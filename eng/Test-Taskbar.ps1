#Requires -Version 7.2
# Interactive smoke test. The PC and Explorer stay running.
[CmdletBinding()]
param([string]$Bundle = 'artifacts/app', [switch]$RealDevices, [switch]$Menus, [switch]$CheckOrder)
$ErrorActionPreference = 'Stop'
$exe = Join-Path (Resolve-Path -LiteralPath $Bundle).Path 'Zancell.Agent.exe'
if (!('ZancellWindowTest' -as [type])) { Add-Type -Path (Join-Path $PSScriptRoot 'TaskbarTest.cs') }

function Wait-ZancellIndicator([int]$ProcessId, [bool]$Child) {
    $deadline = [DateTime]::UtcNow.AddSeconds(4)
    do {
        $h = [ZancellWindowTest]::Find($ProcessId, $Child, 'Zancell.Indicator')
        if ($h -ne 0) {
            # A fast Bluetooth reading may be shown before the receiver answers.
            $rect = [ZancellWindowTest]::Bounds($h)
            $cx = $rect.left + [int](($rect.right - $rect.left) / 2)
            $cy = $rect.top + [int](($rect.bottom - $rect.top) / 2)
            if ([ZancellWindowTest]::Hit($h,$cx,$cy) -eq -1) { return $h }
        }
        Start-Sleep -Milliseconds 50
    } while ([DateTime]::UtcNow -lt $deadline)
    throw 'Two visible groups are required. Check available space, display mode and receiver wake state.'
}

foreach ($child in $false,$true) {
    $name = if ($child) { 'child' } else { 'overlay' }
    $work = Join-Path $PSScriptRoot "../artifacts/bar-$name-$([guid]::NewGuid().ToString('N'))"
    [void][IO.Directory]::CreateDirectory($work)
    $log = Join-Path $work 'run.txt'
    $switches = @('--measure',('"{0}"' -f $log),'12')
    $switches += $child ? '--child' : '--overlay'
    if (!$RealDevices) { $switches += '--demo' }
    $proc = Start-Process -FilePath $exe -WindowStyle Hidden -PassThru -ArgumentList $switches
    try {
        $indicator = Wait-ZancellIndicator $proc.Id $child
        $cls = if ($RealDevices) { 'Zancell.Agent' } else { 'Zancell.Demo' }
        $hostWindow = [ZancellWindowTest]::Find($proc.Id, $false, $cls)
        if ($hostWindow -eq 0) {throw 'No event window'}
        $r = [ZancellWindowTest]::Bounds($indicator)
        $width = $r.right - $r.left
        $mid = [int](($r.top + $r.bottom) / 2)
        $input = foreach ($fraction in 0.06,0.25,0.40,0.60,0.8,0.95) {
            $x = $r.left + [int]($fraction * $width)
            ([ZancellWindowTest]::Hit($indicator,$x,$mid) -eq 1 -and [ZancellWindowTest]::At($indicator,$x,$mid))
        }
        $gap = [ZancellWindowTest]::Hit($indicator, ($r.left + [int]($width / 2)), $mid)
        Write-Output "$name width=$width hit=$($input -join ',') gap=$gap"
        if ($input -contains $false -or $gap -ne -1) { throw 'Indicator or gap failed hit testing.' }
        if ($CheckOrder -and !$child) {
            $x = $r.left + [int]($width * 0.25)
            if (![ZancellWindowTest]::LowerTestOverlay($proc.Id,$indicator)) { throw 'Could not lower test display.' }
            if ([ZancellWindowTest]::At($indicator,$x,$mid)) { throw 'The overlay was not occluded.' }
            $watch = [Diagnostics.Stopwatch]::StartNew()
            [ZancellWindowTest]::CheckOrder($hostWindow)
            while (![ZancellWindowTest]::At($indicator,$x,$mid)) {
                if ($watch.ElapsedMilliseconds -gt 2800) { throw 'Overlay did not reappear in front of the bar.' }
                Start-Sleep -Milliseconds 20
            }
            Write-Output "Z order restored in $($watch.ElapsedMilliseconds) ms, same window"
        }
        if ($Menus) {
            foreach ($position in 0.06,0.25,0.40,0.60,0.80,0.95) {
                [void][ZancellWindowTest]::OpenMenu($indicator, [int]($position*$width), [int](($r.bottom-$r.top)/2))
                $names = [ZancellWindowTest]::InspectMenu($proc.Id, $hostWindow)
                Write-Output "$name menu $position $($names -join ', ')"
                if (($names -join '|') -cnotin ('アプリ更新|設定|終了','Check for updates|Settings|Exit')) {
                    throw 'Unexpected menu items'
                }
            }
        }
        $gdi = [ZancellWindowTest]::GetGuiResources($proc.Handle,0)
        $user = [ZancellWindowTest]::GetGuiResources($proc.Handle,1)
        [ZancellWindowTest]::Power($hostWindow, $false)
        if ([ZancellWindowTest]::Find($proc.Id, $child, 'Zancell.Indicator') -ne 0) { throw 'Indicator was not hidden.' }
        [ZancellWindowTest]::Power($hostWindow, $true)
        [void](Wait-ZancellIndicator $proc.Id $child)
        foreach ($n in 1..3) {
            $watch = [Diagnostics.Stopwatch]::StartNew()
            [ZancellWindowTest]::Rebuild($hostWindow)
            $indicator = Wait-ZancellIndicator $proc.Id $child
            Write-Output "$name simulated shell recreation $n $($watch.ElapsedMilliseconds) ms"
        }
        $dgdi = [ZancellWindowTest]::GetGuiResources($proc.Handle,0) - $gdi
        $duser = [ZancellWindowTest]::GetGuiResources($proc.Handle,1) - $user
        Write-Output "$name GDI change=$dgdi USER change=$duser"
    } finally {
        if (!$proc.WaitForExit(19000) -or $proc.ExitCode -ne 0){ throw 'Agent did not terminate cleanly.' }
        if ([ZancellWindowTest]::Find($proc.Id,$child,'Zancell.Indicator') -ne 0){ throw 'Indicator left behind.' }
    }
}
