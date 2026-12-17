using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using ValheimPerformanceMonitor.Api;
using UnityEngine.LowLevel;

namespace ValheimPerformanceMonitor.Tools
{
    // Where the main thread's time goes (scripts, coroutines, physics, animation, rendering, present),
    // timed by stamps placed around parts of Unity's player loop. Release builds of the game hide the
    // profiler markers that would give this, but the player loop itself can always be timed. The stamps
    // are added the first time the tool records; while no run records they return at once.
    internal sealed class BreakdownTool : VpmTool
    {
        private sealed class Part
        {
            public string Column, Label, Phase, First, Last;
            public bool Found;
        }

        // Part 0 is the whole player loop; the rest wrap the named player-loop systems (First to Last) in a phase.
        private static readonly Part[] Parts =
        {
            new Part { Column = "loop_ms", Label = "Whole frame (player loop)" },
            new Part { Column = "wait_ms", Label = "Waiting for the GPU or frame limit", Phase = "TimeUpdate", First = "WaitForLastPresentationAndUpdateTime", Last = "WaitForLastPresentationAndUpdateTime" },
            new Part { Column = "scripts_fixed_ms", Label = "Scripts (FixedUpdate)", Phase = "FixedUpdate", First = "ScriptRunBehaviourFixedUpdate", Last = "ScriptRunBehaviourFixedUpdate" },
            new Part { Column = "physics_ms", Label = "Physics", Phase = "FixedUpdate", First = "PhysicsFixedUpdate", Last = "PhysicsFixedUpdate" },
            new Part { Column = "scripts_ms", Label = "Scripts (Update)", Phase = "Update", First = "ScriptRunBehaviourUpdate", Last = "ScriptRunBehaviourUpdate" },
            new Part { Column = "coroutines_ms", Label = "Coroutines", Phase = "Update", First = "ScriptRunDelayedDynamicFrameRate", Last = "ScriptRunDelayedDynamicFrameRate" },
            new Part { Column = "animation_ms", Label = "Animation", Phase = "PreLateUpdate", First = "DirectorUpdateAnimationBegin", Last = "DirectorUpdateAnimationEnd" },
            new Part { Column = "scripts_late_ms", Label = "Scripts (LateUpdate)", Phase = "PreLateUpdate", First = "ScriptRunBehaviourLateUpdate", Last = "ScriptRunBehaviourLateUpdate" },
            new Part { Column = "render_ms", Label = "Rendering (main thread)", Phase = "PostLateUpdate", First = "FinishFrameRendering", Last = "FinishFrameRendering" },
            new Part { Column = "present_ms", Label = "Present", Phase = "PostLateUpdate", First = "PresentAfterDraw", Last = "PresentAfterDraw" }
        };

        private const string OtherLabel = "Other engine work";
        private static readonly double TicksToMs = 1000.0 / Stopwatch.Frequency;
        private static bool installed, active;
        private static string installError;
        private static readonly long[] starts = new long[Parts.Length], totals = new long[Parts.Length], lastFrame = new long[Parts.Length];
        private static long loopStart;
        private static int framesPublished;

        private Dictionary<string, double> lastMeans;

        public override string Id { get { return "breakdown"; } }
        public override string Label { get { return "Frame breakdown"; } }
        public override string Description { get { return "Where each frame's time goes: scripts, coroutines, physics, animation, rendering, present."; } }
        public override VpmPresets DefaultIn { get { return VpmPresets.StandardAndUp; } }

