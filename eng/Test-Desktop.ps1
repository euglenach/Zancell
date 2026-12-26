#Requires -Version 7.2
# Only the demo instance is addressed. -Isolated keeps both windows off screen and skips shell menus.
[CmdletBinding()]
param([string]$Bundle = (Join-Path $PSScriptRoot '../artifacts/app'), [switch]$Isolated, [switch]$Child)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
if (!('ZancellWindowTest' -as [type])) { Add-Type -Path (Join-Path $PSScriptRoot 'TaskbarTest.cs') }
$dir = (Resolve-Path -LiteralPath $Bundle).Path
$session = Join-Path $PSScriptRoot "../artifacts/ui-check-$([guid]::NewGuid().ToString('N'))"
[void][IO.Directory]::CreateDirectory($session)
$log = Join-Path $session 'run.txt'
$settingsPath = Join-Path $session 'measure.settings.json'
$type = [Windows.Automation.AutomationElement]
$children = [Windows.Automation.TreeScope]::Children
$agentClass = if ($Isolated) { 'Zancell.Measure.Agent' } else { 'Zancell.Demo' }
$settingsClassName = if ($Isolated) { 'Zancell.Measure.Settings' } else { 'Zancell.Preview.Settings' }
$settingsClass = [Windows.Automation.PropertyCondition]::new($type::ClassNameProperty, $settingsClassName)
$mode = if ($Isolated) { '--demo --benchmark' } else { '--demo' }
$mode += $Child ? ' --child' : ' --overlay'
if ($type::RootElement.FindFirst($children, $settingsClass)) { throw 'Another preview is running.' }

function Wait-ZancellCheck([scriptblock]$Condition, [string]$Description) {
    $until = [DateTime]::UtcNow.AddSeconds(4)
    do {
        $value = & $Condition
        if ($value) { return $value }
        Start-Sleep -Milliseconds 40
    } while ([DateTime]::UtcNow -lt $until)
    throw "Timed out: $Description"
}

function Find-ZancellControl([string]$Id) {
    $byId = [Windows.Automation.PropertyCondition]::new($type::AutomationIdProperty, $Id)
    Wait-ZancellCheck { $window.FindFirst($children, $byId) } $Id
}

