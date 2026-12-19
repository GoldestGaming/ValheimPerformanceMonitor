using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using ValheimPerformanceMonitor.Core;
using Newtonsoft.Json.Linq;

namespace ValheimPerformanceMonitor
{
    // Offline comparison of two saved runs for the History tab. The older run is A.
    public static class HistoryCompare
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static string Compare(SavedRun first, SavedRun second)
        {
            SavedRun a = first.Result.StartedUtc <= second.Result.StartedUtc ? first : second;
            SavedRun b = a == first ? second : first;
            FrameStatistics sa = a.Result.Statistics, sb = b.Result.Statistics;
            var text = new StringBuilder();
            text.Append("<b>A</b>").Append(Column).Append(Describe(a)).Append('\n');
            text.Append("<b>B</b>").Append(Column).Append(Describe(b)).Append("\n\n");
            Row(text, "Average FPS", Pair(sa.AverageFps, sb.AverageFps, "F1", ""));
            Row(text, "1% low FPS", Pair(sa.OnePercentLowFps, sb.OnePercentLowFps, "F1", ""));
            Row(text, "Frame time", Pair(sa.AverageMs, sb.AverageMs, "F2", " ms"));
            Row(text, "P99 frame", Pair(sa.P99Ms, sb.P99Ms, "F2", " ms"));
            foreach (string[] metric in SampleMetrics)
            {
                double va = SampleMean(a, metric[0]), vb = SampleMean(b, metric[0]);
                if (double.IsNaN(va) && metric.Length > 4) { va = SampleMean(a, metric[4]); }
                if (double.IsNaN(vb) && metric.Length > 4) { vb = SampleMean(b, metric[4]); }
                // A collector that read zero (unsupported in that run) is not a real change.
                if (va > 0 && vb > 0) Row(text, metric[1], Pair(va, vb, metric[3], metric[2]));
            }
            text.Append("\n<b>").Append(Verdict(a, b)).Append("</b>\n");
            text.Append(Differences(a, b));
            return text.ToString().TrimEnd('\n');
        }

        // Every saved metric of one run, two label and value pairs per line.
        public static string Detail(SavedRun run)
        {
            BenchmarkResult r = run.Result;
            FrameStatistics s = r.Statistics;
            var text = new StringBuilder();
            text.Append("<b>").Append(Describe(run)).Append("</b>\n");
            text.Append(s.DurationSeconds.ToString("F1", Inv)).Append(" s  ·  ").Append(s.Frames.ToString(Inv)).Append(" frames  ·  stopped: ")
                .Append(string.IsNullOrEmpty(r.StopReason) ? "unknown" : r.StopReason.Replace('_', ' ')).Append('\n');
            Group(text, "Framerate");
            Pairs(text, "Average FPS", s.AverageFps.ToString("F1", Inv), "1% low FPS", s.OnePercentLowFps.ToString("F1", Inv));
            Pairs(text, "Median FPS", s.MedianFps.ToString("F1", Inv), "0.1% low FPS", s.PointOnePercentLowFps.ToString("F1", Inv));
            Pairs(text, "Lowest FPS", s.MinimumFps.ToString("F1", Inv), "Highest FPS", s.MaximumFps.ToString("F1", Inv));
            Group(text, "Frame time");
            Pairs(text, "Average", s.AverageMs.ToString("F2", Inv) + " ms", "Median", s.MedianMs.ToString("F2", Inv) + " ms");
            Pairs(text, "P95 frame", s.P95Ms.ToString("F2", Inv) + " ms", "P99 frame", s.P99Ms.ToString("F2", Inv) + " ms");
            Pairs(text, "Worst frame", s.WorstMs.ToString("F2", Inv) + " ms", "", "");
            Group(text, "Slow frames");
            Pairs(text, "Over 16.7 ms", s.Above16Point67Ms.ToString(Inv), "Over 33.3 ms", s.Above33Point33Ms.ToString(Inv));
            Pairs(text, "Over 50 ms", s.Above50Ms.ToString(Inv), "Over 100 ms", s.Above100Ms.ToString(Inv));
            var samples = new List<string>();
            foreach (string[] metric in SampleMetrics)
            {
                double value = SampleMean(run, metric[0]);
                if (double.IsNaN(value) && metric.Length > 4) value = SampleMean(run, metric[4]);
                if (value > 0) { samples.Add(metric[1]); samples.Add(value.ToString(metric[3], Inv) + metric[2]); }
            }
            if (samples.Count > 0) Group(text, "Memory and rendering");
            for (int i = 0; i < samples.Count; i += 4)
                Pairs(text, samples[i], samples[i + 1], i + 2 < samples.Count ? samples[i + 2] : "", i + 3 < samples.Count ? samples[i + 3] : "");
            JObject collection = CollectionOf(r);
            var mods = collection == null ? null : collection.SelectToken("diagnose.mods") as JArray;
            if (mods != null)
            {
                var measured = mods.Where(m => (string)m["confidence"] != DiagnoseRanking.TooSmall).Take(3).ToList();
                Group(text, "Time in mod code", measured.Count == 0 ? "none above the noise floor" : "cost only; time saved in game code is not counted");
                foreach (JToken mod in measured)
                {
                    int rewritten = (int?)mod["transpilers"] ?? 0;
                    text.Append((string)mod["mod"]).Append("  <color=#B8AE9C>·</color>  ").Append(((double?)mod["selfMsPerFrame"] ?? 0).ToString("F2", Inv)).Append(" ms/frame");
                    if (rewritten > 0) text.Append("  <color=#B8AE9C>·  rewrites ").Append(rewritten.ToString(Inv)).Append(rewritten == 1 ? " game method" : " game methods").Append("</color>");
                    text.Append('\n');
                }
            }
            List<string> flags = Flags(r);
            if (flags.Count > 0)
            {
                Group(text, "Flags");
                foreach (string flag in flags) text.Append(FlagIcon(Severity(flag))).Append("  ").Append(FlagMeaning(flag)).Append('\n');
            }
            return text.ToString().TrimEnd('\n');
        }

