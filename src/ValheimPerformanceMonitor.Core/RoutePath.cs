using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace ValheimPerformanceMonitor.Core
{
    public struct RoutePoint
    {
        public double T;
        public float X, Y, Z, Yaw, Pitch;
        public RoutePoint(double t, float x, float y, float z, float yaw, float pitch) { T = t; X = x; Y = y; Z = z; Yaw = yaw; Pitch = pitch; }
    }

    // A recorded route: positions and view angles over time. One point is a fixed spot.
    // Replays run forward then backward (ping-pong) so a run longer than the route never jumps.
    public static class RoutePath
    {
        public const string Header = "t_seconds,x,y,z,yaw,pitch";

        public static string Format(IList<RoutePoint> points)
        {
            var sb = new StringBuilder(Header).Append('\n');
            foreach (RoutePoint p in points)
                sb.Append(p.T.ToString("0.###", CultureInfo.InvariantCulture)).Append(',')
                  .Append(F(p.X)).Append(',').Append(F(p.Y)).Append(',').Append(F(p.Z)).Append(',')
                  .Append(F(p.Yaw)).Append(',').Append(F(p.Pitch)).Append('\n');
            return sb.ToString();
        }

        private static string F(float v) { return v.ToString("0.###", CultureInfo.InvariantCulture); }

        public static List<RoutePoint> Parse(string text)
        {
            var points = new List<RoutePoint>();
            using (var reader = new StringReader(text ?? ""))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    string[] c = line.Split(',');
                    if (c.Length < 6) continue;
                    double t; float x, y, z, yaw, pitch;
                    if (!double.TryParse(c[0], NumberStyles.Float, CultureInfo.InvariantCulture, out t) || !P(c[1], out x) || !P(c[2], out y) || !P(c[3], out z) || !P(c[4], out yaw) || !P(c[5], out pitch)) continue;
                    // Time must rise; out-of-order rows are dropped.
                    if (points.Count > 0 && t <= points[points.Count - 1].T) continue;
                    points.Add(new RoutePoint(t, x, y, z, yaw, pitch));
                }
            }
            return points;
        }

        private static bool P(string s, out float v) { return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v); }

        public static double Duration(IList<RoutePoint> points) { return points == null || points.Count < 2 ? 0 : points[points.Count - 1].T - points[0].T; }

        public static double Length(IList<RoutePoint> points)
        {
            double length = 0;
            for (int i = 1; i < points.Count; i++)
            {
                double dx = points[i].X - points[i - 1].X, dy = points[i].Y - points[i - 1].Y, dz = points[i].Z - points[i - 1].Z;
                length += Math.Sqrt(dx * dx + dy * dy + dz * dz);
            }
            return length;
        }

        // Point at time t from the start. hint keeps the search cheap for steadily rising t; pass the returned value back.
        public static RoutePoint Sample(IList<RoutePoint> points, double t, ref int hint)
        {
            if (points == null || points.Count == 0) throw new ArgumentException("Empty route.", nameof(points));
            if (points.Count == 1) return points[0];
            double duration = Duration(points);
            double local = t <= 0 ? 0 : t % (2 * duration);
            if (local > duration) local = 2 * duration - local;
            double target = points[0].T + local;
            if (hint < 0 || hint >= points.Count - 1 || points[hint].T > target) hint = 0;
            while (hint < points.Count - 2 && points[hint + 1].T < target) hint++;
            RoutePoint a = points[hint], b = points[hint + 1];
            double span = b.T - a.T;
            float f = span <= 0 ? 0 : (float)Math.Max(0, Math.Min(1, (target - a.T) / span));
            return new RoutePoint(t, Lerp(a.X, b.X, f), Lerp(a.Y, b.Y, f), Lerp(a.Z, b.Z, f), LerpAngle(a.Yaw, b.Yaw, f), Lerp(a.Pitch, b.Pitch, f));
        }

        private static float Lerp(float a, float b, float f) { return a + (b - a) * f; }

        // Shortest way round, in degrees; the result is kept in 0..360.
        public static float LerpAngle(float a, float b, float f)
        {
            float delta = ((b - a) % 360 + 540) % 360 - 180;
            float v = (a + delta * f) % 360;
            return v < 0 ? v + 360 : v;
        }

        // Keeps a recording small: drops points closer than minSeconds, and while standing still keeps one point a second.
        public static bool WorthAdding(IList<RoutePoint> points, RoutePoint next, double minSeconds, float minMove, float minTurn)
        {
            if (points.Count == 0) return true;
            RoutePoint last = points[points.Count - 1];
            if (next.T - last.T < minSeconds) return false;
            float dx = next.X - last.X, dy = next.Y - last.Y, dz = next.Z - last.Z;
            float turn = Math.Abs(((next.Yaw - last.Yaw) % 360 + 540) % 360 - 180) + Math.Abs(next.Pitch - last.Pitch);
            return dx * dx + dy * dy + dz * dz >= minMove * minMove || turn >= minTurn || next.T - last.T >= 1.0;
        }
    }
}
