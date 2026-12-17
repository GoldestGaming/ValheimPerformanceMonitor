using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using ValheimPerformanceMonitor.Api;
using ValheimPerformanceMonitor.Core;
using UnityEngine;

namespace ValheimPerformanceMonitor.Tools
{
    // Keys that more than one mod reacts to. One press runs every action bound to it, so a shared key
    // can start another mod's feature (or change its settings) without the player noticing.
    internal sealed class KeysTool : VpmTool
    {
        internal const string OwnName = "Valheim Performance Monitor";
        internal static KeysTool Instance;
        // Appended to the overlay's key line; empty when no VPM key is shared with another mod.
        internal static string OverlayNote = "";

        private List<KeyClash> clashes;
        private int settings, mods;
        private DateTime scannedAt;
        private double scanMs;
        private float scanAt = -1;
        private bool warned;
        private string lastSaved = "";

        public KeysTool() { Instance = this; }

        public override string Id { get { return "keys"; } }
        public override string Label { get { return "Hotkeys"; } }
        public override string Description { get { return "Keys that more than one mod uses; one press runs every action bound to it."; } }
        public override VpmPresets DefaultIn { get { return VpmPresets.All; } }
        // Waits a few seconds after start so mods that bind keys late are seen, then scans once.
        public override bool WantsTick { get { return clashes == null; } }

        public override IList<VpmAction> Actions
        {
            get
            {
                return new[]
                {
                    new VpmAction("Scan now", Scan),
                    new VpmAction("Save list", () => Save())
                };
            }
        }

        public override void Tick()
        {
            if (scanAt < 0) scanAt = Time.realtimeSinceStartup + 5f;
            if (Time.realtimeSinceStartup >= scanAt) Scan();
        }

        // Called when one of VPM's own keys changes.
        internal void Stale() { if (clashes != null) Scan(); }

        private static IEnumerable<KeyBinding> Bindings(out int mods)
        {
            var list = new List<KeyBinding>();
            mods = 0;
            foreach (PluginInfo info in Chainloader.PluginInfos.Values)
            {
                BaseUnityPlugin plugin = info.Instance;
                if (plugin == null || plugin.Config == null) continue;
                bool any = false;
                foreach (KeyValuePair<ConfigDefinition, ConfigEntryBase> pair in plugin.Config)
                {
                    ConfigEntryBase entry = pair.Value;
                    if (entry == null) continue;
                    string setting = pair.Key.Section + " / " + pair.Key.Key;
                    try
                    {
                        if (entry.SettingType == typeof(KeyCode))
                        {
                            list.Add(new KeyBinding(info.Metadata.Name, setting, ((KeyCode)entry.BoxedValue).ToString(), null, true));
                            any = true;
                        }
                        else if (entry.SettingType == typeof(KeyboardShortcut))
                        {
                            var shortcut = (KeyboardShortcut)entry.BoxedValue;
                            list.Add(new KeyBinding(info.Metadata.Name, setting, shortcut.MainKey.ToString(), shortcut.Modifiers.Select(m => m.ToString()).ToArray(), false));
                            any = true;
                        }
                    }
                    catch { }
                }
                if (any) mods++;
            }
            return list;
        }

        internal void Scan()
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            int modCount;
            List<KeyBinding> bindings = Bindings(out modCount).ToList();
            clashes = KeyClashes.Find(bindings, OwnName);
            settings = bindings.Count(KeyClashes.Bound);
            mods = modCount;
            scannedAt = DateTime.Now;
            scanMs = watch.Elapsed.TotalMilliseconds;
            List<KeyClash> own = clashes.Where(c => c.Involves(OwnName)).ToList();
            OverlayNote = own.Count == 0 ? "" : "\nKeys shared with other mods: " + string.Join(", ", own.Select(c => c.Combo + " (" + ToolServices.Plural(c.Owners.Length - 1, "mod", "mods") + ")").ToArray());
            if (ToolServices.Host != null) ToolServices.Host.HotkeysScanned();
            if (own.Count > 0 && !warned)
            {
                warned = true;
                foreach (KeyClash c in own)
                    ToolServices.Log.LogWarning("Key " + c.Combo + " (" + OwnSetting(c) + ") is also used by " + string.Join(", ", Others(c)) + ". One press runs " + (c.Owners.Length == 2 ? "both" : "all " + c.Owners.Length) + "; set another key under Settings > Controls in the VPM menu.");
            }
        }

