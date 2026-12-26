#Requires -Version 7.5
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Tag,
    [Parameter(Mandatory)][string]$Bundle,
    [Parameter(Mandatory)][string]$PublicKey,
    [Parameter(Mandatory)][string]$Output,
    [string]$Notes, [string]$Previous, [string]$TestKey
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. "$PSScriptRoot/Release.ps1"
$version = Get-ZancellVersion $Tag
$root = Split-Path -Parent $PSScriptRoot
$id = if ($TestKey) { 'Zancell.Test' } else { 'Zancell.App' }
$title = if ($TestKey) { 'Zancell Test' } else { 'Zancell' }
$private = $env:ZANCELL_SIGNING_PFX
$env:ZANCELL_SIGNING_PFX = $null
if (!$TestKey -and !$private) { throw 'Release signing secret missing' }
if (!$Notes) { $Notes = Join-Path $root "releases/$version.json" }
$body = Read-ZancellNotes $Notes
$bundle = (Resolve-Path -LiteralPath $Bundle).Path
$destination = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $destination) { throw 'Use a fresh output folder' }
$licenses = @('LICENSE','THIRD-PARTY-NOTICES.txt')
$expected = @('Zancell.Agent.exe','Zancell.Settings.exe','libSkiaSharp.dll') + $licenses
if (Compare-Object $expected @(Get-ChildItem -LiteralPath $bundle -Force | ForEach-Object Name) -CaseSensitive) {
    throw 'Unexpected bundle contents'
}
foreach ($name in $licenses) {
    if ((Get-ZancellHash (Join-Path $bundle $name)) -ne (Get-ZancellHash (Join-Path $root $name))) {
        throw "Outdated or modified $name in application bundle"
    }
}
$work = (New-Item -ItemType Directory -Path (Join-Path $root "artifacts/pack-$([guid]::NewGuid().ToString('N'))")).FullName
$staging = (New-Item -ItemType Directory -Path (Join-Path $work 'packages')).FullName
$payload = (New-Item -ItemType Directory -Path (Join-Path $work 'app')).FullName
$previousVersion = $null
if ($Previous) {
    $prior = Read-ZancellFeed $Previous $PublicKey $id
    $base = $prior.Assets | Where-Object Type -CEQ 'Full'
    $previousVersion = $base.Version
    if ([version]$previousVersion -ge [version]$version) { throw 'Tag does not advance the previous release' }
    Assert-ZancellAsset $Previous $base
    Copy-Item -LiteralPath (Join-Path $Previous $base.FileName) -Destination $staging
}
function Confirm-ZancellBuild([string]$Directory) {
    foreach ($app in 'Agent','Settings') {
        $file = Join-Path $Directory "Zancell.$app.exe"
        if ([Diagnostics.FileVersionInfo]::GetVersionInfo($file).ProductVersion.Split('+')[0] -cne $version) {
            throw "Unexpected product version in $app"
        }
        $parameters = @('--verify-release',$version)
        if ($app -eq 'Agent') { $parameters += $id,$PublicKey }
        $process = Start-Process -FilePath $file -ArgumentList $parameters -WindowStyle Hidden -PassThru
        if (!$process.WaitForExit(15000) -or $process.ExitCode) { throw "Invalid version, update key or package ID in $app" }
    }
}
foreach ($name in $expected) { Copy-Item -LiteralPath (Join-Path $bundle $name) -Destination $payload }
Confirm-ZancellBuild $payload
$temporary = Join-Path $work 'signing.pfx'
Push-Location -LiteralPath $root
try {
    if ($TestKey) { $pfx = (Resolve-Path -LiteralPath $TestKey).Path }
    else {
        $pfx = $temporary
        [IO.File]::WriteAllBytes($pfx, [Convert]::FromBase64String($private))
        $private = $null
    }
    $cert = [Security.Cryptography.X509Certificates.X509CertificateLoader]::LoadPkcs12FromFile(
        $pfx, $null, [Security.Cryptography.X509Certificates.X509KeyStorageFlags]::EphemeralKeySet)
    try {
        if (!$cert.HasPrivateKey -or (Get-ZancellPublicKey $cert) -cne $PublicKey -or $cert.Subject -cne "CN=$title") {
            throw 'Unexpected release certificate'
        }
        $sign = '/fd SHA256 /f "' + $pfx + '"'
        $options = @('pack','--packId',$id,'--packTitle',$title,'--packVersion',$version,
            '--packDir',$payload,'--mainExe','Zancell.Agent.exe','--icon','src/Zancell.ico',
            '--runtime','win-x64','--outputDir',$staging,'--shortcuts','StartMenuRoot','--signParams',$sign)
        dotnet tool run vpk -- @options
        if ($LASTEXITCODE) { throw 'Velopack signing or packaging failed' }
        $raw = Get-Content -LiteralPath (Join-Path $staging 'releases.win.json') -Raw | ConvertFrom-Json -AsHashtable
        $assets = @($raw.Assets | Where-Object Version -CEQ $version)
        if ($assets.Count -ne (1 + [int][bool]$previousVersion)) { throw 'Missing full or delta package' }
        $package = Join-Path $staging "$id-$version-full.nupkg"
        $files = Get-ZancellPackageContents $package
        $downloads = [ordered]@{}
        foreach ($name in "$id-win-Setup.exe","$id-win-Portable.zip") {
            $downloads[$name] = Get-ZancellHash (Join-Path $staging $name)
        }
        $feed = [ordered]@{ Assets = $assets; Zancell = [ordered]@{
            BaseVersion = $previousVersion; Notes = $body; Files = $files; Downloads = $downloads
        }}
        $index = Join-Path $staging 'releases.win.json'
        $bytes = [Text.Encoding]::UTF8.GetBytes(($feed | ConvertTo-Json -Depth 10 -Compress))
        [IO.File]::WriteAllBytes($index,$bytes)
        $rsa = [Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($cert)
        try {
            $signature = $rsa.SignData($bytes, [Security.Cryptography.HashAlgorithmName]::SHA256,
                [Security.Cryptography.RSASignaturePadding]::Pss)
            [IO.File]::WriteAllBytes("$index.sig",$signature)
        } finally { $rsa.Dispose() }
    } finally { $cert.Dispose() }
} finally {
    if (!$TestKey -and [IO.File]::Exists($temporary)) { [IO.File]::Delete($temporary) }
    Pop-Location
}

# Check the full package and the signed portable copy independently of the build inputs.
$unpacked = Join-Path $work 'portable'
Expand-Archive -LiteralPath (Join-Path $staging "$id-win-Portable.zip") -DestinationPath $unpacked
$current = Join-Path $unpacked 'current'
$paths = [ordered]@{ 'Update.exe' = 'Squirrel.exe'; "$title.exe" = "$($title)_ExecutionStub.exe" }
foreach ($file in $expected + 'sq.version') { $paths["current/$file"] = $file }
foreach ($name in $paths.Keys) {
    $path = Join-Path $unpacked $name
    if ((Get-ZancellHash $path) -ne $files["lib/app/$($paths[$name])"]) {
        throw "Portable and full packages differ at $name"
    }
    if ($name.EndsWith('.exe')) { Assert-ZancellSigned $path $PublicKey }
}
foreach ($name in @('libSkiaSharp.dll') + $licenses) {
    if ((Get-ZancellHash (Join-Path $current $name)) -ne (Get-ZancellHash (Join-Path $bundle $name))) {
        throw "Unexpected $name in portable package"
    }
}
$spec = ([xml](Get-Content -LiteralPath (Join-Path $current 'sq.version') -Raw)).package.metadata
if ($spec.id -cne $id -or $spec.version -cne $version -or $spec.mainExe -cne 'Zancell.Agent.exe' -or
    $spec.channel -cne 'win' -or $spec.rid -cne 'win-x64' -or $spec.shortcutLocations -cne 'StartMenuRoot') {
    throw 'Invalid Windows package metadata'
}
Confirm-ZancellBuild $current
foreach ($app in 'Agent','Settings') {
    $process = Start-Process -FilePath (Join-Path $current "Zancell.$app.exe") -ArgumentList '--verify' -WindowStyle Hidden -PassThru
    if (!$process.WaitForExit(20000) -or $process.ExitCode) { throw "$app failed the portable Native AOT test" }
}
$verified = (New-Item -ItemType Directory -Path (Join-Path $work 'verified')).FullName
foreach ($file in @('releases.win.json','releases.win.json.sig') + @($downloads.Keys) + @($assets | ForEach-Object FileName)) {
    Copy-Item -LiteralPath (Join-Path $staging $file) -Destination $verified
}
[void](Test-ZancellRelease $verified $PublicKey $id $version)
[void][IO.Directory]::CreateDirectory((Split-Path -Parent $destination))
[IO.Directory]::Move($verified,$destination)
Write-Output "Verified $id $version with $($assets.Count) update package(s) in $destination"
