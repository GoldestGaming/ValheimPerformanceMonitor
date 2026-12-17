# Builds and runs tests/ExportTests.cs with the Visual Studio Roslyn compiler.
# Works in Windows PowerShell 5.1; uses the game's Newtonsoft.Json.
# Run: powershell -NoProfile -ExecutionPolicy Bypass -File tests\Run-ExportTests.ps1
param([string]$Managed = 'E:\Program Files\Steam\steamapps\common\Valheim\valheim_Data\Managed')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$csc = 'C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\Roslyn\csc.exe'
$out = Join-Path $root 'outputs\export-tests-host'
[IO.Directory]::CreateDirectory($out) | Out-Null
$json = Join-Path $Managed 'Newtonsoft.Json.dll'
Copy-Item $json $out -Force
$exe = Join-Path $out 'ExportTests.exe'
$plugin = Join-Path $root 'src\ValheimPerformanceMonitor.Plugin'
$sources = @(
    (Join-Path $root 'tests\ExportTests.cs'),
    (Join-Path $plugin 'SessionExport.cs'),
    (Join-Path $plugin 'BenchmarkResult.cs'),
    (Join-Path $plugin 'RunStorage.cs'),
    (Join-Path $plugin 'HistoryCompare.cs')
) + @(Get-ChildItem (Join-Path $root 'src\ValheimPerformanceMonitor.Core') -Filter *.cs | ForEach-Object FullName)
$netstandard = Join-Path ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) 'netstandard.dll'
& $csc /nologo /langversion:7.3 /warnaserror /nowarn:1701,1702 /out:$exe /r:System.Core.dll /r:$netstandard /r:$json $sources
if ($LASTEXITCODE -ne 0) { throw 'Export tests failed to compile.' }
& $exe
if ($LASTEXITCODE -ne 0) { throw 'Export tests failed.' }
