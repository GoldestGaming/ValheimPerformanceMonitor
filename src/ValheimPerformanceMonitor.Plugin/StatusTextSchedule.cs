using System;
using System.Globalization;

namespace ValheimPerformanceMonitor
{
    // Prepared before warmup; selecting a cached string never allocates.
    public sealed class StatusTextSchedule
    {
        private readonly string[] messages;
        private int lastSecond = -1;

        public StatusTextSchedule(string scenario, double requestedSeconds)
        {
            string name = string.IsNullOrWhiteSpace(scenario) ? "Default" : scenario.Trim();
            name = name.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
            // Bound UI memory/width without changing the scenario saved in the result.
            if (name.Length > 120) name = name.Substring(0, 120);
            int end = (int)Math.Ceiling(Math.Max(1, Math.Min(600, requestedSeconds)));
            string target = requestedSeconds.ToString("0.##", CultureInfo.InvariantCulture);
            messages = new string[end + 1];
            for (int i = 0; i < messages.Length; i++)
                messages[i] = "Benchmarking: " + name + " - " + i.ToString(CultureInfo.InvariantCulture) + " / " + target + "s";
        }

        public string PrewarmText { get { return messages[messages.Length - 1]; } }

        public bool TryGetText(double elapsedSeconds, out string text)
        {
            int second = (int)Math.Max(0, Math.Min(messages.Length - 1, Math.Floor(elapsedSeconds)));
            if (second == lastSecond) { text = null; return false; }
            lastSecond = second;
            text = messages[second];
            return true;
        }
    }
}
