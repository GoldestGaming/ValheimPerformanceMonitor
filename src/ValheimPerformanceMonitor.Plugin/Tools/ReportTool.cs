using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using BepInEx;
using BepInEx.Bootstrap;
using ValheimPerformanceMonitor.Api;
using UnityEngine;

namespace ValheimPerformanceMonitor.Tools
{
    // One zip to share when asking for help: a readable report (game, hardware, settings, mods and
    // every tool's findings), the latest run's files and the game and BepInEx logs.
    internal sealed class ReportTool : VpmTool
    {
        private const long LogTailBytes = 16L * 1024 * 1024;
        private string lastZip = "", lastError = "";
        // Deflate needs the runtime's native helper; without it the zip is stored uncompressed.
        // Fully qualified because UnityEngine also has a CompressionLevel.
        private static System.IO.Compression.CompressionLevel level = System.IO.Compression.CompressionLevel.Optimal;
        private readonly List<KeyValuePair<string, Action<TextWriter>>> extras = new List<KeyValuePair<string, Action<TextWriter>>>();

        public override string Id { get { return "report"; } }
        public override string Label { get { return "Share report"; } }
        public override string Description { get { return "One zip with a readable report, the latest run and the logs, to share when asking for help."; } }
        public override bool HasCollector { get { return false; } }

        public override IList<VpmAction> Actions
        {
            get
            {
                return new[]
                {
                    new VpmAction("Make report", () => Make(), () => !ToolServices.Busy),
                    new VpmAction("Open folder", () => ToolServices.OpenFolder(ToolServices.Folder("reports")))
                };
            }
        }

        // Other built-in tools add their session lists (errors, freezes, patches) here.
        internal void AddExtra(string name, Action<TextWriter> write) { extras.Add(new KeyValuePair<string, Action<TextWriter>>(name, write)); }

        public override string PageText()
        {
            var text = new StringBuilder();
            text.Append("Builds a zip in BepInEx/Diagnostics/ValheimPerformanceMonitor/Tools/reports with:\n")
                .Append("  report.txt (game, hardware, settings, mods, every tool's page)\n")
                .Append("  the latest run's files").Append(ToolServices.Host != null && !string.IsNullOrEmpty(ToolServices.Host.LatestRunFolder) ? " (from " + ToolServices.RunTime(ToolServices.Host.LatestRunFolder) + ")" : " (none yet this session)").Append('\n')
                .Append("  the game log and the BepInEx log (last 16 MB of each)\n");
            text.Append("Logs can contain your Steam name and folder paths; look before posting publicly.");
            if (lastZip.Length > 0) text.Append("\nMade: ").Append(lastZip);
            if (lastError.Length > 0) text.Append("\nFailed: ").Append(lastError);
            return text.ToString();
        }

        internal string Make()
        {
            string path = TryMake();
            if (path == null && level != System.IO.Compression.CompressionLevel.NoCompression && lastError.StartsWith("deflate:", StringComparison.Ordinal))
            {
                level = System.IO.Compression.CompressionLevel.NoCompression;
                path = TryMake();
            }
            return path;
        }

        private string TryMake()
        {
            lastError = "";
            string path = Path.Combine(ToolServices.Folder("reports"), "vpm-report-" + ToolServices.Stamp() + ".zip");
            try
            {
                using (var file = new FileStream(path, FileMode.Create, FileAccess.Write))
                using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
                {
                    AddText(zip, "report.txt", WriteReport);
                    foreach (var extra in extras)
                    {
                        Action<TextWriter> write = extra.Value;
                        AddText(zip, extra.Key, w => { try { write(w); } catch (Exception ex) { w.WriteLine("(failed: " + ex.Message + ")"); } });
                    }
                    string run = ToolServices.Host != null ? ToolServices.Host.LatestRunFolder : null;
                    if (!string.IsNullOrEmpty(run) && Directory.Exists(run))
                        foreach (string f in Directory.GetFiles(run))
                            AddFile(zip, "run/" + Path.GetFileName(run) + "/" + Path.GetFileName(f), f, long.MaxValue);
                    AddFile(zip, "logs/LogOutput.log", Path.Combine(Paths.BepInExRootPath, "LogOutput.log"), LogTailBytes);
                    string player = Application.consoleLogPath;
                    if (!string.IsNullOrEmpty(player)) AddFile(zip, "logs/" + Path.GetFileName(player), player, LogTailBytes);
                }
                lastZip = Path.GetFileName(path);
                ToolServices.Log.LogInfo("Report saved: " + path);
                return path;
            }
            catch (Exception ex)
            {
                lastError = (ex is DllNotFoundException || ex is EntryPointNotFoundException || ex is TypeInitializationException ? "deflate: " : "") + ex.Message;
                ToolServices.Log.LogWarning("Report failed: " + ex);
                try { File.Delete(path); } catch { }
                return null;
            }
        }

