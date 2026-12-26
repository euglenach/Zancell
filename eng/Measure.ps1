#Requires -Version 7.2
# Run on an interactive desktop without an existing instance of this mode.
[CmdletBinding()]
param(
    [ValidateRange(10, 1200)][int]$Seconds = 600,
    [ValidateRange(1, 100)][int]$Reopens = 3,
    [switch]$Child, [switch]$Demo, [switch]$AgentOnly, [switch]$Isolated, [switch]$CheckBudget,
    [string]$Bundle = (Join-Path $PSScriptRoot '../artifacts/app')
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
if (!('ZancellWindowTest' -as [type])) { Add-Type -Path (Join-Path $PSScriptRoot 'TaskbarTest.cs') }
$dir = (Resolve-Path -LiteralPath $Bundle).Path
if ($CheckBudget -and ($Seconds -lt 600 -or !$Isolated -or $Demo)) {
    throw 'The idle budget requires -Isolated -AgentOnly, two live devices and at least 600 seconds.'
}
if ($Isolated -and !$AgentOnly) { throw 'Isolated idle measurements require -AgentOnly.' }
$run = Join-Path $PSScriptRoot "../artifacts/measurement-$([Guid]::NewGuid().ToString('N'))"
[void][IO.Directory]::CreateDirectory($run)
$log = Join-Path $run 'display.txt'
$limit = $Seconds + 25 + $(if (!$AgentOnly) { 90 + $Reopens * 5 } else { 0 })
$arguments = @('--measure', ('"{0}"' -f $log), $limit)
$arguments += $Child ? '--child' : '--overlay'
if ($Demo) { $arguments += '--demo' }
$cls = if ($Demo) { 'Zancell.Demo' } else { 'Zancell.Agent' }
if ($Isolated) {
    $arguments += '--benchmark'
    $cls = 'Zancell.Measure.Agent'
}
$formClass = if ($Demo) { 'Zancell.Preview.Settings' } else { 'Zancell.Settings' }
$type = [Windows.Automation.AutomationElement]
$children = [Windows.Automation.TreeScope]::Children
$byClass = [Windows.Automation.PropertyCondition]::new($type::ClassNameProperty, $formClass)
$byTab = [Windows.Automation.PropertyCondition]::new($type::AutomationIdProperty, 'show')
$agent = Start-Process -FilePath (Join-Path $dir 'Zancell.Agent.exe') -WindowStyle Hidden -PassThru -ArgumentList $arguments
$hostWindow = [IntPtr]::Zero
function Measure-ZancellProcess([Diagnostics.Process]$Instance, [int]$Duration, [string]$File) {
    $Instance.Refresh()
    $cpu = $Instance.TotalProcessorTime.TotalMilliseconds
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $samples = do {
        $Instance.Refresh()
        [PSCustomObject]@{
            ElapsedMs = $clock.ElapsedMilliseconds
            CPUms = $Instance.TotalProcessorTime.TotalMilliseconds - $cpu
            PrivateBytes = $Instance.PrivateMemorySize64
            WS = $Instance.WorkingSet64
            Handles = $Instance.HandleCount
            GDI = [ZancellWindowTest]::GetGuiResources($Instance.Handle,0)
            USER = [ZancellWindowTest]::GetGuiResources($Instance.Handle,1)
            Frames = if ($Isolated) { [ZancellWindowTest]::Metric($hostWindow,4) }
            Paints = if ($Isolated) { [ZancellWindowTest]::Metric($hostWindow,5) }
            Devices = if ($Isolated) { [ZancellWindowTest]::Metric($hostWindow,12) }
            Shown = if ($Isolated) { [ZancellWindowTest]::Metric($hostWindow,7) }
        }
        if ($clock.Elapsed.TotalSeconds -ge $Duration) { break }
        Start-Sleep -Milliseconds ([Math]::Min(5000,[int]([Math]::Max(1, $Duration * 1000 - $clock.ElapsedMilliseconds))))
    } while ($true)
    $samples | Export-Csv (Join-Path $run $File)
    $summary = [PSCustomObject]@{
        Process = $Instance.ProcessName
        CPUPercentOfOneCore = 100 * $samples[-1].CPUms / $samples[-1].ElapsedMs
        MeanPrivateMiB = ($samples | Measure-Object PrivateBytes -Average).Average / 1MB
        MeanWorkingSetMiB = ($samples | Measure-Object WS -Average).Average / 1MB
        HandleChange = $samples[-1].Handles - $samples[0].Handles
        Frames = if ($Isolated) { $samples[-1].Frames - $samples[0].Frames }
        Paints = if ($Isolated) { $samples[-1].Paints - $samples[0].Paints }
    }
    $summary
    if ($CheckBudget) {
        if ($samples | Where-Object { $_.Devices -ne 2 -or $_.Shown -ne 1 }) {
            throw 'Two visible devices were not present throughout the run'
        }
        if ($summary.CPUPercentOfOneCore -gt 0.1 -or $summary.MeanPrivateMiB -gt 20) {
            throw 'Average CPU time or private memory exceeded the Agent budget'
        }
    }
}
try {
    Start-Sleep -Seconds 5
    $hostWindow = [ZancellWindowTest]::Find($agent.Id, $false, $cls)
    if ($hostWindow -eq 0 -or $agent.HasExited) { throw 'Agent not running or an instance is already open.' }
    $indicator = if ($Isolated) { [ZancellWindowTest]::TestIndicator($hostWindow,$agent.Id,$Child.IsPresent) }
                 else { [ZancellWindowTest]::Find($agent.Id, $Child.IsPresent, 'Zancell.Indicator') }
    if ($indicator -eq [IntPtr]::Zero) { throw 'No taskbar display.' }
    if ($Isolated) { Write-Output "Visible devices: $([ZancellWindowTest]::Metric($hostWindow,12))" }
    Write-Output "Measuring $run"
    Measure-ZancellProcess $agent $Seconds 'agent.csv'
    if (!$AgentOnly) {
        $launch = [Collections.Generic.List[double]]::new()
        foreach ($i in 0..$Reopens) {
            $timer = [Diagnostics.Stopwatch]::StartNew()
            if (![ZancellWindowTest]::Settings($hostWindow)) { throw 'Could not request Settings' }
            do {
                Start-Sleep -Milliseconds 10
                $window = $type::RootElement.FindFirst($children, $byClass)
                if ($window -and $window.FindFirst($children,$byTab)) { break }
                if ($timer.Elapsed.TotalSeconds -gt 5) { throw 'Settings did not become interactive' }
            } while ($true)
            $launch.Add($timer.Elapsed.TotalMilliseconds)
            $p = Get-Process -Id $window.Current.ProcessId
            if ($p.Path -ne (Join-Path $dir 'Zancell.Settings.exe')) { throw 'Unexpected Settings application' }
            if ($i -eq 0) {
                Measure-ZancellProcess $p 60 'settings.csv'
                $agent.Refresh()
                Write-Output "Agent with Settings open: $($agent.PrivateMemorySize64) bytes"
            }
            if (!$p.CloseMainWindow() -or !$p.WaitForExit(4000)) { throw 'Settings did not exit' }
            Start-Sleep -Milliseconds 250
        }
        $sorted = @($launch | Select-Object -Skip 1 | Sort-Object)
        $launch | Set-Content (Join-Path $run 'startup-ms.txt')
        Write-Output "First=$($launch[0]) ms. Reopen n=$Reopens p50=$($sorted[[Math]::Ceiling(.50*$Reopens)-1]) ms p95=$($sorted[[Math]::Ceiling(.95*$Reopens)-1]) ms"
        $agent.Refresh()
        Write-Output "Agent after Settings exited: $($agent.PrivateMemorySize64) bytes"
    }
} finally {
    if ($hostWindow -ne 0 -and !$agent.HasExited) { [void][ZancellWindowTest]::Close($hostWindow) }
    if (!$agent.WaitForExit(10000) -or $agent.ExitCode -ne 0) { throw 'Agent did not terminate cleanly.' }
    $agent.Dispose()
    Write-Output "Results: $run"
}