        // A category heading in the single-run view.
        private static void Group(StringBuilder text, string title, string note = null)
        {
            text.Append("<size=6> </size>\n<color=#FFA842><b>").Append(title).Append("</b></color>");
            if (note != null) text.Append("  <color=#B8AE9C>").Append(note).Append("</color>");
            text.Append('\n');
        }

        // Quality flags: 1 a note (expected, such as Diagnose), 2 a caution (part of the data is missing),
        // 3 a problem (the result itself may be wrong, such as a run too short or a lost focus).
        public static List<string> Flags(BenchmarkResult result)
        {
            var flags = new List<string>();
            if (result == null) return flags;
            foreach (string flag in (result.QualityFlags ?? "").Split(';'))
                if (flag.Trim().Length > 0 && !flags.Contains(flag.Trim())) flags.Add(flag.Trim());
            if (result.Statistics != null && result.Statistics.InsufficientDuration && !flags.Contains("insufficient_duration")) flags.Add("insufficient_duration");
            return flags;
        }

        public static int Severity(string flag)
        {
            string key = flag.Split(':')[0];
            switch (key)
            {
                case "insufficient_duration": case "focus_lost": case "application_paused": case "started_unfocused":
                case "main_menu_opened_during_capture": case "scene_loaded": case "active_scene_changed":
                    return 3;
                case "diagnose_mode": case "weather_lock_forced_environment": case "status_ui_unavailable":
                case "status_ui_lost": case "status_ui_failed":
                    return 1;
                default: return 2;
            }
        }

        public static int WorstSeverity(BenchmarkResult result)
        {
            int worst = 0;
            foreach (string flag in Flags(result)) worst = Math.Max(worst, Severity(flag));
            return worst;
        }

        public static string FlagIcon(int severity)
        {
            return severity >= 3 ? "<color=#E0705A><b>!</b></color>" : severity == 2 ? "<color=#FFC34D><b>!</b></color>"
                : severity == 1 ? "<color=#8FB8D9><b>i</b></color>" : "";
        }

        public const string FlagLegend = "<color=#E0705A><b>!</b></color> problem   <color=#FFC34D><b>!</b></color> caution   <color=#8FB8D9><b>i</b></color> note";

