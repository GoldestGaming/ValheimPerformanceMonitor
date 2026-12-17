using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using ValheimPerformanceMonitor.Api;
using ValheimPerformanceMonitor.Core;

namespace ValheimPerformanceMonitor.Tools
{
    // How long the game took to start: each plugin's load (timed by the VPM preloader), the game's
    // own startup steps, asset bundles loaded during startup and every world load since.
    internal sealed class LoadTimesTool : VpmTool
    {
        private sealed class WorldLoad { public string Kind; public double Seconds; public DateTime When; }

        private List<PluginLoad> plugins;
        private double chainloaderMs = double.NaN;
        private bool chainloaderComplete, preloaderFound;
        private readonly List<WorldLoad> worldLoads = new List<WorldLoad>();
        private long seenLoadStart;
        private bool autoSaved;
        private string lastSaved = "";

        public override string Id { get { return "loadTimes"; } }
        public override string Label { get { return "Load times"; } }
        public override string Description { get { return "How long startup and world loads took, and which mods loaded slowest."; } }
        public override bool HasCollector { get { return false; } }
        public override bool WantsTick { get { return true; } }

        public override IList<VpmAction> Actions
        {
            get
            {
                return new[]
                {
                    new VpmAction("Save report", () => Save()),
                    new VpmAction("Open folder", () => ToolServices.OpenFolder(ToolServices.Folder("load-times")))
                };
            }
        }

        public override void Tick()
        {
            long start = GameHooks.WorldLoadStartTicks;
            if (start == 0 || start == seenLoadStart) return;
            if (Player.m_localPlayer == null || ZNetScene.instance == null || ToolServices.InLoadingScreen(ZNetScene.instance)) return;
            if (Hud.instance != null && Hud.instance.m_loadingScreen != null && Hud.instance.m_loadingScreen.alpha > 0.01f) return;
            seenLoadStart = start;
            double seconds = (Stopwatch.GetTimestamp() - start) / (double)Stopwatch.Frequency;
            if (worldLoads.Count >= 50) worldLoads.RemoveAt(0);
            worldLoads.Add(new WorldLoad { Kind = GameHooks.WorldLoadKind, Seconds = seconds, When = DateTime.Now });
            GameHooks.StartupOver = true;
            ToolServices.Log.LogInfo("World " + (GameHooks.WorldLoadKind == "join" ? "join" : "load") + " took " + ToolServices.F(seconds, 1) + " s.");
            if (!autoSaved) { autoSaved = true; Save(); }
        }

        private void ReadPreloader()
        {
            if (plugins != null && chainloaderComplete) return;
            // Keys must match LoadTimePatcher.DataKey and StartKey in the preloader assembly, which this one cannot reference.
            var lines = AppDomain.CurrentDomain.GetData("VPM.LoadTimeLog") as List<string>;
            object startData = AppDomain.CurrentDomain.GetData("VPM.LoadTimeStart");
            preloaderFound = lines != null && startData is long;
            if (!preloaderFound) { plugins = new List<PluginLoad>(); return; }
            List<string> copy;
            lock (lines) copy = new List<string>(lines);
            plugins = LoadProfile.ParsePlugins(copy, Stopwatch.Frequency, (long)startData, out chainloaderMs, out chainloaderComplete);
        }

        private PhaseTime MainMenu()
        {
            return GameHooks.Phases.FirstOrDefault(p => p.Name.StartsWith("Main menu: FejdStartup.Start", StringComparison.Ordinal));
        }

        public override string PageText()
        {
            ReadPreloader();
            var text = new StringBuilder();
            PhaseTime menu = MainMenu();
            if (menu != null) text.Append("Startup: ").Append(ToolServices.F(menu.AtSeconds + menu.Ms / 1000, 1)).Append(" s from launch to the main menu.\n");
            if (!preloaderFound) text.Append("Plugin times need the VPM preloader in BepInEx/patchers (included in the download).\n");
            else
            {
                List<PluginLoad> timed = plugins.Where(p => !p.Skipped && !double.IsNaN(p.Ms)).OrderByDescending(p => p.Ms).ToList();
                text.Append("Plugins: ").Append(timed.Count).Append(" loaded");
                if (!double.IsNaN(chainloaderMs)) text.Append(" in ").Append(ToolServices.F(chainloaderMs / 1000, 1)).Append(" s");
                int skipped = plugins.Count(p => p.Skipped);
                if (skipped > 0) text.Append(", ").Append(skipped).Append(" skipped");
                text.Append(". Slowest:\n");
                ToolServices.AppendTop(text, timed, 5, p => p.Name + "  ·  " + ToolServices.F(p.Ms / 1000, 2) + " s");
            }
            List<PhaseTime> phases = GameHooks.Phases.OrderByDescending(p => p.Ms).Take(3).ToList();
            if (phases.Count > 0)
            {
                text.Append("Slowest game steps:\n");
                ToolServices.AppendTop(text, phases, 3, p => p.Name + "  ·  " + ToolServices.F(p.Ms / 1000, 2) + " s");
            }
            if (GameHooks.StartupBundles.Count > 0)
            {
                var byMod = BundlesByMod().Take(2).ToList();
                text.Append("Asset bundles at startup: ").Append(GameHooks.StartupBundles.Count).Append(" in ")
                    .Append(ToolServices.F(GameHooks.StartupBundles.Sum(b => b.Ms) / 1000, 1)).Append(" s; most: ")
                    .Append(string.Join(", ", byMod.Select(m => m.Key + " " + ToolServices.F(m.Value / 1000, 1) + " s").ToArray())).Append('\n');
            }
            if (worldLoads.Count == 0) text.Append("World load: not yet. Load a world to time it.\n");
            else
            {
                WorldLoad last = worldLoads[worldLoads.Count - 1];
                text.Append("World ").Append(last.Kind == "join" ? "join" : "load").Append(": ").Append(ToolServices.F(last.Seconds, 1)).Append(" s");
                if (worldLoads.Count > 1) text.Append(" (").Append(worldLoads.Count).Append(" loads, best ").Append(ToolServices.F(worldLoads.Min(w => w.Seconds), 1)).Append(" s)");
                text.Append('\n');
            }
            if (lastSaved.Length > 0) text.Append("Saved: ").Append(lastSaved);
            return text.ToString().TrimEnd();
        }

