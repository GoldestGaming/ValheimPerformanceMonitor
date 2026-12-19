using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;

namespace ValheimPerformanceMonitor
{
    // Only completed, recognizable exports with the exact known file set are eligible.
    // No recursive deletion; links, extra files, subfolders and KEEP.txt protect a run.
    public static class RunStorage
    {
        private static readonly string[] Files = { "session.json", "summary.txt", "frames.csv", "complete.txt" };
        // Written by collectors when they have data; any other file still protects the run.
        private static readonly string[] OptionalFiles = { "samples.csv", "hitches.csv", "diagnose.csv", "assets.csv" };

        // FrameStatistics keeps private setters; without this every saved metric reads back as 0.
        private static readonly JsonSerializerSettings ReadSettings = new JsonSerializerSettings { ContractResolver = new PrivateSetterResolver() };

        private sealed class PrivateSetterResolver : DefaultContractResolver
        {
            protected override JsonProperty CreateProperty(MemberInfo member, MemberSerialization memberSerialization)
            {
                JsonProperty property = base.CreateProperty(member, memberSerialization);
                var info = member as PropertyInfo;
                if (!property.Writable && info != null && info.GetSetMethod(true) != null) property.Writable = true;
                return property;
            }
        }

        // Each run's session.json parsed once: the menu reads the newest run on every open and History
        // lists every run, and a Diagnose run's session.json can be hundreds of kB. An entry is reused
        // only while session.json and complete.txt keep their size and write time.
        private sealed class ParsedRun
        {
            internal DateTime SessionTime, CompleteTime;
            internal long SessionLength;
            internal bool Valid;
            internal HashSet<string> Known;
            internal JObject Metadata;
            internal BenchmarkResult Result;
        }
        private static readonly Dictionary<string, ParsedRun> parsedRuns = new Dictionary<string, ParsedRun>(StringComparer.OrdinalIgnoreCase);

        private static ParsedRun Parse(string full)
        {
            var session = new FileInfo(Path.Combine(full, "session.json"));
            var complete = new FileInfo(Path.Combine(full, "complete.txt"));
            ParsedRun parsed;
            lock (parsedRuns)
                if (parsedRuns.TryGetValue(full, out parsed) && parsed.SessionTime == session.LastWriteTimeUtc
                    && parsed.SessionLength == session.Length && parsed.CompleteTime == complete.LastWriteTimeUtc) return parsed;
            parsed = new ParsedRun { SessionTime = session.LastWriteTimeUtc, SessionLength = session.Length, CompleteTime = complete.LastWriteTimeUtc };
            if (File.ReadAllText(complete.FullName) == "All benchmark files written successfully.")
            {
                try
                {
                    JObject metadata = JObject.Parse(File.ReadAllText(session.FullName));
                    int? schema = (int?)metadata["schemaVersion"];
                    parsed.Valid = schema >= 1 && schema <= 4 &&
                        (string)metadata["timingSource"] == "Unity.Time.unscaledDeltaTime" &&
                        (string)metadata["rawFramesFile"] == "frames.csv" && metadata["toolVersion"] != null;
                    parsed.Known = RunFiles(metadata);
                    if (parsed.Valid) parsed.Metadata = metadata;
                }
                catch (Newtonsoft.Json.JsonException) { parsed.Valid = false; }
            }
            lock (parsedRuns) parsedRuns[full] = parsed;
            return parsed;
        }

        // The run's result, deserialized on first use from the already-parsed session.json.
        private static BenchmarkResult CachedResult(string run)
        {
            ParsedRun parsed = Parse(Path.GetFullPath(run));
            if (!parsed.Valid) return null;
            if (parsed.Result == null && parsed.Metadata != null)
            {
                parsed.Result = parsed.Metadata.ToObject<BenchmarkResult>(JsonSerializer.Create(ReadSettings));
                parsed.Metadata = null;
            }
            return parsed.Result;
        }

        public static int Prune(string root, int keepNewest, string protectedRun = null)
        {
            if (keepNewest < 0) throw new ArgumentOutOfRangeException(nameof(keepNewest));
            if (keepNewest == 0) return 0; // Unlimited retention.
            return Remove(root, keepNewest, protectedRun);
        }

        public static int Clear(string root) { return Remove(root, 0, null); }

        public static BenchmarkResult ReadMostRecentResult(string root, out string runDirectory)
        {
            runDirectory = null;
            root = Path.GetFullPath(root);
            if (!Directory.Exists(root) || !SafePath(root)) return null;
            var candidates = new List<string>();
            foreach (string day in Directory.GetDirectories(root).OrderByDescending(p => p, StringComparer.Ordinal))
            {
                DateTime date;
                if (!SafePath(day) || !DateTime.TryParseExact(Path.GetFileName(day), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date)) continue;
                foreach (string run in Directory.GetDirectories(day).OrderByDescending(p => p, StringComparer.Ordinal))
                    if (Eligible(root, run)) candidates.Add(run);
            }
            foreach (string run in candidates.OrderByDescending(p => File.GetLastWriteTimeUtc(Path.Combine(p, "complete.txt"))))
            {
                try
                {
                    BenchmarkResult result = CachedResult(run);
                    if (result == null || result.Statistics == null) continue;
                    runDirectory = run;
                    return result;
                }
                catch (Exception) { }
            }
            return null;
        }

