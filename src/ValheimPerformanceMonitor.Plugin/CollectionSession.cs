using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using ValheimPerformanceMonitor.Api;
using ValheimPerformanceMonitor.Core;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Profiling;

namespace ValheimPerformanceMonitor
{
    // One benchmark's optional collectors. Everything that allocates happens in the constructor
    // or at the end of the run; the per-frame and per-sample paths only write into arrays.
    internal sealed class CollectionSession : IDisposable
    {
        public readonly Collectors Enabled;
        public readonly float SampleRateHz;
        public readonly string PresetName;
        public readonly double HitchThresholdMs;
        internal DiagnoseProfiler Diagnose;
        internal readonly ToolHost Tools;

        private readonly double sampleInterval;
        private readonly int frameCapacity;
        private bool frameOverflow;

        // Per-frame data, indexed like frames.csv.
        private float[] cpuMain, cpuRender, gpu;
        private byte[] gcFrame;
        private readonly FrameTiming[] timings = new FrameTiming[1];
        private string frameTimingReason;
        private ProfilerRecorder recMain, recRender, recGpu;
        // Warm-up and recording hit counts per source; reported so a missing split can be diagnosed.
        private int warmupTicks, warmupFtmHits, warmupRecHits, ftmFrames, recFrames;
        private int lastGcCount, gcAtStart;

        // Render counters, averaged over the frames of each sample.
        private static readonly string[] RenderNames = { "Draw Calls Count", "Batches Count", "SetPass Calls Count", "Triangles Count", "Vertices Count" };
        private static readonly string[] RenderColumns = { "draw_calls", "batches", "setpass_calls", "triangles", "vertices" };
        private ProfilerRecorder[] renderRecorders;
        private readonly double[] renderSum = new double[5];
        private readonly bool[] renderSeen = new bool[5];
        private string renderReason;

        private readonly SampleTable table;
        private readonly int cT, cFrames, cAvg, cMonoHeap, cMono, cUnity, cWorking, cPrivate, cCpu, cAlloc, cGcCount,
            cRender0, cPing, cIn, cOut, cLocalQ, cRemoteQ, cZdoSent, cZdoRecv, cInstances, cZdos, cCharacters, cPlayers,
            cX, cY, cZ, cZoneX, cZoneY, cBiome, cNearby;
        private readonly Process process;
        private double elapsed, nextSampleAt, sampleMs, lastSampleWall;
        private int sampleFrames;
        private TimeSpan lastCpu;
        private long lastAlloc, sampleAlloc;
        private int allocGcCount;
        private bool allocAvailable = true, processAvailable = true, memoryAvailable = true, netPeersSeen;
        private string allocReason, processReason, memoryReason;
        private long selfTicks, sampleTicksMax, frames;