        public static string FlagMeaning(string flag)
        {
            string[] parts = flag.Split(new[] { ':' }, 2);
            string tool = parts.Length > 1 ? parts[1] : "";
            switch (parts[0])
            {
                case "insufficient_duration": return "Too short to trust (under 5 s)";
                case "focus_lost": return "The game lost focus during the run";
                case "application_paused": return "The game was paused during the run";
                case "started_unfocused": return "The run started while the game was out of focus";
                case "main_menu_opened_during_capture": return "The menu was opened during the run";
                case "scene_loaded": case "active_scene_changed": return "The scene changed, so the run stopped early";
                case "overlay_toggled": return "The overlay was toggled during the run";
                case "diagnose_mode": return "Diagnose was on; it slows the game on purpose";
                case "weather_lock_forced_environment": return "The area forces its own weather over the lock";
                case "weather_lock_unknown_name": return "Unknown locked weather name; game weather was used";
                case "environment_lock_unavailable": return "Time and weather could not be locked";
                case "collection_failed": return "The collection tools failed to start";
                case "collection_export_failed": return "The collection data could not be saved";
                case "collection_frame_capacity_exceeded": return "The frame buffer filled; later frames are missing";
                case "collection_sample_capacity_exceeded": return "The sample buffer filled; later samples are missing";
                case "markers_capacity_exceeded": return "The marker buffer filled; later markers are missing";
                case "cause_events_overflow": return "Too many hitch causes; some were not recorded";
                case "tool_failed": return "Tool " + tool + " failed";
                case "tool_file_clash": return "Tool " + tool + " wrote a file another tool wrote";
                case "status_ui_unavailable": case "status_ui_lost": case "status_ui_failed": return "The on-screen status could not be shown";
                default: return char.ToUpperInvariant(flag[0]) + flag.Substring(1).Replace('_', ' ');
            }
        }

        // One line for a compared run: its flags with their icons, or that it has none.
        public static string FlagLine(SavedRun run) { return FlagLine(run.Result); }

        public static string FlagLine(BenchmarkResult result)
        {
            List<string> flags = Flags(result).OrderByDescending(Severity).ToList();
            if (flags.Count == 0) return "<color=#B8AE9C>No flags</color>";
            return string.Join("   ", flags.Select(f => FlagIcon(Severity(f)) + " " + FlagMeaning(f)).ToArray());
        }

        private static void Pairs(StringBuilder text, string label1, string value1, string label2, string value2)
        {
            text.Append(label1).Append(Column).Append(value1);
            if (label2.Length > 0) text.Append("<pos=52%>").Append(label2).Append("<pos=76%>").Append(value2);
            text.Append('\n');
        }

        // History list entry: the run's name on the left, then when it ran and its average on the right.
        public static string EntryName(SavedRun run)
        {
            BenchmarkResult r = run.Result;
            return Name(r.Benchmark) + "  ·  " + Name(r.Configuration) + "  <color=#B8AE9C><size=80%>" + run.Preset + "</size></color>";
        }

        // Two runs compare only when they share the scenario or the profile (blank counts as Default).
        public static bool Comparable(SavedRun a, SavedRun b)
        {
            if (a == null || b == null) return false;
            return string.Equals(Name(a.Result.Benchmark).Trim(), Name(b.Result.Benchmark).Trim(), StringComparison.OrdinalIgnoreCase)
                || string.Equals(Name(a.Result.Configuration).Trim(), Name(b.Result.Configuration).Trim(), StringComparison.OrdinalIgnoreCase);
        }

        // History column header: the scenario, then the profile, when it ran and the preset.
        public static string ColumnTitle(SavedRun run) { return Name(run.Result.Benchmark); }

        public static string ColumnSubtitle(SavedRun run)
        {
            BenchmarkResult r = run.Result;
            return Name(r.Configuration) + "  ·  " + r.StartedUtc.ToLocalTime().ToString("MM/dd HH:mm", Inv) + "  ·  " + run.Preset;
        }

        // Every saved metric of one run without the header line, for a run shown on its own.
        public static string DetailBody(SavedRun run)
        {
            string detail = Detail(run);
            int end = detail.IndexOf('\n');
            return end < 0 ? detail : detail.Substring(end + 1);
        }

        // Average FPS against the baseline column, coloured by whether it is better.
        public static string FpsChange(SavedRun run, SavedRun baseline)
        {
            double mine = run.Result.Statistics.AverageFps, theirs = baseline.Result.Statistics.AverageFps;
            double delta = mine - theirs;
            int change = Change(delta, theirs, true);
            if (change == 0) return "Average FPS, within 1% of the baseline";
            return "Average FPS, " + Coloured(Math.Abs(delta).ToString("F1", Inv) + (delta > 0 ? " higher" : " lower") + Percent(mine, theirs), change) + " than the baseline";
        }

        // Percentage change from the baseline, such as " (+5.1%)"; empty when there is no baseline value.
        private static string Percent(double value, double baseline)
        {
            if (double.IsNaN(baseline) || baseline == 0) return "";
            double percent = 100 * (value - baseline) / baseline;
            return " (" + (percent >= 0 ? "+" : "-") + Math.Abs(percent).ToString("0.0", Inv) + "%)";
        }

