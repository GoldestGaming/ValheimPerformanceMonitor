using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using ValheimPerformanceMonitor.Api;
using ValheimPerformanceMonitor.Core;
using UnityEngine;

namespace ValheimPerformanceMonitor.Tools
{
    // Graphs: a live frame-time graph on screen, and a chart of the latest run on this page
    // (frame times or any samples.csv column).
    internal sealed class GraphsTool : VpmTool, IToolPageChart
    {
        private const int RingSize = 256;
        private static readonly double[] FrameGuides = { 1000.0 / 60, 1000.0 / 30 };
        private readonly float[] ring = new float[RingSize];
        private int newest;
        private bool live;
        private ChartPainter livePainter, pagePainter;
        private double liveTop = 50;
        private int liveFrame;
        private string liveText = "";
        private double nextLiveText;

        // Readable names for the common columns; the raw CSV name stays in brackets so the
        // chart can be matched to the file.
        private static readonly Dictionary<string, string> ColumnLabels = new Dictionary<string, string>
        {
            { "frame_ms", "Frame time (ms)" }, { "frames", "FPS (frames each second)" }, { "avg_ms", "Average frame time (ms)" },
            { "process_cpu_pct", "Process CPU (%)" }, { "working_set_mb", "Working set (MB)" }, { "private_mb", "Private memory (MB)" },
            { "mono_used_mb", "GC heap used (MB)" }, { "mono_heap_mb", "GC heap size (MB)" }, { "unity_alloc_mb", "Unity memory (MB)" },
            { "alloc_kb_per_frame", "Allocated per frame (KB)" }, { "gc_collections", "GC collections" }, { "draw_calls", "Draw calls" },
            { "instances", "Scene instances" }, { "ping_ms", "Ping (ms)" }, { "server_fps", "Server FPS" }, { "log_errors", "Log errors" },
        };

        private static string ColumnLabel(string column)
        {
            string label;
            return ColumnLabels.TryGetValue(column, out label) ? label + " [" + column + "]" : column;
        }

        private string loadedFolder, loadedColumn;
        private List<string> columns = new List<string> { "frame_ms" };
        private int columnIndex;
        private List<double> values = new List<double>();
        private string pageNote = "";

        public override string Id { get { return "graphs"; } }
        public override string Label { get { return "Graphs"; } }
        public override string Description { get { return "A live frame-time graph on screen, and charts of the latest run."; } }
        public override bool HasCollector { get { return false; } }
        public override bool WantsTick { get { return live; } }

        public override IList<VpmAction> Actions
        {
            get
            {
                return new[]
                {
                    new VpmAction(live ? "Hide live graph" : "Show live graph", ToggleLive),
                    new VpmAction("Next chart", NextColumn, () => columns.Count > 1),
                    new VpmAction("Reload run", () => loadedFolder = null)
                };
            }
        }

        private void ToggleLive()
        {
            live = !live;
            if (live)
            {
                if (livePainter == null) livePainter = new ChartPainter(RingSize, 64);
                Array.Clear(ring, 0, ring.Length);
                ToolServices.Gui += DrawLive;
            }
            else ToolServices.Gui -= DrawLive;
        }

        public override void Tick()
        {
            // Not drawn while recording, so it costs nothing in a run.
            if (!live || VpmApi.IsRecording) return;
            float ms = Time.unscaledDeltaTime * 1000;
            newest = (newest + 1) % RingSize;
            ring[newest] = ms;
            if (++liveFrame % 4 != 0) return;
            double peak = 0;
            for (int i = 0; i < RingSize; i++) if (ring[i] > peak) peak = ring[i];
            liveTop = ChartData.NiceMax(Math.Max(40, peak));
            livePainter.DrawRing(ring, newest, liveTop, FrameGuides);
            double now = Time.unscaledTimeAsDouble;
            if (now >= nextLiveText)
            {
                nextLiveText = now + 0.5;
                double sum = 0; int n = 0; float worst = 0;
                for (int i = 0; i < RingSize; i++) if (ring[i] > 0) { sum += ring[i]; n++; worst = Math.Max(worst, ring[i]); }
                liveText = n == 0 ? "" : "Frame time  ·  avg " + ToolServices.F(sum / n, 1) + " ms  ·  worst " + ToolServices.F(worst, 1) + " ms  ·  scale " + ToolServices.F(liveTop, 0) + " ms";
            }
        }

