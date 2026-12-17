using System;

namespace ValheimPerformanceMonitor.Core
{
    // Garbage collections during a run. OnFrame takes the collection count and the GC heap's used size
    // after each frame and performs no managed allocation. A frame whose count moved holds a collection;
    // its pause is the frame time above the median of the frames before it. Heap growth on frames
    // without a collection is the allocation (all threads; Boehm hands out heap in blocks, so it is
    // coarse per frame and accurate over seconds).
    public sealed class GcRecorder
    {
        public const int Window = 61;
        private readonly float[] window = new float[Window], scratch = new float[Window];
        private int windowCount, windowNext;
        private readonly int[] frame, collections;
        private readonly double[] seconds;
        private readonly float[] ms, baseline, beforeMb, afterMb;
        private long lastUsed = -1;
        private int lastCount;

        public int Count { get; private set; }
        public bool Overflowed { get; private set; }
        public long AllocatedBytes { get; private set; }
        public int Frames { get; private set; }
        public double Seconds { get; private set; }

        public GcRecorder(int capacity)
        {
            frame = new int[capacity]; collections = new int[capacity]; seconds = new double[capacity];
            ms = new float[capacity]; baseline = new float[capacity]; beforeMb = new float[capacity]; afterMb = new float[capacity];
        }

        public void Begin(int gcCount, long usedBytes)
        {
            Count = 0; Overflowed = false; AllocatedBytes = 0; Frames = 0; Seconds = 0;
            windowCount = windowNext = 0;
            lastCount = gcCount; lastUsed = usedBytes;
        }

        public void OnFrame(int index, double frameMs, int gcCount, long usedBytes)
        {
            Frames++;
            Seconds += frameMs / 1000;
            if (gcCount != lastCount)
            {
                if (Count < frame.Length)
                {
                    int i = Count++;
                    frame[i] = index; collections[i] = gcCount - lastCount; seconds[i] = Seconds; ms[i] = (float)frameMs;
                    baseline[i] = Median(); beforeMb[i] = (float)(lastUsed / 1048576.0); afterMb[i] = (float)(usedBytes / 1048576.0);
                }
                else Overflowed = true;
            }
            else
            {
                if (usedBytes > lastUsed && lastUsed >= 0) AllocatedBytes += usedBytes - lastUsed;
                window[windowNext] = (float)frameMs;
                windowNext = (windowNext + 1) % Window;
                if (windowCount < Window) windowCount++;
            }
            lastCount = gcCount;
            lastUsed = usedBytes;
        }

        private float Median()
        {
            if (windowCount == 0) return float.NaN;
            Array.Copy(window, scratch, windowCount);
            Array.Sort(scratch, 0, windowCount);
            return windowCount % 2 == 1 ? scratch[windowCount / 2] : (scratch[windowCount / 2 - 1] + scratch[windowCount / 2]) / 2;
        }

        public int FrameOf(int i) { return frame[i]; }
        public int CollectionsOf(int i) { return collections[i]; }
        public double SecondsOf(int i) { return seconds[i]; }
        public double MsOf(int i) { return ms[i]; }
        public double BaselineOf(int i) { return baseline[i]; }
        public double PauseOf(int i) { return float.IsNaN(baseline[i]) ? double.NaN : Math.Max(0, ms[i] - baseline[i]); }
        public double BeforeMbOf(int i) { return beforeMb[i]; }
        public double AfterMbOf(int i) { return afterMb[i]; }
    }

    public sealed class GcSummary
    {
        public int Collections, Frames;
        public double Seconds, PerMinute, MeanIntervalSeconds, MedianPauseMs, WorstPauseMs, AllocMbPerSecond, LiveAfterMb, FreedPerCollectionMb;

        public static GcSummary From(GcRecorder r)
        {
            var s = new GcSummary { Frames = r.Frames, Seconds = r.Seconds };
            var pauses = new double[r.Count];
            var after = new double[r.Count];
            var freed = new double[r.Count];
            int pauseCount = 0;
            for (int i = 0; i < r.Count; i++)
            {
                s.Collections += r.CollectionsOf(i);
                double p = r.PauseOf(i);
                if (!double.IsNaN(p)) pauses[pauseCount++] = p;
                after[i] = r.AfterMbOf(i);
                freed[i] = r.BeforeMbOf(i) - r.AfterMbOf(i);
            }
            s.PerMinute = r.Seconds > 0 ? s.Collections * 60 / r.Seconds : double.NaN;
            s.MeanIntervalSeconds = r.Count >= 2 ? (r.SecondsOf(r.Count - 1) - r.SecondsOf(0)) / (r.Count - 1) : s.Collections > 0 && r.Seconds > 0 ? r.Seconds / s.Collections : double.NaN;
            Array.Resize(ref pauses, pauseCount);
            s.MedianPauseMs = Median(pauses);
            s.WorstPauseMs = pauseCount > 0 ? Max(pauses) : double.NaN;
            s.AllocMbPerSecond = r.Seconds > 0 ? r.AllocatedBytes / 1048576.0 / r.Seconds : double.NaN;
            s.LiveAfterMb = Median(after);
            s.FreedPerCollectionMb = Median(freed);
            return s;
        }

        private static double Max(double[] values)
        {
            double m = double.NegativeInfinity;
            foreach (double v in values) if (v > m) m = v;
            return m;
        }

        public static double Median(double[] values)
        {
            if (values.Length == 0) return double.NaN;
            var copy = (double[])values.Clone();
            Array.Sort(copy);
            int n = copy.Length;
            return n % 2 == 1 ? copy[n / 2] : (copy[n / 2 - 1] + copy[n / 2]) / 2;
        }
    }
}
