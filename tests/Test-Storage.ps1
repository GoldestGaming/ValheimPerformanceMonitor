# Checks RunStorage pruning and history listing against throwaway run folders under outputs\storage-tests.
# Run: powershell -NoProfile -ExecutionPolicy Bypass -File tests\Test-Storage.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'TestCompiler.ps1')
$plugin = Join-Path $root 'src\ValheimPerformanceMonitor.Plugin'
$sources = @(@('RunStorage.cs', 'HistoryCompare.cs', 'BenchmarkResult.cs') | ForEach-Object { Join-Path $plugin $_ }) + @(Get-ChildItem (Join-Path $root 'src\ValheimPerformanceMonitor.Core') -Filter *.cs | ForEach-Object FullName)
Add-RoslynType -Path $sources -Json
$fixture = Join-Path $root ('outputs\storage-tests\' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($fixture) | Out-Null
$checks = 0
function Check($condition, $message) { if (-not $condition) { throw $message }; $script:checks++ }
function New-Run([string]$base, [string]$date, [string]$time) {
    $path = Join-Path $base ($date + '\' + $time + '-' + [Guid]::NewGuid().ToString('N'))
    [IO.Directory]::CreateDirectory($path) | Out-Null
    [IO.File]::WriteAllText((Join-Path $path 'session.json'), '{"schemaVersion":1,"toolVersion":"0.1.0","timingSource":"Unity.Time.unscaledDeltaTime","rawFramesFile":"frames.csv"}')
    [IO.File]::WriteAllText((Join-Path $path 'summary.txt'), 'test')
    [IO.File]::WriteAllText((Join-Path $path 'frames.csv'), 'test')
    [IO.File]::WriteAllText((Join-Path $path 'complete.txt'), 'All benchmark files written successfully.')
    return $path
}
$old = New-Run $fixture '2026-09-18' '100000-000'
$middle = New-Run $fixture '2026-09-19' '100000-000'
$new = New-Run $fixture '2026-09-20' '100000-000'
Check ([ValheimPerformanceMonitor.RunStorage]::Prune($fixture, 0) -eq 0) 'Zero disables automatic deletion'
Check (Test-Path $old) 'Unlimited preserves oldest'
Check ([ValheimPerformanceMonitor.RunStorage]::Prune($fixture, 2) -eq 1) 'Keep newest two across dates'
Check (-not (Test-Path $old) -and (Test-Path $middle) -and (Test-Path $new)) 'Correct oldest removed'
Check (-not (Test-Path (Split-Path $old))) 'Empty date directory removed'
$pinned = New-Run $fixture '2026-09-17' '100000-000'
[IO.File]::WriteAllText((Join-Path $pinned 'KEEP.txt'), '')
$incomplete = New-Run $fixture '2026-09-17' '110000-000'
# Delete only an explicitly created fixture file, never user data.
[IO.File]::Delete((Join-Path $incomplete 'complete.txt'))
$extra = New-Run $fixture '2026-09-17' '120000-000'
[IO.File]::WriteAllText((Join-Path $extra 'notes.txt'), 'preserve')
$malformed = New-Run $fixture '2026-09-17' '130000-000'
[IO.File]::WriteAllText((Join-Path $malformed 'session.json'), 'invalid json')
$nested = New-Run $fixture '2026-09-17' '140000-000'
[IO.Directory]::CreateDirectory((Join-Path $nested 'private')) | Out-Null
$rollback = New-Run $fixture '2026-09-16' '100000-000'
Check ([ValheimPerformanceMonitor.RunStorage]::Prune($fixture, 1, $rollback) -eq 2) 'Just exported run protected after clock rollback'
Check (Test-Path $rollback) 'Latest export preserved regardless of timestamp'
Check ([ValheimPerformanceMonitor.RunStorage]::Clear($fixture) -eq 1) 'Manual clear removes eligible runs'
foreach ($path in @($pinned, $incomplete, $extra, $malformed, $nested)) { Check (Test-Path $path) 'Protected/unknown/incomplete run preserved' }
Check ([ValheimPerformanceMonitor.RunStorage]::Clear($fixture) -eq 0) 'Repeated clear safe'
Check ([ValheimPerformanceMonitor.RunStorage]::Clear((Join-Path $fixture 'missing')) -eq 0) 'Missing root safe'
# Junction points to another fixture; cleanup must not traverse it.
$outside = Join-Path $root ('outputs\storage-tests\outside-' + [Guid]::NewGuid().ToString('N'))
$outsideRun = New-Run $outside '2026-09-01' '100000-000'
$linkRoot = Join-Path $fixture 'linked-root'
New-Item -ItemType Junction -Path $linkRoot -Target $outside | Out-Null
$threw = $false
try { [void][ValheimPerformanceMonitor.RunStorage]::Clear($linkRoot) } catch { $threw = $true }
Check $threw 'Linked root rejected'
Check (Test-Path (Join-Path $outsideRun 'frames.csv')) 'Junction target untouched'
$modern = New-Run $fixture '2026-09-21' '100000-000'
$metadata = Join-Path $modern 'session.json'
[IO.File]::WriteAllText($metadata, [IO.File]::ReadAllText($metadata).Replace('"schemaVersion":1', '"schemaVersion":2'))
Check ([ValheimPerformanceMonitor.RunStorage]::Clear($fixture) -eq 1) 'Schema 2 runs remain eligible for cleanup'
$future = New-Run $fixture '2026-09-21' '110000-000'
$metadata = Join-Path $future 'session.json'
[IO.File]::WriteAllText($metadata, [IO.File]::ReadAllText($metadata).Replace('"schemaVersion":1', '"schemaVersion":99'))
Check ([ValheimPerformanceMonitor.RunStorage]::Clear($fixture) -eq 0 -and (Test-Path $future)) 'Unknown schemas preserved'
Write-Output "PASS: $checks storage checks. Isolated fixtures: $fixture"