        public override string PageText()
        {
            var text = new StringBuilder();
            if (installError != null) return "Could not time the player loop: " + installError;
            if (!installed) text.Append("Times parts of Unity's player loop each frame: ").Append(string.Join(", ", Parts.Skip(1).Select(p => p.Label).ToArray())).Append(".\nThe parts are placed on the first run that records this tool.\n");
            else
            {
                Part[] missing = Parts.Where(p => !p.Found).ToArray();
                text.Append("Timing ").Append(Parts.Length - missing.Length).Append(" of ").Append(Parts.Length).Append(" parts of the player loop.");
                if (missing.Length > 0) text.Append(" Not in this game version: ").Append(string.Join(", ", missing.Select(p => p.Label).ToArray())).Append('.');
                text.Append('\n');
            }
            if (lastMeans != null && lastMeans.Count > 0)
            {
                text.Append("Last run, average per frame:\n");
                ToolServices.AppendTop(text, lastMeans.OrderByDescending(p => p.Value).ToList(), 8, p => p.Key + "  ·  " + ToolServices.F(p.Value, 2) + " ms");
            }
            return text.ToString().TrimEnd();
        }

        public override VpmCollector CreateCollector(VpmRunContext context)
        {
            Install();
            return installError != null ? null : new Collector(this, context);
        }

        private static void Install()
        {
            if (installed || installError != null) return;
            try
            {
                PlayerLoopSystem root = PlayerLoop.GetCurrentPlayerLoop();
                PlayerLoopSystem[] phases = root.subSystemList;
                if (phases == null || phases.Length == 0) { installError = "the game's player loop is empty."; return; }
                for (int p = 0; p < phases.Length; p++)
                {
                    var list = phases[p].subSystemList != null ? new List<PlayerLoopSystem>(phases[p].subSystemList) : new List<PlayerLoopSystem>();
                    string phase = phases[p].type != null ? phases[p].type.Name : "";
                    for (int i = 1; i < Parts.Length; i++)
                    {
                        Part part = Parts[i];
                        if (part.Phase != phase) continue;
                        int first = list.FindIndex(s => s.type != null && s.type.Name == part.First);
                        int last = list.FindLastIndex(s => s.type != null && s.type.Name == part.Last);
                        if (first < 0 || last < first) continue;
                        int index = i;
                        list.Insert(last + 1, Stamp(() => End(index)));
                        list.Insert(first, Stamp(() => Begin(index)));
                        part.Found = true;
                    }
                    if (p == 0) list.Insert(0, Stamp(FrameStart));
                    if (p == phases.Length - 1) list.Add(Stamp(FrameEnd));
                    phases[p].subSystemList = list.ToArray();
                }
                Parts[0].Found = true;
                root.subSystemList = phases;
                PlayerLoop.SetPlayerLoop(root);
                installed = true;
                ToolServices.Log.LogInfo("Frame breakdown: timing " + Parts.Count(p => p.Found) + " of " + Parts.Length + " player-loop parts"
                    + (Parts.Any(p => !p.Found) ? "; not found: " + string.Join(", ", Parts.Where(p => !p.Found).Select(p => p.Phase + "." + p.First).ToArray()) : "") + ".");
            }
            catch (Exception ex) { installError = ex.Message; ToolServices.Log.LogWarning("Frame breakdown could not time the player loop: " + ex); }
        }

        private sealed class BreakdownStamp { }

        private static PlayerLoopSystem Stamp(Action action)
        {
            return new PlayerLoopSystem { type = typeof(BreakdownStamp), updateDelegate = () => action() };
        }

        private static void Begin(int i) { if (active) starts[i] = Stopwatch.GetTimestamp(); }

        private static void End(int i)
        {
            if (!active || starts[i] == 0) return;
            totals[i] += Stopwatch.GetTimestamp() - starts[i];
            starts[i] = 0;
        }

        private static void FrameStart()
        {
            if (!active) return;
            if (loopStart != 0) { Array.Copy(totals, lastFrame, totals.Length); framesPublished++; }
            Array.Clear(totals, 0, totals.Length);
            loopStart = Stopwatch.GetTimestamp();
        }

        private static void FrameEnd() { if (active && loopStart != 0) totals[0] = Stopwatch.GetTimestamp() - loopStart; }

