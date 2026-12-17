// Host tests for the Core logic behind the built-in tools. Build and run with tests/Run-ToolTests.ps1.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ValheimPerformanceMonitor.Core;

internal static class ToolTests
{
    private static int checks;
    private static void Check(bool condition, string message) { if (!condition) throw new Exception("FAIL: " + message); checks++; }
    private static void Near(double actual, double expected, double tolerance, string message) { Check(Math.Abs(actual - expected) <= tolerance, message + " (got " + actual + ", expected " + expected + ")"); }

    private static int Main()
    {
        try
        {
            LoadTimes(); Routes(); Charts(); Logs(); Patches(); Counting(); Stalls(); Causes(); Trends(); Scan(); Keys(); Gc(); Crawl();
            Console.WriteLine("Tool tests passed: " + checks + " checks.");
            return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex.Message); return 1; }
    }

    private static void Gc()
    {
        var r = new GcRecorder(4);
        r.Begin(10, 100L << 20);
        long used = 100L << 20;
        int gc = 10;
        for (int i = 0; i < 100; i++)
        {
            bool collect = i == 50 || i == 90;
            if (collect) { gc++; used = 60L << 20; }
            else used += 1L << 20;
            r.OnFrame(i, collect ? 40 : 10, gc, used);
        }
        Check(r.Count == 2 && r.FrameOf(0) == 50 && r.FrameOf(1) == 90, "collection frames found");
        Near(r.PauseOf(0), 30, 1e-6, "pause is frame time above the median of earlier frames");
        Near(r.BeforeMbOf(0), 150, 1e-6, "heap before the collection");
        Near(r.AfterMbOf(0), 60, 1e-6, "heap after the collection");
        Check(r.AllocatedBytes == 98L << 20, "allocation counts growth on frames without a collection");
        GcSummary s = GcSummary.From(r);
        Check(s.Collections == 2, "two collections");
        Near(s.MeanIntervalSeconds, 0.43, 1e-6, "interval between collections");
        Near(s.MedianPauseMs, 30, 1e-6, "median pause");
        Near(s.AllocMbPerSecond, 98 / r.Seconds, 1e-6, "allocation rate");
        Near(s.FreedPerCollectionMb, (90 + 39) / 2.0, 1e-6, "freed per collection");
        var first = new GcRecorder(2);
        first.Begin(0, 0);
        first.OnFrame(0, 50, 1, 0);
        Check(double.IsNaN(first.PauseOf(0)), "no baseline before the first frame");
        var full = new GcRecorder(1);
        full.Begin(0, 0);
        full.OnFrame(0, 10, 1, 0); full.OnFrame(1, 10, 2, 0);
        Check(full.Count == 1 && full.Overflowed, "overflow is flagged");
    }

    private sealed class ModA { public string Name = "abcd"; public int[] Numbers = new int[10]; public ModB Other; public Shared Both; public Game G = new Game(); public ModA Self; }
    private sealed class ModB { public long Value = 1; public List<string> Items = new List<string> { "x" }; }
    private sealed class Shared { public byte[] Data = new byte[100]; }
    private sealed class Game { public byte[] Big = new byte[100000]; }
    private struct Pair { public string Key; public int Value; }

    private static void Crawl()
    {
        Func<Type, int> owner = t => t == typeof(ModA) ? 0 : t == typeof(ModB) ? 1 : t == typeof(Game) ? MemoryCrawl.Stop : MemoryCrawl.Neutral;
        var crawl = new MemoryCrawl(2, owner, 1000);
        Check(crawl.SizeOf("abcd", typeof(string)) == 32, "string size");
        Check(crawl.SizeOf(new int[10], typeof(int[])) == 72, "int array size");
        Check(crawl.SizeOf(new Pair[2], typeof(Pair[])) == 64, "struct array size uses struct layout");
        var shared = new Shared();
        var a = new ModA { Other = new ModB(), Both = shared };
        a.Self = a;
        crawl.AddRoot(0, "A.root", a);
        crawl.AddRoot(1, "B.shared", shared);
        crawl.Run();
        Check(!crawl.StoppedEarly && crawl.Errors == 0, "crawl finished");
        long sharedBytes = crawl.SizeOf(shared, typeof(Shared)) + crawl.SizeOf(shared.Data, typeof(byte[]));
        long aBytes = crawl.SizeOf(a, typeof(ModA)) + 32 + 72 + sharedBytes;
        Check(crawl.OwnerBytes[0] == aBytes, "A charged for its own data and the shared object it reached first, not the game object (" + crawl.OwnerBytes[0] + " vs " + aBytes + ")");
        Check(crawl.Roots.Any(r => r.Owner == 1 && r.Name.StartsWith("(objects")), "another mod's object goes to that mod");
        Check(crawl.OwnerObjects[1] == 4, "ModB object, its list, the list array and the string");
        Check(crawl.Roots.Single(r => r.Name == "B.shared").Bytes == 0, "shared object counted once");
        var pairs = new[] { new Pair { Key = "k1", Value = 1 }, new Pair { Key = "k2", Value = 2 } };
        var structs = new MemoryCrawl(1, t => MemoryCrawl.Neutral, 1000);
        structs.AddRoot(0, "pairs", pairs);
        structs.Run();
        Check(structs.OwnerObjects[0] == 3, "strings inside struct array elements are reached");
        var capped = new MemoryCrawl(1, t => MemoryCrawl.Neutral, 2);
        capped.AddRoot(0, "list", new List<string> { "a", "b", "c" });
        capped.Run();
        Check(capped.StoppedEarly, "object cap stops the crawl");
    }

    private static void LoadTimes()
    {
        const long f = 1000;
        var lines = new[]
        {
            "1000\tBepInEx\tChainloader ready",
            "2000\tBepInEx\tLoading [Jotunn 2.20.1]",
            "2500\tBepInEx\tLoading [Epic Loot 0.10.4]",
            "2600\tBepInEx\tSkipping [Broken Mod 1.0.0] because a dependency is missing",
            "2650\tBepInEx\tLoading [No Version]",
            "4000\tBepInEx\tChainloader startup complete",
            "5000\tBepInEx\tLoading [After 1.0]"
        };
        double total; bool complete;
        List<PluginLoad> loads = LoadProfile.ParsePlugins(lines, f, 0, out total, out complete);
        Check(complete && loads.Count == 4, "four plugin lines before completion");
        Near(loads[0].Ms, 500, 1e-9, "Jotunn time to next line");
        Check(loads[0].Name == "Jotunn" && loads[0].Version == "2.20.1", "name and version split");
        Check(loads[1].Name == "Epic Loot" && loads[1].Version == "0.10.4", "name with a space");
        Near(loads[1].Ms, 100, 1e-9, "Epic Loot ends at the skip line");
        Check(loads[2].Skipped && double.IsNaN(loads[2].Ms), "skipped plugin has no time");
        Check(loads[3].Name == "No Version" && loads[3].Version == "", "no version kept whole");
        Near(loads[3].Ms, 1350, 1e-9, "last plugin ends at completion");
        Near(total, 2000, 1e-9, "chainloader time from first plugin to completion");
        Near(loads[0].StartSeconds, 2, 1e-9, "start seconds from start ticks");
        LoadProfile.ParsePlugins(lines.Take(3).ToArray(), f, 0, out total, out complete);
        Check(!complete && double.IsNaN(total), "incomplete log has no total");
        Check(LoadProfile.ParsePlugins(null, f, 0, out total, out complete).Count == 0, "null lines");
    }

    private static void Routes()
    {
        var points = new List<RoutePoint> { new RoutePoint(0, 0, 0, 0, 350, 0), new RoutePoint(2, 10, 0, 0, 10, 10), new RoutePoint(4, 10, 0, 10, 10, 0) };
        List<RoutePoint> parsed = RoutePath.Parse(RoutePath.Format(points) + "bad,row\n3,1,1,1,1,1\n");
        Check(parsed.Count == 3 && parsed[2].Z == 10, "format and parse round trip, out-of-order row dropped");
        Near(RoutePath.Duration(points), 4, 1e-9, "duration");
        Near(RoutePath.Length(points), 20, 1e-6, "length");
        int hint = 0;
        RoutePoint p = RoutePath.Sample(points, 1, ref hint);
        Near(p.X, 5, 1e-5, "halfway along the first leg");
        Near(p.Yaw, 0, 1e-4, "yaw goes the short way through 0");
        p = RoutePath.Sample(points, 6, ref hint);
        Near(p.X, 10, 1e-5, "ping-pong: 6 s is 2 s back from the end");
        Near(p.Z, 0, 1e-5, "ping-pong back at the second point");
        p = RoutePath.Sample(points, 9, ref hint);
        Near(p.X, 5, 1e-5, "second lap forward again");
        var single = new List<RoutePoint> { new RoutePoint(0, 1, 2, 3, 90, 5) };
        Check(RoutePath.Sample(single, 100, ref hint).X == 1, "one point is a fixed spot");
        Near(RoutePath.LerpAngle(10, 350, 0.5f), 0, 1e-4, "LerpAngle backward through 0");
        Near(RoutePath.LerpAngle(90, 200, 0.25f), 117.5, 1e-4, "LerpAngle plain");
        var rec = new List<RoutePoint> { new RoutePoint(0, 0, 0, 0, 0, 0) };
        Check(!RoutePath.WorthAdding(rec, new RoutePoint(0.05, 5, 0, 0, 0, 0), 0.1, 0.5f, 5), "too soon");
        Check(!RoutePath.WorthAdding(rec, new RoutePoint(0.2, 0.1f, 0, 0, 1, 0), 0.1, 0.5f, 5), "standing still");
        Check(RoutePath.WorthAdding(rec, new RoutePoint(0.2, 1, 0, 0, 0, 0), 0.1, 0.5f, 5), "moved");
        Check(RoutePath.WorthAdding(rec, new RoutePoint(0.2, 0, 0, 0, 358, 0), 0.1, 0.5f, 1), "turned across 0");
        Check(RoutePath.WorthAdding(rec, new RoutePoint(1.0, 0, 0, 0, 0, 0), 0.1, 0.5f, 5), "a point at least each second");
    }

    private static void Charts()
    {
        var values = Enumerable.Range(0, 100).Select(i => (double)i).ToList();
        values[57] = 1000;
        values[3] = double.NaN;
        double[] min = new double[10], max = new double[10], mean = new double[10];
        ChartData.Bucket(values, 10, min, max, mean);
        Near(max[5], 1000, 1e-9, "spike survives in its bucket");
        Near(min[0], 0, 1e-9, "bucket min");
        Near(mean[0], (0 + 1 + 2 + 4 + 5 + 6 + 7 + 8 + 9) / 9.0, 1e-9, "NaN skipped in the mean");
        double[] wide = new double[4], wmax = new double[4], wmean = new double[4];
        ChartData.Bucket(new double[] { 5, 7 }, 4, wide, wmax, wmean);
        Check(!double.IsNaN(wmax[0]) && !double.IsNaN(wmax[3]), "fewer values than columns still fills columns");
        Near(ChartData.NiceMax(33.3), 50, 1e-9, "nice max 50");
        Near(ChartData.NiceMax(16.7), 20, 1e-9, "nice max 20");
        Near(ChartData.NiceMax(200), 200, 1e-9, "nice max exact");
        Near(ChartData.NiceMax(0), 1, 1e-9, "nice max of zero");
        Near(ChartData.Percentile(new double[] { 1, 2, 3, 4, 100 }, 99), 100, 1e-9, "p99");
        Near(ChartData.Percentile(new double[] { 1, 2, 3, 4 }, 50), 2, 1e-9, "p50 nearest rank");
    }

    private static void Logs()
    {
        var tally = new LogTally();
        tally.Add("ModA", LogLevelKind.Error, "Failed in 12 ms", 1);
        tally.Add("ModA", LogLevelKind.Error, "Failed in 13 ms", 2);
        tally.Add("ModA", LogLevelKind.Warning, "slow", 3);
        tally.Add("Unity Log", LogLevelKind.Error, "NullReferenceException: Object reference not set\n  at ModB.Thing.Update () [0x0]", 4);
        tally.Add(null, LogLevelKind.Info, "hello", 5);
        Check(tally.Total == 5, "total");
        List<LogSourceCount> sources = tally.Sources();
        Check(sources[0].Source == "ModA" && sources[0].Errors == 2 && sources[0].Warnings == 1, "errors first, digits folded");
        Check(sources.Any(s => s.Source == "unknown" && s.Other == 1), "missing source named unknown");
        List<LogMessageCount> messages = tally.Messages();
        Check(messages.Count == 4 && messages.First(m => m.Source == "ModA" && m.Level == LogLevelKind.Error).Count == 2, "distinct messages counted");
        Check(messages.Single(m => m.Source == "Unity Log").Exception && messages.Single(m => m.Source == "Unity Log").Text.StartsWith("NullReferenceException"), "exception first line kept");
        for (int i = 0; i < LogTally.MaxDistinct + 10; i++) tally.Add("Spam", LogLevelKind.Info, "line " + (char)('a' + i % 26) + (char)('a' + i / 26 % 26), i);
        Check(tally.Dropped > 0 && tally.Messages().Count(m => m.Level > LogLevelKind.Warning) == LogTally.MaxDistinctOther, "info and debug messages capped");
        tally.Add("LateMod", LogLevelKind.Error, "late failure", 999);
        tally.Add("LateMod", LogLevelKind.Info, "NullReferenceException: late at LateMod.Tick ()", 999);
        Check(tally.Messages().Count(m => m.Source == "LateMod") == 2, "errors and exceptions kept after info chatter fills its budget");
        string unity = "NullReferenceException: Object reference not set to an instance of an object\n" +
            "UnityEngine.Component.GetComponent[T] () (at <abc>:0)\n" +
            "Humanoid.EquipItem (ItemDrop+ItemData item, System.Boolean triggerEquipEffects) (at <abc>:0)\n" +
            "(wrapper dynamic-method) Humanoid.DMD<Humanoid::EquipItem>(Humanoid,ItemDrop/ItemData,bool)\n" +
            "EpicLoot.MagicItemEffects.Patch_EquipItem.Postfix (Humanoid __instance) (at <def>:0)\n" +
            "System.Reflection.MonoMethod.Invoke (System.Object obj) (at <ghi>:0)";
        List<string> types = LogTally.StackTypes(unity);
        Check(types.Count == 2 && types[0] == "Humanoid" && types[1] == "EpicLoot.MagicItemEffects.Patch_EquipItem", "stack types skip engine frames: " + string.Join("|", types));
        string dotnet = "System.Exception: boom\n  at ModC.Feature+Nested.Run () [0x00001] in <x>:0\n  at UnityEngine.Object.Destroy ()";
        types = LogTally.StackTypes(dotnet);
        Check(types.Count == 1 && types[0] == "ModC.Feature", ".NET frames, nested type trimmed");
        Check(!LogTally.IsException("Everything fine") && LogTally.IsException("ArgumentException: bad"), "exception detection");
    }

    private static void Patches()
    {
        Func<string, PatchedMethod> method = name => new PatchedMethod { Method = name };
        PatchedMethod a = method("Player.Update"), b = method("Humanoid.EquipItem"), c = method("ZNet.Awake"), d = method("Game.Start");
        a.Patches.Add(new PatchEntry("modA", PatchKind.Transpiler, false, 400));
        a.Patches.Add(new PatchEntry("modB", PatchKind.Transpiler, false, 400));
        a.Patches.Add(new PatchEntry("modC", PatchKind.Postfix, false, 400));
        b.Patches.Add(new PatchEntry("modA", PatchKind.Prefix, true, 400));
        b.Patches.Add(new PatchEntry("modB", PatchKind.Postfix, false, 400));
        c.Patches.Add(new PatchEntry("modA", PatchKind.Postfix, false, 400));
        c.Patches.Add(new PatchEntry("GoodEnoughForNow.ValheimPerformanceMonitor.x", PatchKind.Prefix, false, 400));
        d.Patches.Add(new PatchEntry("modA", PatchKind.Prefix, false, 400));
        d.Patches.Add(new PatchEntry("modB", PatchKind.Prefix, false, 400));
        var methods = new[] { a, b, c, d };
        Func<string, bool> ignore = o => o.StartsWith("GoodEnoughForNow.ValheimPerformanceMonitor", StringComparison.Ordinal);
        List<PatchOverlap> overlaps = PatchReport.Overlaps(methods, ignore);
        Check(overlaps.Count == 3, "own patches ignored, single-owner methods left out");
        Check(overlaps[0].Method == "Player.Update" && overlaps[0].Risk == PatchRisk.Transpilers && overlaps[0].Owners.Length == 3, "transpilers first");
        Check(overlaps[0].RiskOwners.SequenceEqual(new[] { "modA", "modB" }) && overlaps[1].RiskOwners.SequenceEqual(new[] { "modA" }) && overlaps[2].RiskOwners.Length == 2, "risk owners name only the mods behind the risk");
        Check(overlaps[1].Risk == PatchRisk.SkippingPrefix && overlaps[1].Detail.Contains("modA"), "skipping prefix second");
        Check(overlaps[2].Risk == PatchRisk.Shared, "plain sharing last");
        List<PatchOwner> owners = PatchReport.Owners(methods, ignore);
        PatchOwner modA = owners.Single(o => o.Owner == "modA");
        Check(owners[0].Owner == "modA" && modA.Methods == 4 && modA.Shared == 3 && modA.Transpilers == 1 && modA.Prefixes == 2, "owner totals");
        Check(owners.All(o => !ignore(o.Owner)), "own harmony id not listed");
    }

    private static void Keys()
    {
        var none = new string[0];
        var ctrl = new[] { "LeftControl" };
        var list = new[]
        {
            new KeyBinding("VPM", "Controls / StartStop", "F8", none, false),
            new KeyBinding("Tick profiler", "Client UI / ToggleKey", "F8", none, false),
            new KeyBinding("PUP FPS", "Keys / RestoreAll", "F8", none, true),
            new KeyBinding("Pinner", "General / Pin", "F8", ctrl, false),
            new KeyBinding("Cinematic", "Keys / Clear", "F9", none, false),
            new KeyBinding("Cinematic", "Keys / Other", "F9", none, false),
            new KeyBinding("VPM", "Controls / Overlay", "F9", none, false),
            new KeyBinding("Solo", "Keys / Map", "M", none, false),
            new KeyBinding("Unset", "Keys / Nothing", "None", none, false),
            new KeyBinding("Unset2", "Keys / Nothing", "None", none, true),
            new KeyBinding("Build", "Keys / Fine", "LeftAlt", none, false),
            new KeyBinding("Terrain", "Keys / Alt", "LeftAlt", none, true)
        };
        List<KeyClash> clashes = KeyClashes.Find(list, "VPM");
        Check(clashes.Count == 3, "three clashing combinations (got " + clashes.Count + ")");
        Check(clashes[0].Combo == "F8" && clashes[0].Owners.Length == 3 && clashes[0].Involves("VPM"), "VPM clash with most mods first");
        Check(clashes[1].Combo == "F9" && clashes[1].Owners.SequenceEqual(new[] { "Cinematic", "VPM" }), "one mod using a key twice counts once");
        Check(clashes[2].Combo == "LeftControl + F8" && clashes[2].Owners.SequenceEqual(new[] { "Pinner", "PUP FPS" }), "plain key setting meets the Ctrl combination");
        Check(clashes.All(c => c.Combo != "M" && c.Combo != "None"), "single owner and unbound keys left out");
        Check(clashes.All(c => !c.Combo.Contains("LeftAlt")) && KeyClashes.IsHeldKey("leftshift") && !KeyClashes.IsHeldKey("F8"), "held keys as main keys left out");
        Check(KeyClashes.Combo("F8", new[] { "LeftShift", "LeftControl" }) == "LeftControl + LeftShift + F8", "modifiers sorted");
    }

    private static void Counting()
    {
        var census = new Census();
        census.Add("Beech1", false); census.Add("Beech1", true); census.Add("Rock", true); census.Add("", false);
        Check(census.Total == 4 && census.NearTotal == 2 && census.Kinds == 3, "census totals");
        Check(census.Top(1)[0].Name == "Beech1" && census.Top(1)[0].Count == 2, "top prefab");
        Check(census.TopNear(5).Count == 2 && census.TopNear(5).All(r => r.Near == 1), "near list");
        Check(Census.PrefabName("Beech1(Clone)") == "Beech1" && Census.PrefabName("Rock") == "Rock", "clone suffix removed");
    }

    private static void Stalls()
    {
        var tracker = new StallTracker(2, 5);
        tracker.SetActivity("zone_spawn"); tracker.SetScene("main");
        Check(tracker.Beat(10) == null, "first beat");
        Check(tracker.Beat(10.5) == null, "normal frame");
        string what;
        Check(double.IsNaN(tracker.Check(14, out what)), "frozen 3.5 s: under the warning");
        Near(tracker.Check(16, out what), 5.5, 1e-9, "frozen 5.5 s: live warning");
        Check(what == "zone_spawn", "warning names the activity");
        Check(double.IsNaN(tracker.Check(20, out what)), "one warning per freeze");
        Stall stall = tracker.Beat(21);
        Check(stall != null && Math.Abs(stall.Seconds - 10.5) < 1e-9 && stall.Activity == "zone_spawn" && stall.Scene == "main", "stall recorded when the frame ends");
        Check(tracker.Beat(22) == null && tracker.Count == 1, "back to normal");
        tracker.Reset();
        Check(tracker.Beat(100) == null, "reset skips the gap");
        for (int i = 0; i < StallTracker.Capacity + 5; i++) { tracker.Beat(200 + i * 10); }
        Check(tracker.Stalls().Count == StallTracker.Capacity && tracker.Dropped > 0, "stall list capped");
        Check(tracker.Since(2000).All(s => s.StartSeconds >= 2000), "since filter");
        var loads = new StallTracker(2, 5);
        loads.SetLoading(true);
        loads.Beat(0); Stall startup = loads.Beat(30);
        loads.SetLoading(false);
        loads.Beat(31); Stall play = loads.Beat(34);
        Check(startup.Loading && !play.Loading, "stall tagged with the loading state it froze in");
        Check(loads.InPlay().Count == 1 && loads.InPlay()[0] == play && loads.Stalls().Count == 2, "play freezes listed apart from loading stalls");
        loads.SetLoading(true); loads.Beat(40); loads.SetLoading(false);
        Check(loads.Beat(140).Loading, "a stall that began while loading stays a loading stall when the menu is ready at its end");
    }

    private static void Causes()
    {
        var log = new EventLog(4);
        log.Add(100, 0, 1); log.Add(100, 2, 30); log.Add(100, 2, 12); log.Add(105, 1, 1); log.Add(106, 0, 1);
        Check(log.Overflowed && log.Count == 4, "event log capped without allocating");
        int[] recorded = { 99, 100, 101, 102, 103, 104, 105, 106 };
        var labeler = new CauseLabeler(new[] { "zone_spawn", "world_save", "objects_created" });
        labeler.Build(recorded, recorded.Length, log);
        Check(labeler.Labels(2) == "zone_spawn;objects_created:42;", "event in frame 100 labels the frame recorded at 101: " + labeler.Labels(2));
        Check(labeler.Labels(1) == "" && !labeler.Has(1), "the frame it happened in is not blamed");
        Check(labeler.Labels(7) == "world_save;", "save labels the next frame");
        var hitches = new List<Hitch>
        {
            new Hitch { FrameIndex = 2, Ms = 80, BaselineMs = 10 },
            new Hitch { FrameIndex = 7, Ms = 40, BaselineMs = 10 },
            new Hitch { FrameIndex = 4, Ms = 60, BaselineMs = 10 }
        };
        List<CauseTotal> totals = labeler.Totals(hitches);
        Check(totals.Count == 3 && totals[0].ExcessMs == 70 && totals.Single(t => t.Cause == "world_save").Hitches == 1, "cause totals");
        Check(totals.Single(t => t.Cause == "objects_created").Events == 2, "events counted per cause");
    }

    private static void Trends()
    {
        var x = new List<double>(); var y = new List<double>();
        for (int i = 0; i <= 20; i++) { x.Add(i * 15); y.Add(1000 + i * 15 / 60.0 * 3 + (i % 2 == 0 ? 0.2 : -0.2)); }
        TrendFit fit = Trend.Fit(x, y);
        Near(fit.Slope * 60, 3, 0.05, "3 MB per minute");
        Check(fit.R2 > 0.99 && fit.Points == 21 && fit.SpanX == 300, "fit quality");
        Check(Trend.MemoryVerdict(fit, 2, 1) == "steady growth", "leak verdict");
        Check(Trend.MemoryVerdict(fit, 10, 1).StartsWith("too short"), "short run verdict");
        var flat = Trend.Fit(x, x.Select(v => 500.0).ToList());
        Check(Trend.MemoryVerdict(flat, 2, 1) == "stable" && flat.R2 == 1, "flat is stable");
        var noisy = Trend.Fit(x, x.Select((v, i) => 1000 + v / 60 * 2 + (i % 2 == 0 ? 40 : -40)).ToList());
        Check(Trend.MemoryVerdict(noisy, 2, 1) == "rising with swings", "noisy rise");
        Check(!Trend.Fit(new double[] { 1 }, new double[] { 2 }).Valid, "one point invalid");
        Check(!Trend.Fit(new double[] { 1, 1, 1 }, new double[] { 2, 3, 4 }).Valid, "no x spread invalid");
        Check(Trend.Fit(new[] { 0, double.NaN, 2, 3 }, new double[] { 0, 5, 2, 3 }).Points == 3, "NaN skipped");
    }

    private static int ScanSample(int x) { var list = new List<int> { x }; Console.Write(""); return list.Count + string.Empty.Length; }

    private static void Scan()
    {
        MethodInfo sample = typeof(ToolTests).GetMethod("ScanSample", BindingFlags.Static | BindingFlags.NonPublic);
        List<int> tokens = MethodScan.IlMemberTokens(sample.GetMethodBody().GetILAsByteArray());
        Check(tokens.Count >= 4, "IL tokens found (newobj, Add, Write, Count, Empty)");
        Check(tokens.All(t => sample.Module.ResolveMember(t) != null), "every token resolves");
        Check(MethodScan.Resolvable(sample), "normal method is resolvable");
        Check(MethodScan.IlMemberTokens(new byte[] { 0x00, 0x2A }).Count == 0, "nop ret has no tokens");
        Check(MethodScan.IlMemberTokens(new byte[] { 0x28, 1, 0 }).Count == 0, "truncated operand ignored");
        Check(MethodScan.IlMemberTokens(null).Count == 0, "no body");
        // Built by Run-ToolTests.ps1: MissingB.dll uses a type from MissingA.dll, which is deleted.
        string fixture = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "missingdep", "MissingB.dll");
        Assembly b = Assembly.LoadFrom(fixture);
        Type user = b.GetType("MissingB.User");
        Check(!MethodScan.Resolvable(user.GetMethod("UsesMissing")), "method using a missing assembly is not resolvable");
        Check(!MethodScan.Resolvable(user.GetMethod("CallsMissing")), "method calling into a missing assembly is not resolvable");
        Check(MethodScan.Resolvable(typeof(ToolTests).GetMethod("Main", BindingFlags.Static | BindingFlags.NonPublic)), "Main resolvable");
        Type plain = b.GetType("MissingB.Plain");
        Check(MethodScan.Resolvable(plain.GetMethod("Add")), "plain method in the same assembly is resolvable");
    }
}
