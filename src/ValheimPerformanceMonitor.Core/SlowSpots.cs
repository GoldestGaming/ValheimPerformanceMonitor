using System;
using System.Collections.Generic;
using System.Linq;

namespace ValheimPerformanceMonitor.Core
{
    public sealed class SlowSpot
    {
        public int ZoneX { get; internal set; }
        public int ZoneY { get; internal set; }
        public string Biome { get; internal set; }
        public double X { get; internal set; }
        public double Z { get; internal set; }
        public int Samples { get; internal set; }
        public int Frames { get; internal set; }
        public double AverageMs { get; internal set; }
        public double AverageFps { get { return AverageMs > 0 ? 1000 / AverageMs : 0; } }
    }

    // Groups position-timeline samples by zone and lists zones by frame time, slowest first.
    public static class SlowSpots
    {
        public static List<SlowSpot> Find(double[] zoneX, double[] zoneY, string[] biome, double[] x, double[] z,
            double[] frames, double[] averageMs, int minSamples = 2, int max = 10)
        {
            var groups = new Dictionary<long, List<int>>();
            for (int i = 0; i < zoneX.Length; i++)
            {
                if (double.IsNaN(zoneX[i]) || double.IsNaN(zoneY[i]) || double.IsNaN(frames[i]) || double.IsNaN(averageMs[i]) || frames[i] <= 0) continue;
                long key = ((long)(int)zoneX[i] << 32) ^ (uint)(int)zoneY[i];
                List<int> rows;
                if (!groups.TryGetValue(key, out rows)) groups[key] = rows = new List<int>();
                rows.Add(i);
            }
            var spots = new List<SlowSpot>();
            foreach (var rows in groups.Values)
            {
                if (rows.Count < minSamples) continue;
                double totalFrames = 0, totalMs = 0, sx = 0, sz = 0;
                foreach (int i in rows)
                {
                    totalFrames += frames[i];
                    totalMs += frames[i] * averageMs[i];
                    sx += x[i]; sz += z[i];
                }
                string common = rows.Select(i => biome[i]).Where(b => !string.IsNullOrEmpty(b))
                    .GroupBy(b => b).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
                spots.Add(new SlowSpot
                {
                    ZoneX = (int)zoneX[rows[0]], ZoneY = (int)zoneY[rows[0]], Biome = common,
                    X = Math.Round(sx / rows.Count, 1), Z = Math.Round(sz / rows.Count, 1),
                    Samples = rows.Count, Frames = (int)totalFrames, AverageMs = totalMs / totalFrames
                });
            }
            return spots.OrderByDescending(s => s.AverageMs).Take(max).ToList();
        }
    }
}
