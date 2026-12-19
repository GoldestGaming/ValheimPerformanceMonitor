using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using HarmonyLib;
using Unity.Profiling;
using UnityEngine;
using ValheimPerformanceMonitor.Tools;

namespace ValheimPerformanceMonitor
{
    // The overlay's extra levels, which cover what Valheim's F2 panel shows: Performance (where the frame
    // time goes: main thread, render thread, GPU) and Network (server, players, ping, data, ZDOs).
    internal static class OverlayDetail
    {
        internal const int Compact = 0, Performance = 1, Network = 2, Levels = 3;

        private static double frameSum, mainSum, waitSum, renderSum, gpuSum;
        private static int frames, timed, waitTimed, gpuTimed;
        private static bool tracking;

        internal static string LevelName(int level)
        {
            return level == Performance ? "Performance" : level == Network ? "Network" : "Compact";
        }

        // Called every frame; shown says whether the Performance level is on screen. Its counters run only then.
        internal static void Track(bool shown, double ms)
        {
            if (shown != tracking)
            {
                tracking = shown;
                if (shown) FrameTimes.Acquire(); else FrameTimes.Release();
            }
            if (!shown) return;
            if (ms > 0) { frameSum += ms; frames++; }
            double main, wait, render, gpu;
            if (!FrameTimes.Read(out main, out wait, out render, out gpu)) return;
            mainSum += main;
            timed++;
            if (!double.IsNaN(wait)) { waitSum += wait; waitTimed++; }
            if (!double.IsNaN(render)) renderSum += render;
            if (!double.IsNaN(gpu)) { gpuSum += gpu; gpuTimed++; }
        }

        // The Performance block, averaged since the last call.
        internal static string PerformanceText()
        {
            var text = new StringBuilder();
            double frame = frames > 0 ? frameSum / frames : 0;
            if (timed == 0)
            {
                text.Append(FrameTimes.Available ? "Reading frame timings..." : "Frame timing details are not available in this game build.");
            }
            else
            {
                double main = mainSum / timed, wait = waitTimed > 0 ? waitSum / waitTimed : 0, render = renderSum / timed;
                double gpu = gpuTimed > 0 ? gpuSum / gpuTimed : double.NaN;
                text.Append("Main thread: ").Append(Ms(main));
                if (waitTimed > 0) text.Append(" working, ").Append(Ms(wait)).Append(" waiting for the GPU");
                text.Append('\n');
                text.Append("Render thread: ").Append(Ms(render)).Append(" | GPU: ").Append(double.IsNaN(gpu) ? "not reported" : Ms(gpu)).Append('\n');
                text.Append("Limited by: ").Append(Verdict(frame, main, render, gpu));
            }
            frameSum = mainSum = waitSum = renderSum = gpuSum = 0;
            frames = timed = waitTimed = gpuTimed = 0;
            return text.ToString();
        }

        private static string Verdict(double frame, double main, double render, double gpu)
        {
            double busiest = Math.Max(main, Math.Max(render, double.IsNaN(gpu) ? 0 : gpu));
            bool capped = QualitySettings.vSyncCount > 0 || Application.targetFrameRate > 0;
            if (frame > 0 && busiest < frame * 0.8) return capped ? "the frame cap or vsync (spare time each frame)" : "nothing in particular (frame pacing)";
            if (!double.IsNaN(gpu) && gpu >= main && gpu >= render) return "the GPU (lower graphics settings or resolution)";
            if (render > main) return "the CPU render thread (draw calls: view distance, shadows, building pieces)";
            return "the CPU main thread (game logic and mods; the Mod impact tool finds which mod)";
        }

