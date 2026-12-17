using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using HarmonyLib;
using ValheimPerformanceMonitor.Api;
using ValheimPerformanceMonitor.Core;
using UnityEngine;

namespace ValheimPerformanceMonitor.Tools
{
    // Counts the loaded objects by kind, overall and near the player: big bases, piles of dropped
    // items or crowds of creatures are a common cause of low frame rates.
    internal sealed class CensusTool : VpmTool
    {
        public const float NearMeters = 64;
        public const int CrowdLimit = 400;
        private static AccessTools.FieldRef<ZNetScene, Dictionary<ZDO, ZNetView>> instances;
        private static bool resolved;
        private Census last;
        private int lastZdos = -1;
        private DateTime countedAt;
        private string lastSaved = "";

        public override string Id { get { return "census"; } }
        public override string Label { get { return "Object census"; } }
        public override string Description { get { return "Counts loaded objects by kind, overall and within 64 m of you."; } }
        public override VpmPresets DefaultIn { get { return VpmPresets.StandardAndUp; } }

        public override IList<VpmAction> Actions
        {
            get
            {
                return new[]
                {
                    new VpmAction("Count now", () => Count(), () => ZNetScene.instance != null),
                    new VpmAction("Save list", () => Save(), () => last != null)
                };
            }
        }

        internal Census Count()
        {
            if (!resolved)
            {
                resolved = true;
                try { instances = AccessTools.FieldRefAccess<ZNetScene, Dictionary<ZDO, ZNetView>>("m_instances"); }
                catch (Exception ex) { ToolServices.Log.LogWarning("Object census unavailable: " + ex.Message); }
            }
            ZNetScene scene = ZNetScene.instance;
            if (scene == null || instances == null) return null;
            Dictionary<ZDO, ZNetView> map = instances(scene);
            if (map == null) return null;
            bool hasPlayer = Player.m_localPlayer != null;
            Vector3 at = hasPlayer ? Player.m_localPlayer.transform.position : Vector3.zero;
            float near2 = NearMeters * NearMeters;
            var census = new Census();
            var names = new Dictionary<int, string>();
            foreach (KeyValuePair<ZDO, ZNetView> pair in map)
            {
                ZDO zdo = pair.Key;
                string name = null;
                if (zdo != null)
                {
                    int hash = zdo.GetPrefab();
                    if (!names.TryGetValue(hash, out name))
                    {
                        GameObject prefab = scene.GetPrefab(hash);
                        name = prefab != null ? prefab.name : null;
                        names[hash] = name;
                    }
                }
                if (name == null)
                {
                    ZNetView view = pair.Value;
                    name = view != null ? Census.PrefabName(view.gameObject.name) : "(unknown)";
                }
                bool near = hasPlayer && zdo != null && (zdo.GetPosition() - at).sqrMagnitude <= near2;
                census.Add(name, near);
            }
            last = census;
            try { lastZdos = ZDOMan.instance != null ? ZDOMan.instance.NrOfObjects() : -1; } catch { lastZdos = -1; }
            countedAt = DateTime.Now;
            return census;
        }

        public override string PageText()
        {
            if (last == null) return ZNetScene.instance == null ? "Load a world, then press Count now." : "Press Count now to count the objects around you.";
            var text = new StringBuilder();
            text.Append(ToolServices.N(last.Total)).Append(" loaded objects of ").Append(last.Kinds).Append(" kinds, ").Append(ToolServices.N(last.NearTotal))
                .Append(" within ").Append((int)NearMeters).Append(" m");
            if (lastZdos >= 0) text.Append("  ·  ").Append(ToolServices.N(lastZdos)).Append(" in the world data");
            text.Append(" (counted ").Append(countedAt.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)).Append(").\n");
            text.Append("Most near you:\n");
            ToolServices.AppendTop(text, last.TopNear(5), 5, r => r.Name + "  ·  " + r.Near + " near, " + r.Count + " loaded");
            if (lastSaved.Length > 0) text.Append("Saved: ").Append(lastSaved);
            return text.ToString().TrimEnd();
        }

        internal string Summary()
        {
            if (last == null) Count();
            if (last == null) return "no world loaded";
            return ToolServices.N(last.Total) + " objects, " + ToolServices.N(last.NearTotal) + " within " + (int)NearMeters + " m; most near: "
                + string.Join(", ", last.TopNear(3).Select(r => r.Name + " " + r.Near).ToArray());
        }

        private static void WriteCsv(System.IO.TextWriter w, Census census)
        {
            w.WriteLine("prefab,loaded,near");
            foreach (CensusRow r in census.All()) w.WriteLine(ToolServices.Csv(r.Name) + "," + r.Count + "," + r.Near);
        }

        internal string Save()
        {
            if (last == null && Count() == null) return null;
            string path = System.IO.Path.Combine(ToolServices.Folder("census"), "census-" + ToolServices.Stamp() + ".csv");
            Census census = last;
            ToolServices.WriteFile(path, w => WriteCsv(w, census));
            lastSaved = System.IO.Path.GetFileName(path);
            return path;
        }

        public override VpmCollector CreateCollector(VpmRunContext context) { return new Collector(this); }

        // Counts once at the end of the run (where the player stopped).
        private sealed class Collector : VpmCollector
        {
            private readonly CensusTool tool;
            public Collector(CensusTool tool) { this.tool = tool; }

            public override void Finish(VpmReport report)
            {
                Census census = tool.Count();
                if (census == null) { report.Set("state", "no world"); return; }
                report.Set("objects", census.Total);
                report.Set("near", census.NearTotal);
                report.Set("kinds", census.Kinds);
                if (tool.lastZdos >= 0) report.Set("worldObjects", tool.lastZdos);
                List<CensusRow> top = census.TopNear(3);
                report.AddLine("Objects: " + census.Total + " loaded, " + census.NearTotal + " within " + (int)NearMeters + " m at the end of the run"
                    + (top.Count > 0 ? "; most near: " + string.Join(", ", top.Select(r => r.Name + " " + r.Near).ToArray()) : "") + ".");
                foreach (CensusRow r in census.TopNear(3).Where(r => r.Near > CrowdLimit))
                    report.AddFinding(VpmSeverity.Notice, r.Near + " " + r.Name + " objects are within " + (int)NearMeters + " m. Large piles of one kind of object (build pieces, dropped items, creatures) slow every frame; clearing or spreading them out helps.");
                report.AddFile("census.csv", w => WriteCsv(w, census));
            }
        }
    }
}
