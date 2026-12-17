using System;
using System.Collections.Generic;

namespace ValheimPerformanceMonitor.Core
{
    // Reduces a series to one min/max/mean per chart column, so a spike survives downsampling.
    public static class ChartData
    {
        public static void Bucket(IList<double> values, int buckets, double[] min, double[] max, double[] mean)
        {
            for (int b = 0; b < buckets; b++) { min[b] = double.NaN; max[b] = double.NaN; mean[b] = double.NaN; }
            if (values == null || values.Count == 0 || buckets <= 0) return;
            for (int b = 0; b < buckets; b++)
            {
                int from = (int)((long)b * values.Count / buckets), to = (int)((long)(b + 1) * values.Count / buckets);
                if (to <= from) to = Math.Min(values.Count, from + 1);
                double lo = double.MaxValue, hi = double.MinValue, sum = 0; int n = 0;
                for (int i = from; i < to; i++)
                {
                    double v = values[i];
                    if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                    lo = Math.Min(lo, v); hi = Math.Max(hi, v); sum += v; n++;
                }
                if (n == 0) continue;
                min[b] = lo; max[b] = hi; mean[b] = sum / n;
            }
        }

        // A round top for the scale: 1, 2 or 5 times a power of ten, at least the value.
        public static double NiceMax(double value)
        {
            if (double.IsNaN(value) || value <= 0) return 1;
            double power = Math.Pow(10, Math.Floor(Math.Log10(value)));
            foreach (double step in new[] { 1.0, 2.0, 2.5, 5.0, 10.0 })
                if (step * power >= value * 0.999999) return step * power;
            return 10 * power;
        }

        public static double Percentile(IList<double> values, double p)
        {
            var list = new List<double>();
            foreach (double v in values) if (!double.IsNaN(v) && !double.IsInfinity(v)) list.Add(v);
            if (list.Count == 0) return double.NaN;
            list.Sort();
            int index = (int)Math.Ceiling(p / 100 * list.Count) - 1;
            return list[Math.Max(0, Math.Min(list.Count - 1, index))];
        }
    }
}
