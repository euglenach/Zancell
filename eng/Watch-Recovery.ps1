#Requires -Version 7.2
# Observe user-initiated display, power and shell changes. Do not modify the OS or the user's profile.
[CmdletBinding()]
param([string]$Bundle = (Join-Path $PSScriptRoot '../artifacts/app'), [switch]$Child,
      [ValidateRange(15,1700)][int]$Seconds = 900)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (!('ZancellWindowTest' -as [type])) { Add-Type -Path (Join-Path $PSScriptRoot 'TaskbarTest.cs') }
$dir = (Resolve-Path -LiteralPath $Bundle).Path
$mode = if ($Child) { 'child' } else { 'overlay' }
$run = Join-Path $PSScriptRoot "../artifacts/recovery-$mode-$([guid]::NewGuid().ToString('N'))"
[void][IO.Directory]::CreateDirectory($run)
$log = Join-Path $run 'display.txt'
$csv = Join-Path $run 'windows.csv'
$stop = Join-Path $run 'finish'
$arguments = '--measure "{0}" {1}' -f $log,($Seconds + 30)
$arguments += $Child ? ' --child' : ' --overlay'
$agent = Start-Process -FilePath (Join-Path $dir 'Zancell.Agent.exe') -WindowStyle Hidden -PassThru -ArgumentList $arguments
$target = [IntPtr]::Zero
$timer = [Diagnostics.Stopwatch]::StartNew()
Write-Output "Observing $mode, PID $($agent.Id) in $run"
try {
    $previous = $null
    $next = 0L
    while ($timer.Elapsed.TotalSeconds -lt $Seconds -and !$agent.HasExited -and ![IO.File]::Exists($stop)) {
        if ($target -eq 0) { $target = [ZancellWindowTest]::Find($agent.Id,$false,'Zancell.Agent') }
        $shell = [ZancellWindowTest]::ShellBar()
        $explorer = [ZancellWindowTest]::Owner($shell)
        $monitors = [ZancellWindowTest]::Monitors()
        $indicator = [ZancellWindowTest]::Find($agent.Id,$Child.IsPresent,'Zancell.Indicator')
        $copies = [ZancellWindowTest]::Displays($agent.Id)
        $r = [ZancellWindowTest]::Bounds($indicator)
        $width = $r.right - $r.left
        $height = $r.bottom - $r.top
        $now = $timer.ElapsedMilliseconds
        $current = "$monitors $explorer $shell $indicator $copies $($r.left) $($r.top) $width $height"
        if ($previous -ne $current -or $now -ge $next) {
            $hits = 0
            $accepted = 0
            $gap = $false
            if ($indicator -ne 0 -and $width -gt 0) {
                $y = $r.top + [int]($height / 2)
                try {
                    foreach ($fraction in 0.06,0.25,0.40,0.60,0.80,0.95) {
                        $x = $r.left + [int]($fraction * $width)
                        if ([ZancellWindowTest]::Hit($indicator,$x,$y) -eq 1) {
                            $accepted++
                            if ([ZancellWindowTest]::At($indicator,$x,$y)) { $hits++ }
                        }
                    }
                    $gap = [ZancellWindowTest]::Hit($indicator,($r.left + [int]($width/2)),$y) -eq -1
                } catch [TimeoutException] { $hits = -1 }
            }
            $agent.Refresh()
            [pscustomobject]@{
                Utc=[DateTime]::UtcNow.ToString('O'); Ms=$now; Screens=$monitors; Explorer=$explorer
                Bar=$shell; Indicator=$indicator; Count=$copies; X=$r.left; Y=$r.top; W=$width; H=$height
                Hits=$hits; Accepted=$accepted; Gap=$gap; Handles=$agent.HandleCount
                Gdi=[ZancellWindowTest]::GetGuiResources($agent.Handle,0)
                User=[ZancellWindowTest]::GetGuiResources($agent.Handle,1)
            } | Export-Csv -LiteralPath $csv -Append
            $previous = $current
            $next = $now + 5000
        }
        Start-Sleep -Milliseconds 100
    }
} finally {
    if (!$agent.HasExited -and $target -ne 0 -and [ZancellWindowTest]::Owner($target) -eq $agent.Id) {
        [void][ZancellWindowTest]::Close($target)
    }
    if (!$agent.WaitForExit(10000) -or $agent.ExitCode -ne 0) { throw "Agent exited unexpectedly ($($agent.ExitCode))." }
    if ([ZancellWindowTest]::Displays($agent.Id)) { throw 'Display left after exit' }
    $agent.Dispose()
    Write-Output "Saved $run"
}