        private static void SetActive(bool on)
        {
            active = on;
            loopStart = 0;
            framesPublished = 0;
            Array.Clear(starts, 0, starts.Length);
            Array.Clear(totals, 0, totals.Length);
            Array.Clear(lastFrame, 0, lastFrame.Length);
        }

        private sealed class Collector : VpmCollector
        {
            private readonly BreakdownTool tool;
            private readonly int[] parts;
            private readonly int[] columns;
            private readonly double[] sums;
            private double otherSum;
            private long frames;
            private bool running;

            public Collector(BreakdownTool tool, VpmRunContext context)
            {
                this.tool = tool;
                parts = Enumerable.Range(0, Parts.Length).Where(i => Parts[i].Found).ToArray();
                columns = parts.Select(i => context.AddSampleColumn(Parts[i].Column)).ToArray();
                sums = new double[parts.Length];
            }

            public override void Begin() { SetActive(true); running = true; }

            public override void OnFrame(int index, double ms)
            {
                if (!running || framesPublished == 0) return;
                double inParts = 0;
                for (int k = 0; k < parts.Length; k++)
                {
                    double v = lastFrame[parts[k]] * TicksToMs;
                    sums[k] += v;
                    if (parts[k] != 0) inParts += v;
                }
                otherSum += Math.Max(0, lastFrame[0] * TicksToMs - inParts);
                frames++;
            }

            public override void OnSample(VpmSampleRow row)
            {
                if (!running || framesPublished == 0) return;
                for (int k = 0; k < parts.Length; k++) row.Set(columns[k], lastFrame[parts[k]] * TicksToMs);
            }

            public override void Finish(VpmReport report)
            {
                Stop();
                var means = new Dictionary<string, double>();
                var values = new Dictionary<string, object>();
                if (frames > 0)
                {
                    for (int k = 0; k < parts.Length; k++)
                    {
                        double mean = sums[k] / frames;
                        means[Parts[parts[k]].Label] = mean;
                        values[Parts[parts[k]].Column] = Math.Round(mean, 3);
                    }
                    means[OtherLabel] = otherSum / frames;
                    values["other_ms"] = Math.Round(otherSum / frames, 3);
                }
                tool.lastMeans = means;
                report.Set("meanMs", values);
                report.Set("frames", frames);
                if (frames == 0) return;
                report.AddLine("Frame breakdown (average ms per frame): " + string.Join(", ", means.Where(p => p.Key != Parts[0].Label).OrderByDescending(p => p.Value).Select(p => p.Key + " " + ToolServices.F(p.Value, 2)).ToArray())
                    + " of a " + ToolServices.F(Mean("loop_ms"), 2) + " ms player loop.");
                double loop = Mean("loop_ms"), scripts = Mean("scripts_ms") + Mean("scripts_late_ms") + Mean("scripts_fixed_ms") + Mean("coroutines_ms"), present = Mean("present_ms") + Mean("wait_ms");
                if (loop > 0 && scripts > loop * 0.4)
                    report.AddFinding(VpmSeverity.Notice, "Scripts took " + ToolServices.F(scripts, 1) + " ms of each " + ToolServices.F(loop, 1) + " ms frame. Game and mod code is the main cost; the Hitch causes, Errors and Mod patches tools can point to the mod.");
                if (loop > 0 && present > loop * 0.3)
                    report.AddFinding(VpmSeverity.Notice, "Waiting for the graphics card, VSync or the frame limit took " + ToolServices.F(present, 1) + " ms of each frame. If no frame limit is set, lower graphics settings (resolution, shadows, draw distance) will help more than removing mods.");
            }

            private double Mean(string column)
            {
                for (int k = 0; k < parts.Length; k++) if (Parts[parts[k]].Column == column) return sums[k] / frames;
                return 0;
            }

            private void Stop()
            {
                if (!running) return;
                running = false;
                SetActive(false);
            }

            public override void Dispose() { Stop(); }
        }
    }
}
