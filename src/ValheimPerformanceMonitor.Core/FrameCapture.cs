using System;

namespace ValheimPerformanceMonitor.Core
{
    // Single-thread owner. Allocate before warm-up; Add performs no managed allocation.
    public sealed class FrameCapture
    {
        private readonly double[] samples;
        public int Count { get; private set; }
        public int RejectedSamples { get; private set; }
        public bool CapacityExceeded { get; private set; }
        public bool IsRecording { get; private set; }

        public FrameCapture(int capacity)
        {
            if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
            samples = new double[capacity];
        }

        public void Start()
        {
            if (IsRecording) throw new InvalidOperationException("Already recording.");
            Count = 0;
            RejectedSamples = 0;
            CapacityExceeded = false;
            IsRecording = true;
        }

        public bool Add(double milliseconds)
        {
            if (!IsRecording) return false;
            if (double.IsNaN(milliseconds) || double.IsInfinity(milliseconds) || milliseconds <= 0)
            {
                RejectedSamples++;
                return false;
            }
            if (Count == samples.Length)
            {
                CapacityExceeded = true;
                IsRecording = false;
                return false;
            }
            samples[Count++] = milliseconds;
            return true;
        }

        public void Stop() { IsRecording = false; }

        public double[] CopySamples()
        {
            if (IsRecording) throw new InvalidOperationException("Stop capture before copying.");
            var copy = new double[Count];
            Array.Copy(samples, copy, Count);
            return copy;
        }
    }
}
