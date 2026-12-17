using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using ValheimPerformanceMonitor.Api;
using ValheimPerformanceMonitor.Core;
using UnityEngine.Profiling;
using UnityEngine.Scripting;

namespace ValheimPerformanceMonitor.Tools
{
    // Garbage collection pauses: how often the GC ran, how long each pause took and what drives both.
    // Frequency follows the allocation rate; pause length follows the live heap the collector scans.
    internal sealed class GcTool : VpmTool
    {
        // A collection pause this long or longer is a visible stutter at 60 FPS.
        private const double StutterMs = 8;
        private string lastRun = "";

        public override string Id { get { return "gc"; } }
        public override string Label { get { return "Garbage collection"; } }
        public override string Description { get { return "How often garbage collection pauses the game, how long each pause is and what drives them."; } }
        public override VpmPresets DefaultIn { get { return VpmPresets.All; } }

        private static string Mode()
        {
            try
            {
                return GarbageCollector.isIncremental
                    ? "incremental, " + ToolServices.F(GarbageCollector.incrementalTimeSliceNanoseconds / 1e6, 1) + " ms slices"
                    : "not incremental (each collection stops the game until it finishes)";
            }
            catch (Exception) { return "mode unknown"; }
        }

        public override string PageText()
        {
            var text = new StringBuilder();
            text.Append("Garbage collector: ").Append(Mode()).Append(". GC heap now ")
                .Append(ToolServices.F(Profiler.GetMonoUsedSizeLong() / 1048576.0, 0)).Append(" MB used of ")
                .Append(ToolServices.F(Profiler.GetMonoHeapSizeLong() / 1048576.0, 0)).Append(" MB.\n");
            text.Append(lastRun.Length == 0 ? "No run with this tool yet." : "Last run: " + lastRun);
            return text.ToString();
        }

        public override VpmCollector CreateCollector(VpmRunContext context) { return new Collector(this, context.RequestedSeconds); }

        private sealed class Collector : VpmCollector
        {
            private readonly GcTool tool;
            private readonly GcRecorder recorder;

            public Collector(GcTool tool, double seconds)
            {
                this.tool = tool;
                recorder = new GcRecorder((int)Math.Min(20000, Math.Max(256, seconds * 4)));
            }

            public override void Begin()
            {
                lock (GameHooks.ExplicitGcCallers) GameHooks.ExplicitGcCallers.Clear();
                recorder.Begin(GC.CollectionCount(0), Profiler.GetMonoUsedSizeLong());
            }

            public override void OnFrame(int index, double ms) { recorder.OnFrame(index, ms, GC.CollectionCount(0), Profiler.GetMonoUsedSizeLong()); }

            public override void Finish(VpmReport report)
            {
                GcSummary s = GcSummary.From(recorder);
                string mode = Mode();
                report.Set("mode", mode);
                report.Set("collections", s.Collections);
                report.Set("perMinute", Round(s.PerMinute, 2));
                report.Set("meanIntervalSeconds", Round(s.MeanIntervalSeconds, 2));
                report.Set("medianPauseMs", Round(s.MedianPauseMs, 2));
                report.Set("worstPauseMs", Round(s.WorstPauseMs, 2));
                report.Set("allocMbPerSecond", Round(s.AllocMbPerSecond, 3));
                report.Set("liveAfterMb", Round(s.LiveAfterMb, 1));
                report.Set("freedPerCollectionMb", Round(s.FreedPerCollectionMb, 1));
                if (recorder.Overflowed) report.AddFlag("gc_capacity_exceeded");
                List<KeyValuePair<string, int>> explicitCalls;
                lock (GameHooks.ExplicitGcCallers) explicitCalls = GameHooks.ExplicitGcCallers.OrderByDescending(p => p.Value).ToList();
                if (explicitCalls.Count > 0) report.Set("explicitCollectCallers", explicitCalls.ToDictionary(p => p.Key, p => (object)p.Value));
                if (recorder.Count > 0) report.AddFile("gc.csv", WriteCsv);

                string line;
                if (s.Collections == 0)
                    line = "no collection in " + ToolServices.F(s.Seconds, 0) + " s; allocation about " + ToolServices.F(s.AllocMbPerSecond, 1) + " MB/s (heap growth).";
                else
                    line = ToolServices.Plural(s.Collections, "collection", "collections") + ", one every " + ToolServices.F(s.MeanIntervalSeconds, 1)
                        + " s; pause median " + ToolServices.F(s.MedianPauseMs, 1) + " ms, worst " + ToolServices.F(s.WorstPauseMs, 1)
                        + " ms; allocation about " + ToolServices.F(s.AllocMbPerSecond, 1) + " MB/s; live heap " + ToolServices.F(s.LiveAfterMb, 0) + " MB after a collection.";
                tool.lastRun = line;
                report.AddLine("Garbage collection: " + line);
                if (explicitCalls.Count > 0)
                {
                    string callers = string.Join(", ", explicitCalls.Take(4).Select(p => p.Key + " " + p.Value + "x").ToArray());
                    report.AddLine("Forced collections (GC.Collect): " + callers);
                    report.AddFinding(VpmSeverity.Warning, "Code forced " + ToolServices.Plural(explicitCalls.Sum(p => p.Value), "full garbage collection", "full garbage collections")
                        + " during the run (" + callers + "). Each one stops the game for a full collection; a mod doing this in play is a stutter source.");
                }
                if (s.Collections > 0 && s.MedianPauseMs >= StutterMs)
                    report.AddFinding(VpmSeverity.Warning, "Garbage collection stutters: each collection paused the game about " + ToolServices.F(s.MedianPauseMs, 0)
                        + " ms (worst " + ToolServices.F(s.WorstPauseMs, 0) + " ms), once every " + ToolServices.F(s.MeanIntervalSeconds, 1)
                        + " s. How often it happens follows how fast code allocates (about " + ToolServices.F(s.AllocMbPerSecond, 1)
                        + " MB/s here; Diagnose lists the top allocators). How long each pause lasts follows how much memory stays alive ("
                        + ToolServices.F(s.LiveAfterMb, 0) + " MB here), which mods holding large data raise; the Memory by mod tool lists them.");
            }

            private void WriteCsv(System.IO.TextWriter w)
            {
                w.WriteLine("frame,seconds,collections,frame_ms,baseline_ms,pause_ms,heap_before_mb,heap_after_mb");
                for (int i = 0; i < recorder.Count; i++)
                    w.WriteLine(string.Join(",", new[]
                    {
                        recorder.FrameOf(i).ToString(CultureInfo.InvariantCulture), Cell(recorder.SecondsOf(i)), recorder.CollectionsOf(i).ToString(CultureInfo.InvariantCulture),
                        Cell(recorder.MsOf(i)), Cell(recorder.BaselineOf(i)), Cell(recorder.PauseOf(i)), Cell(recorder.BeforeMbOf(i)), Cell(recorder.AfterMbOf(i))
                    }));
            }

            private static string Cell(double v) { return double.IsNaN(v) ? "" : v.ToString("0.###", CultureInfo.InvariantCulture); }
            private static object Round(double v, int digits) { return double.IsNaN(v) || double.IsInfinity(v) ? null : (object)Math.Round(v, digits); }
        }
    }
}
