using System;
using System.Collections.Generic;
using System.Text;
using ValheimPerformanceMonitor.Api;
using ValheimPerformanceMonitor.Core;
using UnityEngine;
using UnityEngine.Profiling;

namespace ValheimPerformanceMonitor.Tools
{
    // Memory over time: whether it settles or keeps climbing (a leak, usually in a mod). Samples the
    // whole session every 30 seconds and each run every 5 seconds.
    internal sealed class MemoryTrendTool : VpmTool, IToolPageChart
    {
        private const int SessionCapacity = 240;
        private const double SessionEvery = 30, RunEvery = 5;
        private const double RunMinutes = 3, RunLimit = 10, SessionMinutes = 10, SessionLimit = 5;
        private readonly double[] sessionT = new double[SessionCapacity], sessionUnity = new double[SessionCapacity], sessionMono = new double[SessionCapacity], sessionProcess = new double[SessionCapacity];
        private int sessionCount, sessionStart;
        private double nextSession;
        private ChartPainter painter;
        private int paintedCount = -1;
        private string lastRun = "";

        public override string Id { get { return "memory"; } }
        public override string Label { get { return "Memory trend"; } }
        public override string Description { get { return "Whether memory settles or keeps climbing over a session or a run (a leak)."; } }
        public override VpmPresets DefaultIn { get { return VpmPresets.StandardAndUp; } }
        public override bool WantsTick { get { return true; } }

        private static double Mb(long bytes) { return bytes / 1048576.0; }

        public override void Tick()
        {
            double now = Time.realtimeSinceStartupAsDouble;
            if (now < nextSession) return;
            nextSession = now + SessionEvery;
            int slot;
            if (sessionCount < SessionCapacity) slot = sessionCount++;
            else { slot = sessionStart; sessionStart = (sessionStart + 1) % SessionCapacity; }
            sessionT[slot] = now;
            sessionUnity[slot] = Mb(Profiler.GetTotalAllocatedMemoryLong());
            sessionMono[slot] = Mb(GC.GetTotalMemory(false));
            double working, privateMb;
            try { sessionProcess[slot] = ProcessMemory.TryRead(out working, out privateMb) ? privateMb : double.NaN; }
            catch { sessionProcess[slot] = double.NaN; }
        }

        private List<double> Ordered(double[] values)
        {
            var list = new List<double>(sessionCount);
            for (int i = 0; i < sessionCount; i++) list.Add(values[(sessionStart + i) % SessionCapacity]);
            return list;
        }

        private static string Describe(string name, TrendFit fit, string verdict)
        {
            string text = name + ": " + verdict;
            if (fit.Valid) text += " (" + Rate(fit) + ")";
            return text;
        }

        private static string Rate(TrendFit fit)
        {
            return (fit.Slope >= 0 ? "+" : "") + ToolServices.F(fit.Slope * 60, 1) + " MB/min";
        }

        internal string SessionVerdict(out bool growing)
        {
            List<double> t = Ordered(sessionT);
            var parts = new List<string>();
            growing = false;
            foreach (var series in new[] { new KeyValuePair<string, double[]>("Process", sessionProcess), new KeyValuePair<string, double[]>("Unity", sessionUnity), new KeyValuePair<string, double[]>("Scripts (GC heap)", sessionMono) })
            {
                TrendFit fit = Trend.Fit(t, Ordered(series.Value));
                string verdict = Trend.MemoryVerdict(fit, SessionMinutes, SessionLimit);
                if (verdict == "steady growth") growing = true;
                parts.Add(Describe(series.Key, fit, verdict));
            }
            return string.Join("\n", parts.ToArray());
        }

        public override string PageText()
        {
            var text = new StringBuilder();
            if (sessionCount == 0) return "Sampling every 30 s; the first sample comes shortly.";
            int last = (sessionStart + sessionCount - 1) % SessionCapacity;
            text.Append("Now: process ").Append(ToolServices.F(sessionProcess[last], 0)).Append(" MB  ·  Unity ").Append(ToolServices.F(sessionUnity[last], 0))
                .Append(" MB  ·  scripts ").Append(ToolServices.F(sessionMono[last], 0)).Append(" MB  ·  ").Append(sessionCount).Append(" samples over ")
                .Append(ToolServices.F((sessionT[last] - sessionT[sessionStart]) / 60, 0)).Append(" min\n");
            bool growing;
            text.Append(SessionVerdict(out growing)).Append('\n');
            if (chartTop > 0) text.Append("Chart: ").Append(chartName).Append(" memory this session, 0 to ").Append(ToolServices.F(chartTop, 0)).Append(" MB.");
            if (lastRun.Length > 0) text.Append("\nLast run: ").Append(lastRun);
            return text.ToString();
        }

        private string chartName = "process";
        private double chartTop;

