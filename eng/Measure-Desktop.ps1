#Requires -Version 7.2
# Native AOT, fixed readings, real windows off screen. The production app and its data are left alone.
[CmdletBinding()]
param([string]$Bundle = (Join-Path $PSScriptRoot '../artifacts/app'), [ValidateRange(1,500)][int]$Count = 100,
      [ValidateRange(1,5000)][int]$LanguageCount = $Count,
      [ValidateRange(1,300)][int]$IdleSeconds = 60, [ValidateRange(1,100)][int]$FirstStarts = 20,
      [switch]$Child, [switch]$CheckBudget, [switch]$ReuseButtons)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
if (!('ZancellWindowTest' -as [type])) { Add-Type -Path (Join-Path $PSScriptRoot 'TaskbarTest.cs') }
if ($CheckBudget -and ($Count -lt 100 -or $LanguageCount -lt 100 -or $IdleSeconds -lt 60)) {
    throw 'Budget checks require at least 100 iterations and 60 idle seconds.'
}
$dir = (Resolve-Path -LiteralPath $Bundle).Path
$run = Join-Path $PSScriptRoot "../artifacts/desktop-$([guid]::NewGuid().ToString('N'))"
[void][IO.Directory]::CreateDirectory($run)
$rows = [Collections.Generic.List[object]]::new()
$times = [Collections.Generic.List[object]]::new()
$type = [Windows.Automation.AutomationElement]
$frequency = [Diagnostics.Stopwatch]::Frequency

function Wait-ZancellMetric([scriptblock]$Predicate, [string]$Label, [int]$TimeoutMs=5000) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        $value = & $Predicate
        if ($value) { return $value }
        [Threading.Thread]::Sleep(3)
    } while ($timer.ElapsedMilliseconds -lt $TimeoutMs)
    throw "Timeout: $Label"
}

function Add-ZancellTime([string]$Label, [long]$Start, [long]$Finish) {
    if ($Finish -le $Start -or $Start -le 0) { throw "Invalid $Label timestamp ($Start / $Finish)" }
    $times.Add([pscustomobject]@{
        Action=$Label; Trial=$trial; Child=$Child.IsPresent; ReuseButtons=$ReuseButtons.IsPresent; Start=$Start; Finish=$Finish
        Ms=1000.0*($Finish-$Start)/$frequency
    })
}

function Add-ZancellSample([string]$Label, [int]$Index, [Diagnostics.Process]$P, [IntPtr]$H) {
    $P.Refresh()
    $rows.Add([pscustomobject]@{
        Phase=$Label; Index=$Index; Role=$P.ProcessName; Pid=$P.Id; Trial=$trial; Child=$Child.IsPresent
        ReuseButtons=$ReuseButtons.IsPresent
        Qpc=[Diagnostics.Stopwatch]::GetTimestamp(); CPUms=$P.TotalProcessorTime.TotalMilliseconds
        PrivateBytes=$P.PrivateMemorySize64; WS=$P.WorkingSet64; Handles=$P.HandleCount
        GDI=[ZancellWindowTest]::GetGuiResources($P.Handle,0); USER=[ZancellWindowTest]::GetGuiResources($P.Handle,1)
        Revision=[ZancellWindowTest]::Metric($H,3); Frames=[ZancellWindowTest]::Metric($H,4)
        Paints=[ZancellWindowTest]::Metric($H,5); Layouts=[ZancellWindowTest]::Metric($H,6)
        ManagedBytes=[ZancellWindowTest]::Metric($H,8); AllocatedBytes=[ZancellWindowTest]::Metric($H,9)
        Collections=[ZancellWindowTest]::Metric($H,10)
    })
}

function Invoke-ZancellAction([string]$Key, [hashtable]$Patterns) {
    if ($null -ne $Patterns -and $Patterns.ContainsKey($Key)) {
        $Patterns[$Key].Invoke()
        return
    }
    $property = [Windows.Automation.PropertyCondition]::new($type::AutomationIdProperty, $Key)
    $button = Wait-ZancellMetric { $root.FindFirst([Windows.Automation.TreeScope]::Children,$property) } $Key
    $pattern = $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)
    if ($null -ne $Patterns) { $Patterns[$Key] = $pattern }
    $pattern.Invoke()
}

