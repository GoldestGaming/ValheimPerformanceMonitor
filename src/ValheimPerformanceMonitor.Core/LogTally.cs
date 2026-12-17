using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace ValheimPerformanceMonitor.Core
{
    public enum LogLevelKind { Fatal, Error, Warning, Message, Info, Debug }

    public sealed class LogMessageCount
    {
        public string Source { get; internal set; }
        public LogLevelKind Level { get; internal set; }
        public string Text { get; internal set; }
        public int Count { get; internal set; }
        public double FirstSeconds { get; internal set; }
        public bool Exception { get; internal set; }
    }

    public sealed class LogSourceCount
    {
        public string Source { get; internal set; }
        public int Errors { get; internal set; }
        public int Warnings { get; internal set; }
        public int Other { get; internal set; }
        public int Exceptions { get; internal set; }
        public int Total { get { return Errors + Warnings + Other; } }
    }

    // Counts log lines by source and level and keeps the distinct messages (first 300 characters,
    // digits folded so "took 12 ms" and "took 13 ms" are one message). Warnings, errors and
    // exceptions have their own budget, so startup info and debug chatter cannot crowd them out.
    // Thread-safe.
    public sealed class LogTally
    {
        public const int MaxDistinct = 500;
        public const int MaxDistinctOther = 200;
        private int serious, other;
        private readonly object gate = new object();
        private readonly Dictionary<string, LogSourceCount> sources = new Dictionary<string, LogSourceCount>(StringComparer.Ordinal);
        private readonly Dictionary<string, LogMessageCount> messages = new Dictionary<string, LogMessageCount>(StringComparer.Ordinal);
        private static readonly Regex Digits = new Regex(@"\d+", RegexOptions.Compiled);
        public int Total { get; private set; }
        public int Dropped { get; private set; }

        public void Add(string source, LogLevelKind level, string text, double seconds)
        {
            source = string.IsNullOrEmpty(source) ? "unknown" : source;
            text = text ?? "";
            bool exception = IsException(text);
            string first = FirstLine(text);
            string key = ((int)level).ToString() + "|" + source + "|" + Digits.Replace(first.Length > 300 ? first.Substring(0, 300) : first, "#");
            lock (gate)
            {
                Total++;
                LogSourceCount s;
                if (!sources.TryGetValue(source, out s)) sources[source] = s = new LogSourceCount { Source = source };
                if (level <= LogLevelKind.Error) s.Errors++;
                else if (level == LogLevelKind.Warning) s.Warnings++;
                else s.Other++;
                if (exception) s.Exceptions++;
                LogMessageCount m;
                if (messages.TryGetValue(key, out m)) { m.Count++; return; }
                bool important = exception || level <= LogLevelKind.Warning;
                if (important ? serious >= MaxDistinct : other >= MaxDistinctOther) { Dropped++; return; }
                if (important) serious++; else other++;
                messages[key] = new LogMessageCount { Source = source, Level = level, Text = first.Length > 300 ? first.Substring(0, 300) : first, Count = 1, FirstSeconds = seconds, Exception = exception };
            }
        }

        public void Clear() { lock (gate) { sources.Clear(); messages.Clear(); Total = 0; Dropped = 0; serious = 0; other = 0; } }

        public List<LogSourceCount> Sources()
        {
            lock (gate) return sources.Values.Select(s => new LogSourceCount { Source = s.Source, Errors = s.Errors, Warnings = s.Warnings, Other = s.Other, Exceptions = s.Exceptions })
                .OrderByDescending(s => s.Errors).ThenByDescending(s => s.Warnings).ThenByDescending(s => s.Total).ThenBy(s => s.Source, StringComparer.Ordinal).ToList();
        }

        public List<LogMessageCount> Messages()
        {
            lock (gate) return messages.Values.Select(m => new LogMessageCount { Source = m.Source, Level = m.Level, Text = m.Text, Count = m.Count, FirstSeconds = m.FirstSeconds, Exception = m.Exception })
                .OrderBy(m => m.Level).ThenByDescending(m => m.Count).ThenBy(m => m.FirstSeconds).ToList();
        }

        public static bool IsException(string text)
        {
            return text.IndexOf("Exception", StringComparison.Ordinal) >= 0 && (text.IndexOf("\n", StringComparison.Ordinal) >= 0 || text.IndexOf(" at ", StringComparison.Ordinal) >= 0 || text.IndexOf("Exception:", StringComparison.Ordinal) >= 0);
        }

        private static string FirstLine(string text)
        {
            int end = text.IndexOfAny(new[] { '\r', '\n' });
            return (end < 0 ? text : text.Substring(0, end)).Trim();
        }

        // The declaring types of the stack frames in an exception text, top first, without Unity, the
        // BCL, Harmony, BepInEx and other engine frames. The plugin maps each to its assembly and takes
        // the first mod assembly, so a "Unity Log" exception is pinned to the mod whose code threw.
        public static List<string> StackTypes(string text)
        {
            var types = new List<string>();
            if (string.IsNullOrEmpty(text)) return types;
            foreach (Match m in StackFrame.Matches(text))
            {
                string type = m.Groups[1].Value;
                int plus = type.IndexOf('+');
                if (plus > 0) type = type.Substring(0, plus);
                if (IsEngineType(type) || types.Contains(type)) continue;
                types.Add(type);
            }
            return types;
        }

        // Unity: "Type.Method (args)" or "Type:Method (args)"; .NET: "at Type.Method (args)".
        private static readonly Regex StackFrame = new Regex(@"(?:^|\n)\s*(?:at\s+)?(?:\(wrapper [^)]*\)\s*)?([A-Za-z_][\w.`+]*)[.:]([\w<>|`]+)\s*\(", RegexOptions.Compiled);
        private static readonly string[] EnginePrefixes = { "System.", "UnityEngine.", "Unity.", "Mono.", "HarmonyLib.", "BepInEx.", "MonoMod.", "TMPro.", "Steamworks.", "Microsoft.", "DMD<", "(wrapper" };

        private static bool IsEngineType(string type)
        {
            foreach (string prefix in EnginePrefixes) if (type.StartsWith(prefix, StringComparison.Ordinal)) return true;
            return type == "System" || type == "UnityEngine";
        }
    }
}