function Invoke-ZancellButton([string]$Id) {
    $button = Find-ZancellControl $Id
    $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function Switch-ZancellTaskbar([bool]$Show) {
    $control = Find-ZancellControl 'show-taskbar'
    $toggle = $control.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
    $state = if ($Show) { [Windows.Automation.ToggleState]::On } else { [Windows.Automation.ToggleState]::Off }
    $placement = if ($Show) { 'Automatic' } else { 'Tray' }
    if ($toggle.Current.ToggleState -eq $state) { throw "Unexpected starting state: $state" }
    $toggle.Toggle()
    [void](Wait-ZancellCheck {
        $toggle.Current.ToggleState -eq $state -and (Read-ZancellTestSettings).placement -eq $placement
    } "saved taskbar toggle $state")
    if ($Isolated) {
        [void](Wait-ZancellCheck { [ZancellWindowTest]::Metric($hostWindow,7) -eq [int]$Show } "taskbar $state")
    }
}

function Invoke-ZancellIndicatorClick([double]$At, [double]$ReleaseAt = $At) {
    $indicator = [ZancellWindowTest]::TestIndicator($hostWindow, $agent.Id, $Child.IsPresent)
    if ($indicator -eq [IntPtr]::Zero) { throw 'Missing test indicator' }
    $r = [ZancellWindowTest]::Bounds($indicator)
    $width = $r.right - $r.left
    $x = [int]($At * $width)
    $y = [int](($r.bottom - $r.top) / 2)
    $hit = [ZancellWindowTest]::Hit($indicator, $r.left + $x, $r.top + $y)
    $gap = $At -eq 0.50 -and [ZancellWindowTest]::Metric($hostWindow,12) -eq 2
    if (($gap -and $hit -ne -1) -or (!$gap -and $hit -ne 1)) { throw "Unexpected hit at $At" }
    [ZancellWindowTest]::LeftClick($indicator, $x, $y, [int]($ReleaseAt * $width))
}

function Wait-ZancellDevice([string]$Id) {
    $label = (Find-ZancellControl "select-$Id").Current.Name
    $field = (Find-ZancellControl 'name').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    [void](Wait-ZancellCheck {
        $name = $field.Current.Value
        $name -and $label.StartsWith($name, [StringComparison]::Ordinal)
    } "device details for $Id")
}

function Read-ZancellTray([switch]$List) {
    if (![ZancellWindowTest]::TrayMenu($hostWindow, $List.IsPresent)) { throw 'Could not open the tray menu.' }
    [ZancellWindowTest]::InspectMenu($agent.Id, $hostWindow)
}

function Read-ZancellTestSettings {
    # Do not interfere with ReplaceFile while observing the saved revision. Open the
    # actual file directly and allow a short rename window, without hiding JSON errors.
    $share = [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete
    for ($attempt = 0; $attempt -lt 10; ++$attempt) {
        try {
            $stream = [IO.File]::Open($settingsPath, 'Open', 'Read', $share)
            try {
                $reader = [IO.StreamReader]::new($stream)
                try { $json = $reader.ReadToEnd() } finally { $reader.Dispose() }
            } finally { $stream.Dispose() }
            return ($json | ConvertFrom-Json)
        } catch [IO.IOException] {
            if ($attempt -eq 9) { throw }
            Start-Sleep -Milliseconds 15
        }
    }
}

$hostWindow = [IntPtr]::Zero
$startup = if ($Isolated) { $mode } else { "$mode --settings" }
$agent = Start-Process -FilePath (Join-Path $dir 'Zancell.Agent.exe') -PassThru -WindowStyle Hidden `
    -ArgumentList ('{0} --measure "{1}" 28' -f $startup,$log)
try {
    if ($Isolated) {
        $hostWindow = Wait-ZancellCheck {
            $h = [ZancellWindowTest]::Find($agent.Id, $false, $agentClass)
            if ($h -ne [IntPtr]::Zero -and [ZancellWindowTest]::Metric($h,7) -eq 1) { $h }
        } 'isolated taskbar'
        $strip = [ZancellWindowTest]::TestIndicator($hostWindow, $agent.Id, $Child.IsPresent)
        $r = [ZancellWindowTest]::Bounds($strip)
        $frames = [ZancellWindowTest]::Metric($hostWindow,4)
        $points = 0.06,0.23,0.33,0.61,0.78,0.88
        $width = $r.right - $r.left
        $y = [int](($r.bottom - $r.top) / 2)
        # Raise only the private bar. No explicit layout or order message is sent to the Agent.
        foreach ($attempt in 1..5) {
            if (![ZancellWindowTest]::RaiseTestBar($hostWindow, $agent.Id)) { throw 'Failed to raise test bar' }
            [void](Wait-ZancellCheck {
                foreach ($at in $points) {
                    if (![ZancellWindowTest]::At($strip, $r.left + [int]($width * $at), $r.top + $y)) { return $false }
                }
                return $true
            } 'automatic taskbar order recovery')
        }
        if ($frames -ne [ZancellWindowTest]::Metric($hostWindow,4)) { throw 'Reordering rebuilt the display' }
        Write-Output "Taskbar order and input restored without repainting (child=$Child)"
        foreach ($at in $points + 0.50) {
            [ZancellWindowTest]::HoverAndLeave($strip, [int]($width * $at), $y)
            if ($at -ne 0.50) { $frames += 2 }
            if ($frames -ne [ZancellWindowTest]::Metric($hostWindow,4)) { throw "Unexpected hover frame count at $at" }
        }
        Write-Output 'Verified hover and leave on both devices, with no redraw in the gap'
        Invoke-ZancellIndicatorClick 0.50
        Invoke-ZancellIndicatorClick 0.06 0.88
        if ([ZancellWindowTest]::Metric($hostWindow,1) -ne 0) { throw 'Gap or drag opened Settings' }
        Invoke-ZancellIndicatorClick 0.88
    }
    $window = Wait-ZancellCheck { $type::RootElement.FindFirst($children, $settingsClass) } 'Settings'
    $process = Get-Process -Id $window.Current.ProcessId
    if ($agent.HasExited -or $process.Path -ne (Join-Path $dir 'Zancell.Settings.exe')) { throw 'Unexpected process' }
    $hostWindow = [ZancellWindowTest]::Find($agent.Id, $false, $agentClass)
    if ($hostWindow -eq 0) { throw 'No agent window' }
    if ($Isolated) {
        Wait-ZancellDevice 'demo-b'
        Invoke-ZancellButton 'nav-3'
        [void](Find-ZancellControl 'lang-0')
        # Alternate devices so a missed click at any icon, number or percent sign fails.
        foreach ($at in 0.06,0.61,0.23,0.78,0.33) {
            Invoke-ZancellIndicatorClick $at
            if ($at -lt 0.5) { Wait-ZancellDevice 'demo-a' } else { Wait-ZancellDevice 'demo-b' }
        }
        if (Test-Path -LiteralPath $settingsPath) { throw 'Navigation changed user settings' }
    }
    [void][ZancellWindowTest]::Settings($hostWindow)
    Start-Sleep -Milliseconds 180
    if ($type::RootElement.FindAll($children, $settingsClass).Count -ne 1) { throw 'Duplicate settings windows' }
    $edit = Find-ZancellControl 'name'
    $edit.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue('テスト A')
    if ($Isolated) {
        Invoke-ZancellIndicatorClick 0.61
        Wait-ZancellDevice 'demo-b'
    }
    [void](Wait-ZancellCheck { Test-Path -LiteralPath $settingsPath } 'settings file')
    [void](Wait-ZancellCheck { (Read-ZancellTestSettings).devices[0].name -eq 'テスト A' } 'Japanese name')
    if ($Isolated) {
        if ((Read-ZancellTestSettings).devices[1].name) { throw 'Name applied to wrong device' }
        Invoke-ZancellIndicatorClick 0.23
        Wait-ZancellDevice 'demo-a'
    }
    Invoke-ZancellButton 'color-2'
    [void](Wait-ZancellCheck { (Read-ZancellTestSettings).devices[0].color -eq 'Mint' } 'color')
    Invoke-ZancellButton 'higher'
    [void](Wait-ZancellCheck { (Read-ZancellTestSettings).devices[0].threshold -eq 21 } 'threshold')
    $toggle = (Find-ZancellControl 'show').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
    $toggle.Toggle()
    [void](Wait-ZancellCheck { (Read-ZancellTestSettings).devices[0].show -eq $false } 'visibility')
    if ($Isolated) {
        [void](Wait-ZancellCheck { [ZancellWindowTest]::Metric($hostWindow,12) -eq 1 } 'one visible device')
        Invoke-ZancellIndicatorClick 0.50
        Wait-ZancellDevice 'demo-b'
        Invoke-ZancellButton 'select-demo-a'
        Wait-ZancellDevice 'demo-a'
    }
    $toggle.Toggle()
    [void](Wait-ZancellCheck { (Read-ZancellTestSettings).devices[0].show -eq $true } 'restore visibility')
    Invoke-ZancellButton 'right'
    [void](Wait-ZancellCheck { (Read-ZancellTestSettings).devices[1].name -eq 'テスト A' } 'order')
    if ($Isolated) {
        [void](Wait-ZancellCheck {
            [ZancellWindowTest]::Metric($hostWindow,3) -eq [ZancellWindowTest]::Metric([IntPtr]$window.Current.NativeWindowHandle,3)
        } 'reordered taskbar')
        Invoke-ZancellIndicatorClick 0.23
        Wait-ZancellDevice 'demo-b'
        Invoke-ZancellIndicatorClick 0.88
        Wait-ZancellDevice 'demo-a'
        Write-Output "Taskbar click targets, reuse, name edit, hidden devices and order verified (child=$Child)"
    }
    Invoke-ZancellButton 'nav-1'
    Invoke-ZancellButton 'theme-2'
    [void](Wait-ZancellCheck { (Read-ZancellTestSettings).theme -eq 'Dark' } 'dark theme')
    Invoke-ZancellButton 'nav-3'
    Switch-ZancellTaskbar $false
    if (!$Isolated) {
        $trayRows = @(Read-ZancellTray -List)
        if ($trayRows.Count -ne 6 -or $trayRows[1] -notmatch 'テスト A' -or $trayRows[2] -ne '') {
            throw "Tray list or order failed: $trayRows"
        }
    }
    Switch-ZancellTaskbar $true
    Invoke-ZancellButton 'lang-1'
    [void](Wait-ZancellCheck { $window.Current.Name -match 'Settings' -and
        (Read-ZancellTestSettings).language -eq 'en' } 'English window')
    [void](Wait-ZancellCheck { (Find-ZancellControl 'show-taskbar').Current.Name -eq 'Show battery levels on the taskbar · On' } 'English toggle')
    if (!$Isolated -and ((Read-ZancellTray) -join '|') -cne 'Check for updates|Settings|Exit') { throw 'English Agent menu' }
    Invoke-ZancellButton 'updates'
    [void](Wait-ZancellCheck { (Find-ZancellControl 'update-back').Current.HelpText -match 'development build' } 'offline demo explanation')
    Invoke-ZancellButton 'update-back'
    # Keep the last good file open without sharing delete access. File.Replace must fail,
    # leaving both the selected language and the on-disk version unchanged.
    $fileLock = [IO.File]::Open($settingsPath, 'Open', 'Read', 'Read')
    try {
        Invoke-ZancellButton 'lang-2'
        [void](Find-ZancellControl 'retry')
        if ($window.Current.Name -notmatch 'Settings' -or (Read-ZancellTestSettings).language -ne 'en') {
            throw 'The failed language edit did not roll back'
        }
    } finally { $fileLock.Dispose() }
    Invoke-ZancellButton 'retry'
    [void](Wait-ZancellCheck { $window.Current.Name -match '設定' } 'Japanese window')
    if ((Read-ZancellTestSettings).language -ne 'ja') { throw 'The language retry was not saved' }
    [void](Wait-ZancellCheck { (Find-ZancellControl 'show-taskbar').Current.Name -eq 'タスクバーにバッテリー残量を表示する・オン' } 'Japanese toggle')
    if (!$Isolated -and ((Read-ZancellTray) -join '|') -cne 'アプリ更新|設定|終了') { throw 'Japanese Agent menu' }
    if (![ZancellWindowTest]::Updates($hostWindow,$agent.Id)) { throw 'Could not open updates from Agent' }
    [void](Wait-ZancellCheck { (Find-ZancellControl 'update-back').Current.HelpText -match '開発版' } 'Japanese demo explanation')
    Invoke-ZancellButton 'update-back'
    Write-Output 'Verified both manual update routes and localized demo status'
    Invoke-ZancellButton 'lang-0'
    [void](Wait-ZancellCheck { (Read-ZancellTestSettings).language -eq 'system' } 'system language')
    Invoke-ZancellButton 'lang-2'
    [void](Wait-ZancellCheck { (Read-ZancellTestSettings).language -eq 'ja' } 'Japanese selection')
    Invoke-ZancellButton 'nav-0'
    $value = (Find-ZancellControl 'name').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
    if ($value -ne 'テスト A') { throw 'Selected device changed' }
    Invoke-ZancellButton 'reset-name'
    [void](Wait-ZancellCheck { $null -eq (Read-ZancellTestSettings).devices[1].name } 'reset')
    # Close during the input debounce period. The confirmed edit must reach disk before exit.
    $edit = Find-ZancellControl 'name'
    $edit.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue('終了直前の編集')
    $closed = if ($Isolated) { [ZancellWindowTest]::Close([IntPtr]$window.Current.NativeWindowHandle) }
              else { $process.CloseMainWindow() }
    $exited = $process.WaitForExit(3500)
    if (!$exited -or ($null -ne $process.ExitCode -and $process.ExitCode -ne 0) -or $agent.HasExited) {
        throw "Lifetime check failed (close=$closed exited=$exited code=$($process.ExitCode) agentExited=$($agent.HasExited))"
    }
    if ((Read-ZancellTestSettings).devices[1].name -ne '終了直前の編集') { throw 'Last edit was lost on close' }
    [void][ZancellWindowTest]::Settings($hostWindow)
    $window = Wait-ZancellCheck { $type::RootElement.FindFirst($children, $settingsClass) } 'Settings reopened'
    $again = Get-Process -Id $window.Current.ProcessId
    if ($again.Path -ne (Join-Path $dir 'Zancell.Settings.exe')) { throw 'Unexpected Settings process' }
    [void](Find-ZancellControl 'show')
    if ((Find-ZancellControl 'select-demo-b').Current.BoundingRectangle.Top -ge
        (Find-ZancellControl 'select-demo-a').Current.BoundingRectangle.Top) { throw 'Order was not restored.' }
    if ($window.Current.Name -notmatch '設定') { throw 'Language was not restored.' }
    Invoke-ZancellButton 'nav-3'
    Switch-ZancellTaskbar $false
    [void][ZancellWindowTest]::Close($hostWindow)
    if (!$again.WaitForExit(4000)) { throw 'Agent failed to close Settings' }
    Write-Output "UI Automation, single instance, reopen and shutdown verified in $session"
} finally {
    if ($hostWindow -ne [IntPtr]::Zero -and !$agent.HasExited -and [ZancellWindowTest]::Owner($hostWindow) -eq $agent.Id) { [void][ZancellWindowTest]::Close($hostWindow) }
    if (!$agent.WaitForExit(34000) -or $agent.ExitCode -ne 0) { throw 'Agent did not terminate cleanly.' }
}

# Reuse only the test's saved settings and start both processes from scratch.
$restartLog = Join-Path $session 'restart.txt'
$hostWindow = [IntPtr]::Zero
$agent = Start-Process -FilePath (Join-Path $dir 'Zancell.Agent.exe') -PassThru -WindowStyle Hidden `
    -ArgumentList ('{0} --settings --measure "{1}" 12' -f $mode,$restartLog)
try {
    $window = Wait-ZancellCheck { $type::RootElement.FindFirst($children, $settingsClass) } 'Full restart'
    $again = Get-Process -Id $window.Current.ProcessId
    $hostWindow = [ZancellWindowTest]::Find($agent.Id, $false, $agentClass)
    if ($hostWindow -eq 0 -or $again.Path -ne (Join-Path $dir 'Zancell.Settings.exe')) { throw 'Unexpected test windows' }
    $saved = Find-ZancellControl 'select-demo-a'
    if ($saved.Current.Name -notmatch '終了直前の編集' -or $window.Current.Name -notmatch '設定') {
        throw 'Restart lost the last device name or language'
    }
    if (!$Isolated) {
        $trayRows = @(Read-ZancellTray -List)
        if ($trayRows.Count -ne 6 -or $trayRows[1] -notmatch '終了直前の編集' -or $trayRows[-1] -ne '終了') {
            throw 'The restarted Agent did not restore name, order and menu language'
        }
    } else {
        if ([ZancellWindowTest]::Metric($hostWindow,7) -ne 0) { throw 'Taskbar was shown after restarting with the toggle off' }
    }
    Invoke-ZancellButton 'nav-3'
    Switch-ZancellTaskbar $true
    Write-Output 'Verified the taskbar toggle survives a full restart and restores the display'
    [void][ZancellWindowTest]::Close($hostWindow)
    if (!$again.WaitForExit(4000)) { throw 'Restarted Settings did not close' }
    Write-Output 'Confirmed both processes restored the last saved settings'
} finally {
    if ($hostWindow -ne [IntPtr]::Zero -and !$agent.HasExited -and [ZancellWindowTest]::Owner($hostWindow) -eq $agent.Id) { [void][ZancellWindowTest]::Close($hostWindow) }
    if (!$agent.WaitForExit(18000) -or $agent.ExitCode -ne 0) { throw 'Restarted Agent did not terminate cleanly.' }
}