        // A compared run's metrics, one per line. With a baseline each value is green when better and red when worse.
        public static string ColumnMetrics(SavedRun run, SavedRun baseline)
        {
            FrameStatistics s = run.Result.Statistics, b = baseline == null ? null : baseline.Result.Statistics;
            var text = new StringBuilder();
            Metric(text, "1% low FPS", s.OnePercentLowFps, b == null ? double.NaN : b.OnePercentLowFps, "F1", "", true);
            Metric(text, "0.1% low FPS", s.PointOnePercentLowFps, b == null ? double.NaN : b.PointOnePercentLowFps, "F1", "", true);
            Metric(text, "Frame time", s.AverageMs, b == null ? double.NaN : b.AverageMs, "F2", " ms", false);
            Metric(text, "P99 frame", s.P99Ms, b == null ? double.NaN : b.P99Ms, "F2", " ms", false);
            Metric(text, "Worst frame", s.WorstMs, b == null ? double.NaN : b.WorstMs, "F1", " ms", false);
            Metric(text, "Over 50 ms", s.Above50Ms, b == null ? double.NaN : b.Above50Ms, "F0", "", false);
            foreach (string[] metric in SampleMetrics)
            {
                double value = SampleMean(run, metric[0]);
                if (double.IsNaN(value) && metric.Length > 4) value = SampleMean(run, metric[4]);
                if (!(value > 0)) continue;
                double other = double.NaN;
                if (baseline != null)
                {
                    other = SampleMean(baseline, metric[0]);
                    if (double.IsNaN(other) && metric.Length > 4) other = SampleMean(baseline, metric[4]);
                    // A collector that read zero (unsupported in that run) is not a real change.
                    if (!(other > 0)) other = double.NaN;
                }
                Metric(text, metric[1], value, other, metric[3], metric[2], false);
            }
            return text.ToString().TrimEnd('\n');
        }

        // One line on how a compared run differs from the baseline. Reads both frame files.
        public static string ColumnVerdict(SavedRun run, SavedRun baseline)
        {
            try
            {
                double[] secondsA = RunComparison.PerSecondMeans(ReadFrameMs(baseline.Directory));
                double[] secondsB = RunComparison.PerSecondMeans(ReadFrameMs(run.Directory));
                double msA = baseline.Result.Statistics.AverageMs, msB = run.Result.Statistics.AverageMs;
                ComparisonResult result = RunComparison.Compare(secondsA, secondsB, msA, msB);
                if (result.Confidence == "insufficient") return "Too short to judge: each run needs 5 whole seconds.";
                if (result.P >= 0.05 || result.Verdict.StartsWith("No clear difference", StringComparison.Ordinal)) return "No clear difference from the baseline.";
                double percent = 100 * (msB - msA) / msA;
                if (Math.Abs(percent) < RunComparison.MeaningfulPercent) return "Within 1% of the baseline.";
                return (percent < 0 ? Coloured("Faster", 1) + " than the baseline: " + Math.Abs(percent).ToString("0.0", Inv) + "% lower frame time"
                    : Coloured("Slower", -1) + " than the baseline: " + percent.ToString("0.0", Inv) + "% higher frame time")
                    + " (confidence " + result.Confidence + ").";
            }
            catch (Exception ex) { return "No verdict: the frame file could not be read (" + ex.Message + ")."; }
        }

        private static void Metric(StringBuilder text, string label, double value, double baseline, string format, string unit, bool higherIsBetter)
        {
            text.Append("<color=#B8AE9C>").Append(label).Append("</color><pos=58%>");
            string shown = value.ToString(format, Inv) + unit;
            if (!double.IsNaN(baseline)) shown += "<size=78%>" + Percent(value, baseline) + "</size>";
            text.Append(double.IsNaN(baseline) ? shown : Coloured(shown, Change(value - baseline, baseline, higherIsBetter))).Append('\n');
        }

        // 1 better, -1 worse, 0 within 1% of the baseline.
        private static int Change(double delta, double baseline, bool higherIsBetter)
        {
            if (Math.Abs(delta) <= Math.Abs(baseline) * RunComparison.MeaningfulPercent / 100) return 0;
            return (delta > 0) == higherIsBetter ? 1 : -1;
        }

