#Requires -Version 7.2
[CmdletBinding()]
param([switch]$Pack, [switch]$SkipPublish,
      [ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
      [ValidatePattern('^[A-Za-z0-9+/]+=*$')][string]$UpdatePublicKey,
      [switch]$UpdateTest,
      [ValidatePattern('^[a-zA-Z0-9_-]+$')][string]$BundleName = 'app')
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path -Parent $PSScriptRoot
Push-Location -LiteralPath $root
try {
    $out = Join-Path $root 'artifacts'
    $bundle = Join-Path $out $BundleName
    $testId = [Guid]::NewGuid().ToString('N')
    $licenses = @('LICENSE', 'THIRD-PARTY-NOTICES.txt')
    $appFiles = @('Zancell.Agent.exe', 'Zancell.Settings.exe', 'libSkiaSharp.dll') + $licenses
    # Leave a running development build intact, including its companion process.
    $inUse = Get-Process -Name 'Zancell.Agent','Zancell.Settings' -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and (Split-Path -Parent $_.Path) -eq $bundle }
    if ($inUse) { $bundle = Join-Path $out "$BundleName-$testId" }
    # Never include unrelated files left in a previous output directory in the package.
    if ((Test-Path -LiteralPath $bundle) -and (Get-ChildItem -LiteralPath $bundle -Force |
            Where-Object { $_.Name -notin $appFiles -or $_.PSIsContainer })) {
        $bundle = Join-Path $out "app-$testId"
    }
    [void][IO.Directory]::CreateDirectory($bundle)
    $apps = @('Agent', 'Settings')
    $properties = @()
    if ($Version) { $properties += "-p:Version=$Version" }
    if ($UpdatePublicKey) { $properties += "-p:ZancellUpdateKey=$UpdatePublicKey" }
    if ($UpdateTest) { $properties += '-p:ZancellUpdateTest=true' }
    if ($SkipPublish -and $properties.Count) { throw 'Release properties require a fresh publish' }
    if ($Pack -and ($UpdateTest -or $UpdatePublicKey)) { throw 'Use Build-Release.ps1 for signed packages' }
    if (!$SkipPublish -or $Pack) { & "$PSScriptRoot/Test-Licenses.ps1" }
    foreach ($app in $apps) {
        $publish = Join-Path $out "publish/$app"
        if (!$SkipPublish) {
            dotnet publish "src/Zancell.$app" -c Release --no-restore -o $publish @properties
            if ($LASTEXITCODE) { throw "Native AOT publish failed for $app" }
        }
        $exe = Join-Path $publish "Zancell.$app.exe"
        if ($Version -and [Diagnostics.FileVersionInfo]::GetVersionInfo($exe).ProductVersion.Split('+')[0] -cne $Version) {
            throw "Unexpected product version in $exe"
        }
        Copy-Item -LiteralPath $exe -Destination $bundle -Force
    }
    Copy-Item -LiteralPath (Join-Path $out 'publish/Settings/libSkiaSharp.dll') -Destination $bundle -Force
    foreach ($name in $licenses) {
        Copy-Item -LiteralPath (Join-Path $root $name) -Destination $bundle -Force
    }
    $agent = Join-Path $bundle 'Zancell.Agent.exe'
    $settings = Join-Path $bundle 'Zancell.Settings.exe'

    function Invoke-ZancellCheck([string]$File, [string[]]$Parameters) {
        $child = Start-Process -FilePath $File -ArgumentList $Parameters -PassThru -WindowStyle Hidden
        if (!$child.WaitForExit(20000) -or $child.ExitCode -ne 0) {
            throw "Verification failed for $File $Parameters (exit $($child.ExitCode))"
        }
    }

    # Japanese satellites must be inside both native images.
    Invoke-ZancellCheck $agent @('--verify')
    Invoke-ZancellCheck $settings @('--verify')
    $hostProcess = Start-Process -FilePath $agent -ArgumentList '--pipe-host',$testId -WindowStyle Hidden -PassThru
    Invoke-ZancellCheck $settings @('--test-pipe', $testId)
    if (!$hostProcess.WaitForExit(17000) -or $hostProcess.ExitCode -ne 0) { throw 'Pipe host failed' }
    Write-Output "AOT startup, localization, native libraries and IPC verified in $bundle"

    if ($Pack) {
        dotnet tool restore
        if ($LASTEXITCODE) { throw 'Could not restore the local Velopack tool' }
        $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($agent).ProductVersion.Split('+')[0]
        $releases = Join-Path $out "packages/$testId"
        # An unsigned local installer must never own the profile or replace the release.
        dotnet tool run vpk -- pack --packId Zancell.Dev --packTitle 'Zancell Dev' --packVersion $version --packDir $bundle `
            --mainExe Zancell.Agent.exe --icon src/Zancell.ico --runtime win-x64 --outputDir $releases
        if ($LASTEXITCODE) { throw 'Velopack packaging failed' }
        $package = Get-ChildItem -Path $releases -Filter '*-full.nupkg' -File | Select-Object -First 1
        $portable = Get-Item -LiteralPath (Join-Path $releases 'Zancell.Dev-win-Portable.zip')
        foreach ($archive in $package,$portable) {
            $zip = [IO.Compression.ZipFile]::OpenRead($archive.FullName)
            try {
                $prefix = if ($archive -eq $portable) { 'current/' } else { 'lib/app/' }
                foreach ($file in $appFiles) {
                    $entry = $zip.GetEntry($prefix + $file)
                    if (!$entry) { throw "Missing $file in $archive" }
                    $source = Get-FileHash -LiteralPath (Join-Path $bundle $file) -Algorithm SHA256
                    $contents = $entry.Open()
                    try { $packed = Get-FileHash -InputStream $contents -Algorithm SHA256 }
                    finally { $contents.Dispose() }
                    if ($packed.Hash -ne $source.Hash) { throw "Unexpected $file contents in $archive" }
                }
            } finally { $zip.Dispose() }
        }
        $manifest = Get-Content -LiteralPath (Join-Path $releases 'releases.win.json') -Raw | ConvertFrom-Json
        $full = @($manifest.Assets | Where-Object { $_.Type -eq 'Full' -and $_.Version -eq $version })
        if ($full.Count -ne 1 -or $full[0].PackageId -cne 'Zancell.Dev' -or $full[0].FileName -cne $package.Name -or
            $full[0].Size -ne $package.Length -or $full[0].SHA256 -ne (Get-FileHash -LiteralPath $package.FullName).Hash) {
            throw 'Full package does not match the update manifest'
        }
        if (!(Test-Path -LiteralPath (Join-Path $releases 'Zancell.Dev-win-Setup.exe') -PathType Leaf)) {
            throw 'Installer missing'
        }
        Write-Output "Local package verified in $releases"
    }
} finally {
    Pop-Location
}
