using System.Collections.Generic;

namespace ValheimPerformanceMonitor.Core
{
    public sealed class Stall
    {
        public double StartSeconds { get; internal set; }
        public double Seconds { get; internal set; }
        public string Activity { get; internal set; }
        public string Scene { get; internal set; }
        // Startup or a loading screen: long frames are expected there and are timed by Load times.
        public bool Loading { get; internal set; }
    }

    // Freezes of the main thread. The game beats once a frame; a gap longer than the threshold is a
    // stall. A watchdog thread calls Check so a freeze that has not ended yet can still be reported
    // live, naming what the game was doing when it stopped. Times come from the caller (testable).
    public sealed class StallTracker
    {
        public const int Capacity = 200;
        private readonly object gate = new object();
        private readonly List<Stall> stalls = new List<Stall>();
        private double lastBeat = double.NaN;
        private string activity = "", scene = "";
        private bool warned, loading, loadingAtBeat;
        public double ThresholdSeconds { get; set; }
        public double WarnSeconds { get; set; }
        public int Dropped { get; private set; }
        public int Count { get { lock (gate) return stalls.Count + Dropped; } }

        public StallTracker(double thresholdSeconds, double warnSeconds) { ThresholdSeconds = thresholdSeconds; WarnSeconds = warnSeconds; }

        // Main thread, once per frame. Returns the stall that just ended, or null.
        public Stall Beat(double now)
        {
            lock (gate)
            {
                Stall ended = null;
                if (!double.IsNaN(lastBeat) && now - lastBeat >= ThresholdSeconds)
                {
                    ended = new Stall { StartSeconds = lastBeat, Seconds = now - lastBeat, Activity = activity, Scene = scene, Loading = loading || loadingAtBeat };
                    if (stalls.Count < Capacity) stalls.Add(ended); else Dropped++;
                }
                lastBeat = now;
                loadingAtBeat = loading;
                warned = false;
                return ended;
            }
        }

        // What the game is doing now (set by hooks); reported if the next frame takes too long.
        public void SetActivity(string what) { lock (gate) activity = what ?? ""; }
        public void SetScene(string name) { lock (gate) scene = name ?? ""; }
        public void SetLoading(bool value) { lock (gate) loading = value; }
        public bool Loading { get { lock (gate) return loading; } }
        public string Activity { get { lock (gate) return activity; } }

        // Watchdog thread. Returns how long the main thread has been frozen when it first passes
        // WarnSeconds (once per freeze), otherwise NaN.
        public double Check(double now, out string what)
        {
            lock (gate)
            {
                what = activity;
                if (double.IsNaN(lastBeat) || warned) return double.NaN;
                double frozen = now - lastBeat;
                if (frozen < WarnSeconds) return double.NaN;
                warned = true;
                return frozen;
            }
        }

        // Pauses detection (for example while the game window is minimised or a loading screen is expected).
        public void Reset() { lock (gate) { lastBeat = double.NaN; warned = false; } }

        public List<Stall> Stalls() { lock (gate) return new List<Stall>(stalls); }
        public List<Stall> Since(double seconds) { lock (gate) return stalls.FindAll(s => s.StartSeconds >= seconds); }
        public List<Stall> InPlay() { lock (gate) return stalls.FindAll(s => !s.Loading); }
        public void Clear() { lock (gate) { stalls.Clear(); Dropped = 0; } }
    }
}
