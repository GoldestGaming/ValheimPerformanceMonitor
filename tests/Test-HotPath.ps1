# Checks that FrameCapture.Add allocates no managed memory once warmed up and drops no samples.
# Run: powershell -NoProfile -ExecutionPolicy Bypass -File tests\Test-HotPath.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'TestCompiler.ps1')
$source = [IO.File]::ReadAllText((Join-Path $root 'src\ValheimPerformanceMonitor.Core\FrameCapture.cs'))
$source += @'

public static class CaptureAllocationCheck
{
    public static long Run()
    {
        var capture = new ValheimPerformanceMonitor.Core.FrameCapture(262144);
        capture.Start();
        for (int i = 0; i < 10000; i++) capture.Add(3.0);
        capture.Stop();
        capture.Start();
        long before = System.GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200000; i++) capture.Add(3.0);
        long bytes = System.GC.GetAllocatedBytesForCurrentThread() - before;
        if (capture.Count != 200000) throw new System.Exception("Samples dropped.");
        return bytes;
    }
}
'@
Add-RoslynType -TypeDefinition $source
$bytes = [CaptureAllocationCheck]::Run()
if ($bytes -ne 0) { throw "Capture allocated $bytes bytes." }
Write-Output 'PASS: 200,000 warmed-up appends, zero managed bytes allocated, every sample retained. Host runtime only; Unity overhead is not measured.'
