# Builds and runs tests/CollectionTests.cs with the Visual Studio Roslyn compiler.
# Works in Windows PowerShell 5.1 (no Add-Type of the Core sources).
# Run: powershell -NoProfile -ExecutionPolicy Bypass -File tests\Run-CollectionTests.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$csc = 'C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\Roslyn\csc.exe'
$out = Join-Path $root 'outputs\collection-tests'
[IO.Directory]::CreateDirectory($out) | Out-Null
$exe = Join-Path $out 'CollectionTests.exe'
$sources = @(Join-Path $root 'tests\CollectionTests.cs') + @(Get-ChildItem (Join-Path $root 'src\ValheimPerformanceMonitor.Core') -Filter *.cs | ForEach-Object FullName)
& $csc /nologo /langversion:7.3 /warnaserror /out:$exe /r:System.Core.dll $sources
if ($LASTEXITCODE -ne 0) { throw 'Collection tests failed to compile.' }
& $exe
if ($LASTEXITCODE -ne 0) { throw 'Collection tests failed.' }
