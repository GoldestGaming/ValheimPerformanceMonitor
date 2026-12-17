using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using ValheimPerformanceMonitor.Api;
using ValheimPerformanceMonitor.Core;

namespace ValheimPerformanceMonitor
{
    // Built-in collectors that label hitches (hitch causes) implement this.
    internal interface IHitchLabels
    {
        // Called after recording with the run's hitches; labels for one hitch, separated by ';'.
        void SetHitches(List<Hitch> hitches);
        string Labels(int frameIndex);
    }

    // A built-in tool page can show a chart under its text.
    internal interface IToolPageChart
    {
        UnityEngine.Texture2D Chart { get; }
    }

    // Runs the selected tools' collectors inside one benchmark. Every call into a tool is
    // isolated: a tool that throws is switched off for the run and the run is flagged.
    internal sealed class ToolHost
    {
        private sealed class Entry
        {
            public VpmTool Tool;
            public VpmCollector Collector;
            public bool Failed;
            public long Ticks;
        }

        private readonly List<Entry> entries = new List<Entry>();
        private Entry[] active = new Entry[0];
        private readonly Action<string> warn;
        private string flags = "";
        private VpmSampleRow row;
        private double elapsed;
        private long frames;
        private int frameIndex;
        // Markers: fixed arrays so Mark does not allocate beyond the label.
        private const int MarkerCapacity = 4096;
        private readonly double[] markerSeconds = new double[MarkerCapacity];
        private readonly int[] markerFrames = new int[MarkerCapacity];
        private readonly string[] markerLabels = new string[MarkerCapacity];
        private int markerCount;
        private bool markersDropped;

        public IList<string> ToolIds { get { return entries.Select(e => e.Tool.Id).ToArray(); } }

        public ToolHost(IEnumerable<VpmTool> selected, Action<string> warn)
        {
            this.warn = warn;
            foreach (VpmTool tool in selected) entries.Add(new Entry { Tool = tool });
        }

        // Called from the CollectionSession constructor, before the sample table exists.
        public void Create(VpmRunContext context)
        {
            foreach (Entry e in entries)
            {
                try { e.Collector = e.Tool.CreateCollector(context); }
                catch (Exception ex) { Fail(e, "create", ex); }
            }
            active = entries.Where(e => e.Collector != null && !e.Failed).ToArray();
        }

        public void BindRow(VpmSampleRow sampleRow) { row = sampleRow; }

        public void WarmupTick()
        {
            for (int i = 0; i < active.Length; i++)
            {
                Entry e = active[i];
                if (e.Failed) continue;
                try { e.Collector.WarmupTick(); } catch (Exception ex) { Fail(e, "warm-up", ex); }
            }
        }

        public void Begin()
        {
            elapsed = 0; frames = 0; markerCount = 0;
            for (int i = 0; i < active.Length; i++)
            {
                Entry e = active[i];
                if (e.Failed) continue;
                try { e.Collector.Begin(); } catch (Exception ex) { Fail(e, "begin", ex); }
            }
        }

        public void OnFrame(int index, double ms)
        {
            frameIndex = index;
            elapsed += ms / 1000;
            frames++;
            for (int i = 0; i < active.Length; i++)
            {
                Entry e = active[i];
                if (e.Failed) continue;
                long t0 = Stopwatch.GetTimestamp();
                try { e.Collector.OnFrame(index, ms); } catch (Exception ex) { Fail(e, "frame", ex); }
                e.Ticks += Stopwatch.GetTimestamp() - t0;
            }
        }

        public void OnSample(double sampleElapsed)
        {
            if (row == null) return;
            row.ElapsedSeconds = sampleElapsed;
            for (int i = 0; i < active.Length; i++)
            {
                Entry e = active[i];
                if (e.Failed) continue;
                long t0 = Stopwatch.GetTimestamp();
                try { e.Collector.OnSample(row); } catch (Exception ex) { Fail(e, "sample", ex); }
                e.Ticks += Stopwatch.GetTimestamp() - t0;
            }
        }

        public void Mark(string label)
        {
            if (markerCount >= MarkerCapacity) { markersDropped = true; return; }
            markerSeconds[markerCount] = elapsed;
            markerFrames[markerCount] = frameIndex;
            markerLabels[markerCount] = label ?? "";
            markerCount++;
        }

        public void Dispose()
        {
            foreach (Entry e in active)
            {
                try { e.Collector.Dispose(); } catch (Exception ex) { Fail(e, "dispose", ex); }
            }
        }

        public string HitchLabels(int frameIndex)
        {
            string labels = "";
            foreach (Entry e in active)
            {
                var labeler = e.Collector as IHitchLabels;
                if (labeler == null || e.Failed) continue;
                try { labels += labeler.Labels(frameIndex) ?? ""; } catch (Exception ex) { Fail(e, "hitch labels", ex); }
            }
            return labels;
        }

