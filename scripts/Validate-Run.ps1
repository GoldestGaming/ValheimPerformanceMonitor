# Recomputes the frame statistics of an exported session from frames.csv and checks them against
# session.json. Throws on the first mismatch; prints a PASS summary otherwise.
# Run: powershell -NoProfile -ExecutionPolicy Bypass -File scripts\Validate-Run.ps1 -SessionDirectory <session folder>
param([Parameter(Mandatory)][string]$SessionDirectory)
$ErrorActionPreference = 'Stop'
$culture = [Globalization.CultureInfo]::InvariantCulture
$session = Get-Content -LiteralPath (Join-Path $SessionDirectory 'session.json') -Raw | ConvertFrom-Json
$rows = @(Import-Csv -LiteralPath (Join-Path $SessionDirectory 'frames.csv'))
if ($rows.Count -eq 0) { throw 'No samples.' }
$values = [double[]]::new($rows.Count)
$sum = 0.0
for ($i = 0; $i -lt $rows.Count; $i++) {
    if ([int]$rows[$i].frame_index -ne $i) { throw "Frame index discontinuity at $i" }
    $value = [double]::Parse($rows[$i].frame_ms, $culture)
    if ([double]::IsNaN($value) -or [double]::IsInfinity($value) -or $value -le 0) { throw "Invalid interval at $i" }
    $values[$i] = $value
    $sum += $value
    $end = [double]::Parse($rows[$i].end_seconds, $culture)
    if ([Math]::Abs($end - $sum / 1000) -gt 1e-8) { throw "Cumulative timestamp mismatch at $i" }
}
[Array]::Sort($values)
# Linear-interpolated percentile of the sorted frame times; p is a fraction (0.95 = P95).
function Percentile([double]$p) {
    $index = ($values.Length - 1) * $p
    $lo = [int][Math]::Floor($index)
    $hi = [int][Math]::Ceiling($index)
    return $values[$lo] + ($values[$hi] - $values[$lo]) * ($index - $lo)
}
# Average FPS over the slowest `fraction` of frames (1% and 0.1% lows).
function Tail([double]$fraction) {
    $count = [int][Math]::Ceiling($values.Length * $fraction)
    $tailSum = 0.0
    for ($j = $values.Length - $count; $j -lt $values.Length; $j++) { $tailSum += $values[$j] }
    return 1000 * $count / $tailSum
}
$expected = [ordered]@{
    Frames = $rows.Count; DurationSeconds = $sum / 1000; AverageFps = 1000 * $rows.Count / $sum
    MinimumFps = 1000 / $values[-1]; MaximumFps = 1000 / $values[0]
    OnePercentLowFps = (Tail 0.01); PointOnePercentLowFps = (Tail 0.001)
    AverageMs = $sum / $rows.Count; MedianMs = (Percentile 0.5); P95Ms = (Percentile 0.95)
    P99Ms = (Percentile 0.99); WorstMs = $values[-1]
    Above16Point67Ms = @($values | Where-Object { $_ -gt 16.67 }).Count
    Above33Point33Ms = @($values | Where-Object { $_ -gt 33.33 }).Count
    Above50Ms = @($values | Where-Object { $_ -gt 50 }).Count
    Above100Ms = @($values | Where-Object { $_ -gt 100 }).Count
    OnePercentTailFrames = [Math]::Ceiling($rows.Count * 0.01)
    PointOnePercentTailFrames = [Math]::Ceiling($rows.Count * 0.001)
}
$analysisVersion = $session.analysisVersion
if ($session.schemaVersion -ge 2) {
    if ($analysisVersion -ne 2) { throw 'Unsupported or missing analysisVersion for schema 2 or later.' }
    $expected['MedianFps'] = 1000 / (Percentile 0.5)
    $expected['Above8Point33Ms'] = @($values | Where-Object { $_ -gt 8.33 }).Count
    $short = ($sum / 1000) -lt 5
    if ($null -eq $session.statistics.InsufficientDuration -or $session.statistics.InsufficientDuration -ne $short) { throw 'Duration validation mismatch.' }
    if (($session.analysisWarnings -contains 'Insufficient Duration') -ne $short) { throw 'Duration warning mismatch.' }
} elseif ($session.schemaVersion -eq 1) {
    if ($null -eq $analysisVersion -and $session.toolVersion -match '^0\.1\.[0-8]$') { $analysisVersion = '1 (inferred legacy)' }
} else { throw 'Unsupported schema version.' }
foreach ($metric in $expected.Keys) {
    if ($null -eq $session.statistics.$metric) { throw "Missing metric: $metric" }
    if ([Math]::Abs([double]$session.statistics.$metric - $expected[$metric]) -gt 1e-8) { throw "Mismatch: $metric" }
}
if (-not (Test-Path -LiteralPath (Join-Path $SessionDirectory 'complete.txt'))) { throw 'Export completion marker missing.' }
[pscustomobject]@{
    Result = 'PASS'; FramesChecked = $rows.Count; MetricsChecked = $expected.Count
    AnalysisVersion = $analysisVersion
    DurationSeconds = $sum / 1000
    ClockDifferenceMicroseconds = ($session.boundaryElapsedSeconds - $sum / 1000) * 1000000
    QualityFlags = $session.qualityFlags; RejectedSamples = $session.rejectedSamples
    CapacityExceeded = $session.capacityExceeded
} | Format-List