        private void DrawLive()
        {
            if (Event.current.type != EventType.Repaint || livePainter == null) return;
            float w = 384, h = 96;
            var rect = new Rect((Screen.width - w) / 2, Screen.height - h - 64, w, h);
            GUI.DrawTexture(rect, livePainter.Texture);
            GUI.Label(new Rect(rect.x + 6, rect.y - 20, w, 20), liveText);
        }

        private void NextColumn()
        {
            if (columns.Count == 0) return;
            columnIndex = (columnIndex + 1) % columns.Count;
        }

        public Texture2D Chart
        {
            get
            {
                Refresh();
                return values.Count > 1 && pagePainter != null ? pagePainter.Texture : null;
            }
        }

        private void Refresh()
        {
            string folder = ToolServices.Host != null ? ToolServices.Host.LatestRunFolder : null;
            if (string.IsNullOrEmpty(folder)) { pageNote = "No run saved in this session yet. Finish a benchmark (F8) to chart it."; values.Clear(); return; }
            if (folder != loadedFolder)
            {
                try { columns = ReadColumns(folder); }
                catch (Exception ex) { values.Clear(); pageNote = "Could not read the run's columns: " + ex.Message; return; }
                loadedFolder = folder; loadedColumn = null; columnIndex = 0;
            }
            if (columnIndex >= columns.Count) columnIndex = 0;
            string column = columns[columnIndex];
            if (column == loadedColumn) return;
            loadedColumn = column;
            try
            {
                values = column == "frame_ms" ? ReadColumn(Path.Combine(folder, "frames.csv"), "frame_ms") : ReadColumn(Path.Combine(folder, "samples.csv"), column);
                if (pagePainter == null) pagePainter = new ChartPainter(360, 112);
                double top = ChartPainter.ScaleFor(values, column == "frame_ms" ? 20 : 0);
                pagePainter.Draw(values, top, column == "frame_ms" ? FrameGuides : null);
                var finite = values.Where(v => !double.IsNaN(v)).ToList();
                pageNote = finite.Count == 0 ? "No values." :
                    "avg " + ToolServices.F(finite.Average(), 2) + "  ·  p99 " + ToolServices.F(ChartData.Percentile(finite, 99), 2) + "  ·  max " + ToolServices.F(finite.Max(), 2) + "  ·  scale 0 to " + ToolServices.F(top, 0) + (column == "frame_ms" ? " ms" : "") + "\nBlue: range within each column. Yellow: average." + (column == "frame_ms" ? " Brown lines: 60 and 30 FPS." : "");
            }
            catch (Exception ex) { values.Clear(); pageNote = "Could not read " + column + ": " + ex.Message; }
        }

        private static List<string> ReadColumns(string folder)
        {
            var list = new List<string>();
            if (File.Exists(Path.Combine(folder, "frames.csv"))) list.Add("frame_ms");
            string samples = Path.Combine(folder, "samples.csv");
            if (File.Exists(samples))
                using (var reader = new StreamReader(samples))
                {
                    string header = reader.ReadLine();
                    if (header != null) list.AddRange(header.Split(',').Where(c => c != "t_seconds" && c != "biome"));
                }
            if (list.Count == 0) list.Add("frame_ms");
            return list;
        }

        private static List<double> ReadColumn(string path, string column)
        {
            var result = new List<double>();
            int index = -1;
            foreach (string line in File.ReadLines(path))
            {
                string[] cells = line.Split(',');
                if (index < 0) { index = Array.IndexOf(cells, column); if (index < 0) throw new InvalidDataException("no " + column + " column"); continue; }
                double v;
                result.Add(index < cells.Length && double.TryParse(cells[index], NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : double.NaN);
            }
            return result;
        }

        public override string PageText()
        {
            Refresh();
            var text = new StringBuilder();
            if (values.Count > 1)
                text.Append(ColumnLabel(columns[columnIndex])).Append(", latest run at ").Append(ToolServices.RunTime(loadedFolder)).Append(" (").Append(ToolServices.N(values.Count)).Append(columns[columnIndex] == "frame_ms" ? " frames" : " samples").Append(")\n");
            text.Append(pageNote).Append('\n');
            text.Append("Live graph: ").Append(live ? "on (bottom of the screen, hidden while recording)" : "off");
            return text.ToString();
        }

        internal void Shutdown()
        {
            ToolServices.Gui -= DrawLive;
            if (livePainter != null) livePainter.Destroy();
            if (pagePainter != null) pagePainter.Destroy();
        }
    }
}
