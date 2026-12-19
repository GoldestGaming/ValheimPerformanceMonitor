using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using BepInEx.Logging;
using ValheimPerformanceMonitor.Api;

namespace ValheimPerformanceMonitor.Tools
{
    // Things the built-in tools share: the host plugin, a log source, the Tools output folder and formatting.
    internal static class ToolServices
    {
        internal static Plugin Host;
        internal static readonly ManualLogSource Log = Logger.CreateLogSource("VPM Tools");
        // Drawn from the plugin's OnGUI while not recording and the menu is closed.
        internal static event Action Gui;
        internal static bool HasGui { get { return Gui != null; } }

        internal static string Folder(string sub)
        {
            string path = Path.Combine(Path.Combine(Plugin.OutputRoot, "Tools"), sub);
            Directory.CreateDirectory(path);
            return path;
        }

        internal static string Stamp() { return DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture); }

        internal static string F(double value, int decimals)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return "n/a";
            return value.ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        }

        internal static string N(long value) { return value.ToString("N0", CultureInfo.InvariantCulture); }

        internal static string Mb(long bytes) { return F(bytes / 1048576.0, 1) + " MB"; }

        internal static string Csv(string value) { return CollectionSession.Csv(value ?? ""); }
        internal static string Cell(double value) { return CollectionSession.Cell(value); }

        // Short text for a page; long lists are cut with a count of what is left.
        internal static void AppendTop<T>(StringBuilder text, IList<T> items, int max, Func<T, string> line)
        {
            int shown = Math.Min(max, items.Count);
            for (int i = 0; i < shown; i++) text.Append("  ").Append(line(items[i])).Append('\n');
            if (items.Count > shown) text.Append("  and ").Append(items.Count - shown).Append(" more\n");
        }

        internal static void WriteFile(string path, Action<TextWriter> write)
        {
            using (var writer = new StreamWriter(path, false, new UTF8Encoding(false))) write(writer);
        }

        internal static void OpenFolder(string path)
        {
            try { System.Diagnostics.Process.Start("explorer.exe", "\"" + path + "\""); }
            catch (Exception ex) { Log.LogWarning("Could not open " + path + ": " + ex.Message); }
        }

        internal static bool Busy { get { return Host != null && Host.BenchmarkBusy; } }

        // ZNetScene.InLoadingScreen is private in the game; read once through Harmony.
        private static Func<ZNetScene, bool> inLoadingScreen;
        private static bool loadingLookupDone;
        internal static bool InLoadingScreen(ZNetScene scene)
        {
            if (!loadingLookupDone)
            {
                loadingLookupDone = true;
                try { inLoadingScreen = HarmonyLib.AccessTools.MethodDelegate<Func<ZNetScene, bool>>(HarmonyLib.AccessTools.Method(typeof(ZNetScene), "InLoadingScreen")); }
                catch (Exception ex) { Log.LogWarning("ZNetScene.InLoadingScreen not found: " + ex.Message); }
            }
            return inLoadingScreen != null && inLoadingScreen(scene);
        }

        internal static void DrawGui()
        {
            Action gui = Gui;
            if (gui == null) return;
            foreach (Action draw in gui.GetInvocationList())
            {
                try { draw(); }
                catch (Exception ex) { Gui -= (Action)draw; Log.LogWarning("A tool's on-screen drawing failed and was switched off: " + ex); }
            }
        }

        // Main-thread game frame number, used to stamp events.
        internal static int Frame { get { return UnityEngine.Time.frameCount; } }

        // When a run folder was made, as MM/dd HH:mm (its name is a time and an id).
        internal static string RunTime(string folder)
        {
            try { return Directory.GetCreationTime(folder).ToString("MM/dd HH:mm", CultureInfo.InvariantCulture); }
            catch { return Path.GetFileName(folder); }
        }

        // A few names for a page or a finding line: "a, b, c and 4 more". Files keep the full list.
        internal static string Names(IList<string> names, int max = 3)
        {
            if (names.Count <= max) return string.Join(", ", names.Take(max).ToArray());
            return string.Join(", ", names.Take(max).ToArray()) + " and " + (names.Count - max) + " more";
        }

        internal static string Plural(int count, string one, string many) { return count.ToString(CultureInfo.InvariantCulture) + " " + (count == 1 ? one : many); }
    }
}