        private static string Coloured(string text, int change)
        {
            return change == 0 ? text : (change > 0 ? "<color=#8FD16A>" : "<color=#E0705A>") + text + "</color>";
        }

        public static string EntryDetail(SavedRun run)
        {
            BenchmarkResult r = run.Result;
            string icon = FlagIcon(WorstSeverity(r));
            return (icon.Length > 0 ? icon + "   " : "") + r.StartedUtc.ToLocalTime().ToString("MM/dd HH:mm", Inv) + "     " + r.Statistics.AverageFps.ToString("F1", Inv) + " FPS";
        }

        // Label for one run in lists and comparisons.
        public static string Describe(SavedRun run)
        {
            BenchmarkResult r = run.Result;
            return r.StartedUtc.ToLocalTime().ToString("MM/dd HH:mm", Inv) + "  ·  " + Name(r.Benchmark) + "  ·  " +
                Name(r.Configuration) + "  ·  " + run.Preset;
        }

        // Value column of the comparison (TextMesh Pro position tag); labels sit to its left.
        public const string Column = "<pos=24%>";

        private static void Row(StringBuilder text, string label, string value) { text.Append(label).Append(Column).Append(value).Append('\n'); }

        // Per-sample collector means shown when both runs recorded them: column, label, unit, format,
        // and the column name runs before 0.5.0 builds used.
        private static readonly string[][] SampleMetrics =
        {
            new[] { "working_set_mb", "Working set", " MB", "F0" },
            new[] { "mono_used_mb", "GC heap used", " MB", "F0", "gc_heap_mb" },
            new[] { "draw_calls", "Draw calls", "", "F0" }
        };

        private static double SampleMean(SavedRun run, string column)
        {
            JObject collection = CollectionOf(run.Result);
            JToken mean = collection == null ? null : collection.SelectToken("samples." + column + ".mean");
            return mean == null || mean.Type == JTokenType.Null ? double.NaN : (double)mean;
        }

        // The collection block as JSON whether it was just recorded (a dictionary) or read from disk.
        public static JObject CollectionOf(BenchmarkResult result)
        {
            if (result == null || result.Collection == null) return null;
            return result.Collection as JObject ?? JObject.FromObject(result.Collection);
        }

        // Last Result line: scenario, profile, preset and, for Diagnose runs, the mod with the most measurable time in its own code.
        public static string ResultLine(BenchmarkResult result)
        {
            JObject collection = CollectionOf(result);
            string line = Name(result.Benchmark) + "  ·  " + Name(result.Configuration) + "  ·  " +
                (collection == null ? "Frames only" : (string)collection["preset"] ?? "Custom");
            var mods = collection == null ? null : collection.SelectToken("diagnose.mods") as JArray;
            if (mods == null) return line;
            JToken top = mods.FirstOrDefault(m => (string)m["confidence"] != DiagnoseRanking.TooSmall);
            return line + "  ·  " + (top == null ? "no mod above the noise floor" :
                "most time in mod code: " + (string)top["mod"] + " " + ((double?)top["selfMsPerFrame"] ?? 0).ToString("F2", Inv) + " ms/frame");
        }

        private static string Name(string value) { return string.IsNullOrWhiteSpace(value) ? "Default" : value; }

        private static string Pair(double a, double b, string format, string unit)
        {
            string change = a > 0 ? "  (" + (b >= a ? "+" : "") + (100 * (b - a) / a).ToString("0.0", Inv) + "%)" : "";
            return a.ToString(format, Inv) + " to " + b.ToString(format, Inv) + unit + change;
        }

        private static string Verdict(SavedRun a, SavedRun b)
        {
            try
            {
                double[] secondsA = RunComparison.PerSecondMeans(ReadFrameMs(a.Directory));
                double[] secondsB = RunComparison.PerSecondMeans(ReadFrameMs(b.Directory));
                return RunComparison.Compare(secondsA, secondsB, a.Result.Statistics.AverageMs, b.Result.Statistics.AverageMs).Verdict;
            }
            catch (Exception ex) { return "No verdict: the frame file could not be read (" + ex.Message + ")."; }
        }

        public static List<double> ReadFrameMs(string run)
        {
            var values = new List<double>();
            int column = -1;
            foreach (string line in File.ReadLines(Path.Combine(run, "frames.csv")))
            {
                string[] cells = line.Split(',');
                if (column < 0)
                {
                    column = Array.IndexOf(cells, "frame_ms");
                    if (column < 0) throw new InvalidDataException("frames.csv has no frame_ms column");
                    continue;
                }
                double ms;
                if (column < cells.Length && double.TryParse(cells[column], NumberStyles.Float, Inv, out ms)) values.Add(ms);
            }
            return values;
        }

