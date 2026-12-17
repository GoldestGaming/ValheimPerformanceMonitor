using System;
using System.Collections.Generic;

namespace ValheimPerformanceMonitor.Core
{
    public sealed class ComparisonResult
    {
        public int SecondsA { get; internal set; }
        public int SecondsB { get; internal set; }
        public double MeanMsA { get; internal set; }
        public double MeanMsB { get; internal set; }
        public double DeltaMs { get; internal set; }
        public double DeltaPercent { get; internal set; }
        public double T { get; internal set; }
        public double DegreesOfFreedom { get; internal set; }
        public double P { get; internal set; }
        // high, medium, low, or insufficient
        public string Confidence { get; internal set; }
        public string Verdict { get; internal set; }
    }

    // Offline comparison of two saved runs. Per-second mean frame times are the unit of
    // comparison; neighbouring seconds are correlated, so p-values are approximate.
    public static class RunComparison
    {
        public const double MeaningfulPercent = 1.0;

        // Mean frame time of each whole second of the run; a final partial second is dropped.
        public static double[] PerSecondMeans(IList<double> frameMs)
        {
            var means = new List<double>();
            double elapsed = 0, sum = 0;
            int count = 0, second = 0;
            for (int i = 0; i < frameMs.Count; i++)
            {
                double ms = frameMs[i];
                if (double.IsNaN(ms) || double.IsInfinity(ms) || ms <= 0) continue;
                elapsed += ms / 1000;
                sum += ms; count++;
                while (elapsed >= second + 1)
                {
                    if (count > 0) { means.Add(sum / count); sum = 0; count = 0; }
                    second++;
                }
            }
            return means.ToArray();
        }

        // Direction, size and FPS change come from the whole-run mean frame times (what the menu shows);
        // the per-second test only says how sure the difference is. If the two disagree on direction,
        // there is no clear difference.
        public static ComparisonResult Compare(double[] secondsA, double[] secondsB, double runMeanMsA, double runMeanMsB)
        {
            ComparisonResult r = Compare(secondsA, secondsB);
            if (r.Confidence == "insufficient" || r.P >= 0.05 || !(runMeanMsA > 0) || !(runMeanMsB > 0)) return r;
            double delta = runMeanMsB - runMeanMsA;
            if (Math.Sign(delta) != Math.Sign(r.DeltaMs))
            {
                r.Verdict = "No clear difference: whole-run and per-second frame times point opposite ways.";
                return r;
            }
            r.Verdict = Wording(100 * delta / runMeanMsA, runMeanMsA, runMeanMsB, r.Confidence);
            return r;
        }

        public static ComparisonResult Compare(double[] secondsA, double[] secondsB)
        {
            var r = new ComparisonResult { SecondsA = secondsA.Length, SecondsB = secondsB.Length };
            double varA, varB;
            r.MeanMsA = MeanVar(secondsA, out varA);
            r.MeanMsB = MeanVar(secondsB, out varB);
            if (secondsA.Length < 5 || secondsB.Length < 5)
            {
                r.Confidence = "insufficient";
                r.P = double.NaN; r.T = double.NaN; r.DegreesOfFreedom = double.NaN;
                r.DeltaMs = r.MeanMsB - r.MeanMsA;
                r.DeltaPercent = r.MeanMsA > 0 ? 100 * r.DeltaMs / r.MeanMsA : double.NaN;
                r.Verdict = "Not enough data: each run needs at least 5 whole seconds.";
                return r;
            }
            r.DeltaMs = r.MeanMsB - r.MeanMsA;
            r.DeltaPercent = 100 * r.DeltaMs / r.MeanMsA;
            double sa = varA / secondsA.Length, sb = varB / secondsB.Length;
            double se = Math.Sqrt(sa + sb);
            if (se <= 0)
            {
                r.T = r.DeltaMs == 0 ? 0 : double.PositiveInfinity * Math.Sign(r.DeltaMs);
                r.DegreesOfFreedom = secondsA.Length + secondsB.Length - 2;
                r.P = r.DeltaMs == 0 ? 1 : 0;
            }
            else
            {
                r.T = r.DeltaMs / se;
                r.DegreesOfFreedom = (sa + sb) * (sa + sb) /
                    (sa * sa / (secondsA.Length - 1) + sb * sb / (secondsB.Length - 1));
                r.P = TwoSidedP(r.T, r.DegreesOfFreedom);
            }
            r.Confidence = r.P < 0.01 ? "high" : r.P < 0.05 ? "medium" : "low";
            r.Verdict = r.P >= 0.05 ? "No clear difference (B frame time " + Format(r.DeltaPercent) + "%, confidence low)."
                : Wording(r.DeltaPercent, r.MeanMsA, r.MeanMsB, r.Confidence);
            return r;
        }