        private IEnumerable<KeyValuePair<string, double>> BundlesByMod()
        {
            return GameHooks.StartupBundles.GroupBy(b => b.Mod).Select(g => new KeyValuePair<string, double>(g.Key, g.Sum(b => b.Ms))).OrderByDescending(p => p.Value);
        }

        internal string Summary()
        {
            ReadPreloader();
            PhaseTime menu = MainMenu();
            string s = menu != null ? "startup " + ToolServices.F(menu.AtSeconds + menu.Ms / 1000, 1) + " s" : "startup not timed";
            if (worldLoads.Count > 0) s += ", last world load " + ToolServices.F(worldLoads[worldLoads.Count - 1].Seconds, 1) + " s";
            return s;
        }

        private void Save()
        {
            ReadPreloader();
            string folder = ToolServices.Folder("load-times");
            string stamp = ToolServices.Stamp();
            string txt = Path.Combine(folder, "load-times-" + stamp + ".txt");
            ToolServices.WriteFile(txt, w =>
            {
                w.WriteLine("Valheim Performance Monitor load times, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
                w.WriteLine();
                w.WriteLine(PageText());
                w.WriteLine();
                w.WriteLine("Game steps (seconds since launch, duration):");
                foreach (PhaseTime p in GameHooks.Phases.OrderBy(x => x.AtSeconds)) w.WriteLine("  " + ToolServices.F(p.AtSeconds, 2) + " s  " + p.Name + "  " + ToolServices.F(p.Ms, 1) + " ms");
                if (GameHooks.PhasesUnpaired > 0) w.WriteLine("  (" + GameHooks.PhasesUnpaired + " step ends had no recorded start; another mod skipped the timing prefix)");
                w.WriteLine();
                w.WriteLine("World loads:");
                foreach (WorldLoad l in worldLoads) w.WriteLine("  " + l.When.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + "  " + l.Kind + "  " + ToolServices.F(l.Seconds, 2) + " s");
                w.WriteLine();
                w.WriteLine("Asset bundle time at startup by mod:");
                foreach (var m in BundlesByMod()) w.WriteLine("  " + m.Key + "  " + ToolServices.F(m.Value, 0) + " ms");
                if (GameHooks.StartupBundlesDropped > 0) w.WriteLine("  (" + GameHooks.StartupBundlesDropped + " more loads not listed)");
                w.WriteLine("Bundles loaded before VPM started (by mods that load earlier) are not timed.");
                if (GameHooks.Missing.Count > 0) { w.WriteLine(); w.WriteLine("Hooks not installed: " + string.Join("; ", GameHooks.Missing.ToArray())); }
            });
            string csv = Path.Combine(folder, "load-times-" + stamp + ".csv");
            ToolServices.WriteFile(csv, w =>
            {
                w.WriteLine("kind,name,version,start_seconds,ms,detail");
                foreach (PluginLoad p in plugins)
                    w.WriteLine("plugin," + ToolServices.Csv(p.Name) + "," + ToolServices.Csv(p.Version) + "," + ToolServices.Cell(p.StartSeconds) + "," + ToolServices.Cell(p.Ms) + "," + (p.Skipped ? "skipped" : ""));
                foreach (PhaseTime p in GameHooks.Phases)
                    w.WriteLine("step," + ToolServices.Csv(p.Name) + ",," + ToolServices.Cell(p.AtSeconds) + "," + ToolServices.Cell(p.Ms) + ",");
                foreach (BundleLoad b in GameHooks.StartupBundles)
                    w.WriteLine("bundle," + ToolServices.Csv(b.File) + ",," + ToolServices.Cell(b.AtSeconds) + "," + ToolServices.Cell(b.Ms) + "," + ToolServices.Csv(b.Mod));
                foreach (WorldLoad l in worldLoads)
                    w.WriteLine("world," + l.Kind + ",,," + ToolServices.Cell(l.Seconds * 1000) + "," + l.When.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
            });
            lastSaved = "load-times-" + stamp + ".txt";
            ToolServices.Log.LogInfo("Load times saved: " + txt);
        }
    }
}
