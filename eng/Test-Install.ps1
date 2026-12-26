#Requires -Version 7.5
# Explicit, interactive-machine test. Never install the production package here.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Baseline, [Parameter(Mandatory)][string]$Next,
      [Parameter(Mandatory)][string]$PublicKey)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. "$PSScriptRoot/Release.ps1"

$first = Test-ZancellRelease $Baseline $PublicKey 'Zancell.Test'
$second = Test-ZancellRelease $Next $PublicKey 'Zancell.Test'
$old = ($first.Assets | Where-Object Type -CEQ 'Full').Version
$new = ($second.Assets | Where-Object Type -CEQ 'Full').Version
if ($old -cne $second.Zancell.BaseVersion -or ![Environment]::UserInteractive) { throw 'Expected adjacent test versions on a desktop' }

$registry = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Zancell.Test'
$link = Join-Path ([Environment]::GetFolderPath('Programs')) 'Zancell Test.lnk'
$parent = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../artifacts'))
$root = Join-Path $parent "install-test-$([guid]::NewGuid().ToString('N'))"
$updater = Join-Path $root 'Update.exe'
foreach ($path in $registry, $link, $root, (Join-Path $env:LOCALAPPDATA 'Zancell.Test')) {
    if (Test-Path -LiteralPath $path) { throw "Existing test installation at $path" }
}

function Assert-ZancellTestInstallation {
    $registration = Get-ItemProperty -LiteralPath $registry
    if ($registration.DisplayName -cne 'Zancell Test' -or $registration.DisplayVersion -notin $old,$new -or
        $registration.InstallLocation -ne $root -or (Resolve-Path -LiteralPath $root).Path -ne $root -or
        (Split-Path -Parent $root) -ne $parent -or (Get-Item -LiteralPath $root).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
        $registration.QuietUninstallString -cne ('"' + $updater + '" --uninstall --silent')) {
        throw 'Unexpected application, version, installer path or registration'
    }
    Assert-ZancellSigned $updater $PublicKey
    return $registration.DisplayVersion
}

function Assert-ZancellTestShortcut {
    if (!(Test-Path -LiteralPath $link -PathType Leaf)) { throw 'No test shortcut' }
    $shell = New-Object -ComObject WScript.Shell
    $target = $shell.CreateShortcut($link).TargetPath
    if (!$target -or !$target.StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Unexpected test shortcut target'
    }
    Assert-ZancellSigned $target $PublicKey
    Write-Output "Verified Start menu target $target"
}

$setup = (Resolve-Path -LiteralPath (Join-Path $Baseline 'Zancell.Test-win-Setup.exe')).Path
Write-Output "Installing Zancell Test $old at $root"
$process = Start-Process -FilePath $setup -ArgumentList ('--silent --installto "{0}"' -f $root) -WindowStyle Hidden -PassThru
if (!$process.WaitForExit(40000) -or $process.ExitCode) { throw 'Test setup failed' }
try {
    if ((Assert-ZancellTestInstallation) -cne $old) { throw 'Wrong initial version' }
    Assert-ZancellTestShortcut
    & "$PSScriptRoot/Test-ReleaseUpdate.ps1" -Baseline $Baseline -Next $Next -PublicKey $PublicKey -Installed $root
    if ((Assert-ZancellTestInstallation) -cne $new) { throw 'Wrong version after applying the update' }
    Assert-ZancellTestShortcut
} finally {
    # Only remove our own fresh installation after validating its registration and signer again.
    [void](Assert-ZancellTestInstallation)
    if (Get-Process -Name Zancell.Agent,Zancell.Settings -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and $_.Path.StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase) }) {
        throw 'A test process is still running'
    }
    $process = Start-Process -FilePath $updater -ArgumentList '--uninstall','--silent' -WorkingDirectory $parent -WindowStyle Hidden -PassThru
    if (!$process.WaitForExit(40000) -or $process.ExitCode) { throw 'Test uninstall failed' }
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ((Test-Path -LiteralPath $root) -or (Test-Path -LiteralPath $link) -or (Test-Path -LiteralPath $registry)) {
        if ($timer.Elapsed.TotalSeconds -gt 10) { throw 'Test installation, shortcut or registration was not removed' }
        Start-Sleep -Milliseconds 250
    }
    Write-Output 'Zancell Test installation, shortcut and registration removed'
}
