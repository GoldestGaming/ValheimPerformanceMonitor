# Builds and runs tests/ToolTests.cs with the Visual Studio Roslyn compiler.
# Works in Windows PowerShell 5.1 (no Add-Type of the Core sources).
# Run: powershell -NoProfile -ExecutionPolicy Bypass -File tests\Run-ToolTests.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$csc = 'C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\Roslyn\csc.exe'
$out = Join-Path $root 'outputs\tool-tests'
[IO.Directory]::CreateDirectory($out) | Out-Null
$exe = Join-Path $out 'ToolTests.exe'
# Fixture for MethodScan: MissingB.dll refers to MissingA.dll, which is then left out.
$dep = Join-Path $out 'missingdep'
$depA = Join-Path $out 'missingdep-a'
[IO.Directory]::CreateDirectory($dep) | Out-Null
[IO.Directory]::CreateDirectory($depA) | Out-Null
$aSrc = Join-Path $depA 'MissingA.cs'
$bSrc = Join-Path $depA 'MissingB.cs'
Set-Content -Path $aSrc -Encoding UTF8 -Value 'namespace MissingA { public class Thing { public int Value; public static int Make() { return 1; } } }'
Set-Content -Path $bSrc -Encoding UTF8 -Value 'namespace MissingB { public class User { public int UsesMissing() { var t = new MissingA.Thing(); return t.Value; } public int CallsMissing() { return MissingA.Thing.Make(); } } public class Plain { public int Add(int a, int b) { return a + b; } } }'
$aDll = Join-Path $depA 'MissingA.dll'
$bDll = Join-Path $dep 'MissingB.dll'
& $csc /nologo /target:library "/out:$aDll" $aSrc
if ($LASTEXITCODE -ne 0) { throw 'MissingA fixture failed to compile.' }
& $csc /nologo /target:library "/out:$bDll" "/r:$aDll" $bSrc
if ($LASTEXITCODE -ne 0) { throw 'MissingB fixture failed to compile.' }
$sources = @(Join-Path $root 'tests\ToolTests.cs') + @(Get-ChildItem (Join-Path $root 'src\ValheimPerformanceMonitor.Core') -Filter *.cs | ForEach-Object FullName)
& $csc /nologo /langversion:7.3 /warnaserror /out:$exe /r:System.Core.dll $sources
if ($LASTEXITCODE -ne 0) { throw 'Tool tests failed to compile.' }
& $exe
if ($LASTEXITCODE -ne 0) { throw 'Tool tests failed.' }