        private static string Wording(double deltaPercent, double meanMsA, double meanMsB, string confidence)
        {
            if (Math.Abs(deltaPercent) < MeaningfulPercent)
                return "Difference under 1% (B frame time " + Format(deltaPercent) + "%): too small to matter.";
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            string faster = deltaPercent < 0 ? "B" : "A";
            double fps = Math.Abs(1000 / meanMsB - 1000 / meanMsA);
            return "Run " + faster + " is faster: " + Math.Abs(deltaPercent).ToString("0.0", inv) + "% lower frame time, +" +
                fps.ToString("0.0", inv) + " FPS (confidence " + confidence + ").";
        }

        private static string Format(double value)
        {
            return (value > 0 ? "+" : "") + value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        }

        private static double MeanVar(double[] values, out double variance)
        {
            variance = 0;
            if (values.Length == 0) return double.NaN;
            double mean = 0;
            foreach (double v in values) mean += v;
            mean /= values.Length;
            if (values.Length > 1)
            {
                foreach (double v in values) variance += (v - mean) * (v - mean);
                variance /= values.Length - 1;
            }
            return mean;
        }

        // Student t two-sided p-value through the regularized incomplete beta function.
        public static double TwoSidedP(double t, double df)
        {
            if (double.IsNaN(t) || double.IsNaN(df) || df <= 0) return double.NaN;
            if (double.IsInfinity(t)) return 0;
            double x = df / (df + t * t);
            return Math.Min(1, Math.Max(0, IncompleteBeta(df / 2, 0.5, x)));
        }

        private static double IncompleteBeta(double a, double b, double x)
        {
            if (x <= 0) return 0;
            if (x >= 1) return 1;
            double front = Math.Exp(LogGamma(a + b) - LogGamma(a) - LogGamma(b) + a * Math.Log(x) + b * Math.Log(1 - x));
            if (x < (a + 1) / (a + b + 2)) return front * ContinuedFraction(a, b, x) / a;
            return 1 - front * ContinuedFraction(b, a, 1 - x) / b;
        }

        private static double ContinuedFraction(double a, double b, double x)
        {
            const double tiny = 1e-300;
            double c = 1, d = 1 - (a + b) * x / (a + 1);
            if (Math.Abs(d) < tiny) d = tiny;
            d = 1 / d;
            double h = d;
            for (int m = 1; m <= 300; m++)
            {
                int m2 = 2 * m;
                double aa = m * (b - m) * x / ((a + m2 - 1) * (a + m2));
                d = 1 + aa * d; if (Math.Abs(d) < tiny) d = tiny;
                c = 1 + aa / c; if (Math.Abs(c) < tiny) c = tiny;
                d = 1 / d; h *= d * c;
                aa = -(a + m) * (a + b + m) * x / ((a + m2) * (a + m2 + 1));
                d = 1 + aa * d; if (Math.Abs(d) < tiny) d = tiny;
                c = 1 + aa / c; if (Math.Abs(c) < tiny) c = tiny;
                d = 1 / d;
                double delta = d * c;
                h *= delta;
                if (Math.Abs(delta - 1) < 1e-12) break;
            }
            return h;
        }

        private static double LogGamma(double x)
        {
            double[] g = { 676.5203681218851, -1259.1392167224028, 771.32342877765313, -176.61502916214059,
                12.507343278686905, -0.13857109526572012, 9.9843695780195716e-6, 1.5056327351493116e-7 };
            if (x < 0.5) return Math.Log(Math.PI / Math.Abs(Math.Sin(Math.PI * x))) - LogGamma(1 - x);
            x -= 1;
            double sum = 0.99999999999980993;
            for (int i = 0; i < g.Length; i++) sum += g[i] / (x + i + 1);
            double t = x + g.Length - 0.5;
            return 0.5 * Math.Log(2 * Math.PI) + (x + 0.5) * Math.Log(t) - t + Math.Log(sum);
        }
    }
}
