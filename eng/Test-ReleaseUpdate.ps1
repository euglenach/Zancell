#Requires -Version 7.5
# An isolated desktop integration test. Accepts only test builds with the matching key.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Baseline, [Parameter(Mandatory)][string]$Next,
    [Parameter(Mandatory)][string]$PublicKey, [string]$Installed,
    [switch]$Cached, [switch]$CorruptDelta, [switch]$CorruptFull, [switch]$Disconnect, [switch]$Interrupt)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. "$PSScriptRoot/Release.ps1"
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
if (!('ZancellWindowTest' -as [type])) { Add-Type -Path (Join-Path $PSScriptRoot 'TaskbarTest.cs') }
$first = Test-ZancellRelease $Baseline $PublicKey 'Zancell.Test'
$second = Test-ZancellRelease $Next $PublicKey 'Zancell.Test'
$initial = $first.Assets | Where-Object Type -CEQ 'Full'
$target = $second.Assets | Where-Object Type -CEQ 'Full'
$delta = $second.Assets | Where-Object Type -CEQ 'Delta'
if (!$delta -or $second.Zancell.BaseVersion -ne $initial.Version) { throw 'Expected adjacent test releases' }
if (@($Cached, $CorruptDelta, $CorruptFull, $Disconnect, $Interrupt, $Installed | Where-Object { $_ }).Count -gt 1) {
    throw 'Only interrupt a fresh portable test copy, one fault per run'
}
if ([ZancellWindowTest]::BenchmarkSettings() -ne 0) { throw 'Another benchmark is active' }
$work = (New-Item -ItemType Directory -Path (Join-Path $PSScriptRoot "../artifacts/update-test-$([guid]::NewGuid().ToString('N'))")).FullName
Write-Output "Update test in $work"
$feed = (New-Item -ItemType Directory -Path (Join-Path $work 'feed')).FullName
if ($Installed) {
    $app = (Resolve-Path -LiteralPath $Installed).Path
    $entry = Get-ItemProperty -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Zancell.Test'
    if ($entry.InstallLocation -ne $app -or $entry.DisplayVersion -ne $initial.Version) { throw 'Unexpected installed app' }
} else {
    $app = Join-Path $work 'portable'
    Expand-Archive -LiteralPath (Join-Path $Baseline 'Zancell.Test-win-Portable.zip') -DestinationPath $app
    if ($CorruptDelta -or $Cached) {
        [void][IO.Directory]::CreateDirectory((Join-Path $app 'packages'))
        Copy-Item -LiteralPath (Join-Path $Baseline $initial.FileName) -Destination (Join-Path $app 'packages')
    }
}
$agentExe = Join-Path $app 'current/Zancell.Agent.exe'
$settingsExe = Join-Path $app 'current/Zancell.Settings.exe'
foreach ($file in $agentExe,$settingsExe) { Assert-ZancellSigned $file $PublicKey }
function Assert-ZancellInstalledLicenses($Manifest) {
    foreach ($name in 'LICENSE','THIRD-PARTY-NOTICES.txt') {
        if ((Get-ZancellHash (Join-Path $app "current/$name")) -ne $Manifest.Zancell.Files["lib/app/$name"]) {
            throw "Installed $name differs from signed package"
        }
    }
}
Assert-ZancellInstalledLicenses $first
$log = Join-Path $work 'requests.log'
$profile = Join-Path $work 'measure.settings.json'
$sample = [ordered]@{
    schemaVersion = 1; language = 'ja'; theme = 'Dark'; placement = 'Automatic'
    devices = @(@{id='demo-b';name='検証用マウス';threshold=27;color='Mint'},@{id='demo-a';name='Earbuds';threshold=11})
}
[IO.File]::WriteAllText($profile, ($sample | ConvertTo-Json -Depth 4))
$profileHash = Get-ZancellHash $profile
$type = [Windows.Automation.AutomationElement]
$children = [Windows.Automation.TreeScope]::Children

