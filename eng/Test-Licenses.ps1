#Requires -Version 7.2
# Check the notices offline against the Windows dependencies selected by restore.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path -Parent $PSScriptRoot
function Read-ZancellLicense([string]$Path) {
    # The upstream files contain CRLF and some trailing spaces.
    $text = [IO.File]::ReadAllText($Path).ReplaceLineEndings("`n") -creplace '(?m)[ \t]+$', ''
    if ([string]::IsNullOrWhiteSpace($text)) { throw "Empty license file: $Path" }
    return $text.TrimEnd()
}

$license = (Read-ZancellLicense (Join-Path $root 'LICENSE')) -replace '\s+', ' '
$notices = Read-ZancellLicense (Join-Path $root 'THIRD-PARTY-NOTICES.txt')
if ($license -cnotmatch '^MIT License Copyright \(c\) .+ (Permission is hereby granted, .+ DEALINGS IN THE SOFTWARE\.)$') {
    throw 'Missing Zancell MIT license or copyright notice'
}
$mitTerms = $Matches[1]

$packages = @{}
foreach ($app in 'Agent','Settings') {
    $assets = Get-Content -LiteralPath (Join-Path $root "src/Zancell.$app/obj/project.assets.json") -Raw |
        ConvertFrom-Json -AsHashtable
    $targets = @($assets.targets.Keys | Where-Object { $_.EndsWith('/win-x64') })
    if ($targets.Count -ne 1) { throw "Expected one Windows restore target for $app" }
    $target = $targets[0]
    foreach ($item in $assets.targets[$target].GetEnumerator()) {
        if ($item.Value.type -ne 'package') { continue }
        $files = @($item.Value['runtime']?.Keys) + @($item.Value['native']?.Keys)
        if ($files -match '\.(dll|exe)$') {
            $packages[$item.Key] = $assets.packageFolders.Keys
        }
    }
    # Restore lists the Native AOT pack separately from managed/native runtime assets.
    $framework = $assets.project.frameworks[$target.Split('/')[0]]
    $runtime = $framework.downloadDependencies | Where-Object name -EQ 'Microsoft.NETCore.App.Runtime.NativeAOT.win-x64'
    if (!$runtime -or $runtime.version -notmatch '^\[([^,]+),\s*\1\]$') { throw "Missing Native AOT runtime version for $app" }
    $packages["$($runtime.name)/$($Matches[1])"] = $assets.packageFolders.Keys
}

$vpk = (Get-Content -LiteralPath (Join-Path $root '.config/dotnet-tools.json') -Raw | ConvertFrom-Json).tools.vpk.version
if (!$packages.ContainsKey("Velopack/$vpk") -or !$notices.Contains("https://www.nuget.org/packages/vpk/$vpk`n")) {
    throw 'Check the Velopack and vpk versions and notices'
}
foreach ($package in $packages.Keys) {
    if (!$notices.Contains("https://www.nuget.org/packages/$package`n")) {
        throw "Review THIRD-PARTY-NOTICES.txt for $package"
    }
    $folder = $packages[$package] | ForEach-Object { Join-Path $_ $package.ToLowerInvariant() } |
        Where-Object { Test-Path -LiteralPath $_ -PathType Container } | Select-Object -First 1
    if (!$folder) { throw "Missing restored package: $package" }
    if ($package -like 'Velopack/*') {
        # This NuGet package references MIT but ships no LICENSE file.
        $metadata = ([xml](Get-Content -LiteralPath (Join-Path $folder 'velopack.nuspec') -Raw)).package.metadata
        $text = "Copyright © 2021 Caelan Sayler Copyright © 2024 Velopack Ltd. $mitTerms"
        if (!$notices.Contains("https://github.com/velopack/velopack/blob/$($metadata.repository.commit)/LICENSE") -or
            !($notices -replace '\s+', ' ').Contains($text)) { throw 'Review the upstream Velopack license' }
        continue
    }
    $files = @('LICENSE.txt')
    if ($package -like 'SkiaSharp.NativeAssets.Win32/*' -or $package -like 'Microsoft.NETCore.App.Runtime.NativeAOT.win-x64/*') {
        $files += 'THIRD-PARTY-NOTICES.txt'
    }
    foreach ($name in $files) {
        if (!$notices.Contains((Read-ZancellLicense (Join-Path $folder $name)))) {
            throw "Missing or outdated $name for $package in THIRD-PARTY-NOTICES.txt"
        }
    }
}
Write-Output "License notices verified for $(($packages.Keys | Sort-Object) -join ', ') and vpk/$vpk"