        private static void AddText(ZipArchive zip, string name, Action<TextWriter> write)
        {
            ZipArchiveEntry entry = zip.CreateEntry(name, level);
            using (var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false))) write(writer);
        }

        // Copies a file that the game may still be writing (shared read), keeping only its tail when large.
        private static void AddFile(ZipArchive zip, string name, string path, long maxBytes)
        {
            if (!File.Exists(path)) return;
            try
            {
                using (var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (source.Length > maxBytes) source.Seek(source.Length - maxBytes, SeekOrigin.Begin);
                    ZipArchiveEntry entry = zip.CreateEntry(name, level);
                    using (Stream target = entry.Open()) source.CopyTo(target);
                }
            }
            catch (Exception ex) { AddText(zip, name + ".txt", w => w.WriteLine("Could not copy " + path + ": " + ex.Message)); }
        }

        private static void WriteReport(TextWriter w)
        {
            w.WriteLine("Valheim Performance Monitor " + Plugin.ToolVersion + " report, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
            w.WriteLine();
            w.WriteLine("Game");
            Line(w, "Valheim", Safe(() => global::Version.GetVersionString(false)));
            Line(w, "Unity", Application.unityVersion);
            Line(w, "BepInEx", Safe(() => typeof(BaseUnityPlugin).Assembly.GetName().Version.ToString()));
            Line(w, "World", ZNet.instance == null ? "none loaded" : ZNet.instance.IsServer() ? (ZNet.instance.IsDedicated() ? "dedicated server" : "hosting") : "joined a server");
            w.WriteLine();
            w.WriteLine("Hardware");
            Line(w, "OS", SystemInfo.operatingSystem);
            Line(w, "CPU", SystemInfo.processorType + ", " + SystemInfo.processorCount + " threads");
            Line(w, "Memory", SystemInfo.systemMemorySize + " MB");
            Line(w, "GPU", SystemInfo.graphicsDeviceName + ", " + SystemInfo.graphicsMemorySize + " MB, " + SystemInfo.graphicsDeviceType);
            w.WriteLine();
            w.WriteLine("Settings");
            Line(w, "Screen", Screen.width + "x" + Screen.height + ", " + Screen.fullScreenMode);
            Line(w, "Quality level", QualitySettings.GetQualityLevel().ToString(System.Globalization.CultureInfo.InvariantCulture));
            Line(w, "VSync", QualitySettings.vSyncCount.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Line(w, "Frame cap", Application.targetFrameRate <= 0 ? "none" : Application.targetFrameRate.ToString(System.Globalization.CultureInfo.InvariantCulture));
            w.WriteLine();
            var plugins = Chainloader.PluginInfos.Values.OrderBy(p => p.Metadata.Name, StringComparer.OrdinalIgnoreCase).ToList();
            w.WriteLine("Mods (" + plugins.Count + ")");
            foreach (PluginInfo p in plugins) w.WriteLine("  " + p.Metadata.Name + " " + p.Metadata.Version + "  (" + p.Metadata.GUID + ")");
            foreach (VpmTool tool in VpmApi.Tools)
            {
                if (tool.Id == "report") continue;
                w.WriteLine();
                w.WriteLine(tool.Label);
                string page;
                try { page = tool.PageText(); } catch (Exception ex) { page = "(page failed: " + ex.Message + ")"; }
                foreach (string line in (page ?? "").Split('\n')) w.WriteLine("  " + line.TrimEnd('\r'));
            }
        }

        private static void Line(TextWriter w, string label, string value) { w.WriteLine("  " + label + ": " + value); }

        private static string Safe(Func<string> get) { try { return get(); } catch (Exception ex) { return "(" + ex.Message + ")"; } }
    }
}
