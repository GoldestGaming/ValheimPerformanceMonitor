using System;
using System.Collections.Generic;
using System.Globalization;

namespace ValheimPerformanceMonitor.Core
{
    public sealed class PluginLoad
    {
        public string Name { get; internal set; }
        public string Version { get; internal set; }
        public double StartSeconds { get; internal set; }
        public double Ms { get; internal set; }
        public bool Skipped { get; internal set; }
    }

    public sealed class LoadPhase
    {
        public readonly string Name;
        public readonly double Seconds;
        public LoadPhase(string name, double seconds) { Name = name; Seconds = seconds; }
    }

    // Per-plugin load time from the chainloader's own log lines, timestamped by the VPM preloader.
    // A plugin's time runs from its "Loading [Name 1.0]" line to the next timed line, which covers
    // its assembly load and Awake (where most mods load their asset bundles and register content).
    public static class LoadProfile
    {
        public static List<PluginLoad> ParsePlugins(IList<string> lines, long ticksPerSecond, long startTicks, out double chainloaderMs, out bool complete)
        {
            var loads = new List<PluginLoad>();
            chainloaderMs = double.NaN;
            complete = false;
            if (lines == null || ticksPerSecond <= 0) return loads;
            PluginLoad open = null;
            long openTicks = 0, firstTicks = -1;
            foreach (string line in lines)
            {
                string[] parts = (line ?? "").Split(new[] { '\t' }, 3);
                long ticks;
                if (parts.Length < 3 || !long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out ticks)) continue;
                string message = parts[2];
                bool loading = message.StartsWith("Loading [", StringComparison.Ordinal);
                bool skipping = message.StartsWith("Skipping [", StringComparison.Ordinal);
                bool done = message.StartsWith("Chainloader startup complete", StringComparison.Ordinal);
                if (!loading && !skipping && !done) continue;
                if (open != null) { open.Ms = (ticks - openTicks) * 1000.0 / ticksPerSecond; open = null; }
                if (done)
                {
                    complete = true;
                    if (firstTicks >= 0) chainloaderMs = (ticks - firstTicks) * 1000.0 / ticksPerSecond;
                    break;
                }
                if (firstTicks < 0) firstTicks = ticks;
                string name, version;
                SplitPlugin(message, out name, out version);
                var load = new PluginLoad { Name = name, Version = version, StartSeconds = (ticks - startTicks) / (double)ticksPerSecond, Skipped = skipping, Ms = double.NaN };
                loads.Add(load);
                if (loading) { open = load; openTicks = ticks; }
            }
            return loads;
        }

        // "Loading [Some Mod 1.2.3]" or "Skipping [Some Mod 1.2.3] because ..." to name and version.
        public static void SplitPlugin(string message, out string name, out string version)
        {
            name = message; version = "";
            int open = message.IndexOf('['), close = open < 0 ? -1 : message.IndexOf(']', open + 1);
            if (open < 0 || close < 0) return;
            string inside = message.Substring(open + 1, close - open - 1).Trim();
            int space = inside.LastIndexOf(' ');
            if (space > 0 && space < inside.Length - 1 && char.IsDigit(inside[space + 1])) { name = inside.Substring(0, space); version = inside.Substring(space + 1); }
            else name = inside;
        }
    }
}