        // The Network block: what Valheim's F2 panel shows, plus the server's own numbers when it runs VPM.
        internal static string NetworkText()
        {
            ZNet net = ZNet.instance;
            if (net == null) return "Not in a world.";
            var text = new StringBuilder();
            try
            {
                bool host = net.IsServer();
                text.Append(host ? "Hosting " : "Server: ").Append(host ? "" : ZNet.GetServerString(false) + " | ").Append("World: ").Append(net.GetWorldName());
                text.Append(" | ").Append(ZNet.GetConnectionStatus()).Append('\n');
                List<ZNet.PlayerInfo> players = net.GetPlayerList();
                var names = new List<string>();
                if (players != null) foreach (ZNet.PlayerInfo p in players) names.Add(p.m_name);
                text.Append("Players: ").Append(net.GetNrOfPlayers().ToString(CultureInfo.InvariantCulture));
                if (names.Count > 0) text.Append(" (").Append(ToolServices.Names(names, 6)).Append(')');
                text.Append(" | Connections: ").Append(net.GetPeerConnections().ToString(CultureInfo.InvariantCulture)).Append('\n');
                float localQuality, remoteQuality, outBytes, inBytes;
                int ping;
                net.GetNetStats(out localQuality, out remoteQuality, out ping, out outBytes, out inBytes);
                if (!host || net.GetPeerConnections() > 0)
                {
                    text.Append("Ping: ").Append(ping.ToString(CultureInfo.InvariantCulture)).Append(" ms | Quality: ")
                        .Append(Pct(localQuality)).Append(" local, ").Append(Pct(remoteQuality)).Append(" remote\n");
                }
                text.Append("Data: ").Append(ToolServices.F(outBytes / 1024.0, 1)).Append(" kB/s out, ").Append(ToolServices.F(inBytes / 1024.0, 1)).Append(" kB/s in");
                ZDOMan zdos = ZDOMan.instance;
                if (zdos != null)
                {
                    float sent, received;
                    zdos.GetAverageStats(out sent, out received);
                    text.Append(" | Send queue: ").Append(zdos.GetClientChangeQueue().ToString(CultureInfo.InvariantCulture)).Append('\n');
                    text.Append("ZDOs: ").Append(ToolServices.N(zdos.NrOfObjects())).Append(" (pool ").Append(ZDOPool.GetPoolActive().ToString(CultureInfo.InvariantCulture))
                        .Append('/').Append(ZDOPool.GetPoolTotal().ToString(CultureInfo.InvariantCulture)).Append("), ")
                        .Append(ToolServices.F(sent, 1)).Append(" sent/s, ").Append(ToolServices.F(received, 1)).Append(" received/s");
                }
                if (ZNetScene.instance != null) text.Append(" | Objects loaded: ").Append(ToolServices.N(ZNetScene.instance.NrOfInstances()));
                ServerStats.Snapshot server = ServerStats.Latest;
                if (!host && server != null && !server.Local && Time.unscaledTimeAsDouble - server.ReceivedAt < 15)
                    text.Append("\nServer (VPM): ").Append(ToolServices.F(server.Fps, 0)).Append(" FPS, ").Append(ToolServices.F(server.FrameMs, 1)).Append(" ms frame, ")
                        .Append(ToolServices.F(server.RpcPerSecond, 0)).Append(" RPC/s");
            }
            catch (Exception ex) { text.Append("\nNetwork details failed: ").Append(ex.Message); }
            return text.ToString();
        }

        private static string Ms(double ms) { return ToolServices.F(ms, 1) + " ms"; }
        private static string Pct(float quality) { return ((int)(quality * 100)).ToString(CultureInfo.InvariantCulture) + "%"; }

        // True on the frame Valheim's own F2 combination is pressed (F2, or LT + LB + chat on a controller).
        internal static bool VanillaKeyDown()
        {
            try { return ZInput.GetButton("JoyLTrigger") && ZInput.GetButton("JoyLBumper") && ZInput.GetButtonDown("JoyChat"); }
            catch (Exception) { return false; }
        }
    }

    // Per-frame CPU and GPU times in ms, from FrameTimingManager or, when it gives nothing, the engine's
    // frame time counters. The counters run only while someone holds them (Acquire/Release).
    internal static class FrameTimes
    {
        private static readonly FrameTiming[] timings = new FrameTiming[1];
        private static ProfilerRecorder main, wait, render, gpu;
        private static int users;
        private static bool ftmFailed;

