# Checks SessionExport output (JSON, CSV, summary text, escaping) and the saved-result reader.
# Run: powershell -NoProfile -ExecutionPolicy Bypass -File tests\Test-Export.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'TestCompiler.ps1')
$sources = @(
    (Join-Path $root 'src\ValheimPerformanceMonitor.Core\AnalysisDefinition.cs'),
    (Join-Path $root 'src\ValheimPerformanceMonitor.Plugin\BenchmarkResult.cs'),
    (Join-Path $root 'src\ValheimPerformanceMonitor.Core\FrameStatistics.cs'),
    (Join-Path $root 'src\ValheimPerformanceMonitor.Plugin\SessionExport.cs')
)
Add-RoslynType -Path $sources -Json
$checks = 0
function Check($condition, $message) {
    if (-not $condition) { throw $message }
    $script:checks++
}
$samples = [double[]]@(10, 20, 100)
$stats = [ValheimPerformanceMonitor.Core.FrameStatistics]::Calculate($samples)
# Built from char codes: Windows PowerShell reads a BOM-less script as ANSI.
$jp = -join ([char[]](0x65E5, 0x672C, 0x8A9E))
$session = [ValheimPerformanceMonitor.SessionExport]::new("Ocean, `"$jp`"", 'A/B', [DateTime]::UtcNow, 60, 0.13, 'manual', 'focus_lost;', 0, $false, @{unityVersion='test'}, $samples, $stats)
$previous = [Threading.Thread]::CurrentThread.CurrentCulture
try {
    [Threading.Thread]::CurrentThread.CurrentCulture = [Globalization.CultureInfo]::GetCultureInfo('de-DE')
    $directory = $session.Write((Join-Path $root 'outputs\export-tests'))
} finally { [Threading.Thread]::CurrentThread.CurrentCulture = $previous }
$json = Get-Content (Join-Path $directory 'session.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$csv = @(Import-Csv (Join-Path $directory 'frames.csv') -Encoding UTF8)
Check ($json.benchmark -eq "Ocean, `"$jp`"") 'Unicode/quotes JSON round trip'
Check ($csv.Count -eq 3) 'CSV frame count'
Check ($csv[0].frame_ms -eq '10' -and $csv[1].frame_ms -eq '20' -and $csv[2].frame_ms -eq '100') 'Chronological CSV'
$sum = 0.0
foreach ($row in $csv) { $sum += [double]::Parse($row.frame_ms, [Globalization.CultureInfo]::InvariantCulture) }
Check ([Math]::Abs($json.statistics.AverageFps - 3000 / $sum) -lt 1e-9) 'Independent CSV FPS'
Check ([Math]::Abs([double]::Parse($csv[-1].end_seconds, [Globalization.CultureInfo]::InvariantCulture) - $sum / 1000) -lt 1e-9) 'Independent CSV duration'
Check (Test-Path (Join-Path $directory 'complete.txt')) 'Completion marker'
Check ((Get-Content (Join-Path $directory 'summary.txt') -Raw -Encoding UTF8).Contains('focus_lost')) 'Summary quality flags'
$second = $session.Write((Join-Path $root 'outputs\export-tests'))
Check ($second -ne $directory) 'Unique output directory'
$threw = $false
try { [void]$session.Write((Join-Path $directory 'complete.txt')) } catch { $threw = $true }
Check $threw 'Invalid output path surfaces failure'
Check ($json.analysisVersion -eq 2 -and $json.schemaVersion -eq 4 -and $json.toolVersion -match '^\d+\.\d+\.\d+$') 'Independent version fields'
Check ($json.statistics.MedianFps -eq 50 -and $json.statistics.Above8Point33Ms -eq 3) 'New metrics survive JSON'
Check ($json.analysisWarnings -contains 'Insufficient Duration' -and $json.qualityFlags.Contains('insufficient_duration;')) 'Duration warning exported'
$saved = [ValheimPerformanceMonitor.SavedBenchmark]::Read((Get-Content (Join-Path $directory 'session.json') -Raw -Encoding UTF8))
Check ($saved.AnalysisVersion -eq 2 -and -not $saved.AnalysisVersionInferred -and $saved.MedianFps -eq 50) 'New result reader'
$json.PSObject.Properties.Remove('analysisVersion')
$json.PSObject.Properties.Remove('analysisWarnings')
$json.schemaVersion = 1
$json.toolVersion = '0.1.8'
foreach ($key in @('MedianFps','Above8Point33Ms','InsufficientDuration')) { $json.statistics.PSObject.Properties.Remove($key) }
$legacy = [ValheimPerformanceMonitor.SavedBenchmark]::Read(($json | ConvertTo-Json -Depth 20))
Check ($legacy.AnalysisVersion -eq 1 -and $legacy.AnalysisVersionInferred) 'Known legacy analysis identified'
Check ($null -eq $legacy.MedianFps -and $null -eq $legacy.Above8Point33Ms -and $null -eq $legacy.InsufficientDuration) 'Missing legacy fields remain unknown'
Check ($null -eq $legacy.Document['analysisVersion']) 'Reader does not alter original metadata'
$json.toolVersion = '9.9.9'
$unknown = [ValheimPerformanceMonitor.SavedBenchmark]::Read(($json | ConvertTo-Json -Depth 20))
Check ($null -eq $unknown.AnalysisVersion) 'Unknown unversioned analysis not invented'
$longRaw = [double[]]@(2500,2500)
$longStats = [ValheimPerformanceMonitor.Core.FrameStatistics]::Calculate($longRaw)
$manual = [ValheimPerformanceMonitor.SessionExport]::new('Manual', 'Test', [DateTime]::UtcNow, 60, 5, 'manual', '', 0, $false, @{}, $longRaw, $longStats)
Check ($manual.Result.QualityFlags -eq '' -and $manual.Result.AnalysisWarnings.Length -eq 0) 'Manual stop is not a quality warning'
Check ($session.Summary.Contains('Median FPS: 50.00') -and $session.Summary.Contains('Analysis version: 2') -and $session.Summary.Contains('Insufficient Duration')) 'TXT metrics versions warnings'
Write-Output "PASS: $checks export checks. Fixtures: $directory"
