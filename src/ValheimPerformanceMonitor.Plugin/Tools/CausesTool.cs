using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ValheimPerformanceMonitor.Api;
using ValheimPerformanceMonitor.Core;
using UnityEngine;

namespace ValheimPerformanceMonitor.Tools
{
    // Names what happened in each hitch's frame: a new zone spawning, a location or dungeon being
    // built, a world or character save, a burst of objects being created or an asset bundle loading.
    internal sealed class CausesTool : VpmTool
    {
        private static readonly Dictionary<string, string> Advice = new Dictionary<string, string>
        {
            { "zone_spawn", "New ground loading in as you move. Expected when exploring; a faster drive or fewer world-generation mods helps." },
            { "location_spawn", "Locations (ruins, camps, dungeon entrances) being placed. Mods that add many locations make this worse." },
            { "dungeon_generate", "A dungeon being built. Mods that add dungeon rooms make this slower." },
            { "world_save", "The world saving. Raise the save interval or move the save folder to a faster drive." },
            { "profile_save", "Your character saving. Large inventories or mods storing data on the character make it slower." },
            { "objects_created", "Many objects appearing at once (bases, items, creatures coming into range)." },
            { "asset_bundle_load", "A mod loading assets during play instead of at startup." },
            { "explicit_gc", "Code forcing a full garbage collection (GC.Collect). The Garbage collection tool names the mod that called it." }
        };
        private List<CauseTotal> lastTotals = new List<CauseTotal>();
        private int lastHitches;

        public override string Id { get { return "causes"; } }
        public override string Label { get { return "Hitch causes"; } }
        public override string Description { get { return "Names what the game was doing in each hitch: spawning zones, saving, loading assets."; } }
        public override VpmPresets DefaultIn { get { return VpmPresets.StandardAndUp; } }

        public override string PageText()
        {
            var text = new StringBuilder();
            text.Append("Labels each hitch in hitches.csv with the game events in its frame. Hooks installed: ").Append(GameHooks.Installed.Count);
            if (GameHooks.Missing.Count > 0) text.Append(", not found in this game version: ").Append(string.Join(", ", GameHooks.Missing.Select(m => m.Split(':')[0]).Take(4).ToArray())).Append(GameHooks.Missing.Count > 4 ? " and " + (GameHooks.Missing.Count - 4) + " more" : "");
            text.Append(".\n");
            if (lastTotals.Count == 0) text.Append("No run with this tool yet.");
            else
            {
                text.Append("Last run, ").Append(ToolServices.Plural(lastHitches, "hitch", "hitches")).Append(":\n");
                ToolServices.AppendTop(text, lastTotals, 5, t => t.Cause + "  ·  " + ToolServices.Plural(t.Hitches, "hitch", "hitches") + ", " + ToolServices.Plural(t.Events, "event", "events") + ", " + ToolServices.F(t.ExcessMs, 0) + " ms lost");
            }
            return text.ToString().TrimEnd();
        }

        internal string Summary()
        {
            if (lastTotals.Count == 0) return "no run yet";
            return string.Join(", ", lastTotals.Take(3).Select(t => t.Cause + " in " + ToolServices.Plural(t.Hitches, "hitch", "hitches")).ToArray());
        }

        public override VpmCollector CreateCollector(VpmRunContext context) { return new Collector(this, context.FrameCapacity); }

        private sealed class Collector : VpmCollector, IHitchLabels
        {
            private readonly CausesTool tool;
            private readonly int[] gameFrames;
            private int count;
            private readonly CauseLabeler labeler = new CauseLabeler(GameHooks.Names);
            private List<Hitch> hitches;
            private bool built;

            public Collector(CausesTool tool, int capacity) { this.tool = tool; gameFrames = new int[capacity]; }

            public override void Begin()
            {
                GameHooks.Events.Clear();
                count = 0;
                GameHooks.Recording = true;
            }

            public override void OnFrame(int index, double ms)
            {
                if (index < 0 || index >= gameFrames.Length) return;
                gameFrames[index] = Time.frameCount;
                if (index >= count) count = index + 1;
            }

            private void Build()
            {
                if (built) return;
                built = true;
                GameHooks.Recording = false;
                labeler.Build(gameFrames, count, GameHooks.Events);
            }

            public void SetHitches(List<Hitch> list) { hitches = list; Build(); }
            public string Labels(int frameIndex) { Build(); return labeler.Labels(frameIndex); }

            public override void Finish(VpmReport report)
            {
                Build();
                List<Hitch> list = hitches ?? new List<Hitch>();
                List<CauseTotal> totals = labeler.Totals(list);
                tool.lastTotals = totals;
                tool.lastHitches = list.Count;
                int labelled = list.Count(h => labeler.Has(h.FrameIndex));
                report.Set("events", GameHooks.Events.Count);
                report.Set("hitchesWithCause", labelled);
                if (GameHooks.Events.Overflowed) report.AddFlag("cause_events_overflow");
                var causes = new Dictionary<string, object>();
                foreach (CauseTotal t in totals) causes[t.Cause] = new Dictionary<string, object> { { "events", t.Events }, { "hitches", t.Hitches }, { "excessMs", Math.Round(t.ExcessMs, 1) } };
                report.Set("causes", causes);
                string[] topCauses = totals.Where(t => t.Hitches > 0).Take(3).Select(t => t.Cause + " " + t.Hitches).ToArray();
                if (list.Count > 0)
                    report.AddLine("Hitch causes: " + labelled + " of " + ToolServices.Plural(list.Count, "hitch", "hitches") + " had a game event in their frame"
                        + (topCauses.Length > 0 ? "; " + string.Join(", ", topCauses) : "") + ".");
                CauseTotal top = totals.Where(t => t.Hitches > 0).OrderByDescending(t => t.Hitches).FirstOrDefault();
                if (top != null && list.Count >= 4 && top.Hitches > list.Count * 0.25)
                {
                    string advice;
                    Advice.TryGetValue(top.Cause, out advice);
                    report.AddFinding(VpmSeverity.Notice, top.Hitches + " of " + list.Count + " hitches came with " + top.Cause.Replace('_', ' ') + ". " + (advice ?? ""));
                }
                var events = GameHooks.Events;
                int n = events.Count;
                if (n == 0) return;
                var frameOf = new Dictionary<int, int>(count);
                for (int i = 0; i < count; i++) frameOf[gameFrames[i]] = i;
                var rows = new string[n];
                for (int e = 0; e < n; e++)
                {
                    int index;
                    int code = events.Code(e);
                    string name = code >= 0 && code < GameHooks.Names.Length ? GameHooks.Names[code] : code.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    rows[e] = events.Frame(e) + "," + (frameOf.TryGetValue(events.Frame(e) + 1, out index) ? index.ToString(System.Globalization.CultureInfo.InvariantCulture) : "") + "," + name + "," + events.Value(e);
                }
                report.AddFile("events.csv", w =>
                {
                    w.WriteLine("game_frame,run_frame,event,value");
                    foreach (string row in rows) w.WriteLine(row);
                });
            }

            public override void Dispose() { GameHooks.Recording = false; }
        }
    }
}
