using System;
using System.Collections.Generic;
using ValheimPerformanceMonitor.Core;
using UnityEngine;

namespace ValheimPerformanceMonitor.Tools
{
    // Draws a series into a texture: a min/max band per column with the mean as a line, and
    // optional guide lines. Pixels are reused, so redrawing does not allocate.
    internal sealed class ChartPainter
    {
        private static readonly Color32 Back = new Color32(18, 18, 20, 235);
        private static readonly Color32 Grid = new Color32(70, 70, 76, 255);
        private static readonly Color32 Guide = new Color32(150, 110, 40, 255);
        private static readonly Color32 Band = new Color32(110, 150, 190, 255);
        private static readonly Color32 Line = new Color32(255, 196, 80, 255);

        public readonly Texture2D Texture;
        private readonly Color32[] pixels;
        private readonly int width, height;
        private readonly double[] min, max, mean;

        public ChartPainter(int width, int height)
        {
            this.width = width; this.height = height;
            Texture = new Texture2D(width, height, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
            pixels = new Color32[width * height];
            min = new double[width]; max = new double[width]; mean = new double[width];
        }

        // Scale top for a series: a round number above nearly all values, so one spike does not flatten the rest.
        public static double ScaleFor(IList<double> values, double atLeast)
        {
            double p = ChartData.Percentile(values, 99.5);
            return ChartData.NiceMax(Math.Max(atLeast, double.IsNaN(p) ? 0 : p * 1.15));
        }

        public void Draw(IList<double> values, double top, double[] guides)
        {
            ChartData.Bucket(values, width, min, max, mean);
            Fill(min, max, mean, top, guides);
        }

        // Ring-buffer form for the live graph: one value per column, newest at the right.
        public void DrawRing(float[] ring, int newest, double top, double[] guides)
        {
            int n = ring.Length;
            for (int x = 0; x < width; x++)
            {
                float v = ring[(newest + 1 + (x * n / width)) % n];
                min[x] = max[x] = mean[x] = v <= 0 ? double.NaN : v;
            }
            Fill(min, max, mean, top, guides);
        }

        private void Fill(double[] lo, double[] hi, double[] mid, double top, double[] guides)
        {
            for (int i = 0; i < pixels.Length; i++) pixels[i] = Back;
            for (int g = 1; g < 4; g++) HLine(height * g / 4, Grid);
            if (guides != null) foreach (double v in guides) if (v < top) HLine(Row(v, top), Guide);
            int lastRow = -1;
            for (int x = 0; x < width; x++)
            {
                if (double.IsNaN(mid[x])) { lastRow = -1; continue; }
                int a = Row(lo[x], top), b = Row(hi[x], top);
                for (int y = a; y <= b; y++) pixels[y * width + x] = Band;
                int m = Row(mid[x], top);
                int from = lastRow < 0 ? m : Math.Min(lastRow, m), to = lastRow < 0 ? m : Math.Max(lastRow, m);
                for (int y = from; y <= to; y++) pixels[y * width + x] = Line;
                lastRow = m;
            }
            Texture.SetPixels32(pixels);
            Texture.Apply(false);
        }

        private int Row(double v, double top) { return Math.Max(0, Math.Min(height - 1, (int)Math.Round(v / top * (height - 1)))); }

        private void HLine(int row, Color32 color)
        {
            if (row < 0 || row >= height) return;
            for (int x = 0; x < width; x += 2) pixels[row * width + x] = color;
        }

        public void Destroy() { if (Texture != null) UnityEngine.Object.Destroy(Texture); }
    }
}