        private static string[] Others(KeyClash c) { return c.Owners.Where(o => o != OwnName).ToArray(); }

        private static string OwnSetting(KeyClash c)
        {
            return string.Join(", ", c.Bindings.Where(b => b.Owner == OwnName).Select(b => b.Setting.Substring(b.Setting.LastIndexOf('/') + 1).Trim()).ToArray());
        }

        public override string PageText()
        {
            if (clashes == null) return "Not scanned yet (the scan runs a few seconds after start). Press Scan now.";
            var text = new StringBuilder();
            List<KeyClash> own = clashes.Where(c => c.Involves(OwnName)).ToList();
            text.Append(ToolServices.Plural(clashes.Count, "key is", "keys are")).Append(" used by more than one mod (").Append(ToolServices.Plural(settings, "key setting", "key settings"))
                .Append(" in ").Append(ToolServices.Plural(mods, "mod", "mods")).Append(", scanned ").Append(scannedAt.ToString("HH:mm", CultureInfo.InvariantCulture)).Append(", ").Append(ToolServices.F(scanMs, 0)).Append(" ms).\n");
            if (own.Count > 0)
            {
                text.Append("VPM's keys:\n");
                foreach (KeyClash c in own) text.Append("  ").Append(c.Combo).Append(" ").Append(OwnSetting(c)).Append("  ·  also ").Append(ToolServices.Names(Others(c))).Append('\n');
                text.Append("Change them under Settings > Controls in the VPM menu.\n");
            }
            else text.Append("VPM's keys are not used by any other mod.\n");
            List<KeyClash> rest = clashes.Where(c => !c.Involves(OwnName)).ToList();
            if (rest.Count > 0)
            {
                text.Append("Other shared keys:\n");
                ToolServices.AppendTop(text, rest, 3, c => c.Combo + "  ·  " + ToolServices.Names(c.Owners));
            }
            text.Append("Only keys in loaded mods' BepInEx configs are seen; Shift, Ctrl and Alt set alone are left out.\n");
            if (lastSaved.Length > 0) text.Append("Saved: ").Append(lastSaved);
            return text.ToString().TrimEnd();
        }

        internal void WriteCsv(System.IO.TextWriter w)
        {
            if (clashes == null) Scan();
            w.WriteLine("key,mod,setting,mods_sharing");
            foreach (KeyClash c in clashes)
                foreach (KeyBinding b in c.Bindings)
                    w.WriteLine(ToolServices.Csv(c.Combo) + "," + ToolServices.Csv(b.Owner) + "," + ToolServices.Csv(b.Setting) + "," + c.Owners.Length);
        }

        internal string Save()
        {
            Scan();
            string path = System.IO.Path.Combine(ToolServices.Folder("keys"), "keys-" + ToolServices.Stamp() + ".csv");
            ToolServices.WriteFile(path, WriteCsv);
            lastSaved = System.IO.Path.GetFileName(path);
            return path;
        }

        public override VpmCollector CreateCollector(VpmRunContext context) { return new Collector(this); }

        private sealed class Collector : VpmCollector
        {
            private readonly KeysTool tool;
            public Collector(KeysTool tool) { this.tool = tool; }

            public override void Finish(VpmReport report)
            {
                tool.Scan();
                List<KeyClash> own = tool.clashes.Where(c => c.Involves(OwnName)).ToList();
                report.Set("sharedKeys", tool.clashes.Count);
                report.Set("vpmKeysShared", own.Select(c => c.Combo).ToArray());
                if (tool.clashes.Count > 0) report.AddFile("keys.csv", tool.WriteCsv);
                if (own.Count == 0) return;
                report.AddLine("Hotkeys: " + string.Join("; ", own.Select(c => c.Combo + " also used by " + string.Join(", ", Others(c))).ToArray()) + ".");
                report.AddFinding(VpmSeverity.Notice, "VPM's " + string.Join(", ", own.Select(c => c.Combo).ToArray()) + (own.Count == 1 ? " key is" : " keys are") + " also bound in "
                    + ToolServices.Names(own.SelectMany(Others).Distinct().ToList()) + ". Starting a run with a shared key also runs those mods' actions, which can change what the run measures; start runs from the menu or set other keys.");
            }
        }
    }
}