        // Eligible runs, newest first, for the History tab.
        public static List<SavedRun> ListRuns(string root, int max = 200)
        {
            var runs = new List<SavedRun>();
            root = Path.GetFullPath(root);
            if (!Directory.Exists(root) || !SafePath(root)) return runs;
            // Forget runs whose folders were deleted outside VPM.
            lock (parsedRuns)
                foreach (string gone in parsedRuns.Keys.Where(k => !Directory.Exists(k)).ToList()) parsedRuns.Remove(gone);
            foreach (string day in Directory.GetDirectories(root).OrderByDescending(p => p, StringComparer.Ordinal))
            {
                DateTime date;
                if (!SafePath(day) || !DateTime.TryParseExact(Path.GetFileName(day), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date)) continue;
                foreach (string run in Directory.GetDirectories(day).OrderByDescending(p => p, StringComparer.Ordinal))
                {
                    if (runs.Count >= max) return runs;
                    if (!Eligible(root, run)) continue;
                    try
                    {
                        BenchmarkResult result = CachedResult(run);
                        if (result != null && result.Statistics != null) runs.Add(new SavedRun(run, result));
                    }
                    catch (Exception) { }
                }
            }
            return runs;
        }

        private static bool SafePath(string path)
        {
            // Check every existing ancestor as well as the target for junctions/symlinks.
            for (var current = new DirectoryInfo(path); current != null; current = current.Parent)
                if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            return true;
        }

        // A run folder that cannot be read (locked, no access) is skipped, never listed or deleted.
        // fresh: read the files again instead of using the parse cache (used right before a deletion).
        private static bool Eligible(string root, string path, bool fresh = false)
        {
            try { return EligibleRun(root, path, fresh); }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private static bool EligibleRun(string root, string path, bool fresh)
        {
            string full = Path.GetFullPath(path);
            string prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !SafePath(full)) return false;
            var directory = new DirectoryInfo(full);
            DateTime date, time;
            Guid id;
            if (directory.Parent == null || !DateTime.TryParseExact(directory.Parent.Name, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date)) return false;
            string name = directory.Name;
            if (name.Length != 43 || name[10] != '-' ||
                !DateTime.TryParseExact(name.Substring(0, 10), "HHmmss-fff", CultureInfo.InvariantCulture, DateTimeStyles.None, out time) ||
                !Guid.TryParseExact(name.Substring(11), "N", out id)) return false;
            var entries = directory.GetFileSystemInfos();
            if (entries.Any(e => (e.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) ||
                Files.Any(f => !entries.Any(e => e.Name == f))) return false;
            if (fresh) lock (parsedRuns) parsedRuns.Remove(full);
            ParsedRun parsed = Parse(full);
            // Any file the run did not write itself (KEEP.txt, a user's notes) protects the run.
            return parsed.Valid && entries.All(e => parsed.Known.Contains(e.Name));
        }

        // The files a run wrote: the fixed set, the 0.5.0 optional files and, from schema 4, the
        // files listed in collection.files (tool output). Names with folders or KEEP.txt never count.
        private static HashSet<string> RunFiles(string run)
        {
            try { return RunFiles(JObject.Parse(File.ReadAllText(Path.Combine(run, "session.json")))); }
            catch (Newtonsoft.Json.JsonException) { return RunFiles((JObject)null); }
            catch (IOException) { return RunFiles((JObject)null); }
        }

        private static HashSet<string> RunFiles(JObject metadata)
        {
            var known = new HashSet<string>(Files.Concat(OptionalFiles), StringComparer.Ordinal);
            if (metadata != null)
            {
                JArray listed = metadata["collection"] == null ? null : metadata["collection"]["files"] as JArray;
                if (listed != null)
                    foreach (JToken token in listed.Take(256))
                    {
                        string name = token.Type == JTokenType.String ? (string)token : null;
                        if (!string.IsNullOrEmpty(name) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
                            name != "." && name != ".." && !string.Equals(name, "KEEP.txt", StringComparison.OrdinalIgnoreCase))
                            known.Add(name);
                    }
            }
            return known;
        }

        private static int Remove(string root, int keep, string protectedRun)
        {
            root = Path.GetFullPath(root);
            if (!Directory.Exists(root)) return 0;
            if (!SafePath(root)) throw new IOException("Cleanup refuses a linked diagnostics directory.");
            var runs = new List<string>();
            foreach (string day in Directory.GetDirectories(root))
            {
                DateTime date;
                if (!SafePath(day) || !DateTime.TryParseExact(Path.GetFileName(day), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date)) continue;
                foreach (string run in Directory.GetDirectories(day))
                    if (Eligible(root, run)) runs.Add(run);
            }
            // Folder names encode UTC start time. Pin the just-exported run even if the clock moved backwards.
            runs = runs.OrderByDescending(p => protectedRun != null && string.Equals(p, Path.GetFullPath(protectedRun), StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(p => p, StringComparer.Ordinal).ToList();
            int removed = 0;
            foreach (string run in runs.Skip(keep))
            {
                if (!Eligible(root, run, true)) continue; // Recheck from disk directly before deletion.
                foreach (string file in RunFiles(run))
                {
                    string path = Path.Combine(run, file);
                    if (File.Exists(path)) File.Delete(path);
                }
                Directory.Delete(run, false);
                lock (parsedRuns) parsedRuns.Remove(Path.GetFullPath(run));
                removed++;
                string day = Path.GetDirectoryName(run);
                if (SafePath(day) && Directory.GetFileSystemEntries(day).Length == 0) Directory.Delete(day, false);
            }
            return removed;
        }
    }

    public sealed class SavedRun
    {
        public readonly string Directory;
        public readonly BenchmarkResult Result;
        public SavedRun(string directory, BenchmarkResult result) { Directory = directory; Result = result; }
        public string Preset
        {
            get
            {
                JObject collection = HistoryCompare.CollectionOf(Result);
                return collection == null ? "Frames only" : (string)collection["preset"] ?? "Custom";
            }
        }
    }
}
