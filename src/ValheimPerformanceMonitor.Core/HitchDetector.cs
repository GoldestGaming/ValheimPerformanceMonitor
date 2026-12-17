using System;
using System.Collections.Generic;

namespace ValheimPerformanceMonitor.Core
{
    public sealed class Hitch
    {
        public int FrameIndex { get; internal set; }
        public double EndSeconds { get; internal set; }
        public double Ms { get; internal set; }
        public double BaselineMs { get; internal set; }
        public bool CoincidedWithGc { get; internal set; }
        public bool GpuSlowerThanCpu { get; internal set; }
        public string Context { get; set; }
    }

    public sealed class HitchSummary
    {
        public int Count { get; internal set; }
        public double PerMinute { get; internal set; }
        public double WorstMs { get; internal set; }
        public double ExcessMs { get; internal set; }
        public int WithGc { get; internal set; }
        public int GpuSlower { get; internal set; }
        public bool Truncated { get; internal set; }
        public double ThresholdMs { get; internal set; }
        public double Factor { get; internal set; }
        public int Window { get; internal set; }
    }

    // Runs after capture on the saved arrays, so it costs nothing during the run.
    // A hitch is a frame slower than max(threshold, factor × median of the preceding window).
    public static class HitchDetector
    {
        public const double DefaultFactor = 2.5;
        public const int DefaultWindow = 120;

        public static List<Hitch> Detect(double[] frameMs, double thresholdMs, out HitchSummary summary,
            byte[] gcCollections = null, float[] cpuMainMs = null, float[] gpuMs = null,
            double factor = DefaultFactor, int window = DefaultWindow, int maxReported = 2000)
        {
            if (frameMs == null) throw new ArgumentNullException(nameof(frameMs));
            var hitches = new List<Hitch>();
            summary = new HitchSummary { ThresholdMs = thresholdMs, Factor = factor, Window = window };
            var sorted = new List<double>(window);
            var queue = new Queue<double>(window);
            double elapsed = 0, total = 0;
            for (int i = 0; i < frameMs.Length; i++)
            {
                double ms = frameMs[i];
                elapsed += ms / 1000;
                total += ms;
                double baseline = sorted.Count == 0 ? double.NaN : Median(sorted);
                double limit = double.IsNaN(baseline) ? thresholdMs : Math.Max(thresholdMs, factor * baseline);
                if (ms > limit)
                {
                    bool gc = gcCollections != null && i < gcCollections.Length && gcCollections[i] > 0;
                    bool gpu = cpuMainMs != null && gpuMs != null && i < cpuMainMs.Length && i < gpuMs.Length &&
                        gpuMs[i] > 0 && cpuMainMs[i] > 0 && gpuMs[i] > cpuMainMs[i] * 1.2f;
                    summary.Count++;
                    summary.ExcessMs += ms - (double.IsNaN(baseline) ? 0 : baseline);
                    if (ms > summary.WorstMs) summary.WorstMs = ms;
                    if (gc) summary.WithGc++;
                    if (gpu) summary.GpuSlower++;
                    if (hitches.Count < maxReported)
                        hitches.Add(new Hitch { FrameIndex = i, EndSeconds = elapsed, Ms = ms, BaselineMs = baseline, CoincidedWithGc = gc, GpuSlowerThanCpu = gpu });
                    else summary.Truncated = true;
                }
                // Hitch frames still enter the window; a long run of slow frames becomes the new normal.
                if (queue.Count == window)
                {
                    double old = queue.Dequeue();
                    int at = sorted.BinarySearch(old);
                    sorted.RemoveAt(at >= 0 ? at : ~at);
                }
                queue.Enqueue(ms);
                int insert = sorted.BinarySearch(ms);
                sorted.Insert(insert >= 0 ? insert : ~insert, ms);
            }
            summary.PerMinute = total > 0 ? summary.Count / (total / 60000) : 0;
            return hitches;
        }

        public static string Labels(Hitch hitch)
        {
            string labels = "";
            if (hitch.CoincidedWithGc) labels += "coincided with GC;";
            if (hitch.GpuSlowerThanCpu) labels += "GPU slower than CPU;";
            return labels;
        }

        private static double Median(List<double> sorted)
        {
            int n = sorted.Count;
            return (n & 1) == 1 ? sorted[n / 2] : (sorted[n / 2 - 1] + sorted[n / 2]) / 2;
        }
    }
}
