using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using ValheimPerformanceMonitor.Core;
using Newtonsoft.Json;
namespace ValheimPerformanceMonitor
{
    public sealed class SessionExport
    {
        public BenchmarkResult Result { get; private set; }
        private readonly double[] samples;
        private readonly DateTime started;
        private readonly CollectionExport collection;
        public readonly string Summary;
        // The few lines the overlay shows after a run; the rest lives in the menu and summary.txt.
        public readonly string ShortSummary;
        public SessionExport(string name, string config, DateTime start, double requested, double wall, string reason,
            string flags, int rejected, bool overflow, object environment, double[] raw, FrameStatistics s, CollectionExport collected = null)
        {
            samples = raw;
            started = start;
            collection = collected;
            if (s.InsufficientDuration) flags += "insufficient_duration;";
            Result = new BenchmarkResult {
                SchemaVersion = 4, ToolVersion = VersionInfo.Tool, AnalysisVersion = AnalysisDefinition.CurrentVersion,
                Benchmark = name, Configuration = config,
                StartedUtc = start, RequestedSeconds = requested, BoundaryElapsedSeconds = wall, StopReason = reason,
                QualityFlags = flags, RejectedSamples = rejected, CapacityExceeded = overflow,
                AnalysisWarnings = s.InsufficientDuration ? new[] { "Insufficient Duration" } : new string[0],
                TimingSource = "Unity.Time.unscaledDeltaTime", PercentileMethod = "Type7",
                LowFpsMethod = "reciprocal_mean_slowest_ceil_fraction", RawFramesFile = "frames.csv",
                Statistics = s, Environment = environment, Collection = collected == null ? null : collected.Summary,
                Limitations = "Collector availability depends on the game build; see collection.availability. Per-mod figures (Diagnose) are estimates with probe bias subtracted."
            };
            Summary = string.Format(CultureInfo.InvariantCulture,
                "Benchmark: {0}\nProfile: {1}\nDuration: {2:F3} s | Frames: {3}\nAverage FPS: {4:F2} | Min/Max: {5:F2}/{6:F2}\n1% Low: {7:F2} | 0.1% Low: {8:F2}\nFrame ms mean/median: {9:F3}/{10:F3}\nP95/P99/worst ms: {11:F3}/{12:F3}/{13:F3}\nFrames >16.67/33.33/50/100 ms: {14}/{15}/{16}/{17}\nStop: {18} | Flags: {19} | Rejected: {20}\n{21}",
                string.IsNullOrWhiteSpace(name) ? "Default" : name, config, s.DurationSeconds, s.Frames, s.AverageFps, s.MinimumFps, s.MaximumFps,
                s.OnePercentLowFps, s.PointOnePercentLowFps, s.AverageMs, s.MedianMs, s.P95Ms, s.P99Ms, s.WorstMs,
                s.Above16Point67Ms, s.Above33Point33Ms, s.Above50Ms, s.Above100Ms, reason, flags, rejected,
                s.PointOnePercentTailFrames < 20 ? "Warning: 0.1% tail has fewer than 20 frames." : "") +
                string.Format(CultureInfo.InvariantCulture,
                    "\nMedian FPS: {0:F2}\nFrames >8.33 ms: {1}\nTool version: {2} | Schema: {3} | Analysis version: {4}\n{5}",
                    s.MedianFps, s.Above8Point33Ms, Result.ToolVersion, Result.SchemaVersion, Result.AnalysisVersion,
                    s.InsufficientDuration ? "Warning: Insufficient Duration (less than 5 seconds)." : "") +
                (collected == null || string.IsNullOrEmpty(collected.SummaryText) ? "" : "\n" + collected.SummaryText);
            ShortSummary = string.Format(CultureInfo.InvariantCulture, "Last benchmark: {0} | {1:F0} s\nAverage {2:F1} FPS | 1% low {3:F1} FPS",
                string.IsNullOrWhiteSpace(name) ? "Default" : name, s.DurationSeconds, s.AverageFps, s.OnePercentLowFps) +
                (s.InsufficientDuration ? "\nToo short to trust (under 5 s)." : "");
        }
        public string Write(string root)
        {
            string directory = Path.Combine(root, started.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                started.ToString("HHmmss-fff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "session.json"), JsonConvert.SerializeObject(Result, Formatting.Indented));
            File.WriteAllText(Path.Combine(directory, "summary.txt"), Summary);
            using (var writer = new StreamWriter(Path.Combine(directory, "frames.csv"), false, new UTF8Encoding(false)))
            {
                List<FrameColumn> extra = collection == null ? new List<FrameColumn>() : collection.FrameColumns;
                var header = new StringBuilder("frame_index,end_seconds,frame_ms");
                foreach (FrameColumn column in extra) header.Append(',').Append(column.Name);
                writer.WriteLine(header.ToString());
                double elapsed = 0;
                var line = new StringBuilder();
                for (int i = 0; i < samples.Length; i++)
                {
                    elapsed += samples[i] / 1000;
                    line.Length = 0;
                    line.Append(i.ToString(CultureInfo.InvariantCulture)).Append(',').Append(elapsed.ToString("R", CultureInfo.InvariantCulture))
                        .Append(',').Append(samples[i].ToString("R", CultureInfo.InvariantCulture));
                    foreach (FrameColumn column in extra) line.Append(',').Append(column.Cell(i));
                    writer.WriteLine(line.ToString());
                }
            }
            if (collection != null)
                foreach (ExtraFile file in collection.Files)
                    using (var writer = new StreamWriter(Path.Combine(directory, file.Name), false, new UTF8Encoding(false)))
                        file.Write(writer);
            File.WriteAllText(Path.Combine(directory, "complete.txt"), "All benchmark files written successfully.");
            return directory;
        }
    }

    // What the optional collectors add to an export: a summary object, summary lines, frame columns and files.
    public sealed class CollectionExport
    {
        public object Summary;
        public string SummaryText = "";
        public readonly List<FrameColumn> FrameColumns = new List<FrameColumn>();
        public readonly List<ExtraFile> Files = new List<ExtraFile>();
    }

    // Optional per-frame column appended to frames.csv; blank past its recorded length.
    public sealed class FrameColumn
    {
        public readonly string Name;
        private readonly float[] floats;
        private readonly byte[] bytes;
        private readonly int count;
        public FrameColumn(string name, float[] values, int count) { Name = name; floats = values; this.count = count; }
        public FrameColumn(string name, byte[] values, int count) { Name = name; bytes = values; this.count = count; }
        public string Cell(int index)
        {
            if (index >= count) return "";
            if (bytes != null) return index < bytes.Length ? bytes[index].ToString(CultureInfo.InvariantCulture) : "";
            if (index >= floats.Length || floats[index] <= 0 || float.IsNaN(floats[index])) return "";
            return floats[index].ToString("0.###", CultureInfo.InvariantCulture);
        }
    }

    public sealed class ExtraFile
    {
        public readonly string Name;
        public readonly Action<TextWriter> Write;
        public ExtraFile(string name, Action<TextWriter> write) { Name = name; Write = write; }
    }
}