        public CollectionSession(string presetName, Collectors enabled, float sampleRateHz, double hitchThresholdMs, double requestedSeconds, ToolHost tools = null)
        {
            PresetName = presetName;
            Enabled = enabled;
            SampleRateHz = Mathf.Clamp(sampleRateHz, 0.5f, 10f);
            HitchThresholdMs = hitchThresholdMs;
            sampleInterval = 1.0 / SampleRateHz;
            // Generous for high frame rates; past this the per-frame columns stop and the run is flagged.
            frameCapacity = (int)Math.Min(262144, Math.Ceiling(requestedSeconds * 400) + 4096);
            if (Has(Collectors.FrameTiming)) { cpuMain = new float[frameCapacity]; cpuRender = new float[frameCapacity]; gpu = new float[frameCapacity]; }
            if (Has(Collectors.MemoryGC) || Has(Collectors.Hitches)) gcFrame = new byte[frameCapacity];

            var columns = new List<string> { "t_seconds", "frames", "avg_ms" };
            // The general profile fallback is in every preset: process CPU and memory.
            columns.AddRange(new[] { "process_cpu_pct", "working_set_mb", "private_mb" });
            if (Has(Collectors.MemoryGC)) columns.AddRange(new[] { "mono_used_mb", "mono_heap_mb", "unity_alloc_mb", "alloc_kb_per_frame", "gc_collections" });
            if (Has(Collectors.RenderCounters)) columns.AddRange(RenderColumns);
            if (Has(Collectors.Network)) columns.AddRange(new[] { "ping_ms", "net_in_kbps", "net_out_kbps", "local_quality", "remote_quality", "zdos_sent", "zdos_recv" });
            if (Has(Collectors.World)) columns.AddRange(new[] { "instances", "zdos", "characters", "players" });
            if (Has(Collectors.PositionTimeline)) columns.AddRange(new[] { "x", "y", "z", "zone_x", "zone_y", "biome", "nearby_characters" });
            Tools = tools;
            if (tools != null)
            {
                bool open = true;
                tools.Create(new VpmRunContext(presetName, requestedSeconds, SampleRateHz, frameCapacity, name =>
                {
                    if (!open) return -1;
                    string clean = new string((name ?? "").Where(ch => char.IsLetterOrDigit(ch) || ch == '_').ToArray()).ToLowerInvariant();
                    if (clean.Length == 0) clean = "tool";
                    string unique = clean; int n = 2;
                    while (columns.Contains(unique)) unique = clean + "_" + (n++).ToString(CultureInfo.InvariantCulture);
                    columns.Add(unique);
                    return columns.Count - 1;
                }));
                open = false;
            }
            table = new SampleTable(columns.ToArray(), (int)Math.Ceiling(requestedSeconds * SampleRateHz) + 64);
            if (tools != null) tools.BindRow(new VpmSampleRow(table.Set));
            Func<string, int> at = table.IndexOf;
            cT = at("t_seconds"); cFrames = at("frames"); cAvg = at("avg_ms");
            cCpu = at("process_cpu_pct"); cWorking = at("working_set_mb"); cPrivate = at("private_mb");
            cMono = at("mono_used_mb"); cMonoHeap = at("mono_heap_mb"); cUnity = at("unity_alloc_mb"); cAlloc = at("alloc_kb_per_frame"); cGcCount = at("gc_collections");
            cRender0 = at("draw_calls");
            cPing = at("ping_ms"); cIn = at("net_in_kbps"); cOut = at("net_out_kbps"); cLocalQ = at("local_quality"); cRemoteQ = at("remote_quality");
            cZdoSent = at("zdos_sent"); cZdoRecv = at("zdos_recv");
            cInstances = at("instances"); cZdos = at("zdos"); cCharacters = at("characters"); cPlayers = at("players");
            cX = at("x"); cY = at("y"); cZ = at("z"); cZoneX = at("zone_x"); cZoneY = at("zone_y"); cBiome = at("biome"); cNearby = at("nearby_characters");

            try { process = Process.GetCurrentProcess(); }
            catch (Exception ex) { processAvailable = false; processReason = ex.GetType().Name + ": " + ex.Message; }

            if (Has(Collectors.FrameTiming))
            {
                // Two sources, tried every frame: FrameTimingManager when the game build enables frame
                // timing stats, otherwise the same timings through profiler recorders.
                recMain = Start(ProfilerCategory.Internal, "CPU Main Thread Frame Time");
                recRender = Start(ProfilerCategory.Internal, "CPU Render Thread Frame Time");
                recGpu = Start(ProfilerCategory.Internal, "GPU Frame Time");
            }
            if (Has(Collectors.RenderCounters))
            {
                renderRecorders = new ProfilerRecorder[RenderNames.Length];
                for (int i = 0; i < RenderNames.Length; i++) renderRecorders[i] = Start(ProfilerCategory.Render, RenderNames[i]);
            }
        }

        public bool Has(Collectors collector) { return (Enabled & collector) != 0; }

        private static ProfilerRecorder Start(ProfilerCategory category, string name)
        {
            try { return ProfilerRecorder.StartNew(category, name, 1); }
            catch (Exception) { return default(ProfilerRecorder); }
        }

        // Called every warm-up frame: finds which sources produce data before recording starts.
        public void WarmupTick()
        {
            if (Has(Collectors.FrameTiming))
            {
                warmupTicks++;
                if (ReadFtm()) warmupFtmHits++;
                if (recMain.Valid && recMain.LastValue > 0) warmupRecHits++;
            }
            if (renderRecorders != null)
                for (int i = 0; i < renderRecorders.Length; i++)
                    if (renderRecorders[i].Valid && renderRecorders[i].LastValue > 0) renderSeen[i] = true;
            if (Tools != null) Tools.WarmupTick();
        }