function Test-ZancellEdits([string]$Label, [string]$First, [string]$Second, [int]$Iterations) {
    # Reuse only while both controls remain on the same page of this instance.
    $patterns = if ($ReuseButtons) { @{} } else { $null }
    foreach ($i in 1..$Iterations) {
        $target = 1 + [ZancellWindowTest]::Metric($eventWindow,3)
        $before = [ZancellWindowTest]::Metric($settingsWindow,2)
        $key = if ($i % 2) { $First } else { $Second }
        Invoke-ZancellAction $key $patterns
        try {
            [void](Wait-ZancellMetric {
                [ZancellWindowTest]::Metric($eventWindow,3) -eq $target -and
                [ZancellWindowTest]::Metric($settingsWindow,3) -eq $target -and
                [ZancellWindowTest]::Metric($settingsWindow,2) -gt $before
            } "$Label $i, revision $target")
        } catch {
            # A rejected edit intentionally blocks closing Settings. Release
            # only the failed draft in this isolated run and fail the trial.
            $condition = [Windows.Automation.PropertyCondition]::new($type::AutomationIdProperty,'discard')
            $discard = $root.FindFirst([Windows.Automation.TreeScope]::Children,$condition)
            if ($null -ne $discard -and $root.Current.ProcessId -eq $settings.Id -and
                [ZancellWindowTest]::BenchmarkSettings() -eq $settingsWindow) {
                $discard.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
                [void](Wait-ZancellMetric {
                    $null -eq $root.FindFirst([Windows.Automation.TreeScope]::Children,$condition)
                } 'discard failed benchmark edit')
                throw "Edit rejected at $Label $i, revision $target. See $log"
            }
            throw
        }
        $inputTime = [ZancellWindowTest]::Metric($settingsWindow,1)
        if ($inputTime -le $before) { throw "Failed to capture input for $Label $i" }
        $done = [Math]::Max([ZancellWindowTest]::Metric($settingsWindow,2),[ZancellWindowTest]::Metric($eventWindow,2))
        Add-ZancellTime $Label $inputTime $done
        Add-ZancellSample $Label $i $agent $eventWindow
        Add-ZancellSample $Label $i $settings $settingsWindow
    }
}

