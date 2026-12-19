# Unit checks for ImpactStats (mod impact test: window order, trimming, paired interval, verdicts, stop rule).
# Needs no game install.
# Run: powershell -NoProfile -ExecutionPolicy Bypass -File tests\Test-Impact.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'TestCompiler.ps1')
Add-RoslynType -Path @((Join-Path $root 'src/ValheimPerformanceMonitor.Core/ImpactStats.cs'))
$S = [ValheimPerformanceMonitor.Core.ImpactStats]
$script:checks = 0
function Check($condition, $message) {
    if (-not $condition) { throw $message }
    $script:checks++
}
function Near($actual, $expected, $message, $tol = 0.0001) {
    Check ([Math]::Abs($actual - $expected) -lt $tol) "$message (got $actual, expected $expected)"
}
function Windows([double[]]$main, [double[]]$frame) {
    $list = New-Object 'System.Collections.Generic.List[ValheimPerformanceMonitor.Core.ImpactWindow]'
    for ($i = 0; $i -lt $frame.Length; $i++) {
        $w = New-Object ValheimPerformanceMonitor.Core.ImpactWindow
        $w.ModOn = $S::ModOnInWindow($i)
        $w.MainMs = if ($main) { $main[$i] } else { [double]::NaN }
        $w.FrameMs = $frame[$i]
        $w.Frames = 100
        $list.Add($w)
    }
    , $list
}

# ABBA order
$order = (0..7 | ForEach-Object { $S::ModOnInWindow($_) }) -join ','
Check ($order -eq 'True,False,False,True,True,False,False,True') 'ABBA order'

# Trimmed mean drops freeze-sized frames over 4x the median and keeps smaller spikes
$kept = 0
$m = $S::TrimmedMean([double[]]@(10, 10, 10, 10, 100), 0, 5, [ref]$kept)
Near $m 10 'Hitch trimmed'
Check ($kept -eq 4) 'Kept count'
$m = $S::TrimmedMean([double[]]@(10, 10, 10, 30), 0, 4, [ref]$kept)
Near $m 15 'Mod-sized spike kept'
$m = $S::TrimmedMean([double[]]@(5, 10, 20, 30), 1, 2, [ref]$kept)
Near $m 15 'Range respected'
Check ([double]::IsNaN($S::TrimmedMean([double[]]@(), 0, 0, [ref]$kept))) 'Empty is NaN'

# t table
Near $S::TCritical95(5) 2.571 't df 5'
Near $S::TCritical95(200) 1.960 't large df'

# A mod that costs 2 ms: on windows 2 ms slower with small noise
$main = New-Object double[] 16; $frame = New-Object double[] 16
$noise = @(0.05, -0.04, 0.03, -0.02, 0.01, -0.05, 0.04, -0.03, 0.02, -0.01, 0.05, -0.04, 0.03, -0.02, 0.01, 0)
for ($i = 0; $i -lt 16; $i++) {
    $on = $S::ModOnInWindow($i)
    $main[$i] = 8 + $noise[$i] + $(if ($on) { 2 } else { 0 })
    $frame[$i] = 12 + $noise[$i] + $(if ($on) { 2 } else { 0 })
}
$r = $S::Summarize((Windows $main $frame))
Check ($r.Pairs -eq 8) 'Eight pairs'
Check $r.MainThread 'Main thread metric used'
Near $r.MeanMs 2 'Cost mean' 0.1
Check ($r.Verdict -eq $S::Costs) "Costs verdict ($($r.Verdict))"
Check $S::ShouldStop($r) 'Firm cost stops early'
Check ($S::Describe($r) -like 'costs 2.0* ms/frame*on the main thread*FPS with it*') "Describe cost: $($S::Describe($r))"
Check ($r.OffFps -gt $r.OnFps) 'FPS higher without'

# A mod that saves time (a performance mod): on windows faster
for ($i = 0; $i -lt 16; $i++) {
    $on = $S::ModOnInWindow($i)
    $main[$i] = 10 + $noise[$i] - $(if ($on) { 3 } else { 0 })
    $frame[$i] = 14 + $noise[$i] - $(if ($on) { 3 } else { 0 })
}
$r = $S::Summarize((Windows $main $frame))
Check ($r.Verdict -eq $S::Saves) 'Saves verdict'
Check ($S::Describe($r) -like 'saves 3.0*') "Describe saves: $($S::Describe($r))"

# No effect: tiny noise only
for ($i = 0; $i -lt 12; $i++) { $main[$i] = 8 + $noise[$i] / 5; $frame[$i] = 12 + $noise[$i] / 5 }
$r = $S::Summarize((Windows $main[0..11] $frame[0..11]))
Check ($r.Verdict -eq $S::Negligible) "Negligible verdict ($($r.Verdict) $($r.MeanMs) $($r.HalfWidthMs))"
Check $S::ShouldStop($r) 'Negligible stops'
Check ($S::Describe($r) -like 'no measurable effect*') 'Describe negligible'

# Noisy: big spread, small effect -> unclear, keep going until max
$wild = @(3, -2.5, 2, -3, 2.8, -2, 1.5, -3.2, 2.2, -1.8, 3.1, -2.6)
for ($i = 0; $i -lt 12; $i++) { $main[$i] = 10 + $wild[$i]; $frame[$i] = 14 + $wild[$i] }
$r = $S::Summarize((Windows $main[0..11] $frame[0..11]))
Check ($r.Verdict -eq $S::Unclear) "Unclear verdict ($($r.Verdict))"
Check (-not $S::ShouldStop($r)) 'Unclear keeps going'
Check ($S::Describe($r) -like 'unclear*standing still*') 'Describe unclear'

# Minimum pairs: a clear result with too few pairs does not stop yet
for ($i = 0; $i -lt 16; $i++) { $on = $S::ModOnInWindow($i); $main[$i] = 8 + $noise[$i] + $(if ($on) { 2 } else { 0 }); $frame[$i] = 12 + $(if ($on) { 2 } else { 0 }) }
$r = $S::Summarize((Windows $main[0..7] $frame[0..7]))
Check ($r.Pairs -eq 4 -and -not $S::ShouldStop($r)) 'Under minimum pairs keeps going'

# Rejected window drops its pair; frame time fallback when no main thread timing
$ws = Windows $null $frame[0..7]
$ws[2].Rejected = 'moved'
$r = $S::Summarize($ws)
Check ($r.Pairs -eq 3 -and $r.RejectedWindows -eq 1) 'Rejected pair dropped'
Check (-not $r.MainThread) 'Frame fallback'
Check ($S::Describe($r) -like '*of frame time*') 'Fallback described'

# Max pairs always stops
$ws = Windows $main $frame
for ($k = 16; $k -lt 32; $k++) { $w = New-Object ValheimPerformanceMonitor.Core.ImpactWindow; $w.ModOn = $S::ModOnInWindow($k); $w.MainMs = 9; $w.FrameMs = 13; $ws.Add($w) }
$r = $S::Summarize($ws)
Check ($r.Pairs -eq 16 -and $S::ShouldStop($r)) 'Max pairs stops'

# Nothing usable
$r = $S::Summarize((New-Object 'System.Collections.Generic.List[ValheimPerformanceMonitor.Core.ImpactWindow]'))
Check ($r.Verdict -eq $S::Unclear -and $S::Describe($r) -like '*too few*') 'Empty unclear'

Write-Output "PASS: $script:checks impact checks."