        // What differs between the runs apart from the result: settings that affect frame time and the mod list.
        private static string Differences(SavedRun a, SavedRun b)
        {
            var notes = new List<string>();
            if (Name(a.Result.Benchmark) != Name(b.Result.Benchmark)) notes.Add("scenario " + Name(a.Result.Benchmark) + " to " + Name(b.Result.Benchmark));
            JObject ea = Environment(a), eb = Environment(b);
            if (ea != null && eb != null)
            {
                string resA = (string)ea["width"] + "x" + (string)ea["height"], resB = (string)eb["width"] + "x" + (string)eb["height"];
                if (resA != resB) notes.Add("resolution " + resA + " to " + resB);
                foreach (string[] setting in Settings)
                {
                    string va = SettingValue(setting[0], ea[setting[0]]), vb = SettingValue(setting[0], eb[setting[0]]);
                    if (va != vb) notes.Add(setting[1] + " " + va + " to " + vb);
                }
                string lockA = Lock(ea["timeAndWeatherLock"]), lockB = Lock(eb["timeAndWeatherLock"]);
                if (lockA != lockB) notes.Add("time/weather lock " + lockA + " to " + lockB);
                Dictionary<string, string> pa = Plugins(ea), pb = Plugins(eb);
                var added = pb.Keys.Where(k => !pa.ContainsKey(k)).Select(k => "+" + pb[k]).ToList();
                var removed = pa.Keys.Where(k => !pb.ContainsKey(k)).Select(k => "-" + pa[k]).ToList();
                var changed = pa.Keys.Where(k => pb.ContainsKey(k) && pa[k] != pb[k]).Select(k => pa[k] + " to " + pb[k]).ToList();
                var mods = added.Concat(removed).Concat(changed).ToList();
                if (mods.Count > 0)
                    notes.Add("mods: " + string.Join(", ", mods.Take(6).ToArray()) + (mods.Count > 6 ? " and " + (mods.Count - 6).ToString(Inv) + " more" : ""));
            }
            if (a.Preset != b.Preset) notes.Add("collection " + a.Preset + " to " + b.Preset + (a.Preset == "Diagnose" || b.Preset == "Diagnose" ? " (Diagnose slows the game; compare like with like)" : ""));
            return notes.Count == 0 ? "Same settings and mods." : "Differences: " + string.Join("; ", notes.ToArray()) + ".";
        }

        // Environment keys compared between runs, with their labels.
        private static readonly string[][] Settings =
        {
            new[] { "qualityLevel", "quality level" }, new[] { "vSyncCount", "vSync" }, new[] { "targetFrameRate", "frame cap" },
            new[] { "fullscreen", "window mode" }, new[] { "gpu", "GPU" }, new[] { "valheimVersion", "Valheim version" }
        };

        private static string SettingValue(string key, JToken value)
        {
            string text = value == null || value.Type == JTokenType.Null ? null : (string)value;
            if (text == null) return "unknown";
            if (key == "targetFrameRate" && (text == "-1" || text == "0")) return "unlimited";
            if (key == "vSyncCount") return text == "0" ? "off" : "every " + text + " frame(s)";
            return text;
        }

        // Short label for the lock record: off, not applied, or hour and weather.
        private static string Lock(JToken record)
        {
            if (record == null || record.Type != JTokenType.Object) return "unknown";
            if (!((bool?)record["enabled"] ?? true)) return "off";
            if (!((bool?)record["applied"] ?? false)) return "not applied";
            string weather = (string)record["weather"];
            double? hour = (double?)record["hour"];
            string time = hour.HasValue ? hour.Value.ToString("0.##", Inv) + "h" : "game time";
            return time + " " + (string.IsNullOrEmpty(weather) ? "game weather" : weather);
        }

        private static JObject Environment(SavedRun run) { return run.Result.Environment as JObject; }

        private static Dictionary<string, string> Plugins(JObject environment)
        {
            var plugins = new Dictionary<string, string>();
            var list = environment["plugins"] as JArray;
            if (list == null) return plugins;
            foreach (JToken plugin in list)
            {
                string guid = (string)plugin["guid"];
                if (guid != null) plugins[guid] = ((string)plugin["name"] ?? guid) + " " + (string)plugin["version"];
            }
            return plugins;
        }
    }
}