        public void Begin()
        {
            if (Has(Collectors.FrameTiming) && warmupFtmHits == 0 && warmupRecHits == 0)
            {
                bool feature = false;
                try { feature = FrameTimingManager.IsFeatureEnabled(); } catch (Exception) { }
                frameTimingReason = frameTimingReason ?? (feature
                    ? "Frame timings stayed empty during warm-up on this graphics API."
                    : "This game build has frame timing stats turned off, and the profiler recorders returned no data.");
                cpuMain = cpuRender = gpu = null;
                recMain.Dispose(); recRender.Dispose(); recGpu.Dispose();
            }
            if (renderRecorders != null)
            {
                var missing = new List<string>();
                for (int i = 0; i < renderRecorders.Length; i++)
                    if (!renderRecorders[i].Valid || !renderSeen[i]) missing.Add(RenderNames[i]);
                if (missing.Count == RenderNames.Length)
                {
                    renderReason = "Render counter recorders returned no data in this game build.";
                    DisposeRender();
                }
                else if (missing.Count > 0) renderReason = "No data from: " + string.Join(", ", missing.ToArray()) + ".";
            }
            lastGcCount = gcAtStart = GC.CollectionCount(0);
            if (AllocationCounter.Detect() == AllocationCounter.Kind.None) { allocAvailable = false; allocReason = AllocationCounter.NoneReason; }
            else { lastAlloc = AllocationCounter.Read(); allocGcCount = lastGcCount; sampleAlloc = 0; }
            if (processAvailable)
            {
                try { process.Refresh(); lastCpu = process.TotalProcessorTime; }
                catch (Exception ex) { processAvailable = false; processReason = ex.GetType().Name + ": " + ex.Message; }
            }
            lastSampleWall = Clock;
            elapsed = 0; sampleMs = 0; sampleFrames = 0;
            nextSampleAt = sampleInterval;
            if (Diagnose != null) Diagnose.Begin();
            if (Tools != null) Tools.Begin();
        }

