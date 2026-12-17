# Unit checks for FrameStatistics and FrameCapture (statistics, thresholds, capture limits).
# Needs no game install.
# Run: powershell -NoProfile -ExecutionPolicy Bypass -File tests\Test-Core.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'TestCompiler.ps1')
Add-RoslynType -Path @(
    (Join-Path $root 'src/ValheimPerformanceMonitor.Core/AnalysisDefinition.cs'),
    (Join-Path $root 'src/ValheimPerformanceMonitor.Core/FrameStatistics.cs'),
    (Join-Path $root 'src/ValheimPerformanceMonitor.Core/FrameCapture.cs')
)
$script:checks = 0
function Check($condition, $message) {
    if (-not $condition) { throw $message }
    $script:checks++
}
function Near($actual, $expected, $message) {
    Check ([Math]::Abs($actual - $expected) -lt 0.0000001) $message
}
$steady = [ValheimPerformanceMonitor.Core.FrameStatistics]::Calculate([double[]](1..1000 | ForEach-Object { 10 }))
Near $steady.AverageFps 100 'Steady FPS'
Near $steady.DurationSeconds 10 'Duration'
Near $steady.PointOnePercentLowFps 100 'Steady tail'
$uneven = [double[]]@(10, 30)
$stats = [ValheimPerformanceMonitor.Core.FrameStatistics]::Calculate($uneven)
Near $stats.AverageFps 50 'Must use frame count / time, not mean instantaneous FPS'
Near $stats.MedianMs 20 'Even median'
Near $stats.P95Ms 29 'Interpolated P95'
Near $stats.P99Ms 29.8 'Interpolated P99'
Near $stats.MinimumFps (1000 / 30) 'Minimum FPS'
Near $stats.MaximumFps 100 'Maximum FPS'
Check ($uneven[0] -eq 10 -and $uneven[1] -eq 30) 'Source preserved'
$tail = [double[]](1..1000 | ForEach-Object { 10 })
$tail[0] = 100
$s = [ValheimPerformanceMonitor.Core.FrameStatistics]::Calculate($tail)
Near $s.OnePercentLowFps (1000 / 19) 'Slowest ten average'
Near $s.PointOnePercentLowFps 10 'Slowest one'
Check ($s.OnePercentTailFrames -eq 10) 'Tail population'
$threshold = [ValheimPerformanceMonitor.Core.FrameStatistics]::Calculate([double[]]@(16.67, 33.33, 50, 100, 101))
Check ($threshold.Above16Point67Ms -eq 4 -and $threshold.Above33Point33Ms -eq 3 -and $threshold.Above50Ms -eq 2 -and $threshold.Above100Ms -eq 1) 'Strict cumulative thresholds'
Near ([ValheimPerformanceMonitor.Core.FrameStatistics]::Calculate([double[]]@(8))).P99Ms 8 'Single sample'
foreach ($bad in @([double[]]@(), [double[]]@(0), [double[]]@(-1), [double[]]@([double]::NaN), [double[]]@([double]::PositiveInfinity))) {
    $threw = $false
    try { [void][ValheimPerformanceMonitor.Core.FrameStatistics]::Calculate($bad) } catch { $threw = $true }
    Check $threw 'Invalid data must be rejected'
}
$capture = [ValheimPerformanceMonitor.Core.FrameCapture]::new(2)
Check (-not $capture.Add(10)) 'Idle capture'
$capture.Start()
Check (-not $capture.Add(0) -and $capture.RejectedSamples -eq 1) 'Rejected sample flag'
Check ($capture.Add(10) -and $capture.Add(20)) 'Capture samples'
Check (-not $capture.Add(30) -and $capture.CapacityExceeded -and -not $capture.IsRecording) 'Overflow stops explicitly'
$copy = $capture.CopySamples()
Check ($copy.Count -eq 2 -and $copy[0] -eq 10 -and $copy[1] -eq 20) 'Chronological copy'
$capture.Start()
Check ($capture.Count -eq 0 -and -not $capture.CapacityExceeded -and $capture.RejectedSamples -eq 0) 'Restart resets'
$threw = $false
try { [void]$capture.CopySamples() } catch { $threw = $true }
Check $threw 'No copy during capture'
$capture.Stop()
Near $stats.MedianFps 50 'Median FPS is reciprocal median time, not median instantaneous FPS'
$boundary = [ValheimPerformanceMonitor.Core.FrameStatistics]::Calculate([double[]]@(8.33, 8.330001))
Check ($boundary.Above8Point33Ms -eq 1) '8.33 threshold is strict'
Check $boundary.InsufficientDuration 'Short run flagged'
Check (-not ([ValheimPerformanceMonitor.Core.FrameStatistics]::Calculate([double[]]@(5000))).InsufficientDuration) 'Exactly five seconds is sufficient'
Check ([ValheimPerformanceMonitor.Core.FrameStatistics]::Calculate([double[]]@(4999.999))).InsufficientDuration 'Just below five seconds flagged'
Check ([ValheimPerformanceMonitor.Core.AnalysisDefinition]::CurrentVersion -eq 2) 'Analysis version independent of plugin'
Write-Output "PASS: $script:checks core checks. This is a host-runtime correctness test, not a Unity overhead test."
