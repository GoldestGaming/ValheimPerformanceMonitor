using System;
using System.Collections.Generic;
using System.Linq;

namespace ValheimPerformanceMonitor.Core
{
    // Raw diagnose counters for one run. Ticks use TickFrequency per second.
    public sealed class DiagnoseInput
    {
        public string[] Owners;
        public int[] OwnerTranspilers;
        public string[] MethodNames;
        public int[] MethodOwner;
        public long[] MethodSelfTicks, MethodCalls, MethodChildCalls, MethodSelfAlloc;
        // Per owner and second, flattened as owner * Buckets + second.
        public int Buckets;
        public long[] BucketSelfTicks, BucketCalls, BucketChildCalls;
        public int[] BucketFrames;
        public long TotalFrames;
        public double TickFrequency;
        // Probe cost recorded as self time per call, probe cost landing in the caller per
        // nested call, the calibration spread of the self bias, and allocation per call.
        public double SelfBiasTicks, OutsideBiasTicks, SelfBiasSpreadTicks, AllocBiasBytes;
    }

    public sealed class MethodRank
    {
        public string Method { get; internal set; }
        public long Calls { get; internal set; }
        public double SelfMsPerFrame { get; internal set; }
        public double AllocKbPerFrame { get; internal set; }
    }

    public sealed class OwnerRank
    {
        public string Owner { get; internal set; }
        public int Methods { get; internal set; }
        public long Calls { get; internal set; }
        public double CallsPerFrame { get; internal set; }
        public double RawSelfMsPerFrame { get; internal set; }
        public double SelfMsPerFrame { get; internal set; }
        public double NoiseFloorMs { get; internal set; }
        public double StandardErrorMs { get; internal set; }
        // high, medium, low or "too small to tell"
        public string Confidence { get; internal set; }
        public double AllocKbPerFrame { get; internal set; }
        public int Transpilers { get; internal set; }
        public List<MethodRank> TopMethods { get; internal set; }
    }

    public static class DiagnoseRanking
    {
        public const string TooSmall = "too small to tell";
        public const double FloorMinimumMs = 0.005;
        // Calibration runs in a tight, cache-warm loop; in game a probe costs more. Each call adds this share of the bias to the floor.
        public const double CallMarginFraction = 0.25;

        public static List<OwnerRank> Rank(DiagnoseInput d, int topMethods = 5)
        {
            if (d.TotalFrames <= 0 || d.TickFrequency <= 0) return new List<OwnerRank>();
            double msPerTick = 1000.0 / d.TickFrequency;
            double frames = d.TotalFrames;
            var ranks = new List<OwnerRank>();
            for (int o = 0; o < d.Owners.Length; o++)
            {
                long calls = 0, childCalls = 0;
                double rawTicks = 0, corrected = 0, alloc = 0;
                int methods = 0;
                var top = new List<MethodRank>();
                for (int m = 0; m < d.MethodOwner.Length; m++)
                {
                    if (d.MethodOwner[m] != o) continue;
                    methods++;
                    double c = d.MethodSelfTicks[m] - d.MethodCalls[m] * d.SelfBiasTicks - d.MethodChildCalls[m] * d.OutsideBiasTicks;
                    double a = Math.Max(0, d.MethodSelfAlloc[m] - d.MethodCalls[m] * d.AllocBiasBytes);
                    calls += d.MethodCalls[m]; childCalls += d.MethodChildCalls[m];
                    rawTicks += d.MethodSelfTicks[m]; corrected += c; alloc += a;
                    if (d.MethodCalls[m] > 0)
                        top.Add(new MethodRank { Method = d.MethodNames[m], Calls = d.MethodCalls[m], SelfMsPerFrame = c * msPerTick / frames, AllocKbPerFrame = a / 1024 / frames });
                }
                if (methods == 0 && (d.OwnerTranspilers == null || d.OwnerTranspilers[o] == 0)) continue;
                var rank = new OwnerRank
                {
                    Owner = d.Owners[o], Methods = methods, Calls = calls, CallsPerFrame = calls / frames,
                    RawSelfMsPerFrame = rawTicks * msPerTick / frames,
                    SelfMsPerFrame = corrected * msPerTick / frames,
                    AllocKbPerFrame = alloc / 1024 / frames,
                    Transpilers = d.OwnerTranspilers == null ? 0 : d.OwnerTranspilers[o],
                    TopMethods = top.OrderByDescending(t => t.SelfMsPerFrame).Take(topMethods).ToList()
                };
                rank.NoiseFloorMs = (2 * d.SelfBiasSpreadTicks + CallMarginFraction * d.SelfBiasTicks) * msPerTick * (calls + childCalls) / frames + FloorMinimumMs;
                rank.StandardErrorMs = BucketStandardError(d, o, msPerTick);
                if (calls == 0 || rank.SelfMsPerFrame < rank.NoiseFloorMs) rank.Confidence = TooSmall;
                else if (double.IsNaN(rank.StandardErrorMs)) rank.Confidence = "low";
                else if (rank.StandardErrorMs == 0 || rank.SelfMsPerFrame > 3 * rank.StandardErrorMs) rank.Confidence = "high";
                else if (rank.SelfMsPerFrame > 2 * rank.StandardErrorMs) rank.Confidence = "medium";
                else rank.Confidence = "low";
                ranks.Add(rank);
            }
            return ranks.OrderByDescending(r => r.SelfMsPerFrame).ToList();
        }

        // Standard error of the per-second corrected self ms per frame.
        private static double BucketStandardError(DiagnoseInput d, int owner, double msPerTick)
        {
            if (d.Buckets <= 0 || d.BucketFrames == null) return double.NaN;
            var values = new List<double>();
            for (int b = 0; b < d.Buckets; b++)
            {
                int frames = d.BucketFrames[b];
                if (frames <= 0) continue;
                int i = owner * d.Buckets + b;
                double ticks = d.BucketSelfTicks[i] - d.BucketCalls[i] * d.SelfBiasTicks - d.BucketChildCalls[i] * d.OutsideBiasTicks;
                values.Add(ticks * msPerTick / frames);
            }
            if (values.Count < 3) return double.NaN;
            double mean = values.Average();
            double variance = values.Sum(v => (v - mean) * (v - mean)) / (values.Count - 1);
            return Math.Sqrt(variance / values.Count);
        }
    }
}
