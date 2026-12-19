using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using ValheimPerformanceMonitor.Api;
using ValheimPerformanceMonitor.Core;
using UnityEngine;

namespace ValheimPerformanceMonitor.Tools
{
    // Mod impact: switches one mod's per-frame code off and on every few seconds while the player stands
    // still, and reports how much frame time the mod costs or saves. Unlike Diagnose, which times only the
    // code inside a mod's patches, this measures the whole effect on the frame, including work a mod saves
    // or adds in game code. Solo worlds only: switching a mod off on one side of a multiplayer game could
    // desync it.
    internal sealed class ModImpactTool : VpmTool
    {
        private const double FirstSettleSeconds = 3, SettleSeconds = 0.5, MeasureSeconds = 2.5;
        private const int MaxRejectedInARow = 6, TopCount = 10, Rows = 12;
        private const float MoveLimit = 0.5f, TurnLimit = 5f;
        // A world save finishes writing on another thread; windows this soon after one are not used.
        private const float AfterSaveSeconds = 10f;

        private enum State { Idle, Arming, Settle, Measure }

        private List<ImpactGate.ModPlan> plans;
        private readonly Dictionary<string, double> diagnoseMs = new Dictionary<string, double>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> results = new Dictionary<string, string>(StringComparer.Ordinal);
        private int selected;
        private string diagnoseFrom;

        private State state;
        private Queue<ImpactGate.ModPlan> pending;
        private ImpactGate.ModPlan current;
        private int batchSize, batchDone;
        private readonly List<ImpactWindow> windows = new List<ImpactWindow>();
        private int window, rejectedInARow, windowStartFrame, gateFailures, callsAtStart, callsInTest;
        private bool menuClosedForTest;
        private string bannerText = "";
        private float phaseEnd;
        private string rejectReason, message = "", lastFile;
        private Vector3 position;
        private Quaternion rotation;
        private readonly List<double> frameMs = new List<double>(512), mainMs = new List<double>(512);
        private bool timesHeld;
        private ImpactResult latest;
        private string csvPath;
        private GUIStyle bannerStyle;

        public override string Id { get { return "modimpact"; } }
        public override string Label { get { return "Mod impact"; } }
        public override string Description { get { return "Switches one mod off and on while you stand still and measures how much frame time it really costs or saves."; } }
        public override bool HasCollector { get { return false; } }
        public override bool WantsTick { get { return state != State.Idle; } }

        public override IList<VpmAction> Actions
        {
            get
            {
                Func<bool> idle = () => state == State.Idle;
                return new[]
                {
                    new VpmAction("< Previous", () => Move(-1), () => idle() && Plans().Count > 1),
                    new VpmAction("Next >", () => Move(1), () => idle() && Plans().Count > 1),
                    new VpmAction("Test this mod", () => StartTest(1), () => idle() && Selected() != null && Selected().Testable && CanStart() == null),
                    new VpmAction("Test top " + TopCount, () => StartTest(TopCount), () => idle() && Plans().Any(p => p.Testable) && CanStart() == null)
                };
            }
        }

        public override string Activity
        {
            get
            {
                if (state == State.Idle) return null;
                string who = current == null ? "" : current.Owner + (batchSize > 1 ? " (" + (batchDone + 1) + "/" + batchSize + ")" : "");
                if (state == State.Arming) return "preparing " + who;
                return who + ", pair " + (windows.Count(w => w.Rejected == null) / 2) + " of " + ImpactStats.MinPairs + "-" + ImpactStats.MaxPairs + ", mod " + (ImpactGate.Off ? "off" : "on");
            }
        }

        private List<ImpactGate.ModPlan> Plans()
        {
            if (plans == null) Rescan();
            return plans;
        }

        private ImpactGate.ModPlan Selected()
        {
            List<ImpactGate.ModPlan> list = Plans();
            return list.Count == 0 ? null : list[Math.Max(0, Math.Min(selected, list.Count - 1))];
        }

        private void Move(int step)
        {
            int n = Plans().Count;
            if (n > 0) selected = ((selected + step) % n + n) % n;
        }

