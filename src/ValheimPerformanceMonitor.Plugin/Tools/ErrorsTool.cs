using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using BepInEx.Logging;
using HarmonyLib;
using ValheimPerformanceMonitor.Api;
using ValheimPerformanceMonitor.Core;

namespace ValheimPerformanceMonitor.Tools
{
    // Errors and warnings from every mod and the game, counted by source, with exceptions traced
    // back to the mod whose code threw. Counts the whole session and each run.
    internal sealed class ErrorsTool : VpmTool, ILogListener
    {
        private readonly LogTally session = new LogTally();
        private volatile LogTally run;
        private int sampleErrors, sampleWarnings;
        private readonly Dictionary<string, string> modOfType = new Dictionary<string, string>(StringComparer.Ordinal);
        private string lastSaved = "";
        private bool listening;

        public override string Id { get { return "errors"; } }
        public override string Label { get { return "Errors"; } }
        public override string Description { get { return "Errors, warnings and exceptions from mods and the game, and which mod they came from."; } }
        public override VpmPresets DefaultIn { get { return VpmPresets.All; } }

        public override IList<VpmAction> Actions
        {
            get
            {
                return new[]
                {
                    new VpmAction("Save list", () => Save()),
                    new VpmAction("Clear", () => { session.Clear(); lastSaved = ""; })
                };
            }
        }

        internal void Start()
        {
            if (listening) return;
            BepInEx.Logging.Logger.Listeners.Add(this);
            listening = true;
        }

        internal void Stop()
        {
            if (!listening) return;
            BepInEx.Logging.Logger.Listeners.Remove(this);
            listening = false;
        }

        public void Dispose() { }

        // Any thread. Must not log (that would call back here).
        public void LogEvent(object sender, LogEventArgs e)
        {
            if (e == null) return;
            LogLevel level = e.Level;
            LogLevelKind kind;
            if ((level & LogLevel.Fatal) != 0) kind = LogLevelKind.Fatal;
            else if ((level & LogLevel.Error) != 0) kind = LogLevelKind.Error;
            else if ((level & LogLevel.Warning) != 0) kind = LogLevelKind.Warning;
            else if ((level & LogLevel.Message) != 0) kind = LogLevelKind.Message;
            else if ((level & LogLevel.Info) != 0) kind = LogLevelKind.Info;
            else kind = LogLevelKind.Debug;
            string source = e.Source != null ? e.Source.SourceName : "?";
            string text = e.Data != null ? e.Data.ToString() : "";
            double seconds = GameHooks.SinceStart(Stopwatch.GetTimestamp());
            session.Add(source, kind, text, seconds);
            LogTally current = run;
            if (current == null) return;
            current.Add(source, kind, text, seconds);
            if (kind <= LogLevelKind.Error) Interlocked.Increment(ref sampleErrors);
            else if (kind == LogLevelKind.Warning) Interlocked.Increment(ref sampleWarnings);
        }

        // The mod that owns the first mod type in an exception's stack, or "".
        internal string ModOf(string text)
        {
            foreach (string typeName in LogTally.StackTypes(text))
            {
                string mod;
                lock (modOfType)
                {
                    if (!modOfType.TryGetValue(typeName, out mod))
                    {
                        mod = "";
                        try
                        {
                            Type type = AccessTools.TypeByName(typeName);
                            Assembly a = type != null ? type.Assembly : null;
                            if (a != null && a != typeof(ErrorsTool).Assembly && Plugin.IsModAssembly(a)) mod = a.GetName().Name;
                        }
                        catch { }
                        if (modOfType.Count < 2000) modOfType[typeName] = mod;
                    }
                }
                if (mod.Length > 0) return mod;
            }
            return "";
        }

        private static bool Serious(LogLevelKind level) { return level <= LogLevelKind.Warning; }

        public override string PageText()
        {
            var text = new StringBuilder();
            List<LogSourceCount> sources = session.Sources().Where(s => s.Errors + s.Warnings + s.Exceptions > 0)
                .OrderByDescending(s => s.Exceptions).ThenByDescending(s => s.Errors).ThenByDescending(s => s.Warnings).ToList();
            int errors = sources.Sum(s => s.Errors), warnings = sources.Sum(s => s.Warnings), exceptions = sources.Sum(s => s.Exceptions);
            text.Append("This session: ").Append(ToolServices.Plural(errors, "error", "errors")).Append(", ")
                .Append(ToolServices.Plural(warnings, "warning", "warnings")).Append(", ")
                .Append(ToolServices.Plural(exceptions, "exception", "exceptions")).Append(" (").Append(ToolServices.N(session.Total)).Append(" log lines in all).\n");
            if (!listening) text.Append("Not listening: the log listener could not be added.\n");
            if (sources.Count == 0) text.Append("No errors or warnings so far.\n");
            else
            {
                text.Append("By source:\n");
                ToolServices.AppendTop(text, sources, 4, s => s.Source + "  ·  " + ToolServices.Plural(s.Errors, "error", "errors") + ", " + ToolServices.Plural(s.Warnings, "warning", "warnings") + (s.Exceptions > 0 ? ", " + ToolServices.Plural(s.Exceptions, "exception", "exceptions") : ""));
                var top = session.Messages().Where(m => Serious(m.Level)).OrderByDescending(m => m.Exception).ThenByDescending(m => m.Count).Take(2).ToList();
                if (top.Count > 0)
                {
                    text.Append("Top messages (exceptions first):\n");
                    foreach (LogMessageCount m in top)
                    {
                        string mod = m.Exception ? ModOf(m.Text) : "";
                        text.Append("  ").Append(m.Count).Append("x ").Append(mod.Length > 0 ? "[" + mod + "] " : "").Append(FirstLine(m.Text, 90)).Append('\n');
                    }
                }
            }
            if (lastSaved.Length > 0) text.Append("Saved: ").Append(lastSaved);
            return text.ToString().TrimEnd();
        }

