using System;
using System.Collections.Generic;

namespace ValheimPerformanceMonitor.Core
{
    public struct TrendFit
    {
        public int Points;
        public double Slope, Intercept, R2, SpanX;
        public bool Valid { get { return Points >= 3 && !double.IsNaN(Slope); } }
    }

    // Least squares line through (x, y); NaN values are skipped.
    public static class Trend
    {
        public static TrendFit Fit(IList<double> x, IList<double> y)
        {
            var fit = new TrendFit { Slope = double.NaN, Intercept = double.NaN, R2 = double.NaN };
            if (x == null || y == null) return fit;
            int n = 0; double sx = 0, sy = 0, sxx = 0, sxy = 0, syy = 0, minX = double.MaxValue, maxX = double.MinValue;
            for (int i = 0; i < x.Count && i < y.Count; i++)
            {
                double a = x[i], b = y[i];
                if (double.IsNaN(a) || double.IsNaN(b) || double.IsInfinity(a) || double.IsInfinity(b)) continue;
                n++; sx += a; sy += b; sxx += a * a; sxy += a * b; syy += b * b;
                minX = Math.Min(minX, a); maxX = Math.Max(maxX, a);
            }
            fit.Points = n;
            if (n < 2) return fit;
            double dx = n * sxx - sx * sx;
            if (dx <= 0) return fit;
            fit.Slope = (n * sxy - sx * sy) / dx;
            fit.Intercept = (sy - fit.Slope * sx) / n;
            double dy = n * syy - sy * sy;
            fit.R2 = dy <= 0 ? 1 : Math.Pow(n * sxy - sx * sy, 2) / (dx * dy);
            fit.SpanX = maxX - minX;
            return fit;
        }

        // A leak signal: steady growth (a straight line explains most of the change) over long enough.
        public static string MemoryVerdict(TrendFit fit, double minMinutes, double mbPerMinuteLimit)
        {
            if (!fit.Valid) return "not enough samples";
            if (fit.SpanX / 60 < minMinutes) return "too short to judge (needs " + minMinutes.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " min)";
            double perMinute = fit.Slope * 60;
            if (perMinute > mbPerMinuteLimit && fit.R2 >= 0.6) return "steady growth";
            if (perMinute > mbPerMinuteLimit) return "rising with swings";
            if (perMinute < -mbPerMinuteLimit) return "falling";
            return "stable";
        }
    }
}