        private static double Clock { get { return (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency; } }

        // True when FrameTimingManager has a completed frame with a main-thread time.
        private bool ReadFtm()
        {
            if (frameTimingReason != null) return false;
            try
            {
                FrameTimingManager.CaptureFrameTimings();
                return FrameTimingManager.GetLatestTimings(1, timings) > 0 && timings[0].cpuMainThreadFrameTime > 0;
            }
            catch (Exception ex) { frameTimingReason = "FrameTimingManager failed: " + ex.Message; return false; }
        }

        private void SampleMemory()
        {
            try
            {
                double working, privateMb;
                if (!ProcessMemory.TryRead(out working, out privateMb))
                {
                    memoryAvailable = false;
                    memoryReason = "K32GetProcessMemoryInfo returned no data.";
                    return;
                }
                table.Set(cWorking, working);
                table.Set(cPrivate, privateMb);
            }
            catch (Exception ex) { memoryAvailable = false; memoryReason = "Process memory needs Windows psapi: " + ex.GetType().Name; }
        }

        // Called once per accepted frame, with the frame's index in frames.csv.
        public void OnFrame(int index, double ms)
        {
            long t0 = Stopwatch.GetTimestamp();
            frames++;
            if (index < frameCapacity)
            {
                if (cpuMain != null)
                {
                    if (ReadFtm())
                    {
                        cpuMain[index] = (float)timings[0].cpuMainThreadFrameTime;
                        cpuRender[index] = (float)timings[0].cpuRenderThreadFrameTime;
                        gpu[index] = (float)timings[0].gpuFrameTime;
                        ftmFrames++;
                    }
                    else if (recMain.Valid && recMain.LastValue > 0)
                    {
                        // Recorder values are nanoseconds.
                        cpuMain[index] = recMain.LastValue * 1e-6f;
                        cpuRender[index] = recRender.Valid ? recRender.LastValue * 1e-6f : 0f;
                        gpu[index] = recGpu.Valid ? recGpu.LastValue * 1e-6f : 0f;
                        recFrames++;
                    }
                }
                if (gcFrame != null)
                {
                    int count = GC.CollectionCount(0);
                    gcFrame[index] = count != lastGcCount ? (byte)1 : (byte)0;
                    lastGcCount = count;
                }
            }
            else frameOverflow = true;
            if (renderRecorders != null)
                for (int i = 0; i < renderRecorders.Length; i++)
                    if (renderRecorders[i].Valid) renderSum[i] += renderRecorders[i].LastValue;
            if (allocAvailable && cAlloc >= 0)
            {
                // Heap mode: growth on frames without a collection (a collection shrinks the heap).
                long alloc = AllocationCounter.Read();
                int count = GC.CollectionCount(0);
                if (alloc > lastAlloc && (count == allocGcCount || AllocationCounter.Mode == AllocationCounter.Kind.Thread)) sampleAlloc += alloc - lastAlloc;
                lastAlloc = alloc; allocGcCount = count;
            }
            if (Diagnose != null) Diagnose.OnFrame(ms);
            if (Tools != null) Tools.OnFrame(index, ms);
            sampleFrames++;
            sampleMs += ms;
            elapsed += ms / 1000;
            long sampleTicks = 0;
            if (elapsed >= nextSampleAt)
            {
                long s0 = Stopwatch.GetTimestamp();
                TakeSample();
                sampleTicks = Stopwatch.GetTimestamp() - s0;
                if (sampleTicks > sampleTicksMax) sampleTicksMax = sampleTicks;
                nextSampleAt += sampleInterval;
                if (nextSampleAt <= elapsed) nextSampleAt = elapsed + sampleInterval;
            }
            selfTicks += Stopwatch.GetTimestamp() - t0;
        }

        private void TakeSample()
        {
            double wall = Clock;
            double wallDelta = wall - lastSampleWall;
            lastSampleWall = wall;
            if (table.BeginRow())
            {
                table.Set(cT, elapsed);
                table.Set(cFrames, sampleFrames);
                table.Set(cAvg, sampleFrames > 0 ? sampleMs / sampleFrames : double.NaN);
                if (processAvailable)
                {
                    try
                    {
                        process.Refresh();
                        TimeSpan cpu = process.TotalProcessorTime;
                        if (wallDelta > 0) table.Set(cCpu, 100.0 * (cpu - lastCpu).TotalSeconds / (wallDelta * Environment.ProcessorCount));
                        lastCpu = cpu;
                    }
                    catch (Exception ex) { processAvailable = false; processReason = ex.GetType().Name + ": " + ex.Message; }
                }
                if (memoryAvailable) SampleMemory();
                if (cMono >= 0)
                {
                    table.Set(cMono, Profiler.GetMonoUsedSizeLong() / 1048576.0);
                    table.Set(cMonoHeap, Profiler.GetMonoHeapSizeLong() / 1048576.0);
                    table.Set(cUnity, Profiler.GetTotalAllocatedMemoryLong() / 1048576.0);
                    table.Set(cGcCount, GC.CollectionCount(0) - gcAtStart);
                    if (allocAvailable && sampleFrames > 0) table.Set(cAlloc, sampleAlloc / 1024.0 / sampleFrames);
                    sampleAlloc = 0;
                }
                if (renderRecorders != null && sampleFrames > 0)
                    for (int i = 0; i < renderRecorders.Length; i++)
                        if (renderRecorders[i].Valid && renderSeen[i]) table.Set(cRender0 + i, renderSum[i] / sampleFrames);
                if (cPing >= 0) SampleNetwork();
                if (cInstances >= 0) SampleWorld();
                if (cX >= 0) SamplePosition();
                if (Tools != null) Tools.OnSample(elapsed);
                table.CommitRow();
            }
            if (Diagnose != null) Diagnose.OnSample();
            Array.Clear(renderSum, 0, renderSum.Length);
            sampleFrames = 0;
            sampleMs = 0;
        }

        private void SampleNetwork()
        {
            // Single player has no peers: every stat is zero, so nothing is recorded.
            ZNet net = ZNet.instance;
            if (net == null || net.GetPeerConnections() == 0) return;
            netPeersSeen = true;
            {
                float localQ, remoteQ, outRate, inRate; int ping;
                net.GetNetStats(out localQ, out remoteQ, out ping, out outRate, out inRate);
                table.Set(cPing, ping);
                table.Set(cIn, inRate * 8 / 1000.0);
                table.Set(cOut, outRate * 8 / 1000.0);
                table.Set(cLocalQ, localQ);
                table.Set(cRemoteQ, remoteQ);
            }
            ZDOMan zdo = ZDOMan.instance;
            if (zdo != null)
            {
                table.Set(cZdoSent, zdo.GetSentZDOs());
                table.Set(cZdoRecv, zdo.GetRecvZDOs());
            }
        }

        private void SampleWorld()
        {
            if (ZNetScene.instance != null) table.Set(cInstances, ZNetScene.instance.NrOfInstances());
            if (ZDOMan.instance != null) table.Set(cZdos, ZDOMan.instance.NrOfObjects());
            table.Set(cCharacters, Character.GetAllCharacters().Count);
            if (ZNet.instance != null) table.Set(cPlayers, ZNet.instance.GetNrOfPlayers());
        }

        private void SamplePosition()
        {
            Player player = Player.m_localPlayer;
            if (player == null) return;
            Vector3 p = player.transform.position;
            table.Set(cX, p.x); table.Set(cY, p.y); table.Set(cZ, p.z);
            Vector2s zone = ZoneSystem.GetZone(p);
            table.Set(cZoneX, zone.x); table.Set(cZoneY, zone.y);
            if (WorldGenerator.instance != null) table.Set(cBiome, (int)WorldGenerator.instance.GetBiome(p));
            int nearby = 0;
            List<Character> all = Character.GetAllCharacters();
            for (int i = 0; i < all.Count; i++)
            {
                Character c = all[i];
                if (c != null && c != player && (c.transform.position - p).sqrMagnitude < 64f * 64f) nearby++;
            }
            table.Set(cNearby, nearby);
        }

        public void Dispose()
        {
            DisposeCore();
            if (Tools != null && !toolsDisposed) { toolsDisposed = true; Tools.Dispose(); }
        }
        private bool toolsDisposed;

        private void DisposeCore()
        {
            recMain.Dispose(); recRender.Dispose(); recGpu.Dispose();
            DisposeRender();
            // Probes stop recording here; the plugin removes them (in slices after a run, at once otherwise).
            if (Diagnose != null) Diagnose.Stop();
        }

        private void DisposeRender()
        {
            if (renderRecorders == null) return;
            foreach (ProfilerRecorder recorder in renderRecorders) recorder.Dispose();
            renderRecorders = null;
        }

        // Builds the export after recording stops. Allocation is fine here.
        public CollectionExport Finish(double[] frameMs, ref string flags)
        {
            // Tools stay alive until they have finished; Dispose (from the plugin) ends them.
            DisposeCore();
            var export = new CollectionExport();
            var summary = new Dictionary<string, object>();
            var lines = new List<string>();
            double msPerTick = 1000.0 / Stopwatch.Frequency;
            summary["preset"] = PresetName;
            summary["collectors"] = CollectionPresets.All.Where(Has).Select(CollectionPresets.Key).ToArray();
            summary["sampleRateHz"] = SampleRateHz;
            summary["overhead"] = new Dictionary<string, object>
            {
                { "meanMsPerFrame", frames > 0 ? selfTicks * msPerTick / frames : 0 },
                { "worstSampleMs", sampleTicksMax * msPerTick },
                { "scope", "Time spent inside VPM's per-frame collection code; excludes Diagnose probes, which are reported separately." }
            };
            var availability = new Dictionary<string, object>();
            availability["process"] = Availability(processAvailable, processAvailable ? "System.Diagnostics.Process" : null, processReason);
            availability["processMemory"] = Availability(memoryAvailable, memoryAvailable ? "K32GetProcessMemoryInfo" : null, memoryReason);
            int timedFrames = ftmFrames + recFrames;
            string frameTimingSource = ftmFrames > 0 && recFrames > 0 ? "FrameTimingManager + ProfilerRecorder" : ftmFrames > 0 ? "FrameTimingManager" : recFrames > 0 ? "ProfilerRecorder" : null;
            if (Has(Collectors.FrameTiming))
            {
                if (timedFrames == 0 && frameTimingReason == null)
                    frameTimingReason = "Frame timing sources returned no data while recording.";
                Dictionary<string, object> ft = Availability(timedFrames > 0, frameTimingSource, timedFrames > 0 ? null : frameTimingReason);
                ft["warmup"] = new Dictionary<string, object> { { "frames", warmupTicks }, { "frameTimingManager", warmupFtmHits }, { "profilerRecorder", warmupRecHits } };
                ft["recordedFrames"] = new Dictionary<string, object> { { "frames", frames }, { "frameTimingManager", ftmFrames }, { "profilerRecorder", recFrames } };
                availability["frameTiming"] = ft;
            }
            if (Has(Collectors.Network)) availability["network"] = Availability(netPeersSeen, netPeersSeen ? "ZNet.GetNetStats" : null, netPeersSeen ? null : "No peers connected (single player), so there is no network traffic to measure.");
            if (Has(Collectors.MemoryGC)) availability["allocationRate"] = Availability(allocAvailable, allocAvailable ? AllocationCounter.Source : null, allocReason);
            if (Has(Collectors.RenderCounters)) availability["renderCounters"] = Availability(renderReason == null || renderReason.StartsWith("No data from", StringComparison.Ordinal), "ProfilerRecorder", renderReason);
            summary["availability"] = availability;
            if (frameOverflow) flags += "collection_frame_capacity_exceeded;";
            if (table.CapacityExceeded) flags += "collection_sample_capacity_exceeded;";

            // Per-sample summaries.
            var columns = new Dictionary<string, object>();
            for (int c = 0; c < table.Columns.Length; c++)
            {
                if (c == cT || c == cBiome || c == cZoneX || c == cZoneY || c == cX || c == cY || c == cZ) continue;
                double mean, min, max; int present;
                if (table.Summarize(c, out mean, out min, out max, out present))
                    columns[table.Columns[c]] = new Dictionary<string, object> { { "mean", Round(mean) }, { "min", Round(min) }, { "max", Round(max) }, { "samples", present } };
            }
            summary["samples"] = columns;
            if (table.Count > 0) export.Files.Add(new ExtraFile("samples.csv", WriteSamples));
            AddLine(lines, columns, "process_cpu_pct", "Process CPU (all cores)", "%", "F1");
            AddLine(lines, columns, "working_set_mb", "Working set", " MB", "F0");
            AddHeapLine(lines, columns);
            AddLine(lines, columns, "unity_alloc_mb", "Unity memory", " MB", "F0");
            AddLine(lines, columns, "alloc_kb_per_frame", AllocationCounter.Mode == AllocationCounter.Kind.Heap ? "Allocation (GC heap growth, approximate)" : "Main-thread allocation", " KB/frame", "F1");
            AddLine(lines, columns, "draw_calls", "Draw calls", "", "F0");
            AddLine(lines, columns, "ping_ms", "Ping", " ms", "F0");
            AddLine(lines, columns, "instances", "Scene instances", "", "F0");

            // CPU/GPU split.
            int framesWithTiming = Math.Min(frameMs.Length, frameCapacity);
            if (cpuMain != null && timedFrames == 0) cpuMain = cpuRender = gpu = null;
            if (cpuMain != null)
            {
                double cpuMean = MeanPositive(cpuMain, framesWithTiming), renderMean = MeanPositive(cpuRender, framesWithTiming), gpuMean = MeanPositive(gpu, framesWithTiming);
                string bound = double.IsNaN(cpuMean) || double.IsNaN(gpuMean) ? "unknown" :
                    gpuMean > cpuMean * 1.1 ? "GPU-bound likely" : cpuMean > gpuMean * 1.1 ? "CPU-bound likely" : "balanced";
                summary["frameTiming"] = new Dictionary<string, object>
                {
                    { "source", frameTimingSource }, { "cpuMainMeanMs", Round(cpuMean) }, { "cpuRenderMeanMs", Round(renderMean) },
                    { "gpuMeanMs", Round(gpuMean) }, { "verdict", bound },
                    { "framesWithData", timedFrames },
                    { "note", "FrameTimingManager values are the newest completed frame's timings and can lag the recorded frame by a few frames; profiler recorder values are for the previous frame." }
                };
                lines.Add(string.Format(CultureInfo.InvariantCulture, "CPU main / render / GPU: {0} / {1} / {2} ms ({3})", F(cpuMean, "F2"), F(renderMean, "F2"), F(gpuMean, "F2"), bound));
                export.FrameColumns.Add(new FrameColumn("cpu_main_ms", cpuMain, framesWithTiming));
                export.FrameColumns.Add(new FrameColumn("cpu_render_ms", cpuRender, framesWithTiming));
                export.FrameColumns.Add(new FrameColumn("gpu_ms", gpu, framesWithTiming));
            }
            if (gcFrame != null && Has(Collectors.MemoryGC)) export.FrameColumns.Add(new FrameColumn("gc", gcFrame, framesWithTiming));

            // Hitches.
            List<Hitch> hitches = null;
            if (Has(Collectors.Hitches))
            {
                HitchSummary hs;
                hitches = HitchDetector.Detect(frameMs, HitchThresholdMs, out hs, gcFrame, cpuMain, gpu);
                foreach (Hitch h in hitches) h.Context = ContextAt(h.EndSeconds);
                summary["hitches"] = new Dictionary<string, object>
                {
                    { "count", hs.Count }, { "perMinute", Round(hs.PerMinute) }, { "worstMs", Round(hs.WorstMs) }, { "excessMs", Round(hs.ExcessMs) },
                    { "withGc", hs.WithGc }, { "gpuSlower", hs.GpuSlower }, { "truncated", hs.Truncated },
                    { "rule", "frame > max(" + HitchThresholdMs.ToString("0.##", CultureInfo.InvariantCulture) + " ms, " +
                        hs.Factor.ToString("0.##", CultureInfo.InvariantCulture) + " x median of the previous " + hs.Window + " frames)" }
                };
                lines.Add(string.Format(CultureInfo.InvariantCulture, "Hitches: {0} ({1:F1}/min), worst {2:F1} ms, {3} with GC", hs.Count, hs.PerMinute, hs.WorstMs, hs.WithGc));
                List<Hitch> found = hitches;
                if (hitches.Count > 0) export.Files.Add(new ExtraFile("hitches.csv", w => WriteHitches(w, found, Tools)));
            }

            // Slow spots from the position timeline.
            if (cX >= 0 && table.Count > 0)
            {
                string[] biomes = new string[table.Count];
                for (int r = 0; r < table.Count; r++) biomes[r] = BiomeName(table.Get(r, cBiome));
                List<SlowSpot> spots = SlowSpots.Find(table.Column(cZoneX), table.Column(cZoneY), biomes, table.Column(cX), table.Column(cZ), table.Column(cFrames), table.Column(cAvg));
                summary["slowSpots"] = spots.Select(s => new Dictionary<string, object>
                {
                    { "zoneX", s.ZoneX }, { "zoneY", s.ZoneY }, { "biome", s.Biome }, { "x", s.X }, { "z", s.Z },
                    { "samples", s.Samples }, { "averageMs", Round(s.AverageMs) }, { "averageFps", Round(s.AverageFps) }
                }).ToArray();
                if (spots.Count == 1)
                    lines.Add(string.Format(CultureInfo.InvariantCulture, "Position: one zone visited ({0} zone {1},{2}, {3:F1} FPS); move between zones to compare spots", spots[0].Biome ?? "unknown biome", spots[0].ZoneX, spots[0].ZoneY, spots[0].AverageFps));
                else if (spots.Count > 1)
                    lines.Add(string.Format(CultureInfo.InvariantCulture, "Slowest spot of {0} zones: {1} zone {2},{3} at {4:F1} FPS", spots.Count, spots[0].Biome ?? "unknown biome", spots[0].ZoneX, spots[0].ZoneY, spots[0].AverageFps));
            }

            if (Diagnose != null) Diagnose.Export(export, summary, lines, ref flags);
            if (Tools != null) Tools.Finish(export, summary, lines, hitches, elapsed, ref flags);

            summary["files"] = export.Files.Select(f => f.Name).ToArray();
            lines.Add(string.Format(CultureInfo.InvariantCulture, "Collection: {0} | overhead {1:F3} ms/frame", PresetName, frames > 0 ? selfTicks * msPerTick / frames : 0));
            export.Summary = summary;
            export.SummaryText = string.Join("\n", lines.ToArray());
            return export;
        }

        private static Dictionary<string, object> Availability(bool available, string source, string reason)
        {
            var d = new Dictionary<string, object> { { "available", available } };
            if (source != null) d["source"] = source;
            if (reason != null) d["reason"] = reason;
            return d;
        }

        private static void AddLine(List<string> lines, Dictionary<string, object> columns, string key, string label, string unit, string format)
        {
            object value;
            if (!columns.TryGetValue(key, out value)) return;
            var d = (Dictionary<string, object>)value;
            if (d["mean"] == null) return;
            lines.Add(label + ": " + Convert.ToDouble(d["mean"]).ToString(format, CultureInfo.InvariantCulture) + unit + " mean (" +
                Convert.ToDouble(d["min"]).ToString(format, CultureInfo.InvariantCulture) + " to " + Convert.ToDouble(d["max"]).ToString(format, CultureInfo.InvariantCulture) + ")");
        }

        private static void AddHeapLine(List<string> lines, Dictionary<string, object> columns)
        {
            object used, heap;
            if (!columns.TryGetValue("mono_used_mb", out used) || ((Dictionary<string, object>)used)["mean"] == null) return;
            string text = "GC heap: used " + Convert.ToDouble(((Dictionary<string, object>)used)["mean"]).ToString("F0", CultureInfo.InvariantCulture);
            if (columns.TryGetValue("mono_heap_mb", out heap) && ((Dictionary<string, object>)heap)["mean"] != null)
                text += " of " + Convert.ToDouble(((Dictionary<string, object>)heap)["mean"]).ToString("F0", CultureInfo.InvariantCulture);
            lines.Add(text + " MB mean");
        }

        private string ContextAt(double seconds)
        {
            if (cX < 0 || table.Count == 0) return "";
            for (int r = 0; r < table.Count; r++)
            {
                if (table.Get(r, cT) < seconds) continue;
                double zx = table.Get(r, cZoneX);
                if (double.IsNaN(zx)) return "";
                return BiomeName(table.Get(r, cBiome)) + " zone " + zx.ToString("0", CultureInfo.InvariantCulture) + "," + table.Get(r, cZoneY).ToString("0", CultureInfo.InvariantCulture);
            }
            return "";
        }

        private static string BiomeName(double value)
        {
            if (double.IsNaN(value)) return null;
            return ((Heightmap.Biome)(int)value).ToString();
        }

        private void WriteSamples(TextWriter writer)
        {
            writer.WriteLine(string.Join(",", table.Columns));
            var cells = new string[table.Columns.Length];
            for (int r = 0; r < table.Count; r++)
            {
                for (int c = 0; c < cells.Length; c++)
                {
                    double v = table.Get(r, c);
                    cells[c] = c == cBiome ? (BiomeName(v) ?? "") : Cell(v);
                }
                writer.WriteLine(string.Join(",", cells));
            }
        }

        private static void WriteHitches(TextWriter writer, List<Hitch> hitches, ToolHost tools)
        {
            writer.WriteLine("frame_index,end_seconds,frame_ms,baseline_ms,gc,gpu_slower,labels,context");
            foreach (Hitch h in hitches)
                writer.WriteLine(string.Join(",", new[]
                {
                    h.FrameIndex.ToString(CultureInfo.InvariantCulture), Cell(h.EndSeconds), Cell(h.Ms), Cell(h.BaselineMs),
                    h.CoincidedWithGc ? "1" : "0", h.GpuSlowerThanCpu ? "1" : "0", Csv(HitchDetector.Labels(h) + (tools == null ? "" : tools.HitchLabels(h.FrameIndex))), Csv(h.Context)
                }));
        }

        internal static string Cell(double v)
        {
            return double.IsNaN(v) || double.IsInfinity(v) ? "" : v.ToString("0.####", CultureInfo.InvariantCulture);
        }

        internal static string Csv(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) < 0 ? s : "\"" + s.Replace("\"", "\"\"") + "\"";
        }

        private static double MeanPositive(float[] values, int count)
        {
            double sum = 0; int n = 0;
            for (int i = 0; i < count && i < values.Length; i++) if (values[i] > 0) { sum += values[i]; n++; }
            return n == 0 ? double.NaN : sum / n;
        }

        // JSON has no NaN: missing values serialize as null.
        internal static object Round(double v) { return double.IsNaN(v) || double.IsInfinity(v) ? (object)null : Math.Round(v, 4); }
        private static string F(double v, string format) { return double.IsNaN(v) ? "n/a" : v.ToString(format, CultureInfo.InvariantCulture); }
    }
}
