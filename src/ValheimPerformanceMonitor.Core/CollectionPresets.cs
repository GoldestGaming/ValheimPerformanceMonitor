using System;

namespace ValheimPerformanceMonitor.Core
{
    // Frame times are always collected; these are the optional collectors.
    [Flags]
    public enum Collectors
    {
        None = 0,
        FrameTiming = 1,
        MemoryGC = 2,
        Hitches = 4,
        RenderCounters = 8,
        Network = 16,
        World = 32,
        PositionTimeline = 64,
        Diagnose = 128
    }

    public static class CollectionPresets
    {
        public const string Custom = "Custom";
        public static readonly string[] Names = { "Quick", "Standard", "Full", "Diagnose" };

        // Display order for Settings → Advanced.
        public static readonly Collectors[] All =
        {
            Collectors.FrameTiming, Collectors.MemoryGC, Collectors.Hitches, Collectors.RenderCounters,
            Collectors.Network, Collectors.World, Collectors.PositionTimeline, Collectors.Diagnose
        };

        private const Collectors QuickSet = Collectors.FrameTiming | Collectors.MemoryGC | Collectors.Hitches;
        private const Collectors StandardSet = QuickSet | Collectors.RenderCounters | Collectors.Network | Collectors.World;

        public static bool TryGet(string name, out Collectors collectors, out float sampleRateHz)
        {
            sampleRateHz = 1f;
            switch ((name ?? "").Trim().ToLowerInvariant())
            {
                case "quick": collectors = QuickSet; return true;
                case "standard": collectors = StandardSet; return true;
                case "full": collectors = StandardSet | Collectors.PositionTimeline; sampleRateHz = 2f; return true;
                case "diagnose": collectors = StandardSet | Collectors.Diagnose; return true;
                default: collectors = QuickSet; return false;
            }
        }

        // The preset whose collectors and sample rate match exactly, otherwise Custom.
        public static string Match(Collectors collectors, float sampleRateHz)
        {
            foreach (string name in Names)
            {
                Collectors c; float rate;
                TryGet(name, out c, out rate);
                if (c == collectors && Math.Abs(rate - sampleRateHz) < 0.001f) return name;
            }
            return Custom;
        }

        public static string Label(Collectors collector)
        {
            switch (collector)
            {
                case Collectors.FrameTiming: return "CPU/GPU split";
                case Collectors.MemoryGC: return "Memory and GC";
                case Collectors.Hitches: return "Hitch report";
                case Collectors.RenderCounters: return "Render counters";
                case Collectors.Network: return "Network";
                case Collectors.World: return "World counts";
                case Collectors.PositionTimeline: return "Position timeline";
                case Collectors.Diagnose: return "Per-mod diagnose";
                default: return collector.ToString();
            }
        }

        public static string Key(Collectors collector)
        {
            switch (collector)
            {
                case Collectors.FrameTiming: return "frameTiming";
                case Collectors.MemoryGC: return "memoryGc";
                case Collectors.Hitches: return "hitches";
                case Collectors.RenderCounters: return "renderCounters";
                case Collectors.Network: return "network";
                case Collectors.World: return "world";
                case Collectors.PositionTimeline: return "positionTimeline";
                case Collectors.Diagnose: return "diagnose";
                default: return collector.ToString();
            }
        }
    }
}
