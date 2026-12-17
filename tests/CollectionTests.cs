// Host tests for the Core collection and diagnose analysis code. Build and run with tests/Run-CollectionTests.ps1.
using System;
using System.Linq;
using ValheimPerformanceMonitor.Core;

internal static class CollectionTests
{
    private static int checks;
    private static void Check(bool condition, string message) { if (!condition) throw new Exception("FAIL: " + message); checks++; }
    private static void Near(double actual, double expected, double tolerance, string message) { Check(Math.Abs(actual - expected) <= tolerance, message + " (got " + actual + ", expected " + expected + ")"); }

    private static int Main()
    {
        try
        {
            Presets(); Samples(); Hitches(); Comparison(); Diagnose(); Spots();
            Console.WriteLine("Collection tests passed: " + checks + " checks.");
            return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex.Message); return 1; }
    }

    private static void Presets()
    {
        Collectors c; float rate;
        Check(CollectionPresets.TryGet("Quick", out c, out rate) && c == (Collectors.FrameTiming | Collectors.MemoryGC | Collectors.Hitches) && rate == 1f, "Quick set");
        Check(CollectionPresets.TryGet("full", out c, out rate) && (c & Collectors.PositionTimeline) != 0 && (c & Collectors.Diagnose) == 0 && rate == 2f, "Full includes timeline, excludes diagnose, 2 Hz");
        Check(CollectionPresets.TryGet("Diagnose", out c, out rate) && (c & Collectors.Diagnose) != 0 && (c & Collectors.PositionTimeline) == 0, "Diagnose set");
        Check(!CollectionPresets.TryGet("nonsense", out c, out rate) && c == (Collectors.FrameTiming | Collectors.MemoryGC | Collectors.Hitches), "Unknown falls back to Quick");
        foreach (string name in CollectionPresets.Names)
        {
            CollectionPresets.TryGet(name, out c, out rate);
            Check(CollectionPresets.Match(c, rate) == name, "Round trip " + name);
        }
        CollectionPresets.TryGet("Standard", out c, out rate);
        Check(CollectionPresets.Match(c, 5f) == CollectionPresets.Custom, "Changed rate is Custom");
        Check(CollectionPresets.Match(c & ~Collectors.Network, rate) == CollectionPresets.Custom, "Changed toggle is Custom");
        Check(CollectionPresets.All.Distinct().Count() == 8 && CollectionPresets.All.All(x => CollectionPresets.Key(x) != x.ToString()), "All collectors keyed");
    }

    private static void Samples()
    {
        var t = new SampleTable(new[] { "a", "b" }, 2);
        Check(t.BeginRow(), "First row");
        t.Set(0, 1.5); t.CommitRow();
        Check(t.Get(0, 0) == 1.5 && double.IsNaN(t.Get(0, 1)), "Unset cell is NaN");
        t.BeginRow(); t.Set(1, 4); t.CommitRow();
        Check(!t.BeginRow() && t.CapacityExceeded && t.Count == 2, "Capacity stops rows");
        t.Set(0, 99); t.CommitRow();
        Check(t.Count == 2, "Set after full ignored");
        double mean, min, max; int n;
        Check(t.Summarize(1, out mean, out min, out max, out n) && n == 1 && mean == 4, "Summary skips NaN");
        Check(t.IndexOf("b") == 1 && t.IndexOf("z") == -1, "IndexOf");
    }

    private static void Hitches()
    {
        double[] frames = Enumerable.Repeat(10.0, 600).ToArray();
        frames[300] = 100; frames[400] = 30;
        var gc = new byte[600]; gc[300] = 1;
        HitchSummary s;
        var list = HitchDetector.Detect(frames, 33.33, out s, gc);
        Check(list.Count == 1 && list[0].FrameIndex == 300 && list[0].CoincidedWithGc, "One hitch with GC label; 30 ms under threshold");
        Near(list[0].BaselineMs, 10, 1e-9, "Baseline median");
        Near(list[0].EndSeconds, 3.1, 1e-9, "Hitch time");
        Check(s.Count == 1 && s.WithGc == 1 && s.WorstMs == 100, "Summary");
        Near(s.ExcessMs, 90, 1e-9, "Excess over baseline");
        list = HitchDetector.Detect(frames, 20, out s);
        Check(list.Count == 2, "Lower threshold catches 30 ms (3x median)");
        double[] slow = Enumerable.Repeat(40.0, 300).ToArray();
        list = HitchDetector.Detect(slow, 33.33, out s);
        Check(list.Count == 1 && list[0].FrameIndex == 0, "Steady slow frames are not hitches after the first");
        var cpu = new float[600]; var gpu = new float[600];
        cpu[300] = 5; gpu[300] = 50;
        list = HitchDetector.Detect(frames, 33.33, out s, null, cpu, gpu);
        Check(list[0].GpuSlowerThanCpu && HitchDetector.Labels(list[0]).Contains("GPU"), "GPU label");
        list = HitchDetector.Detect(frames, 1, out s, factor: 0.5, maxReported: 5);
        Check(list.Count == 5 && s.Truncated && s.Count > 5, "Report cap keeps counting");
    }

    private static void Comparison()
    {
        double[] perSecond = RunComparison.PerSecondMeans(Enumerable.Repeat(10.0, 250).ToArray());
        Check(perSecond.Length == 2 && perSecond.All(v => Math.Abs(v - 10) < 1e-9), "Whole seconds only");
        Near(RunComparison.TwoSidedP(0, 10), 1, 1e-9, "p at t=0");
        Near(RunComparison.TwoSidedP(2.228, 10), 0.05, 0.001, "p at t=2.228 df=10");
        Near(RunComparison.TwoSidedP(-2.228, 10), 0.05, 0.001, "Symmetric");
        Near(RunComparison.TwoSidedP(1.96, 1e6), 0.05, 0.001, "Normal limit");
        var rng = new Random(7);
        double[] a = Enumerable.Range(0, 60).Select(i => 10 + rng.NextDouble() * 0.4).ToArray();
        double[] b = Enumerable.Range(0, 60).Select(i => 12 + rng.NextDouble() * 0.4).ToArray();
        var r = RunComparison.Compare(a, b);
        Check(r.Confidence == "high" && r.DeltaMs > 1.5 && r.Verdict.StartsWith("Run A is faster"), "Clear slowdown: " + r.Verdict);
        r = RunComparison.Compare(a, a.Select(v => v + 0.0001).ToArray());
        Check(r.Verdict.StartsWith("No clear") || r.Verdict.StartsWith("Difference under 1%"), "Same run: " + r.Verdict);
        double[] quiet = Enumerable.Range(0, 60).Select(i => 10 + rng.NextDouble() * 0.02).ToArray();
        r = RunComparison.Compare(quiet, quiet.Select(v => v * 1.003).ToArray());
        Check(r.Verdict.StartsWith("Difference under 1%"), "Significant but tiny: " + r.Verdict);
        r = RunComparison.Compare(new double[] { 10, 10 }, a);
        Check(r.Confidence == "insufficient", "Short run");
        // Whole-run means set direction and size; the per-second test sets confidence.
        r = RunComparison.Compare(b, a, 12.2, 10.2);
        Check(r.Verdict.StartsWith("Run B is faster: 16.4% lower frame time, +16.1 FPS (confidence high)"), "Run means wording: " + r.Verdict);
        r = RunComparison.Compare(b, a, 10.0, 10.5);
        Check(r.Verdict.StartsWith("No clear difference"), "Run means disagree with seconds: " + r.Verdict);
    }

    private static void Diagnose()
    {
        // 1000 frames, 10 buckets of 100 frames, 1 tick = 1 microsecond.
        var d = new DiagnoseInput
        {
            Owners = new[] { "Busy", "Heavy", "Transpiler only" },
            OwnerTranspilers = new[] { 0, 0, 2 },
            MethodNames = new[] { "Busy.Tiny", "Heavy.Work", "Heavy.Light" },
            MethodOwner = new[] { 0, 1, 1 },
            // Busy: 1000 calls per frame, recorded self equal to the bias only.
            MethodCalls = new long[] { 1000000, 1000, 1000 },
            MethodSelfTicks = new long[] { 1000000 * 2, 1000 * 2 + 2000000, 1000 * 2 },
            MethodChildCalls = new long[] { 0, 0, 0 },
            MethodSelfAlloc = new long[] { 1000000 * 8, 1000 * 8 + 1024 * 1000, 1000 * 8 },
            TotalFrames = 1000, TickFrequency = 1e6,
            SelfBiasTicks = 2, OutsideBiasTicks = 1, SelfBiasSpreadTicks = 0.05, AllocBiasBytes = 8,
            Buckets = 10, BucketFrames = Enumerable.Repeat(100, 10).ToArray()
        };
        d.BucketSelfTicks = new long[30]; d.BucketCalls = new long[30]; d.BucketChildCalls = new long[30];
        for (int b = 0; b < 10; b++)
        {
            d.BucketCalls[b] = 100000; d.BucketSelfTicks[b] = 200000;
            d.BucketCalls[10 + b] = 200; d.BucketSelfTicks[10 + b] = 400 + 200000 + (b % 2 == 0 ? 1000 : -1000);
        }
        var ranks = DiagnoseRanking.Rank(d);
        Check(ranks[0].Owner == "Heavy", "Ranked by corrected self time, not calls");
        Near(ranks[0].SelfMsPerFrame, 2.0, 1e-9, "Heavy 2 ms per frame");
        Near(ranks[0].AllocKbPerFrame, 1.0, 1e-9, "Heavy 1 KB per frame after allocation bias");
        Check(ranks[0].Confidence == "high", "Heavy high confidence");
        Check(ranks[0].TopMethods[0].Method == "Heavy.Work", "Top method");
        var busy = ranks.First(r => r.Owner == "Busy");
        Near(busy.SelfMsPerFrame, 0, 1e-9, "Busy bias removed");
        Check(busy.Confidence == DiagnoseRanking.TooSmall, "High call count without real cost is too small to tell");
        Near(busy.NoiseFloorMs, (2 * 0.05 + DiagnoseRanking.CallMarginFraction * 2) * 1e-3 * 1000 + DiagnoseRanking.FloorMinimumMs, 1e-9, "Noise floor scales with calls and bias");
        var transpiler = ranks.First(r => r.Owner == "Transpiler only");
        Check(transpiler.Transpilers == 2 && transpiler.Confidence == DiagnoseRanking.TooSmall, "Transpiler-only owner listed");
        Check(DiagnoseRanking.Rank(new DiagnoseInput { TotalFrames = 0 }).Count == 0, "No frames");
    }

    private static void Spots()
    {
        double[] zx = { 0, 0, 1, 1, 1, 2 }, zy = { 0, 0, 0, 0, 0, 5 };
        string[] biome = { "Meadows", "Meadows", "BlackForest", "BlackForest", "Meadows", "Swamp" };
        double[] x = { 1, 3, 70, 72, 74, 130 }, z = { 0, 0, 1, 1, 1, 9 };
        double[] frames = { 60, 60, 30, 30, 30, 10 }, ms = { 16, 18, 33, 34, 35, 100 };
        var spots = SlowSpots.Find(zx, zy, biome, x, z, frames, ms);
        Check(spots.Count == 2, "Single-sample zone dropped");
        Check(spots[0].ZoneX == 1 && spots[0].Biome == "BlackForest" && spots[0].Samples == 3, "Slowest zone first with majority biome");
        Near(spots[0].AverageMs, 34, 1e-9, "Frame-weighted mean");
        Near(spots[1].AverageMs, 17, 1e-9, "Second zone");
        Near(spots[0].X, 72, 1e-9, "Mean position");
    }
}
