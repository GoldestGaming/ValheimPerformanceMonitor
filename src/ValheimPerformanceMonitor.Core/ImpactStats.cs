using System;
using System.Collections.Generic;
using System.Globalization;

namespace ValheimPerformanceMonitor.Core
{
    // One measured window of a mod impact test: the mod's code ran (On) or was skipped (Off).
    public sealed class ImpactWindow
    {
        public bool ModOn;
        // Trimmed mean main-thread work (NaN when the game gives no frame timings) and frame time, in ms.
        public double MainMs = double.NaN, FrameMs = double.NaN;
        public int Frames;
        // Set when the window cannot be used (camera moved, game paused, a save ran...).
        public string Rejected;
    }

    public sealed class ImpactResult
    {
        public int Pairs, RejectedWindows;
        // Mean of (on - off) per pair and the half width of its 95% interval, in ms per frame.
        public double MeanMs, HalfWidthMs;
        public double FrameMeanMs, FrameHalfWidthMs;
        // Average frame time with the mod's code on and off, over the paired windows.
        public double OnFrameMs, OffFrameMs;
        public bool MainThread;
        public string Verdict;
        public bool Clear;
        public double OnFps { get { return OnFrameMs > 0 ? 1000 / OnFrameMs : 0; } }
        public double OffFps { get { return OffFrameMs > 0 ? 1000 / OffFrameMs : 0; } }
    }

    // Paired on/off windows in ABBA order (on, off, off, on, ...): each pair is two neighbouring windows,
    // so slow drift (streaming, weather, time of day) cancels out across pairs.
    public static class ImpactStats
    {
        public const int MinPairs = 6, MaxPairs = 16;
        // Below this bound on the effect (ms per frame) the result is "no measurable effect".
        public const double NegligibleMs = 0.2;
        public const string Costs = "costs", Saves = "saves", Negligible = "no measurable effect", Unclear = "unclear";

        public static bool ModOnInWindow(int index)
        {
            int k = index % 4;
            return k == 0 || k == 3;
        }

        // Mean of values[start .. start+count) without freeze-sized frames (over 4x the median), which come from
        // loading or the garbage collector rather than steady per-frame work. A mod's own periodic spikes stay
        // in unless they are that large. NaN when empty.
        public static double TrimmedMean(double[] values, int start, int count, out int kept)
        {
            kept = 0;
            if (values == null || count <= 0) return double.NaN;
            var sorted = new List<double>(count);
            for (int i = start; i < start + count && i < values.Length; i++)
                if (!double.IsNaN(values[i]) && !double.IsInfinity(values[i]) && values[i] > 0) sorted.Add(values[i]);
            if (sorted.Count == 0) return double.NaN;
            sorted.Sort();
            int n = sorted.Count;
            double median = n % 2 == 1 ? sorted[n / 2] : (sorted[n / 2 - 1] + sorted[n / 2]) / 2;
            double limit = median * 4, sum = 0;
            foreach (double v in sorted)
                if (v <= limit) { sum += v; kept++; }
            return kept == 0 ? double.NaN : sum / kept;
        }

        // Two-sided 95% Student t critical value.
        public static double TCritical95(int df)
        {
            double[] table = { 12.706, 4.303, 3.182, 2.776, 2.571, 2.447, 2.365, 2.306, 2.262, 2.228, 2.201, 2.179, 2.160, 2.145, 2.131, 2.120, 2.110, 2.101, 2.093, 2.086 };
            if (df < 1) return double.NaN;
            if (df <= table.Length) return table[df - 1];
            return df <= 30 ? 2.042 : df <= 60 ? 2.000 : 1.960;
        }

        public static void MeanInterval(IList<double> d, out double mean, out double half)
        {
            mean = half = double.NaN;
            if (d == null || d.Count == 0) return;
            double sum = 0;
            foreach (double v in d) sum += v;
            mean = sum / d.Count;
            if (d.Count < 2) return;
            double ss = 0;
            foreach (double v in d) ss += (v - mean) * (v - mean);
            half = TCritical95(d.Count - 1) * Math.Sqrt(ss / (d.Count - 1)) / Math.Sqrt(d.Count);
        }