        private void Rescan()
        {
            plans = new List<ImpactGate.ModPlan>();
            try
            {
                LoadDiagnose();
                plans = ImpactGate.Scan(Plugin.IsModAssembly)
                    .OrderByDescending(p => p.Testable)
                    .ThenByDescending(p => { double ms; return diagnoseMs.TryGetValue(p.Owner, out ms) ? ms : -1; })
                    .ThenByDescending(p => p.Gates.Count)
                    .ThenBy(p => p.Owner, StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch (Exception ex) { message = "Could not list mods: " + ex.Message; ToolServices.Log.LogWarning("Mod impact scan failed: " + ex); }
        }

        // The newest saved Diagnose run orders the list; without one, mods with the most switchable code go first.
        private void LoadDiagnose()
        {
            diagnoseMs.Clear();
            diagnoseFrom = null;
            foreach (SavedRun run in RunStorage.ListRuns(Plugin.OutputRoot, 60))
            {
                JObject collection = HistoryCompare.CollectionOf(run.Result);
                var mods = collection == null ? null : collection.SelectToken("diagnose.mods") as JArray;
                if (mods == null) continue;
                foreach (JToken mod in mods)
                {
                    string name = (string)mod["mod"];
                    if (name != null && !diagnoseMs.ContainsKey(name)) diagnoseMs[name] = (double?)mod["selfMsPerFrame"] ?? 0;
                }
                diagnoseFrom = ToolServices.RunTime(run.Directory);
                return;
            }
        }

        // Null when a test can start, otherwise why not.
        private string CanStart()
        {
            if (Player.m_localPlayer == null || ZNet.instance == null) return "Load into a world first.";
            if (!ZNet.instance.IsServer() || ZNet.instance.GetPeerConnections() > 0) return "Solo worlds only: switching a mod off while others are connected could desync the game.";
            if (ToolServices.Busy || VpmApi.IsRecording) return "Wait for the benchmark run to finish.";
            if (ToolServices.Host != null && ToolServices.Host.DiagnoseProbesActive) return "Wait for the Diagnose probes to be removed.";
            return null;
        }

        public override string PageText()
        {
            var text = new StringBuilder();
            if (state != State.Idle) return Activity + "\n\nOpen the VPM menu (or move) to stop the test.";
            text.Append("Switches one mod's per-frame code off and on every 3 seconds and measures the difference. Stand still in a busy spot (your base) and don't touch anything; the menu closes while it runs. About 40 s to 2 min per mod; ").Append(TopCount).Append(" mods take up to 15 min.\n");
            text.Append("While a mod is off its effects pause too (building support, damage and saving are always left on). Save your world before testing.\n");
            string why = CanStart();
            if (why != null) text.Append(why).Append('\n');
            if (QualitySettings.vSyncCount > 0 || Application.targetFrameRate > 0)
                text.Append("A frame cap or vsync is on, so FPS may not change; main-thread time still shows the cost.\n");
            if (message.Length > 0) text.Append(message).Append('\n');
            List<ImpactGate.ModPlan> list = Plans();
            if (list.Count == 0) { text.Append("\nNo mod code found that this test can switch."); return text.ToString(); }
            text.Append('\n').Append(diagnoseFrom != null ? "Ordered by the Diagnose run of " + diagnoseFrom : "Run a Diagnose collection to order this list by cost").Append(":\n");
            int sel = Math.Max(0, Math.Min(selected, list.Count - 1));
            int first = Math.Max(0, Math.Min(sel - Rows / 2, list.Count - Rows));
            for (int i = first; i < Math.Min(list.Count, first + Rows); i++)
            {
                ImpactGate.ModPlan p = list[i];
                text.Append(i == sel ? "> " : "   ").Append(p.Owner);
                double ms;
                if (diagnoseMs.TryGetValue(p.Owner, out ms)) text.Append("  ·  Diagnose ").Append(ToolServices.F(ms, 2)).Append(" ms");
                string result;
                if (results.TryGetValue(p.Owner, out result)) text.Append("  ·  ").Append(result);
                else if (!p.Testable) text.Append("  ·  ").Append(Untestable(p));
                text.Append('\n');
            }
            ImpactGate.ModPlan s = Selected();
            if (s != null)
            {
                text.Append('\n').Append(s.Owner).Append(": ").Append(ToolServices.Plural(s.Gates.Count, "method switched", "methods switched"));
                var left = new List<string>();
                if (s.Transpilers > 0) left.Add(ToolServices.Plural(s.Transpilers, "transpiler", "transpilers"));
                if (s.Coroutines > 0) left.Add(ToolServices.Plural(s.Coroutines, "coroutine", "coroutines"));
                if (s.NotSwitched > 0) left.Add(s.NotSwitched + " other");
                if (s.MonoModHooks) left.Add("MonoMod hooks");
                if (left.Count > 0) text.Append("; left running: ").Append(string.Join(", ", left.ToArray())).Append(" (compare History runs with and without the mod for those)");
                text.Append('\n');
            }
            if (lastFile != null) text.Append("Results: ").Append(lastFile);
            return text.ToString().TrimEnd('\n');
        }

        private static string Untestable(ImpactGate.ModPlan p)
        {
            if (p.Transpilers > 0) return "rewrites game code; compare History runs";
            if (p.MonoModHooks) return "uses MonoMod hooks; compare History runs";
            return "nothing per frame to switch";
        }

        private void StartTest(int count)
        {
            string why = CanStart();
            if (why != null) { message = why; return; }
            Rescan();
            List<ImpactGate.ModPlan> list = count == 1 ? new List<ImpactGate.ModPlan> { Selected() } : Plans().Where(p => p.Testable).Take(count).ToList();
            list = list.Where(p => p != null && p.Testable).ToList();
            if (list.Count == 0) { message = "Nothing to test."; return; }
            pending = new Queue<ImpactGate.ModPlan>(list);
            batchSize = list.Count;
            batchDone = 0;
            message = "";
            csvPath = Path.Combine(ToolServices.Folder("mod-impact"), "impact-" + ToolServices.Stamp() + ".csv");
            menuClosedForTest = false;
            if (!timesHeld) { FrameTimes.Acquire(); timesHeld = true; }
            ToolServices.Gui -= DrawBanner;
            ToolServices.Gui += DrawBanner;
            NextMod();
        }

        private void NextMod()
        {
            if (pending.Count == 0) { End(batchSize > 1 ? "Tested " + ToolServices.Plural(batchSize, "mod", "mods") + "." : ""); return; }
            current = pending.Dequeue();
            windows.Clear();
            window = 0;
            rejectedInARow = 0;
            latest = null;
            gateFailures = 0;
            callsInTest = 0;
            try { ImpactGate.Begin(current); }
            catch (Exception ex)
            {
                ToolServices.Log.LogWarning("Mod impact could not prepare " + current.Owner + ": " + ex);
                End("Could not prepare " + current.Owner + ": " + ex.Message);
                return;
            }
            state = State.Arming;
            UpdateBanner();
        }

        public override void Tick()
        {
            if (state == State.Idle) return;
            string stop = StopReason();
            if (stop != null) { End(stop); if (stop == MenuStop) ToolServices.Host.ShowToolInMenu(this); return; }
            float now = Time.realtimeSinceStartup;
            switch (state)
            {
                case State.Arming:
                    // The menu that started the test is closed once; opening it again stops the test.
                    if (ToolServices.Host != null && ToolServices.Host.MenuOpen)
                    {
                        if (menuClosedForTest) { End(MenuStop); ToolServices.Host.ShowToolInMenu(this); return; }
                        menuClosedForTest = true;
                        ToolServices.Host.CloseMenuFromTool();
                        return;
                    }
                    menuClosedForTest = true;
                    int failed;
                    if (!ImpactGate.PatchStep(0.012, out failed)) { gateFailures += failed; return; }
                    gateFailures += failed;
                    BeginWindow(now, FirstSettleSeconds);
                    break;
                case State.Settle:
                    if (now >= phaseEnd) BeginMeasure(now);
                    break;
                case State.Measure:
                    Sample();
                    if (now >= phaseEnd) EndWindow(now);
                    break;
            }
        }

        private const string MenuStop = "Stopped: the VPM menu was opened.";

        private string StopReason()
        {
            if (!ImpactGate.Active) return "Stopped: the scene changed or VPM shut down.";
            if (ToolServices.Busy || VpmApi.IsRecording) return "Stopped: a benchmark run started.";
            if (Player.m_localPlayer == null || ZNet.instance == null) return "Stopped: left the world.";
            if (ZNet.instance.GetPeerConnections() > 0) return "Stopped: another player connected.";
            if (state != State.Arming && ToolServices.Host != null && ToolServices.Host.MenuOpen) return MenuStop;
            return null;
        }

        private void BeginWindow(float now, double settle)
        {
            ImpactGate.Off = !ImpactStats.ModOnInWindow(window);
            windowStartFrame = Time.frameCount;
            rejectReason = null;
            phaseEnd = now + (float)settle;
            state = State.Settle;
            UpdateBanner();
        }

        private void BeginMeasure(float now)
        {
            frameMs.Clear();
            mainMs.Clear();
            Transform view = ViewTransform();
            if (view != null) { position = view.position; rotation = view.rotation; }
            phaseEnd = now + (float)MeasureSeconds;
            callsAtStart = ImpactGate.Calls;
            state = State.Measure;
        }

        private static Transform ViewTransform()
        {
            if (GameCamera.instance != null) return GameCamera.instance.transform;
            Camera main = Camera.main;
            return main != null ? main.transform : null;
        }

        private void Sample()
        {
            frameMs.Add(Time.unscaledDeltaTime * 1000.0);
            // Main-thread work, without the wait for the GPU.
            double main, wait, render, gpu;
            mainMs.Add(FrameTimes.Read(out main, out wait, out render, out gpu) ? main : double.NaN);
            if (rejectReason != null) return;
            Transform view = ViewTransform();
            if (view != null && (Vector3.Distance(view.position, position) > MoveLimit || Quaternion.Angle(view.rotation, rotation) > TurnLimit)) rejectReason = "moved";
            else if (Time.timeScale == 0 || Game.IsPaused()) rejectReason = "paused";
            else if (ZNetScene.instance != null && ToolServices.InLoadingScreen(ZNetScene.instance)) rejectReason = "loading";
            else if (ImpactGate.LastSaveFrame >= windowStartFrame || Time.realtimeSinceStartup - ImpactGate.LastSaveTime < AfterSaveSeconds) rejectReason = "saving";
            else if (InventoryGui.IsVisible() || Minimap.IsOpen() || Menu.IsVisible()) rejectReason = "a game menu was open";
        }

        private void EndWindow(float now)
        {
            int keptFrames, keptMain;
            double[] frames = frameMs.ToArray(), main = mainMs.ToArray();
            var w = new ImpactWindow
            {
                ModOn = !ImpactGate.Off,
                FrameMs = ImpactStats.TrimmedMean(frames, 0, frames.Length, out keptFrames),
                MainMs = ImpactStats.TrimmedMean(main, 0, main.Length, out keptMain),
                Frames = keptFrames,
                Rejected = rejectReason ?? (keptFrames < 10 ? "too few frames" : null)
            };
            // A window without main-thread timing makes the mod compare on frame time only.
            if (keptMain < keptFrames / 2) w.MainMs = double.NaN;
            windows.Add(w);
            callsInTest += unchecked(ImpactGate.Calls - callsAtStart);
            rejectedInARow = w.Rejected == null ? 0 : rejectedInARow + 1;
            window++;
            if (rejectedInARow >= MaxRejectedInARow)
            {
                Record(null, "unclear: too many disturbed windows (" + w.Rejected + "); stand still and try again");
                FinishMod();
                return;
            }
            // Nothing went through the gates in the first pair: the mod's switched code does not run here, or the
            // switch did not take. Either way the windows cannot tell its cost.
            if (window == 2 && callsInTest == 0)
            {
                Record(null, "unclear: none of its switched code ran during the test; try where the mod is active, or compare History runs with and without it");
                FinishMod();
                return;
            }
            if (window % 2 == 0)
            {
                latest = ImpactStats.Summarize(windows);
                if (ImpactStats.ShouldStop(latest) || window >= 2 * ImpactStats.MaxPairs + 2 * MaxRejectedInARow)
                {
                    Record(latest, ImpactStats.Describe(latest));
                    FinishMod();
                    return;
                }
            }
            BeginWindow(now, SettleSeconds);
        }

        private void FinishMod()
        {
            ImpactGate.Restore();
            batchDone++;
            NextMod();
        }

        private void Record(ImpactResult r, string text)
        {
            string shortText = text;
            int cut = shortText.IndexOf(';');
            results[current.Owner] = cut > 0 && r != null && r.Verdict != ImpactStats.Unclear ? shortText.Substring(0, cut) : shortText;
            ToolServices.Log.LogInfo("Mod impact: " + current.Owner + " " + text + (gateFailures > 0 ? " (" + gateFailures + " methods could not be switched)" : ""));
            try
            {
                bool header = !File.Exists(csvPath);
                using (var w = new StreamWriter(csvPath, true, new UTF8Encoding(false)))
                {
                    if (header) w.WriteLine("mod,verdict,main_thread_ms,main_thread_ci95_ms,frame_ms,frame_ci95_ms,pairs,rejected_windows,fps_with,fps_without,methods_switched,transpilers,coroutines,other_not_switched,switch_failures,text");
                    w.WriteLine(string.Join(",", new[]
                    {
                        ToolServices.Csv(current.Owner), ToolServices.Csv(r == null ? ImpactStats.Unclear : r.Verdict),
                        Cell(r == null || !r.MainThread ? double.NaN : r.MeanMs), Cell(r == null || !r.MainThread ? double.NaN : r.HalfWidthMs),
                        Cell(r == null ? double.NaN : r.FrameMeanMs), Cell(r == null ? double.NaN : r.FrameHalfWidthMs),
                        (r == null ? 0 : r.Pairs).ToString(), (r == null ? 0 : r.RejectedWindows).ToString(),
                        Cell(r == null ? double.NaN : r.OnFps), Cell(r == null ? double.NaN : r.OffFps),
                        current.Gates.Count.ToString(), current.Transpilers.ToString(), current.Coroutines.ToString(), current.NotSwitched.ToString(), gateFailures.ToString(),
                        ToolServices.Csv(text)
                    }));
                }
                lastFile = csvPath;
            }
            catch (Exception ex) { ToolServices.Log.LogWarning("Mod impact could not write " + csvPath + ": " + ex.Message); }
            gateFailures = 0;
        }

        private static string Cell(double v) { return double.IsNaN(v) ? "" : ToolServices.Cell(v); }

        private void End(string why)
        {
            ImpactGate.Restore();
            if (current != null && state != State.Idle && pending != null && why.StartsWith("Stopped", StringComparison.Ordinal))
            {
                ImpactResult r = ImpactStats.Summarize(windows);
                if (r.Pairs >= 2) Record(r, ImpactStats.Describe(r) + " (stopped early)");
            }
            state = State.Idle;
            current = null;
            pending = null;
            ReleaseTimes();
            ToolServices.Gui -= DrawBanner;
            message = why;
        }

        internal void Shutdown()
        {
            ImpactGate.Restore();
            ReleaseTimes();
            ToolServices.Gui -= DrawBanner;
            state = State.Idle;
        }

        private void ReleaseTimes()
        {
            if (timesHeld) { FrameTimes.Release(); timesHeld = false; }
        }

        private void DrawBanner()
        {
            if (state == State.Idle) return;
            if (bannerStyle == null)
            {
                bannerStyle = new GUIStyle(GUI.skin.box) { fontSize = 16, alignment = TextAnchor.MiddleCenter, wordWrap = true };
                bannerStyle.normal.textColor = Color.white;
            }
            float width = Math.Min(620, Screen.width - 40);
            GUI.Box(new Rect((Screen.width - width) / 2, 40, width, 56), bannerText, bannerStyle);
        }

        // The banner text changes only when a window starts, so it is built then rather than on every GUI event.
        private void UpdateBanner()
        {
            bannerText = state == State.Arming || (state == State.Settle && window == 0)
                ? "VPM mod impact test starting: stand still and don't touch anything"
                : Label + ": " + Activity + "\nStand still. Open the VPM menu to stop.";
        }
    }
}
