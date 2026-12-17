using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using ValheimPerformanceMonitor.Api;
using ValheimPerformanceMonitor.Core;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ValheimPerformanceMonitor.Tools
{
    // Freezes of 2 seconds or more, with what the game was doing when it froze. A watchdog thread
    // writes a log line while a freeze is still going (after 5 seconds), so even a freeze that ends in
    // a crash leaves a trace. Stalls with no player in the world (startup, menus, world load, respawn)
    // or in a loading screen are expected: they are kept apart as loading stalls (the Load times tool
    // owns those durations) and logged as info, not warnings.
    internal sealed class StallsTool : VpmTool
    {
        private StallTracker Tracker { get { return GameHooks.Stalls; } }
        private Thread watchdog;
        private volatile bool running;
        private bool focused = true;
        private string lastSaved = "";

        public override string Id { get { return "stalls"; } }
        public override string Label { get { return "Freezes"; } }
        public override string Description { get { return "Freezes of 2 seconds or more and what the game was doing at the time."; } }
        public override VpmPresets DefaultIn { get { return VpmPresets.All; } }
        public override bool WantsTick { get { return true; } }

        public override IList<VpmAction> Actions
        {
            get
            {
                return new[]
                {
                    new VpmAction("Save list", () => Save(), () => Tracker.Count > 0),
                    new VpmAction("Clear", () => { Tracker.Clear(); lastSaved = ""; })
                };
            }
        }

        private static double Now { get { return GameHooks.SinceStart(Stopwatch.GetTimestamp()); } }

        internal void Start()
        {
            if (running) return;
            running = true;
            SceneManager.activeSceneChanged += SceneChanged;
            Tracker.SetScene(SceneManager.GetActiveScene().name);
            watchdog = new Thread(Watch) { IsBackground = true, Name = "VPM freeze watchdog", Priority = System.Threading.ThreadPriority.AboveNormal };
            watchdog.Start();
        }

        internal void Stop()
        {
            running = false;
            SceneManager.activeSceneChanged -= SceneChanged;
            // Wake the sleeping watchdog so a quick restart cannot leave two running.
            if (watchdog != null) { try { watchdog.Interrupt(); } catch { } watchdog = null; }
        }

        private void SceneChanged(Scene from, Scene to) { Tracker.SetScene(to.name); }

        private void Watch()
        {
            while (running)
            {
                try
                {
                    Thread.Sleep(250);
                    string what;
                    double frozen = Tracker.Check(Now, out what);
                    if (double.IsNaN(frozen)) continue;
                    string line = "The game has been frozen for " + ToolServices.F(frozen, 0) + " s" + (string.IsNullOrEmpty(what) ? "" : " during " + what) + ".";
                    if (Tracker.Loading) ToolServices.Log.LogInfo("Loading: " + line);
                    else ToolServices.Log.LogWarning(line);
                }
                catch (ThreadInterruptedException) { return; }
                catch { }
            }
        }

        public override void Tick()
        {
            // Time spent unfocused or minimised is not a freeze.
            bool nowFocused = Application.isFocused;
            if (nowFocused != focused) { focused = nowFocused; Tracker.Reset(); }
            if (!focused) return;
            Tracker.SetLoading(Player.m_localPlayer == null || (ZNetScene.instance != null && ToolServices.InLoadingScreen(ZNetScene.instance)));
            Stall ended = Tracker.Beat(Now);
            if (ended == null) return;
            string line = ToolServices.F(ended.Seconds, 1) + " s" + Where(ended) + ".";
            if (ended.Loading) ToolServices.Log.LogInfo("Loading stall: " + line);
            else ToolServices.Log.LogWarning("Freeze: " + line);
        }

        private static string Where(Stall s)
        {
            string text = string.IsNullOrEmpty(s.Activity) ? "" : " during " + s.Activity;
            if (!string.IsNullOrEmpty(s.Scene)) text += " (" + s.Scene + " scene)";
            return text;
        }

        public override string PageText()
        {
            List<Stall> stalls = Tracker.InPlay();
            List<Stall> loading = Tracker.Stalls().FindAll(s => s.Loading);
            var text = new StringBuilder();
            if (stalls.Count == 0) text.Append("No freezes of ").Append(ToolServices.F(Tracker.ThresholdSeconds, 0)).Append(" s or more in play this session.\n");
            else
            {
                text.Append(ToolServices.Plural(stalls.Count, "freeze", "freezes")).Append(" in play this session, ").Append(ToolServices.F(stalls.Sum(s => s.Seconds), 1)).Append(" s in all. Longest:\n");
                ToolServices.AppendTop(text, stalls.OrderByDescending(s => s.Seconds).ToList(), 4, s => ToolServices.F(s.Seconds, 1) + " s at " + Clock(s.StartSeconds) + Where(s));
            }
            if (loading.Count > 0)
                text.Append("Loading stalls (startup, menus, world loads and loading screens): ").Append(loading.Count).Append(", longest ").Append(ToolServices.F(loading.Max(s => s.Seconds), 1)).Append(" s.\n");
            if (Tracker.Dropped > 0) text.Append("List full: ").Append(Tracker.Dropped).Append(" more not kept.\n");
            text.Append("Watchdog: ").Append(running ? "on (logs a warning while a freeze passes 5 s)" : "off");
            if (lastSaved.Length > 0) text.Append("\nSaved: ").Append(lastSaved);
            return text.ToString();
        }

        // Seconds since launch as "12 min 5 s after launch" (m:ss read like a clock time).
        private static string Clock(double seconds)
        {
            int s = (int)seconds;
            var c = System.Globalization.CultureInfo.InvariantCulture;
            return (s >= 60 ? (s / 60).ToString(c) + " min " : "") + (s % 60).ToString(c) + " s after launch";
        }

        internal string Summary()
        {
            List<Stall> stalls = Tracker.InPlay();
            return stalls.Count == 0 ? "no freezes in play" : ToolServices.Plural(stalls.Count, "freeze", "freezes") + ", longest " + ToolServices.F(stalls.Max(s => s.Seconds), 1) + " s";
        }

        private static void WriteCsv(System.IO.TextWriter w, IEnumerable<Stall> stalls)
        {
            w.WriteLine("start_seconds,seconds,activity,scene,loading");
            foreach (Stall s in stalls) w.WriteLine(ToolServices.Cell(s.StartSeconds) + "," + ToolServices.Cell(s.Seconds) + "," + ToolServices.Csv(s.Activity) + "," + ToolServices.Csv(s.Scene) + "," + (s.Loading ? "1" : "0"));
        }

        internal void WriteSession(System.IO.TextWriter w) { WriteCsv(w, Tracker.Stalls()); }

        internal string Save()
        {
            string path = System.IO.Path.Combine(ToolServices.Folder("freezes"), "freezes-" + ToolServices.Stamp() + ".csv");
            ToolServices.WriteFile(path, WriteSession);
            lastSaved = System.IO.Path.GetFileName(path);
            return path;
        }

        public override VpmCollector CreateCollector(VpmRunContext context) { return new Collector(this); }

        private sealed class Collector : VpmCollector
        {
            private readonly StallsTool tool;
            private double start;
            public Collector(StallsTool tool) { this.tool = tool; }

            public override void Begin() { start = Now; }

            public override void Finish(VpmReport report)
            {
                // The run's last frame ends the last possible stall, so Beat has seen it.
                List<Stall> stalls = tool.Tracker.Since(start).FindAll(s => !s.Loading);
                report.Set("freezes", stalls.Count);
                if (stalls.Count == 0) return;
                Stall worst = stalls.OrderByDescending(s => s.Seconds).First();
                report.Set("longestSeconds", Math.Round(worst.Seconds, 2));
                report.AddLine("Freezes: " + stalls.Count + ", longest " + ToolServices.F(worst.Seconds, 1) + " s" + Where(worst) + ".");
                report.AddFinding(VpmSeverity.Warning, "The game froze " + ToolServices.Plural(stalls.Count, "time", "times") + " during the run, the longest for " + ToolServices.F(worst.Seconds, 1) + " s" + Where(worst) + ".");
                report.AddFile("freezes.csv", w => WriteCsv(w, stalls));
            }
        }
    }
}