        // Merges every tool's report into the run's export. Called after the core collectors finished.
        public void Finish(CollectionExport export, Dictionary<string, object> summary, List<string> lines, List<Hitch> hitches, double durationSeconds, ref string runFlags)
        {
            double msPerTick = 1000.0 / Stopwatch.Frequency;
            var tools = new Dictionary<string, object>();
            var findings = new List<Dictionary<string, object>>();
            var fileNames = new HashSet<string>(export.Files.Select(f => f.Name), StringComparer.OrdinalIgnoreCase)
                { "session.json", "summary.txt", "frames.csv", "complete.txt", "markers.csv", "KEEP.txt" };
            if (hitches != null)
                foreach (Entry e in active)
                {
                    var labeler = e.Collector as IHitchLabels;
                    if (labeler == null || e.Failed) continue;
                    try { labeler.SetHitches(hitches); } catch (Exception ex) { Fail(e, "hitches", ex); }
                }
            foreach (Entry e in entries.OrderBy(x => x.Tool.FinishOrder))
            {
                if (e.Collector == null && !e.Failed) continue;
                var tool = new Dictionary<string, object>();
                tools[e.Tool.Id] = tool;
                if (e.Failed) { tool["state"] = "failed"; continue; }
                var report = new VpmReport(e.Tool.Id) { DurationSeconds = durationSeconds, Collection = summary };
                try { e.Collector.Finish(report); }
                catch (Exception ex) { Fail(e, "finish", ex); tool["state"] = "failed"; continue; }
                tool["state"] = "ok";
                tool["overheadMsPerFrame"] = frames > 0 ? Math.Round(e.Ticks * msPerTick / frames, 5) : 0;
                foreach (var pair in report.Values) tool[pair.Key] = pair.Value;
                foreach (string line in report.Lines) lines.Add(line);
                foreach (var file in report.Files)
                {
                    if (!fileNames.Add(file.Key)) { runFlags += "tool_file_clash:" + e.Tool.Id + ";"; continue; }
                    string id = e.Tool.Id;
                    Action<TextWriter> write = file.Value;
                    export.Files.Add(new ExtraFile(file.Key, w => SafeWrite(id, w, write)));
                }
                runFlags += report.Flags;
                foreach (VpmFinding f in report.Findings)
                    findings.Add(new Dictionary<string, object> { { "severity", f.Severity.ToString().ToLowerInvariant() }, { "source", f.Source }, { "text", f.Text } });
            }
            if (tools.Count > 0) summary["tools"] = tools;
            // Warnings first, then notices, then info; stable within a level.
            Dictionary<string, object>[] ordered = findings.OrderBy(f => SeverityRank((string)f["severity"])).ToArray();
            summary["findings"] = ordered;
            // The findings are the plain-language answer, so summary.txt and the end-of-run overlay show them too.
            if (ordered.Length > 0)
            {
                lines.Add("Findings:");
                foreach (Dictionary<string, object> f in ordered)
                {
                    string severity = (string)f["severity"];
                    lines.Add("  " + char.ToUpperInvariant(severity[0]) + severity.Substring(1) + ": " + f["text"]);
                }
            }
            if (markerCount > 0)
            {
                int count = markerCount;
                double[] seconds = (double[])markerSeconds.Clone();
                int[] frameAt = (int[])markerFrames.Clone();
                string[] labels = (string[])markerLabels.Clone();
                export.Files.Add(new ExtraFile("markers.csv", w =>
                {
                    w.WriteLine("frame_index,end_seconds,label");
                    for (int i = 0; i < count; i++)
                        w.WriteLine(frameAt[i].ToString(CultureInfo.InvariantCulture) + "," + CollectionSession.Cell(seconds[i]) + "," + CollectionSession.Csv(labels[i]));
                }));
                summary["markers"] = count;
            }
            if (markersDropped) runFlags += "markers_capacity_exceeded;";
            runFlags += flags;
        }

        private static int SeverityRank(string severity) { return severity == "warning" ? 0 : severity == "notice" ? 1 : 2; }

        // A tool's file that fails part way ends with an error line instead of failing the export.
        private void SafeWrite(string id, TextWriter writer, Action<TextWriter> write)
        {
            try { write(writer); }
            catch (Exception ex)
            {
                writer.WriteLine();
                writer.WriteLine("VPM: tool " + id + " failed while writing this file: " + ex.GetType().Name + ": " + ex.Message);
                warn("VPM tool " + id + " failed writing a file: " + ex);
            }
        }

        private void Fail(Entry e, string stage, Exception ex)
        {
            if (e.Failed) return;
            e.Failed = true;
            flags += "tool_failed:" + e.Tool.Id + ";";
            warn("VPM tool " + e.Tool.Id + " failed at " + stage + " and is off for this run: " + ex);
        }
    }
}
