using System;

namespace ValheimPerformanceMonitor.Core
{
    public sealed class FrameStatistics
    {
        public int Frames { get; private set; }
        public double DurationSeconds { get; private set; }
        public double AverageFps { get; private set; }
        public double MinimumFps { get; private set; }
        public double MaximumFps { get; private set; }
        public double OnePercentLowFps { get; private set; }
        public double PointOnePercentLowFps { get; private set; }
        public double AverageMs { get; private set; }
        public double MedianMs { get; private set; }
        public double MedianFps { get; private set; }
        public bool InsufficientDuration { get; private set; }
        public double P95Ms { get; private set; }
        public double P99Ms { get; private set; }
        public double WorstMs { get; private set; }
        public int Above16Point67Ms { get; private set; }
        public int Above8Point33Ms { get; private set; }
        public int Above33Point33Ms { get; private set; }
        public int Above50Ms { get; private set; }
        public int Above100Ms { get; private set; }
        public int OnePercentTailFrames { get; private set; }
        public int PointOnePercentTailFrames { get; private set; }

        // Called only after capture. Never sorts or changes the chronological input.
        public static FrameStatistics Calculate(double[] milliseconds)
        {
            if (milliseconds == null) throw new ArgumentNullException(nameof(milliseconds));
            if (milliseconds.Length == 0) throw new ArgumentException("No complete frames captured.");
            var sorted = (double[])milliseconds.Clone();
            var result = new FrameStatistics { Frames = sorted.Length };
            double sum = 0;
            foreach (double value in sorted)
            {
                if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0)
                    throw new ArgumentException("Frame intervals must be finite and positive.");
                sum += value;
                if (value > 8.33) result.Above8Point33Ms++;
                if (value > 16.67) result.Above16Point67Ms++;
                if (value > 33.33) result.Above33Point33Ms++;
                if (value > 50) result.Above50Ms++;
                if (value > 100) result.Above100Ms++;
            }
            if (double.IsInfinity(sum)) throw new ArgumentException("Duration overflow.");
            Array.Sort(sorted);
            result.DurationSeconds = sum / 1000;
            result.InsufficientDuration = result.DurationSeconds < AnalysisDefinition.MinimumRecommendedDuration;
            result.AverageMs = sum / sorted.Length;
            result.AverageFps = 1000 / result.AverageMs;
            result.WorstMs = sorted[sorted.Length - 1];
            result.MinimumFps = 1000 / result.WorstMs;
            result.MaximumFps = 1000 / sorted[0];
            result.MedianMs = Percentile(sorted, 0.5);
            result.MedianFps = 1000 / result.MedianMs;
            result.P95Ms = Percentile(sorted, 0.95);
            result.P99Ms = Percentile(sorted, 0.99);
            result.OnePercentTailFrames = Math.Max(1, (int)Math.Ceiling(sorted.Length * 0.01));
            result.PointOnePercentTailFrames = Math.Max(1, (int)Math.Ceiling(sorted.Length * 0.001));
            result.OnePercentLowFps = TailFps(sorted, result.OnePercentTailFrames);
            result.PointOnePercentLowFps = TailFps(sorted, result.PointOnePercentTailFrames);
            return result;
        }

        // Linear interpolation at (N - 1) * p, also known as Type 7.
        private static double Percentile(double[] sorted, double p)
        {
            double index = (sorted.Length - 1) * p;
            int lower = (int)index;
            int upper = Math.Min(lower + 1, sorted.Length - 1);
            return sorted[lower] + (sorted[upper] - sorted[lower]) * (index - lower);
        }

        private static double TailFps(double[] sorted, int count)
        {
            double sum = 0;
            for (int i = sorted.Length - count; i < sorted.Length; i++) sum += sorted[i];
            return 1000 / (sum / count);
        }
    }
}