        internal static void Acquire()
        {
            if (users++ > 0) return;
            main = Start("CPU Main Thread Frame Time");
            wait = Start("CPU Main Thread Present Wait Time");
            render = Start("CPU Render Thread Frame Time");
            gpu = Start("GPU Frame Time");
        }

        internal static void Release()
        {
            if (users == 0 || --users > 0) return;
            main.Dispose(); wait.Dispose(); render.Dispose(); gpu.Dispose();
            main = wait = render = gpu = default(ProfilerRecorder);
        }

        private static ProfilerRecorder Start(string name)
        {
            try { return ProfilerRecorder.StartNew(ProfilerCategory.Internal, name, 1); }
            catch (Exception) { return default(ProfilerRecorder); }
        }

        internal static bool Available
        {
            get
            {
                if (main.Valid) return true;
                try { return !ftmFailed && FrameTimingManager.IsFeatureEnabled(); }
                catch (Exception) { return false; }
            }
        }

        // The latest frame's main-thread work (without the wait for the GPU), that wait, render thread and GPU, in ms;
        // NaN where not reported. False when nothing is reported. Values lag a few frames.
        internal static bool Read(out double mainMs, out double waitMs, out double renderMs, out double gpuMs)
        {
            mainMs = waitMs = renderMs = gpuMs = double.NaN;
            if (!ftmFailed)
            {
                try
                {
                    FrameTimingManager.CaptureFrameTimings();
                    if (FrameTimingManager.GetLatestTimings(1, timings) > 0 && timings[0].cpuMainThreadFrameTime > 0)
                    {
                        mainMs = timings[0].cpuMainThreadFrameTime;
                        waitMs = Math.Max(0, timings[0].cpuMainThreadPresentWaitTime);
                        renderMs = Math.Max(0, timings[0].cpuRenderThreadFrameTime);
                        if (timings[0].gpuFrameTime > 0) gpuMs = timings[0].gpuFrameTime;
                        return true;
                    }
                }
                catch (Exception) { ftmFailed = true; }
            }
            if (!main.Valid || main.LastValue <= 0) return false;
            // Counter values are nanoseconds.
            mainMs = main.LastValue * 1e-6;
            if (wait.Valid) waitMs = Math.Max(0, wait.LastValue * 1e-6);
            if (render.Valid) renderMs = Math.Max(0, render.LastValue * 1e-6);
            if (gpu.Valid && gpu.LastValue > 0) gpuMs = gpu.LastValue * 1e-6;
            return true;
        }
    }

    // Keeps Valheim's F2 panel closed while VPM's overlay replaces it (Overlay > ReplaceF2).
    internal static class F2Replacement
    {
        public const string HarmonyId = "GoodEnoughForNow.ValheimPerformanceMonitor.f2";
        private static Harmony harmony;

        internal static void Set(bool replace)
        {
            if (replace == (harmony != null)) return;
            try
            {
                if (replace)
                {
                    harmony = new Harmony(HarmonyId);
                    harmony.Patch(AccessTools.Method(typeof(ConnectPanel), "Update"), prefix: new HarmonyMethod(typeof(F2Replacement), nameof(Prefix)));
                }
                else
                {
                    harmony.UnpatchSelf();
                    harmony = null;
                }
            }
            catch (Exception ex)
            {
                harmony = null;
                ToolServices.Log.LogWarning("Could not " + (replace ? "replace" : "restore") + " Valheim's F2 panel: " + ex.Message);
            }
        }

        private static bool Prefix(ConnectPanel __instance)
        {
            if (__instance.m_connectRoot != null && __instance.m_connectRoot.gameObject.activeSelf) __instance.m_connectRoot.gameObject.SetActive(false);
            if (__instance.m_performanceRoot != null && __instance.m_performanceRoot.gameObject.activeSelf) __instance.m_performanceRoot.gameObject.SetActive(false);
            return false;
        }
    }
}