if ([ZancellWindowTest]::BenchmarkSettings() -ne [IntPtr]::Zero) { throw 'A benchmark is already running.' }
function Invoke-ZancellTrial([int]$trial) {
    $full = $trial -eq $FirstStarts
    $reopens = if ($full) { $Count } else { 0 }
    $limit = if ($full) { [Math]::Min(1800,120 + $IdleSeconds + $Count * 3 + $LanguageCount) } else { 20 }
    $log = if ($full) { Join-Path $run 'display.txt' } else { Join-Path $run "first-$trial.txt" }
    $arguments = '--benchmark --demo --measure "{0}" {1}' -f $log,$limit
    $arguments += $Child ? ' --child' : ' --overlay'
    $agent = Start-Process -FilePath (Join-Path $dir 'Zancell.Agent.exe') -WindowStyle Hidden -PassThru -ArgumentList $arguments
    $eventWindow = [IntPtr]::Zero
    try {
        $eventWindow = Wait-ZancellMetric {
            if ($agent.HasExited) { throw 'Benchmark Agent failed to start' }
            $h = [ZancellWindowTest]::Find($agent.Id,$false,'Zancell.Measure.Agent')
            if ($h -ne 0 -and [ZancellWindowTest]::Metric($h,0) -gt 0) { $h }
        } 'Agent display'
        Add-ZancellSample 'initial' $trial $agent $eventWindow
        foreach ($iteration in 0..$reopens) {
            if (![ZancellWindowTest]::Settings($eventWindow)) { throw 'Cannot open Settings' }
            $settingsWindow = Wait-ZancellMetric {
                $h = [ZancellWindowTest]::BenchmarkSettings()
                if ($h -ne 0 -and [ZancellWindowTest]::Metric($h,0) -gt 0) { $h }
            } "open $iteration"
            $settings = Get-Process -Id ([ZancellWindowTest]::Owner($settingsWindow))
            if ($settings.Path -ne (Join-Path $dir 'Zancell.Settings.exe')) { throw 'Unexpected test process' }
            $open = if ($iteration -eq 0) { 'first' } else { 'reopen' }
            Add-ZancellTime $open ([ZancellWindowTest]::Metric($eventWindow,1)) ([ZancellWindowTest]::Metric($settingsWindow,0))
            Add-ZancellSample $open $iteration $agent $eventWindow
            Add-ZancellSample $open $iteration $settings $settingsWindow
            if ($full -and !$iteration) {
                $root = $type::FromHandle($settingsWindow)
                [Threading.Thread]::Sleep(500)
                $watch = [Diagnostics.Stopwatch]::StartNew()
                $samples = 0
                do {
                    Add-ZancellSample 'idle' $samples $agent $eventWindow
                    Add-ZancellSample 'idle' $samples $settings $settingsWindow
                    $samples++
                    if ($watch.Elapsed.TotalSeconds -ge $IdleSeconds) { break }
                    Start-Sleep -Milliseconds ([int][Math]::Clamp($IdleSeconds*1000L - $watch.ElapsedMilliseconds,1L,5000L))
                } while ($true)
                foreach ($role in 'Zancell.Agent','Zancell.Settings') {
                    $idle = @($rows | Where-Object { $_.Role -eq $role -and $_.Phase -eq 'idle' })
                    $frames = $idle[-1].Frames - $idle[0].Frames
                    $paints = $idle[-1].Paints - $idle[0].Paints
                    $mem = ($idle | Measure-Object PrivateBytes -Average).Average / 1MB
                    Write-Output "$role idle frames=$frames paints=$paints private=$mem MiB"
                    if ($frames) { throw "Unexpected idle frames from $role" }
                    if ($CheckBudget -and $role -eq 'Zancell.Settings' -and $mem -gt 100) {
                        throw "Settings idle memory exceeded 100 MiB"
                    }
                }
                # Windows can request another copy of a cached bitmap at any time.
                $indicator = [ZancellWindowTest]::TestIndicator($eventWindow,$agent.Id,$Child.IsPresent)
                foreach ($pair in @(@($eventWindow,$indicator), @($settingsWindow,$settingsWindow))) {
                    $frames = [ZancellWindowTest]::Metric($pair[0],4)
                    $paints = [ZancellWindowTest]::Metric($pair[0],5)
                    if ($pair[1] -eq [IntPtr]::Zero) { throw 'Missing window for repaint check' }
                    if ($pair[0] -eq $eventWindow) { [ZancellWindowTest]::LayeredPaint($pair[1]) }
                    elseif (![ZancellWindowTest]::Repaint($pair[1])) { throw 'Cannot request a repaint' }
                    $name = if ($pair[0] -eq $eventWindow) { 'Agent' } else { 'Settings' }
                    [void](Wait-ZancellMetric { [ZancellWindowTest]::Metric($pair[0],5) -gt $paints } "WM_PAINT ($name)" 1200)
                    if ([ZancellWindowTest]::Metric($pair[0],4) -ne $frames) { throw 'WM_PAINT generated an extra frame' }
                }
                Add-ZancellSample 'repaint' 0 $agent $eventWindow
                Add-ZancellSample 'repaint' 0 $settings $settingsWindow
                Test-ZancellEdits 'edit' 'color-1' 'color-2' $Count
                Invoke-ZancellAction 'nav-3'
                $firstLanguage = if ($root.Current.Name -match '設定') { 'lang-1' } else { 'lang-2' }
                $secondLanguage = if ($firstLanguage -eq 'lang-1') { 'lang-2' } else { 'lang-1' }
                Test-ZancellEdits 'language' $firstLanguage $secondLanguage $LanguageCount
                Invoke-ZancellAction 'nav-0'
                [void](Wait-ZancellMetric {
                    $root.FindFirst([Windows.Automation.TreeScope]::Children,
                        [Windows.Automation.PropertyCondition]::new($type::AutomationIdProperty, 'show'))
                } 'devices page')
                if (![ZancellWindowTest]::Shorten($settingsWindow)) { throw 'Resize failed' }
                [Threading.Thread]::Sleep(130)
                Add-ZancellSample 'scroll' 0 $settings $settingsWindow
                foreach ($i in 1..$Count) {
                    $before = [ZancellWindowTest]::Metric($settingsWindow,2)
                    $delta = if ($i % 2) { -120 } else { 120 }
                    if (![ZancellWindowTest]::Scroll($settingsWindow,$delta)) { throw 'Wheel input failed' }
                    [void](Wait-ZancellMetric { [ZancellWindowTest]::Metric($settingsWindow,2) -gt $before } "scroll $i")
                    Add-ZancellTime 'scroll' ([ZancellWindowTest]::Metric($settingsWindow,1)) ([ZancellWindowTest]::Metric($settingsWindow,2))
                    Add-ZancellSample 'scroll' $i $settings $settingsWindow
                }
                $root = $null
            }

            if (![ZancellWindowTest]::Close($settingsWindow) -or !$settings.WaitForExit(4000)) { throw 'Cannot close Settings' }
            $settings.Dispose()
            [Threading.Thread]::Sleep(60)
            if ($full) { Add-ZancellSample 'closed' $iteration $agent $eventWindow }
        }
        if (!$full) { return }
        # Vary the allotted width on our own off-screen bar only. The user's
        # desktop, DPI, monitor configuration and Explorer are unaffected.
        $bar = [IntPtr][ZancellWindowTest]::Metric($eventWindow,11)
        $original = [ZancellWindowTest]::Bounds($bar)
        $width = $original.right - $original.left
        $display = [ZancellWindowTest]::TestIndicator($eventWindow,$agent.Id,$Child.IsPresent)
        $startX = [ZancellWindowTest]::Bounds($display).left
        foreach ($size in 1280,610,$width) {
            $checks = [ZancellWindowTest]::Metric($eventWindow,6)
            if (![ZancellWindowTest]::ResizeTestBar($eventWindow,$agent.Id,$size)) { throw 'Test bar resize failed' }
            [ZancellWindowTest]::DisplayChanged($eventWindow)
            [void](Wait-ZancellMetric {
                [ZancellWindowTest]::Metric($eventWindow,6) -gt $checks
            } "measure bar width $size")
            if ($size -eq 610) {
                [Threading.Thread]::Sleep(300)
                if ([ZancellWindowTest]::Metric($eventWindow,7) -ne 0) { throw 'No safe space, but overlay visible' }
            } else {
                [void](Wait-ZancellMetric {
                    $display = [ZancellWindowTest]::TestIndicator($eventWindow,$agent.Id,$Child.IsPresent)
                    $display -ne 0 -and [ZancellWindowTest]::Bounds($display).left -eq ($startX + $size - $width)
                } "reposition on bar width $size")
            }
            Add-ZancellSample 'width' $size $agent $eventWindow
        }
        $lostAt = [Diagnostics.Stopwatch]::GetTimestamp()
        [ZancellWindowTest]::DestroyTestBar($eventWindow)
        [void](Wait-ZancellMetric { [ZancellWindowTest]::Metric($eventWindow,7) -eq 0 } 'taskbar destruction before restart' 1500)
        Add-ZancellTime 'hide' $lostAt ([Diagnostics.Stopwatch]::GetTimestamp())
        [ZancellWindowTest]::Rebuild($eventWindow)
        [void](Wait-ZancellMetric { [ZancellWindowTest]::Metric($eventWindow,7) -eq 1 } 'taskbar recreation')
        $beforeLayout = [ZancellWindowTest]::Metric($eventWindow,6)
        $beforeFrame = [ZancellWindowTest]::Metric($eventWindow,4)
        [ZancellWindowTest]::DelayLayout($eventWindow)
        [void](Wait-ZancellMetric { [ZancellWindowTest]::Metric($eventWindow,7) -eq 0 } 'late layout retreat')
        [void](Wait-ZancellMetric { [ZancellWindowTest]::Metric($eventWindow,7) -eq 1 } 'late layout recovery')
        if ([ZancellWindowTest]::Metric($eventWindow,6) -lt ($beforeLayout + 2) -or
            [ZancellWindowTest]::Metric($eventWindow,4) -ne ($beforeFrame + 1)) {
            throw 'Stale coordinates were applied or no fresh measurement was made'
        }
        foreach ($i in 1..5) {
            [ZancellWindowTest]::DemoReceiver($eventWindow,$false)
            [void](Wait-ZancellMetric { [ZancellWindowTest]::Metric($eventWindow,12) -eq 1 } 'receiver unplugged')
            $oldParent = [ZancellWindowTest]::Metric($eventWindow,11)
            [ZancellWindowTest]::Power($eventWindow,$false)
            [ZancellWindowTest]::DisplayChanged($eventWindow)
            [ZancellWindowTest]::Rebuild($eventWindow)
            if ([ZancellWindowTest]::Metric($eventWindow,11) -eq $oldParent) { throw 'Test taskbar did not change' }
            [ZancellWindowTest]::DemoReceiver($eventWindow,$true)
            [void](Wait-ZancellMetric { [ZancellWindowTest]::Metric($eventWindow,12) -eq 2 } 'receiver reconnected')
            if ([ZancellWindowTest]::Metric($eventWindow,7) -ne 0) { throw 'Did not stay hidden during suspend' }
            $start = [Diagnostics.Stopwatch]::GetTimestamp()
            [ZancellWindowTest]::Power($eventWindow,$true)
            [void](Wait-ZancellMetric { [ZancellWindowTest]::Metric($eventWindow,7) -eq 1 } 'resume')
            Add-ZancellTime 'recovery' $start ([ZancellWindowTest]::Metric($eventWindow,2))
            if ([ZancellWindowTest]::TestIndicator($eventWindow,$agent.Id,$Child.IsPresent) -eq [IntPtr]::Zero) {
                throw 'No display under the expected parent'
            }
            Add-ZancellSample 'recovery' $i $agent $eventWindow
        }
        Write-Output 'Resize, retreat, layout timeout, stale result and combined recovery verified.'
    } finally {
        if ($eventWindow -ne 0 -and !$agent.HasExited) { [void][ZancellWindowTest]::Close($eventWindow) }
        if (!$agent.WaitForExit(9000) -or $agent.ExitCode -ne 0) { throw 'Agent did not exit cleanly.' }
        $agent.Dispose()
    }
}

Write-Output "Measurement: $run"
try {
    foreach ($trial in 1..$FirstStarts) { Invoke-ZancellTrial $trial }
} finally {
    $rows | Export-Csv -LiteralPath (Join-Path $run 'samples.csv')
    $times | Export-Csv -LiteralPath (Join-Path $run 'times.csv')
}
$budgets = @{ reopen = 300; edit = 50; language = 100 }
$summary = foreach ($group in $times | Group-Object Action) {
    $sorted = @($group.Group.Ms | Sort-Object)
    $n = $sorted.Count
    [pscustomobject]@{
        Action=$group.Name; N=$n; P50ms=$sorted[[Math]::Ceiling(0.5*$n)-1]
        P95ms=$sorted[[Math]::Ceiling(0.95*$n)-1]; MaxMs=$sorted[-1]; BudgetMs=$budgets[$group.Name]
    }
}
$summary | Export-Csv -LiteralPath (Join-Path $run 'summary.csv')
$summary | Format-Table -AutoSize
if ($CheckBudget) {
    $misses = @($summary | Where-Object { $_.BudgetMs -and $_.P95ms -gt $_.BudgetMs })
    if ($misses.Count) { throw "p95 over budget: $($misses.Action -join ', ')" }
}
