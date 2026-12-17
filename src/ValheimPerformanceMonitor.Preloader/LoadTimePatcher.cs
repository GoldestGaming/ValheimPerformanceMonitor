using System;
using System.Collections.Generic;
using System.Diagnostics;
using BepInEx.Logging;
using Mono.Cecil;

[assembly: System.Reflection.AssemblyTitle("Valheim Performance Monitor Preloader")]
[assembly: System.Reflection.AssemblyVersion("1.0.0")]

namespace ValheimPerformanceMonitor.Preloader
{
    // A BepInEx patcher that patches nothing. It only timestamps the chainloader's log lines
    // ("Loading [Plugin 1.2.3]", "Chainloader startup complete") so VPM's Load times tool can
    // work out how long each plugin took to load. The lines are handed over through AppDomain
    // data as plain strings: "stopwatchTimestamp<TAB>source<TAB>message".
    public static class LoadTimePatcher
    {
        public const string DataKey = "VPM.LoadTimeLog";
        public const string StartKey = "VPM.LoadTimeStart";
        public static IEnumerable<string> TargetDLLs { get { return new string[0]; } }
        public static void Patch(AssemblyDefinition assembly) { }

        public static void Initialize()
        {
            var lines = new List<string>();
            AppDomain.CurrentDomain.SetData(DataKey, lines);
            AppDomain.CurrentDomain.SetData(StartKey, Stopwatch.GetTimestamp());
            Logger.Listeners.Add(new LoadTimeListener(lines));
        }
    }

    internal sealed class LoadTimeListener : ILogListener
    {
        private const int MaxLines = 4000;
        private readonly List<string> lines;
        private bool done;

        public LoadTimeListener(List<string> lines) { this.lines = lines; }

        public void LogEvent(object sender, LogEventArgs eventArgs)
        {
            if (done || eventArgs == null) return;
            long now = Stopwatch.GetTimestamp();
            string source = eventArgs.Source == null ? "" : eventArgs.Source.SourceName;
            string message = eventArgs.Data == null ? "" : eventArgs.Data.ToString();
            bool keep = message.StartsWith("Loading [", StringComparison.Ordinal) || message.StartsWith("Skipping [", StringComparison.Ordinal) ||
                message.IndexOf("Chainloader", StringComparison.Ordinal) >= 0;
            if (!keep) return;
            lock (lines)
            {
                if (lines.Count >= MaxLines) { done = true; return; }
                lines.Add(now.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\t" + source + "\t" + message.Replace('\t', ' ').Replace('\n', ' '));
            }
            // Plugin loading ends here; later lines are not timed.
            if (message.StartsWith("Chainloader startup complete", StringComparison.Ordinal)) done = true;
        }

        public void Dispose() { done = true; }
    }
}
