using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using ValheimPerformanceMonitor.Core;
using EventLog = ValheimPerformanceMonitor.Core.EventLog;

namespace ValheimPerformanceMonitor.Tools
{
    internal sealed class PhaseTime
    {
        public string Name;
        public double AtSeconds;   // since the process started
        public double Ms;
    }

    internal sealed class BundleLoad
    {
        public string File;
        public string Mod;
        public double Ms;
        public double AtSeconds;
    }

    // Game hooks shared by the tools: events stamped with the frame they happened in (hitch causes),
    // what the main thread is doing (stall reports) and startup timings (load times). Each patch is
    // applied on its own so a missing method only loses that one hook.
    internal static class GameHooks
    {
        public const string HarmonyId = "GoodEnoughForNow.ValheimPerformanceMonitor.hooks";
        public const int ZoneSpawn = 0, LocationSpawn = 1, DungeonGenerate = 2, WorldSave = 3, ProfileSave = 4, ObjectsCreated = 5, BundleLoaded = 6, ExplicitGc = 7;
        public static readonly string[] Names = { "zone_spawn", "location_spawn", "dungeon_generate", "world_save", "profile_save", "objects_created", "asset_bundle_load", "explicit_gc" };

        public static readonly EventLog Events = new EventLog(65536);
        // Set by the hitch-causes collector while a run records.
        public static bool Recording;
        public static readonly StallTracker Stalls = new StallTracker(2, 5);

        public static readonly List<PhaseTime> Phases = new List<PhaseTime>();
        public static readonly List<BundleLoad> StartupBundles = new List<BundleLoad>();
        public static int StartupBundlesDropped;
        // Set by the load-times tool after the first world finished loading.
        public static bool StartupOver;
        public static long WorldLoadStartTicks;
        public static string WorldLoadKind = "";

        // Code that called GC.Collect while a run recorded, by mod (read and cleared by the GC tool).
        public static readonly Dictionary<string, int> ExplicitGcCallers = new Dictionary<string, int>();
        // Per thread, so a GC.Collect on a worker thread cannot hide one made on the main thread.
        [ThreadStatic] private static bool inExplicitGc;

        public static readonly List<string> Installed = new List<string>();
        public static readonly List<string> Missing = new List<string>();

        private static int mainThread;
        private static double processOffset;
        private static Harmony harmony;
        private static readonly Dictionary<MethodBase, string> activities = new Dictionary<MethodBase, string>();
        private static readonly Dictionary<MethodBase, int> codes = new Dictionary<MethodBase, int>();
        private static readonly Dictionary<MethodBase, string> phaseNames = new Dictionary<MethodBase, string>();
        private static Func<ZNetScene, int> instanceCount;

        private static bool OnMain { get { return Thread.CurrentThread.ManagedThreadId == mainThread; } }

        // Seconds since the process started for a Stopwatch timestamp.
        public static double SinceStart(long ticks) { return (double)ticks / Stopwatch.Frequency + processOffset; }