function Wait-ZancellUpdate([scriptblock]$Check, [string]$Description, [int]$Seconds = 12) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        try { $value = & $Check; if ($value) { return $value } }
        catch [Windows.Automation.ElementNotAvailableException] { }
        Start-Sleep -Milliseconds 80
    } while ($timer.Elapsed.TotalSeconds -lt $Seconds)
    if (Test-Path -LiteralPath $log) { Write-Host (Get-Content -LiteralPath $log -Tail 15) }
    $w = [ZancellWindowTest]::BenchmarkSettings()
    if ($w -ne 0) {
        $nodes = $type::FromHandle($w).FindAll($children,[Windows.Automation.Condition]::TrueCondition)
        foreach ($node in $nodes) { Write-Host $node.Current.AutomationId $node.Current.HelpText }
    }
    throw "Timed out waiting for $Description"
}
function Find-ZancellUpdateControl([string]$Id) {
    $byId = [Windows.Automation.PropertyCondition]::new($type::AutomationIdProperty, $Id)
    $h = [ZancellWindowTest]::BenchmarkSettings()
    if ($h -eq 0) { return }
    $window = $type::FromHandle($h)
    # During rollback and retry the old HWND can disappear between FindWindow
    # and FromHandle. Only inspect a live peer at the exact test path.
    if (!$window) { return }
    $processId = $window.Current.ProcessId
    if (!$processId) { return }
    $peer = Get-Process -Id $processId -ErrorAction SilentlyContinue
    if (!$peer -or !$peer.Path) { return }
    if ($peer.Path -ne $settingsExe) { throw 'Unexpected Settings process' }
    $window.FindFirst($children,$byId)
}
function Test-ZancellUpdateText([string]$Id, [string]$Text) {
    $control = Find-ZancellUpdateControl $Id
    return $control -and $control.Current.HelpText.Contains($Text)
}
function Invoke-ZancellUpdateControl([string]$Id) {
    $control = Wait-ZancellUpdate { Find-ZancellUpdateControl $Id } $Id
    $control.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
}
function Start-ZancellTestAgent {
    $arg = '--demo --settings --benchmark --measure "{0}" 120' -f (Join-Path $work 'run.txt')
    $p = Start-Process -FilePath $agentExe -ArgumentList $arg -WindowStyle Hidden -PassThru
    [void](Wait-ZancellUpdate { Find-ZancellUpdateControl 'nav-3' } 'isolated Settings')
    return $p
}
function Stop-ZancellTestAgent {
    foreach ($p in Get-Process -Name 'Zancell.Agent' -ErrorAction SilentlyContinue | Where-Object Path -EQ $agentExe) {
        $hostWindow = [ZancellWindowTest]::Find($p.Id,$false,'Zancell.Measure.Agent')
        if ($hostWindow -ne 0) { [void][ZancellWindowTest]::Close($hostWindow) }
        if (!$p.WaitForExit(10000)) { throw 'Isolated Agent did not exit' }
    }
}
function Set-ZancellDamagedCopy([string]$File) {
    $source = [IO.File]::ReadAllBytes((Join-Path $Next $File))
    $source[10] = $source[10] -bxor 1
    [IO.File]::WriteAllBytes((Join-Path $feed $File), $source)
}
function Get-ZancellPackages {
    if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log | Where-Object { $_ -like '*.nupkg' } }
}
function Set-ZancellFeed {
    $assets = foreach ($file in Get-ChildItem -LiteralPath $Next -File) {
        Copy-Item -LiteralPath $file.FullName -Destination $feed -Force
        @{ name=$file.Name; browser_download_url="https://github.com/euglenach/Zancell/releases/download/v$($target.Version)/$($file.Name)" }
    }
    $release = @{name="v$($target.Version)"; prerelease=$false; assets=@($assets); published_at='2026-01-02T10:00:00Z'}
    $json = ConvertTo-Json -InputObject @($release) -Depth 6
    [IO.File]::WriteAllText((Join-Path $feed 'github.json'), $json)
}
try {
    $agent = Start-ZancellTestAgent
    Invoke-ZancellUpdateControl 'nav-3'
    Invoke-ZancellUpdateControl 'updates'
    [void](Wait-ZancellUpdate { Test-ZancellUpdateText 'update-retry' '接続' } 'offline explanation')
    Set-ZancellFeed
    Set-ZancellDamagedCopy 'releases.win.json.sig'
    Invoke-ZancellUpdateControl 'update-retry'
    [void](Wait-ZancellUpdate { Test-ZancellUpdateText 'update-retry' '署名' } 'signature rejection')
    Copy-Item -LiteralPath (Join-Path $Next 'releases.win.json.sig') -Destination $feed -Force
    Invoke-ZancellUpdateControl 'update-retry'
    $offer = Wait-ZancellUpdate { Find-ZancellUpdateControl 'update-later' } 'verified offer'
    $expectedNotes = $second.Zancell.Notes['ja'] ?? $second.Zancell.Notes['en']
    if (!$offer.Current.HelpText.Contains($target.Version) -or !$offer.Current.HelpText.Contains($expectedNotes)) {
        throw 'Missing localized release notes'
    }
    Invoke-ZancellUpdateControl 'update-later'
    [void](Wait-ZancellUpdate { Find-ZancellUpdateControl 'updates' } 'General after Later')
    Stop-ZancellTestAgent
    $agent = Start-ZancellTestAgent
    if (@(Get-ZancellPackages).Count -or (Get-ZancellHash $profile) -ne $profileHash) { throw 'Deferral changed local data' }
    Write-Output 'Connection failure, signature rejection, localized notes and Later across restart passed'
    $h = [ZancellWindowTest]::Find($agent.Id,$false,'Zancell.Measure.Agent')
    if (![ZancellWindowTest]::Updates($h,$agent.Id)) { throw 'Unable to request updates from the Agent' }
    [void](Wait-ZancellUpdate { Find-ZancellUpdateControl 'update-install' } 'Agent update route')
    if ($CorruptDelta) { Set-ZancellDamagedCopy $delta.FileName }
    if ($CorruptFull -or $Disconnect) {
        $disconnectFile = Join-Path $work 'disconnect'
        if ($Disconnect) { [IO.File]::WriteAllText($disconnectFile, '') }
        else { Set-ZancellDamagedCopy $target.FileName }
        Invoke-ZancellUpdateControl 'update-install'
        $reason = if ($Disconnect) { '接続' } else { '署名' }
        [void](Wait-ZancellUpdate { Test-ZancellUpdateText 'update-retry' $reason } 'failed download')
        if ($agent.HasExited -or (Get-ZancellHash $profile) -ne $profileHash -or (Test-Path -LiteralPath "$profile.update.json")) {
            throw 'Failed update changed app state'
        }
        if ($Disconnect) { [IO.File]::Delete($disconnectFile) }
        else { Copy-Item -LiteralPath (Join-Path $Next $target.FileName) -Destination $feed -Force }
        Invoke-ZancellUpdateControl 'update-retry'
        Write-Output 'Interrupted or corrupt package rejected before handoff'
    }
    $gate = Join-Path $work 'hold-exit'
    if ($Interrupt) { [IO.File]::WriteAllText($gate,'') }
    Invoke-ZancellUpdateControl 'update-install'
    if ($Interrupt) {
        [void](Wait-ZancellUpdate { Test-Path -LiteralPath (Join-Path $work 'handoff') } 'Velopack waiting for exit' 30)
        $staged = (Resolve-Path -LiteralPath (Join-Path $app "packages/$($target.FileName)")).Path
        if ((Split-Path -Parent $staged) -ne (Join-Path $work 'portable/packages') -or
            !(Test-Path -LiteralPath "$profile.update.json")) { throw 'Unexpected handoff location' }
        # Withdraw our test copy only after the updater has started. Simulate an
        # incomplete settings migration in the separate benchmark profile.
        [IO.File]::Move($staged, (Join-Path $work 'interrupted.nupkg'))
        [IO.File]::WriteAllText($profile, '{"schemaVersion":254}')
        [IO.File]::Delete($gate)
    }
    [void](Wait-ZancellUpdate { $agent.HasExited } 'Agent to hand off to Velopack' 30)
    if ($Interrupt) {
        [void](Wait-ZancellUpdate { Test-ZancellUpdateText 'update-retry' '更新前' } 'Velopack rollback to previous version' 45)
        foreach ($file in $agentExe,$settingsExe) {
            if ([Diagnostics.FileVersionInfo]::GetVersionInfo($file).ProductVersion.Split('+')[0] -ne $initial.Version) {
                throw 'Wrong version after rollback'
            }
        }
        if ((Get-ZancellHash $profile) -ne $profileHash -or !(Test-Path -LiteralPath "$profile.after-update") -or
            (Test-Path -LiteralPath "$profile.update.json")) { throw 'Did not recover settings' }
        Write-Output 'Velopack restarted the prior release and the original settings were restored'
        Invoke-ZancellUpdateControl 'update-retry'
        Invoke-ZancellUpdateControl 'update-install'
    }
    [void](Wait-ZancellUpdate { Test-ZancellUpdateText 'update-back' '更新しました' } 'restarted app' 45)
    Assert-ZancellInstalledLicenses $second
    foreach ($file in $agentExe,$settingsExe) {
        Assert-ZancellSigned $file $PublicKey
        if ([Diagnostics.FileVersionInfo]::GetVersionInfo($file).ProductVersion.Split('+')[0] -ne $target.Version) {
            throw "Unexpected version in $file"
        }
    }
    if ((Get-ZancellHash $profile) -ne $profileHash -or (Get-ZancellHash "$profile.before-update") -ne $profileHash -or
        (Test-Path -LiteralPath "$profile.update.json")) { throw 'Settings migration mismatch' }
    $requests = @(Get-ZancellPackages)
    Write-Output "Updated to $($target.Version), exact settings retained, packages requested: $($requests -join ', ')"
    if ($CorruptDelta) {
        if ($requests.Count -ne 2 -or $requests[0] -ne $delta.FileName -or $requests[1] -ne $target.FileName) {
            throw 'Missing fallback to full download'
        }
    } elseif ($Installed -or $Cached) {
        if ($requests.Count -ne 1 -or $requests[0] -ne $delta.FileName) { throw 'Delta was not used alone' }
    } elseif ($requests -notcontains $target.FileName) { throw 'Full package not requested' }
    Invoke-ZancellUpdateControl 'update-back'
    Invoke-ZancellUpdateControl 'lang-1'
    [void](Wait-ZancellUpdate { $control = Find-ZancellUpdateControl 'updates'; $control -and $control.Current.Name -ceq 'Check for updates' } 'live English UI')
    Invoke-ZancellUpdateControl 'updates'
    [void](Wait-ZancellUpdate { Test-ZancellUpdateText 'update-back' 'up to date' } 'latest release')
    Write-Output 'English UI and current version confirmed'
} finally { Stop-ZancellTestAgent }