        public static ImpactResult Summarize(IList<ImpactWindow> windows)
        {
            var result = new ImpactResult { MeanMs = double.NaN, HalfWidthMs = double.NaN, FrameMeanMs = double.NaN, FrameHalfWidthMs = double.NaN };
            var pairs = new List<KeyValuePair<ImpactWindow, ImpactWindow>>();
            bool main = true;
            for (int i = 0; i < windows.Count; i++) if (windows[i].Rejected != null) result.RejectedWindows++;
            for (int i = 0; i + 1 < windows.Count; i += 2)
            {
                ImpactWindow a = windows[i], b = windows[i + 1];
                if (a.Rejected != null || b.Rejected != null || a.ModOn == b.ModOn) continue;
                if (double.IsNaN(a.FrameMs) || double.IsNaN(b.FrameMs)) continue;
                ImpactWindow on = a.ModOn ? a : b, off = a.ModOn ? b : a;
                if (double.IsNaN(on.MainMs) || double.IsNaN(off.MainMs)) main = false;
                pairs.Add(new KeyValuePair<ImpactWindow, ImpactWindow>(on, off));
            }
            result.Pairs = pairs.Count;
            result.MainThread = main && pairs.Count > 0;
            if (pairs.Count == 0) { result.Verdict = Unclear; return result; }
            var mainDiff = new List<double>();
            var frameDiff = new List<double>();
            double onSum = 0, offSum = 0;
            foreach (var p in pairs)
            {
                if (result.MainThread) mainDiff.Add(p.Key.MainMs - p.Value.MainMs);
                frameDiff.Add(p.Key.FrameMs - p.Value.FrameMs);
                onSum += p.Key.FrameMs; offSum += p.Value.FrameMs;
            }
            result.OnFrameMs = onSum / pairs.Count;
            result.OffFrameMs = offSum / pairs.Count;
            double fm, fh;
            MeanInterval(frameDiff, out fm, out fh);
            result.FrameMeanMs = fm; result.FrameHalfWidthMs = fh;
            if (result.MainThread)
            {
                double mm, mh;
                MeanInterval(mainDiff, out mm, out mh);
                result.MeanMs = mm; result.HalfWidthMs = mh;
            }
            else { result.MeanMs = fm; result.HalfWidthMs = fh; }
            Classify(result);
            return result;
        }

        private static void Classify(ImpactResult r)
        {
            double mean = r.MeanMs, half = r.HalfWidthMs;
            if (r.Pairs < 2 || double.IsNaN(half)) { r.Verdict = Unclear; r.Clear = false; return; }
            // A floor on the interval: frame timings are rounded and a near-zero spread is not real precision.
            half = Math.Max(half, 0.02);
            if (Math.Abs(mean) > half) { r.Verdict = mean > 0 ? Costs : Saves; r.Clear = true; }
            else if (Math.Abs(mean) + half < NegligibleMs) { r.Verdict = Negligible; r.Clear = true; }
            else { r.Verdict = Unclear; r.Clear = false; }
        }

        // Enough pairs for a firm answer, or the most the test allows.
        public static bool ShouldStop(ImpactResult r)
        {
            if (r.Pairs >= MaxPairs) return true;
            if (r.Pairs < MinPairs || !r.Clear) return false;
            if (r.Verdict == Negligible) return true;
            return r.HalfWidthMs <= Math.Max(0.1, 0.3 * Math.Abs(r.MeanMs));
        }

        // "costs 1.90 ms/frame (±0.30) on the main thread; 71 FPS with it, 77 without".
        public static string Describe(ImpactResult r)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            string where = r.MainThread ? " on the main thread" : " of frame time";
            string fps = r.Pairs > 0 ? string.Format(c, "; {0:F0} FPS with it, {1:F0} without", r.OnFps, r.OffFps) : "";
            switch (r.Verdict)
            {
                case Costs: return string.Format(c, "costs {0:F2} ms/frame (±{1:F2}){2}{3}", r.MeanMs, r.HalfWidthMs, where, fps);
                case Saves: return string.Format(c, "saves {0:F2} ms/frame (±{1:F2}){2}{3}", -r.MeanMs, r.HalfWidthMs, where, fps);
                case Negligible: return string.Format(c, "no measurable effect (under {0:F2} ms/frame){1}", Math.Abs(r.MeanMs) + Math.Max(r.HalfWidthMs, 0.02), fps);
                default:
                    return r.Pairs < 2 ? "unclear: too few usable windows"
                        : string.Format(c, "unclear: {0:+0.00;-0.00} ms/frame (±{1:F2}); test again standing still in a busy spot{2}", r.MeanMs, r.HalfWidthMs, fps);
            }
        }
    }
}