        internal string Summary()
        {
            bool growing;
            SessionVerdict(out growing);
            return growing ? "steady growth this session" : "no steady growth this session (" + sessionCount + " samples)";
        }

        public Texture2D Chart
        {
            get
            {
                if (sessionCount < 2) return null;
                if (paintedCount != sessionCount + sessionStart * 1000)
                {
                    paintedCount = sessionCount + sessionStart * 1000;
                    if (painter == null) painter = new ChartPainter(360, 112);
                    List<double> values = Ordered(sessionProcess);
                    bool any = values.Exists(v => !double.IsNaN(v));
                    if (!any) values = Ordered(sessionUnity);
                    chartName = any ? "process" : "Unity";
                    chartTop = ChartPainter.ScaleFor(values, 256);
                    painter.Draw(values, chartTop, null);
                }
                return painter.Texture;
            }
        }

        internal void Shutdown() { if (painter != null) painter.Destroy(); }

        public override VpmCollector CreateCollector(VpmRunContext context) { return new Collector(this, context.RequestedSeconds); }

        private sealed class Collector : VpmCollector
        {
            private readonly MemoryTrendTool tool;
            private readonly double[] t, unity, mono;
            private int count;
            private double next;

            public Collector(MemoryTrendTool tool, double seconds)
            {
                this.tool = tool;
                int capacity = (int)Math.Min(20000, Math.Ceiling(Math.Max(seconds, 60) / RunEvery) + 16);
                t = new double[capacity]; unity = new double[capacity]; mono = new double[capacity];
            }

            public override void Begin() { count = 0; next = 0; }

            public override void OnSample(VpmSampleRow row)
            {
                double at = row.ElapsedSeconds;
                if (at < next || count >= t.Length) return;
                next = at + RunEvery;
                t[count] = at;
                unity[count] = Mb(Profiler.GetTotalAllocatedMemoryLong());
                mono[count] = Mb(GC.GetTotalMemory(false));
                count++;
            }

            public override void Finish(VpmReport report)
            {
                var x = new ArraySegmentList(t, count);
                TrendFit fu = Trend.Fit(x, new ArraySegmentList(unity, count));
                TrendFit fm = Trend.Fit(x, new ArraySegmentList(mono, count));
                string vu = Trend.MemoryVerdict(fu, RunMinutes, RunLimit), vm = Trend.MemoryVerdict(fm, RunMinutes, RunLimit);
                report.Set("samples", count);
                report.Set("unityVerdict", vu);
                report.Set("scriptsVerdict", vm);
                if (fu.Valid) report.Set("unityMbPerMinute", Math.Round(fu.Slope * 60, 2));
                if (fm.Valid) report.Set("scriptsMbPerMinute", Math.Round(fm.Slope * 60, 2));
                tool.lastRun = "Unity " + vu + ", scripts " + vm + ".";
                // One verdict for both when they match, so "too short to judge" is not said twice.
                if (vu == vm && fu.Valid && fm.Valid)
                    report.AddLine("Memory trend: " + vu + "; Unity " + Rate(fu) + ", scripts " + Rate(fm) + ".");
                else
                    report.AddLine("Memory trend: " + Describe("Unity", fu, vu) + "; " + Describe("scripts", fm, vm) + ".");
                if (vu == "steady growth" || vm == "steady growth")
                    report.AddFinding(VpmSeverity.Warning, "Memory grew steadily during the run (" + (vu == "steady growth" ? "Unity +" + ToolServices.F(fu.Slope * 60, 1) : "scripts +" + ToolServices.F(fm.Slope * 60, 1))
                        + " MB/min). That pattern points to a leak, usually in a mod; long sessions will slow down and may run out of memory.");
            }
        }

        // A read-only list view over the first count items of an array (no copy).
        private sealed class ArraySegmentList : IList<double>
        {
            private readonly double[] items; private readonly int count;
            public ArraySegmentList(double[] items, int count) { this.items = items; this.count = count; }
            public double this[int index] { get { return items[index]; } set { throw new NotSupportedException(); } }
            public int Count { get { return count; } }
            public bool IsReadOnly { get { return true; } }
            public int IndexOf(double item) { return Array.IndexOf(items, item, 0, count); }
            public bool Contains(double item) { return IndexOf(item) >= 0; }
            public void CopyTo(double[] array, int index) { Array.Copy(items, 0, array, index, count); }
            public IEnumerator<double> GetEnumerator() { for (int i = 0; i < count; i++) yield return items[i]; }
            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() { return GetEnumerator(); }
            public void Add(double item) { throw new NotSupportedException(); }
            public void Clear() { throw new NotSupportedException(); }
            public void Insert(int index, double item) { throw new NotSupportedException(); }
            public bool Remove(double item) { throw new NotSupportedException(); }
            public void RemoveAt(int index) { throw new NotSupportedException(); }
        }
    }
}
