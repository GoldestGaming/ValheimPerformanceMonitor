// Host checks for the export and storage paths the collectors use: extra frame columns,
// extra files, the collection summary, run eligibility and retention with optional files.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ValheimPerformanceMonitor;
using ValheimPerformanceMonitor.Core;
using Newtonsoft.Json.Linq;

internal static class ExportTests
{
    private static int checks;

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("FAILED: " + message);
        checks++;
    }

    private static string Export(string root, CollectionExport collected, double[] samples)
    {
        FrameStatistics stats = FrameStatistics.Calculate(samples);
        var session = new SessionExport("Test", "A", DateTime.UtcNow, 60, 1, "manual", "", 0, false,
            new Dictionary<string, object> { { "unityVersion", "test" } }, samples, stats, collected);
        return session.Write(root);
    }

    private static int Main()
    {
        try
        {
            string root = Path.Combine(Path.GetTempPath(), "vpm-export-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try { Run(root); }
            finally { Directory.Delete(root, true); }
            Console.WriteLine("Export tests passed: " + checks + " checks.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine(ex);
            return 1;
        }
    }

    private static void Run(string root)
    {
        double[] samples = { 10, 20, 30, 40 };
        var collected = new CollectionExport
        {
            Summary = new Dictionary<string, object> { { "preset", "Standard" }, { "sampleRateHz", 1.0 } },
            SummaryText = "Collection: Standard"
        };
        collected.FrameColumns.Add(new FrameColumn("draw_calls", new float[] { 100, 0, 250.5f, 300 }, 3));
        collected.FrameColumns.Add(new FrameColumn("hitch", new byte[] { 0, 1, 0, 0 }, 4));
        collected.Files.Add(new ExtraFile("samples.csv", w => w.WriteLine("t,cpu_percent\n0,12.5")));

        string run = Export(root, collected, samples);
        string[] frames = File.ReadAllLines(Path.Combine(run, "frames.csv"));
        Check(frames[0] == "frame_index,end_seconds,frame_ms,draw_calls,hitch", "frame header lists extra columns");
        Check(frames.Length == 5, "one row per frame");
        Check(frames[1].EndsWith(",10,100,0"), "first row cells: " + frames[1]);
        Check(frames[2].EndsWith(",20,,1"), "zero float reads blank: " + frames[2]);
        Check(frames[3].EndsWith(",30,250.5,0"), "float formatting: " + frames[3]);
        Check(frames[4].EndsWith(",40,,0"), "cells past a column's count read blank: " + frames[4]);
        Check(File.ReadAllText(Path.Combine(run, "samples.csv")).StartsWith("t,cpu_percent"), "extra file written");
        Check(File.ReadAllText(Path.Combine(run, "summary.txt")).Contains("\nCollection: Standard"), "summary text appended");

        JObject json = JObject.Parse(File.ReadAllText(Path.Combine(run, "session.json")));
        Check((int)json["schemaVersion"] == 4 && (string)json["toolVersion"] == VersionInfo.Tool, "schema 4 and tool version");
        Check((string)json["collection"]["preset"] == "Standard", "collection summary in session.json");

        // A frames-only run carries no collection object and keeps the old header.
        string plain = Export(root, null, samples);
        JObject plainJson = JObject.Parse(File.ReadAllText(Path.Combine(plain, "session.json")));
        Check(plainJson["collection"] == null, "no collection object without collectors");
        Check(File.ReadAllLines(Path.Combine(plain, "frames.csv"))[0] == "frame_index,end_seconds,frame_ms", "plain frame header");

        // Tool files listed in collection.files belong to the run (schema 4).
        var toolCollected = new CollectionExport
        {
            Summary = new Dictionary<string, object> { { "preset", "Full" }, { "files", new[] { "markers.csv", "errors.csv" } } },
            SummaryText = "Collection: Full"
        };
        toolCollected.Files.Add(new ExtraFile("markers.csv", w => w.WriteLine("frame_index,end_seconds,label")));
        toolCollected.Files.Add(new ExtraFile("errors.csv", w => w.WriteLine("source,level,count")));
        string tooled = Export(root, toolCollected, samples);
        Check(RunStorage.ListRuns(root).Any(r => r.Directory == tooled), "run with listed tool files is eligible");
        File.WriteAllText(Path.Combine(tooled, "extra.csv"), "unlisted");
        Check(!RunStorage.ListRuns(root).Any(r => r.Directory == tooled), "unlisted file still protects a tool run");
        File.Delete(Path.Combine(tooled, "extra.csv"));

        List<SavedRun> runs = RunStorage.ListRuns(root).Where(r => r.Directory != tooled).ToList();
        Check(runs.Count == 2, "both runs listed, optional files allowed: " + runs.Count);
        SavedRun withCollection = runs.First(r => r.Directory == run);
        SavedRun framesOnly = runs.First(r => r.Directory == plain);
        Check(withCollection.Preset == "Standard", "preset read back");
        Check(framesOnly.Preset == "Frames only", "frames-only label");
        Check(withCollection.Result.Statistics.Frames == 4, "statistics read back with private setters");

        List<double> frameMs = HistoryCompare.ReadFrameMs(run);
        Check(frameMs.Count == 4 && frameMs[3] == 40, "frame_ms read past extra columns");
        string comparison = HistoryCompare.Compare(withCollection, framesOnly);
        Check(comparison.Contains("Not enough data"), "short runs get no verdict: " + comparison);
        Check(comparison.Contains("collection Standard to Frames only") || comparison.Contains("collection Frames only to Standard"), "collection difference listed: " + comparison);
        Check(comparison.Contains("Average FPS" + HistoryCompare.Column + "40.0 to 40.0  (+0.0%)"), "metric pair: " + comparison);
        Check(comparison.Contains("P99 frame" + HistoryCompare.Column), "P99 pair: " + comparison);
        Check(!comparison.Contains("Working set"), "sample metrics need both runs: " + comparison);

        // An unknown file protects a run from listing and cleanup.
        File.WriteAllText(Path.Combine(plain, "notes.txt"), "mine");
        Check(RunStorage.ListRuns(root).Count == 2, "unknown file makes a run ineligible");
        Check(RunStorage.Clear(root) == 2, "clear removes only the eligible runs");
        Check(!Directory.Exists(run), "run with optional files fully removed");
        Check(!Directory.Exists(tooled), "run with tool files fully removed");
        Check(File.Exists(Path.Combine(plain, "notes.txt")), "protected run kept");
    }
}