        public static void Install()
        {
            if (harmony != null) return;
            Installed.Clear();
            Missing.Clear();
            mainThread = Thread.CurrentThread.ManagedThreadId;
            try
            {
                double sinceStart = (DateTime.Now - Process.GetCurrentProcess().StartTime).TotalSeconds;
                processOffset = sinceStart - (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
            }
            catch { processOffset = 0; }
            harmony = new Harmony(HarmonyId);

            Activity(typeof(ZoneSystem), "SpawnZone", "zone spawn", -1);
            Patch(Find(typeof(ZoneSystem), "SpawnZone"), null, "SpawnZoneDone");
            Activity(typeof(ZoneSystem), "SpawnLocation", "location spawn", LocationSpawn);
            Activity(typeof(ZoneSystem), "SpawnProxyLocation", "location spawn", LocationSpawn);
            Activity(typeof(DungeonGenerator), "Generate", "dungeon generation", DungeonGenerate);
            Activity(typeof(ZNet), "SaveWorld", "world save", WorldSave);
            Activity(typeof(Game), "SavePlayerProfile", "profile save", ProfileSave);
            Activity(typeof(ZNetScene), "CreateObjects", "object creation", -1);
            Activity(typeof(ZNetScene), "RemoveObjects", "object removal", -1);
            Activity(typeof(ZoneSystem), "GenerateLocations", "location generation", -1);
            Activity(typeof(FejdStartup), "LoadMainScene", "loading the world scene", -1);
            Activity(typeof(ZNet), "LoadWorld", "world file load", -1);
            try
            {
                var field = AccessTools.FieldRefAccess<ZNetScene, Dictionary<ZDO, ZNetView>>("m_instances");
                instanceCount = scene => { Dictionary<ZDO, ZNetView> d = field(scene); return d == null ? 0 : d.Count; };
                Patch(Find(typeof(ZNetScene), "CreateObjects"), "CountBefore", "CountAfter");
            }
            catch (Exception ex) { Missing.Add("ZNetScene.m_instances: " + ex.Message); }

            Phase(typeof(FejdStartup), "Awake", "Main menu: FejdStartup.Awake");
            Phase(typeof(FejdStartup), "Start", "Main menu: FejdStartup.Start");
            Phase(typeof(ObjectDB), "Awake", "ObjectDB.Awake (items and recipes)");
            Phase(typeof(ZNetScene), "Awake", "ZNetScene.Awake (prefabs)");
            Phase(typeof(ZNet), "Awake", "ZNet.Awake (network)");
            Phase(typeof(ZNet), "LoadWorld", "ZNet.LoadWorld (world file)");
            Phase(typeof(ZoneSystem), "Start", "ZoneSystem.Start");
            Phase(typeof(Player), "OnSpawned", "Player.OnSpawned");

            foreach (string name in new[] { "OnWorldStart", "OnJoinStart" })
                Patch(Find(typeof(FejdStartup), name), "WorldLoadStarting", null);

            foreach (MethodInfo m in typeof(UnityEngine.AssetBundle).GetMethods(BindingFlags.Public | BindingFlags.Static))
                if ((m.Name == "LoadFromFile" || m.Name == "LoadFromMemory" || m.Name == "LoadFromStream") && m.ReturnType == typeof(UnityEngine.AssetBundle))
                    Patch(m, "BundleBefore", "BundleAfter");

            foreach (MethodInfo m in typeof(GC).GetMethods(BindingFlags.Public | BindingFlags.Static))
                if (m.Name == "Collect") Patch(m, "ExplicitGcBefore", "ExplicitGcAfter");
        }

        public static void Uninstall()
        {
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
            harmony = null;
        }

        private static void Activity(Type type, string name, string label, int code)
        {
            List<MethodInfo> methods = AccessTools.GetDeclaredMethods(type).Where(m => m.Name == name && !m.IsGenericMethodDefinition && !m.IsAbstract).ToList();
            if (methods.Count == 0) { Missing.Add(type.Name + "." + name); return; }
            foreach (MethodInfo m in methods)
            {
                activities[m] = label;
                if (code >= 0) codes[m] = code;
                Patch(m, "ActivityBefore", "ActivityAfter");
            }
        }

        private static void Phase(Type type, string name, string label)
        {
            MethodInfo m = Find(type, name);
            if (m == null) return;
            phaseNames[m] = label;
            try
            {
                harmony.Patch(m,
                    prefix: new HarmonyMethod(typeof(GameHooks), "PhaseBefore") { priority = Priority.First },
                    postfix: new HarmonyMethod(typeof(GameHooks), "PhaseAfter") { priority = Priority.Last });
                Installed.Add(type.Name + "." + name + " (timing)");
            }
            catch (Exception ex) { Missing.Add(type.Name + "." + name + ": " + ex.Message); }
        }

        // Looks up a game method by name. A missing method, or one another mod has overloaded so the name is
        // ambiguous, is recorded in Missing and skipped instead of stopping the rest of the install.
        private static MethodInfo Find(Type type, string name)
        {
            MethodInfo m = null;
            try { m = AccessTools.Method(type, name); }
            catch (Exception ex) { Missing.Add(type.Name + "." + name + ": " + ex.Message); return null; }
            if (m == null) Missing.Add(type.Name + "." + name);
            return m;
        }

        private static void Patch(MethodBase m, string prefix, string postfix)
        {
            if (m == null) return;
            try
            {
                harmony.Patch(m, prefix == null ? null : new HarmonyMethod(typeof(GameHooks), prefix), postfix == null ? null : new HarmonyMethod(typeof(GameHooks), postfix));
                Installed.Add(m.DeclaringType.Name + "." + m.Name);
            }
            catch (Exception ex) { Missing.Add(m.DeclaringType.Name + "." + m.Name + ": " + ex.Message); }
        }

        private static void Add(int code, int value)
        {
            if (Recording && OnMain) Events.Add(ToolServices.Frame, code, value);
        }

        // Activity: what the main thread is inside, restored on the way out.
        private static void ActivityBefore(MethodBase __originalMethod, out string __state)
        {
            __state = null;
            if (!OnMain) return;
            string label;
            if (!activities.TryGetValue(__originalMethod, out label)) return;
            __state = Stalls.Activity;
            Stalls.SetActivity(label);
        }

        private static void ActivityAfter(MethodBase __originalMethod, string __state)
        {
            if (__state == null) return;
            Stalls.SetActivity(__state);
            int code;
            string label;
            // A nested call of the same kind (one overload calling another) counts once.
            if (codes.TryGetValue(__originalMethod, out code) && activities.TryGetValue(__originalMethod, out label) && label != __state) Add(code, 1);
        }

        private static void SpawnZoneDone(bool __result) { if (__result) Add(ZoneSpawn, 1); }

        // Not __state: Harmony shares one __state per patch class and method, and ActivityBefore already uses it
        // as a string on CreateObjects. A second type there makes the patched method invalid IL under Mono.
        private static int instancesBefore = -1;

        private static void CountBefore(ZNetScene __instance)
        {
            instancesBefore = Recording && OnMain && instanceCount != null ? instanceCount(__instance) : -1;
        }

        private static void CountAfter(ZNetScene __instance)
        {
            if (instancesBefore < 0) return;
            int created = instanceCount(__instance) - instancesBefore;
            if (created > 0) Add(ObjectsCreated, created);
        }

        // Start times are kept here rather than in Harmony's __state: in large modpacks another patch on the
        // same method can leave __state unset, which turned "seconds since launch" into a step duration.
        private static readonly Dictionary<MethodBase, List<long>> phaseStarts = new Dictionary<MethodBase, List<long>>();
        public static int PhasesUnpaired;

        private static void PhaseBefore(MethodBase __originalMethod)
        {
            if (!OnMain) return;
            List<long> starts;
            if (!phaseStarts.TryGetValue(__originalMethod, out starts)) phaseStarts[__originalMethod] = starts = new List<long>();
            if (starts.Count < 16) starts.Add(Stopwatch.GetTimestamp());
        }

        private static void PhaseAfter(MethodBase __originalMethod)
        {
            long end = Stopwatch.GetTimestamp();
            if (!OnMain) return;
            List<long> starts;
            if (!phaseStarts.TryGetValue(__originalMethod, out starts) || starts.Count == 0) { PhasesUnpaired++; return; }
            long start = starts[starts.Count - 1];
            starts.RemoveAt(starts.Count - 1);
            string name;
            if (!phaseNames.TryGetValue(__originalMethod, out name) || Phases.Count >= 128) return;
            Phases.Add(new PhaseTime { Name = name, AtSeconds = SinceStart(start), Ms = (end - start) * 1000.0 / Stopwatch.Frequency });
        }

        private static void WorldLoadStarting(MethodBase __originalMethod)
        {
            WorldLoadStartTicks = Stopwatch.GetTimestamp();
            WorldLoadKind = __originalMethod.Name == "OnJoinStart" ? "join" : "start";
        }

        private static void BundleBefore(out long __state) { __state = Stopwatch.GetTimestamp(); }

        private static void BundleAfter(object[] __args, long __state)
        {
            long end = Stopwatch.GetTimestamp();
            double ms = (end - __state) * 1000.0 / Stopwatch.Frequency;
            Add(BundleLoaded, (int)Math.Round(ms));
            if (StartupOver) return;
            if (StartupBundles.Count >= 1000) { StartupBundlesDropped++; return; }
            string file = __args != null && __args.Length > 0 && __args[0] is string ? System.IO.Path.GetFileName((string)__args[0]) : "(memory or stream)";
            StartupBundles.Add(new BundleLoad { File = file, Mod = CallerMod(), Ms = ms, AtSeconds = SinceStart(__state) });
        }

        // Overloads call each other; the outermost call counts. The stack walk only runs while recording.
        private static void ExplicitGcBefore(out bool __state)
        {
            __state = !inExplicitGc;
            if (!__state) return;
            inExplicitGc = true;
            if (!Api.VpmApi.IsRecording || !OnMain) return;
            Add(ExplicitGc, 1);
            string mod = CallerMod();
            int count;
            ExplicitGcCallers.TryGetValue(mod, out count);
            ExplicitGcCallers[mod] = count + 1;
        }

        private static void ExplicitGcAfter(bool __state) { if (__state) inExplicitGc = false; }

        // The mod assembly that made the call (first mod frame on the stack); used for bundle loads and GC.Collect.
        private static string CallerMod()
        {
            try
            {
                var trace = new StackTrace(2, false);
                Assembly own = typeof(GameHooks).Assembly;
                for (int i = 0; i < trace.FrameCount; i++)
                {
                    MethodBase m = trace.GetFrame(i).GetMethod();
                    if (m == null || m.DeclaringType == null) continue;
                    Assembly a = m.DeclaringType.Assembly;
                    if (a == own || a.IsDynamic) continue;
                    if (Plugin.IsModAssembly(a)) return a.GetName().Name;
                }
            }
            catch { }
            return "(unknown)";
        }
    }
}