        internal static string FirstLine(string text, int max)
        {
            if (text == null) return "";
            int nl = text.IndexOfAny(new[] { '\r', '\n' });
            string line = nl >= 0 ? text.Substring(0, nl) : text;
            return line.Length > max ? line.Substring(0, max) + " (cut)" : line;
        }

        internal string Summary()
        {
            var sources = session.Sources();
            return ToolServices.Plural(sources.Sum(s => s.Errors), "error", "errors") + ", " + ToolServices.Plural(sources.Sum(s => s.Warnings), "warning", "warnings") + ", " + ToolServices.Plural(sources.Sum(s => s.Exceptions), "exception", "exceptions");
        }

        private void WriteCsv(System.IO.TextWriter w, LogTally tally)
        {
            w.WriteLine("source,level,count,first_seconds,exception,mod,text");
            foreach (LogMessageCount m in tally.Messages().OrderBy(x => x.Level).ThenByDescending(x => x.Count))
                w.WriteLine(ToolServices.Csv(m.Source) + "," + m.Level.ToString().ToLowerInvariant() + "," + m.Count + "," + ToolServices.Cell(m.FirstSeconds) + ","
                    + (m.Exception ? "1" : "0") + "," + ToolServices.Csv(m.Exception ? ModOf(m.Text) : "") + "," + ToolServices.Csv(m.Text));
            if (tally.Dropped > 0) w.WriteLine("(more),,,,,," + ToolServices.Csv(tally.Dropped + " more distinct messages not kept"));
        }

        internal string Save()
        {
            string path = System.IO.Path.Combine(ToolServices.Folder("errors"), "errors-" + ToolServices.Stamp() + ".csv");
            ToolServices.WriteFile(path, w => WriteCsv(w, session));
            lastSaved = System.IO.Path.GetFileName(path);
            return path;
        }

        // Session list for the report bundle.
        internal void WriteSession(System.IO.TextWriter w) { WriteCsv(w, session); }

        public override VpmCollector CreateCollector(VpmRunContext context) { return new Collector(this, context); }

        private sealed class Collector : VpmCollector
        {
            private readonly ErrorsTool tool;
            private readonly int cErrors, cWarnings;
            private readonly LogTally tally = new LogTally();

            public Collector(ErrorsTool tool, VpmRunContext context)
            {
                this.tool = tool;
                cErrors = context.AddSampleColumn("log_errors");
                cWarnings = context.AddSampleColumn("log_warnings");
            }

            public override void Begin()
            {
                Interlocked.Exchange(ref tool.sampleErrors, 0);
                Interlocked.Exchange(ref tool.sampleWarnings, 0);
                tool.run = tally;
            }

            public override void OnSample(VpmSampleRow row)
            {
                row.Set(cErrors, Interlocked.Exchange(ref tool.sampleErrors, 0));
                row.Set(cWarnings, Interlocked.Exchange(ref tool.sampleWarnings, 0));
            }

            public override void Finish(VpmReport report)
            {
                if (tool.run == tally) tool.run = null;
                List<LogSourceCount> sources = tally.Sources();
                int errors = sources.Sum(s => s.Errors), warnings = sources.Sum(s => s.Warnings), exceptions = sources.Sum(s => s.Exceptions);
                double perSecond = report.DurationSeconds > 0 ? tally.Total / report.DurationSeconds : 0;
                report.Set("errors", errors);
                report.Set("warnings", warnings);
                report.Set("exceptions", exceptions);
                report.Set("logLinesPerSecond", Math.Round(perSecond, 2));
                report.AddLine("Log: " + ToolServices.Plural(errors, "error", "errors") + ", " + ToolServices.Plural(warnings, "warning", "warnings") + ", " + ToolServices.Plural(exceptions, "exception", "exceptions") + ", " + ToolServices.F(perSecond, 1) + " lines/s.");
                if (tally.Total == 0) return;
                var thrown = tally.Messages().Where(m => m.Exception).OrderByDescending(m => m.Count).ToList();
                if (thrown.Count > 0)
                {
                    var byMod = thrown.GroupBy(m => tool.ModOf(m.Text)).Select(g => new { Mod = g.Key, Count = g.Sum(m => m.Count), Sample = g.First() }).OrderByDescending(g => g.Count).ToList();
                    foreach (var g in byMod.Take(3))
                        report.AddFinding(VpmSeverity.Warning, (g.Mod.Length > 0 ? g.Mod : "Unknown code") + " threw " + ToolServices.Plural(g.Count, "exception", "exceptions") + " during the run: " + FirstLine(g.Sample.Text, 120)
                            + ". Exceptions every frame cost time and often mean a mod is broken or clashes with another.");
                }
                if (perSecond > 10)
                {
                    LogSourceCount loudest = sources.OrderByDescending(s => s.Total).First();
                    report.AddFinding(VpmSeverity.Notice, "Mods wrote " + ToolServices.F(perSecond, 0) + " log lines per second, most from " + loudest.Source + ". Heavy logging costs frame time; check that mod's debug or log settings.");
                }
                report.AddFile("errors.csv", w => tool.WriteCsv(w, tally));
            }

            public override void Dispose() { if (tool.run == tally) tool.run = null; }
        }
    }
}
