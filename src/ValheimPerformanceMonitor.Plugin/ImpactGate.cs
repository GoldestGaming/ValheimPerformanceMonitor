using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using HarmonyLib;
using ValheimPerformanceMonitor.Core;
using UnityEngine;

namespace ValheimPerformanceMonitor
{
    // Switches one mod's per-frame code off and on without changing any patch order: each of the mod's
    // Harmony prefixes, postfixes and finalizers, and its MonoBehaviour Update, LateUpdate, FixedUpdate and
    // OnGUI, gets a gate prefix that reads one flag. Flipping the flag costs nothing, so the impact test can
    // switch every few seconds; the gates go on once before the test and come off after it.
    //
    // Left running (reported as not switched): passthrough postfixes and exception finalizers (their return
    // value is the game's), coroutines (gating MoveNext would end them), transpilers (they rewrite game code)
    // and every patch on a method one of those shares, so a prefix's state never reaches a postfix that
    // missed it. One-time and world-changing code (Awake, Start, saving, loading, spawning, damage, building
    // support and wear) is never gated either: skipping it could leave an object, a building or a save
    // without the mod's part.
    internal static class ImpactGate
    {
        public const string HarmonyId = "GoodEnoughForNow.ValheimPerformanceMonitor.impact";

        // True while the tested mod's code is skipped. Main thread writes; gates read it on any thread.
        internal static volatile bool Off;
        // Frame and time of the last save that started (windows that saw one, or start soon after, are rejected).
        internal static int LastSaveFrame = -1;
        internal static float LastSaveTime = -1000f;
        // Calls through any gate, on or off: zero over a window means none of the mod's switched code ran.
        internal static int Calls;

        private static Harmony harmony;
        private static readonly List<MethodBase> patched = new List<MethodBase>();
        private static List<Step> queue;
        private static int next;
        private static HashSet<string> skipKeys;
        private static bool saveHooks;

        private static readonly string[] OneTimeExact = { "Awake", "Start", "OnEnable", "OnDisable", "OnDestroy", "OnApplicationQuit", "Reset", "OnValidate", ".ctor", ".cctor" };
        private static readonly string[] OneTimeParts = { "Save", "Load", "Serializ", "Logout", "Shutdown", "Quit", "Disconnect", "Destroy", "Spawn", "Create", "Init", "Register", "Setup", "Connect", "Instantiate", "Prepare", "Damage", "Support", "Repair", "Remove", "Death", "OnDie", "Drop" };
        private static readonly string[] UnityMessages = { "Update", "LateUpdate", "FixedUpdate", "OnGUI" };

        internal sealed class Target
        {
            public MethodBase Method;
            public bool BoolPrefix;
            public string Key, Name;
        }

        internal sealed class ModPlan
        {
            public string Owner;
            public readonly List<Target> Gates = new List<Target>();
            // Game methods whose replacement is rebuilt so an inlined copy of a gated patch is replaced.
            public readonly List<MethodBase> Originals = new List<MethodBase>();
            public int NotSwitched, Coroutines, Transpilers, OneTime;
            public bool MonoModHooks;
            public bool Testable { get { return Gates.Count > 0; } }
        }

        private struct Step { public MethodBase Method; public bool Gate, BoolPrefix; public string Key, Name; }

        internal static bool Active { get { return harmony != null; } }

        internal static bool IsOneTime(MethodBase original)
        {
            string name = original.Name;
            if (OneTimeExact.Contains(name)) return true;
            foreach (string part in OneTimeParts)
                if (name.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            Type type = original.DeclaringType;
            return type == typeof(FejdStartup) || type == typeof(WearNTear) || type == typeof(Destructible);
        }

        // Every mod with code this test can switch, or that it has to report as not switchable.
        internal static List<ModPlan> Scan(Func<Assembly, bool> isModAssembly)
        {
            string unusedA, unusedB;
            skipKeys = PatchGuard.LoadSkips(out unusedA, out unusedB);
            var plans = new Dictionary<string, ModPlan>(StringComparer.Ordinal);
            var pluginNames = new Dictionary<Assembly, string>();
            foreach (PluginInfo info in Chainloader.PluginInfos.Values)
                if (info.Instance != null && !pluginNames.ContainsKey(info.Instance.GetType().Assembly))
                    pluginNames[info.Instance.GetType().Assembly] = info.Metadata.Name;
            Assembly self = typeof(ImpactGate).Assembly;
            Func<Assembly, string, string> ownerName = (assembly, fallback) =>
            {
                string name;
                return pluginNames.TryGetValue(assembly, out name) ? name : fallback ?? assembly.GetName().Name;
            };
            Func<string, ModPlan> plan = owner =>
            {
                ModPlan p;
                if (!plans.TryGetValue(owner, out p)) plans[owner] = p = new ModPlan { Owner = owner };
                return p;
            };

            // Per patch method: the originals it is on, and whether any of them forbids gating it.
            var blocked = new HashSet<MethodInfo>();
            var candidates = new Dictionary<MethodInfo, KeyValuePair<string, bool>>();
            var originalsOf = new Dictionary<MethodInfo, List<MethodBase>>();
            foreach (MethodBase original in Harmony.GetAllPatchedMethods().ToList())
            {
                Patches info = Harmony.GetPatchInfo(original);
                if (info == null) continue;
                bool oneTime = IsOneTime(original);
                // owner -> its patch methods on this original, and whether all of them can be gated.
                var byOwner = new Dictionary<string, List<MethodInfo>>(StringComparer.Ordinal);
                var ownerOk = new Dictionary<string, bool>(StringComparer.Ordinal);
                foreach (Patch patch in info.Prefixes.Concat(info.Postfixes).Concat(info.Finalizers))
                {
                    if (patch.owner == null || patch.owner.StartsWith("GoodEnoughForNow.ValheimPerformanceMonitor", StringComparison.Ordinal)) continue;
                    MethodInfo method = patch.PatchMethod;
                    if (method == null || method.DeclaringType == null || method.DeclaringType.Assembly == self || !isModAssembly(method.DeclaringType.Assembly)) continue;
                    string owner = ownerName(method.DeclaringType.Assembly, patch.owner);
                    List<MethodInfo> list;
                    if (!byOwner.TryGetValue(owner, out list)) { byOwner[owner] = list = new List<MethodInfo>(); ownerOk[owner] = true; }
                    list.Add(method);
                    string kind = info.Prefixes.Contains(patch) ? "prefix" : info.Postfixes.Contains(patch) ? "postfix" : "finalizer";
                    bool boolPrefix = kind == "prefix" && method.ReturnType == typeof(bool);
                    bool gateable = method.ReturnType == typeof(void) || boolPrefix;
                    if (!gateable || oneTime) ownerOk[owner] = false;
                    if (!candidates.ContainsKey(method))
                        candidates[method] = new KeyValuePair<string, bool>(owner, boolPrefix);
                    List<MethodBase> on;
                    if (!originalsOf.TryGetValue(method, out on)) originalsOf[method] = on = new List<MethodBase>();
                    on.Add(original);
                }
                foreach (KeyValuePair<string, List<MethodInfo>> entry in byOwner)
                    if (!ownerOk[entry.Key])
                    {
                        foreach (MethodInfo m in entry.Value) blocked.Add(m);
                        if (oneTime) plan(entry.Key).OneTime += entry.Value.Count;
                    }
                foreach (Patch patch in info.Transpilers)
                {
                    if (patch.owner == null || patch.owner.StartsWith("GoodEnoughForNow.ValheimPerformanceMonitor", StringComparison.Ordinal)) continue;
                    MethodInfo method = patch.PatchMethod;
                    if (method != null && method.DeclaringType != null && !isModAssembly(method.DeclaringType.Assembly)) continue;
                    string owner = method == null || method.DeclaringType == null ? patch.owner : ownerName(method.DeclaringType.Assembly, patch.owner);
                    plan(owner).Transpilers++;
                }
            }
            var seen = new HashSet<MethodBase>();
            foreach (KeyValuePair<MethodInfo, KeyValuePair<string, bool>> c in candidates)
            {
                ModPlan p = plan(c.Value.Key);
                if (blocked.Contains(c.Key))
                {
                    // One-time patches were counted above; the rest share a method with code that cannot be switched.
                    if (!originalsOf[c.Key].All(IsOneTime)) p.NotSwitched++;
                    continue;
                }
                // A game method that crashed while being patched before stays untouched, and so do the gates that
                // would need it rebuilt.
                if (originalsOf[c.Key].Any(o => { string k = PatchGuard.MethodKey(o); return k == null || PatchGuard.Skipped(skipKeys, k); })) { p.NotSwitched++; continue; }
                if (!AddGate(p, seen, c.Key, c.Value.Value, c.Key.DeclaringType.FullName + "." + c.Key.Name)) { p.NotSwitched++; continue; }
                foreach (MethodBase original in originalsOf[c.Key])
                    if (!p.Originals.Contains(original)) p.Originals.Add(original);
            }

            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly == self || !isModAssembly(assembly)) continue;
                string owner = ownerName(assembly, null);
                bool monoMod = false;
                try { monoMod = assembly.GetReferencedAssemblies().Any(r => r.Name.StartsWith("MMHOOK", StringComparison.OrdinalIgnoreCase)); }
                catch (Exception) { }
                ModPlan p = null;
                if (monoMod) { p = plan(owner); p.MonoModHooks = true; }
                foreach (Type type in DiagnoseProfiler.SafeTypes(assembly))
                {
                    if (type.ContainsGenericParameters) continue;
                    try
                    {
                        if (typeof(MonoBehaviour).IsAssignableFrom(type))
                            foreach (string message in UnityMessages)
                            {
                                MethodInfo method = type.GetMethod(message, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                                if (method == null || method.ReturnType != typeof(void)) continue;
                                if (p == null) p = plan(owner);
                                if (!AddGate(p, seen, method, false, type.FullName + "." + message)) p.NotSwitched++;
                            }
                        if (type.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false) && typeof(System.Collections.IEnumerator).IsAssignableFrom(type))
                        {
                            if (p == null) p = plan(owner);
                            p.Coroutines++;
                        }
                    }
                    catch (Exception) { }
                }
            }
            // A mod with only coroutines and nothing else per frame is not worth a row.
            return plans.Values.Where(p => p.Testable || p.Transpilers > 0 || p.MonoModHooks).ToList();
        }

        private static bool AddGate(ModPlan p, HashSet<MethodBase> seen, MethodBase method, bool boolPrefix, string name)
        {
            if (!seen.Add(method)) return true;
            if (method.IsAbstract || method.ContainsGenericParameters || (method.DeclaringType != null && method.DeclaringType.ContainsGenericParameters)) return false;
            if ((method.GetMethodImplementationFlags() & (MethodImplAttributes.InternalCall | MethodImplAttributes.Native | MethodImplAttributes.Runtime)) != 0) return false;
            if ((method.Attributes & MethodAttributes.PinvokeImpl) != 0) return false;
            try { if (method.GetMethodBody() == null) return false; } catch (Exception) { return false; }
            string key = PatchGuard.MethodKey(method);
            if (key == null || PatchGuard.Skipped(skipKeys, key)) return false;
            p.Gates.Add(new Target { Method = method, BoolPrefix = boolPrefix, Key = key, Name = name });
            return true;
        }

        // Queues the gates for one mod; PatchStep applies them a slice at a time.
        internal static void Begin(ModPlan plan)
        {
            Restore();
            Off = false;
            harmony = new Harmony(HarmonyId);
            InstallSaveHooks();
            queue = new List<Step>();
            foreach (Target t in plan.Gates)
                queue.Add(new Step { Method = t.Method, Gate = true, BoolPrefix = t.BoolPrefix, Key = t.Key, Name = t.Name });
            // Rebuilding each game method's patched copy makes it call the gated patch methods, even where the
            // JIT had inlined a small one when the mod first patched it.
            foreach (MethodBase original in plan.Originals)
                queue.Add(new Step { Method = original, Gate = false, Key = PatchGuard.MethodKey(original), Name = original.DeclaringType.Name + "." + original.Name });
            next = 0;
        }

        // Applies gates until the time budget (seconds) is spent. True when all are in.
        internal static bool PatchStep(double budget, out int failed)
        {
            failed = 0;
            if (queue == null) return true;
            float end = Time.realtimeSinceStartup + (float)budget;
            var gateVoid = new HarmonyMethod(typeof(ImpactGate), nameof(GateVoid)) { priority = Priority.First };
            var gateBool = new HarmonyMethod(typeof(ImpactGate), nameof(GateBool)) { priority = Priority.First };
            var touch = new HarmonyMethod(typeof(ImpactGate), nameof(Touch)) { priority = Priority.Last };
            while (next < queue.Count)
            {
                Step s = queue[next++];
                if (!MethodScan.Resolvable(s.Method)) { failed++; continue; }
                try
                {
                    if (s.Key != null) PatchGuard.Write(s.Key, s.Name);
                    if (s.Gate) harmony.Patch(s.Method, prefix: s.BoolPrefix ? gateBool : gateVoid);
                    else harmony.Patch(s.Method, postfix: touch);
                    patched.Add(s.Method);
                }
                catch (Exception ex)
                {
                    failed++;
                    Tools.ToolServices.Log.LogWarning("Mod impact could not switch " + s.Name + ": " + ex.Message);
                }
                if (Time.realtimeSinceStartup >= end) return next >= queue.Count && Finish();
            }
            return Finish();
        }

        private static bool Finish()
        {
            PatchGuard.Clear();
            queue = null;
            return true;
        }

        // Switches the mod back on and removes every gate. Safe to call at any time and more than once.
        internal static void Restore()
        {
            Off = false;
            PatchGuard.Clear();
            queue = null;
            if (harmony == null) return;
            try { harmony.UnpatchSelf(); }
            catch (Exception ex) { Tools.ToolServices.Log.LogWarning("Mod impact gates could not all be removed: " + ex.Message); }
            patched.Clear();
            harmony = null;
            saveHooks = false;
        }

        // Saves run with every mod on: a skipped mod could leave its data out of the save.
        private static void InstallSaveHooks()
        {
            if (saveHooks) return;
            saveHooks = true;
            var before = new HarmonyMethod(typeof(ImpactGate), nameof(SaveStarting)) { priority = Priority.First };
            foreach (KeyValuePair<Type, string> m in new[] { new KeyValuePair<Type, string>(typeof(ZNet), "SaveWorld"), new KeyValuePair<Type, string>(typeof(Game), "SavePlayerProfile"), new KeyValuePair<Type, string>(typeof(Game), "Logout"), new KeyValuePair<Type, string>(typeof(ZNet), "Shutdown") })
            {
                try
                {
                    foreach (MethodInfo method in AccessTools.GetDeclaredMethods(m.Key).Where(x => x.Name == m.Value && !x.IsGenericMethodDefinition && !x.IsAbstract))
                        harmony.Patch(method, prefix: before);
                }
                catch (Exception ex) { Tools.ToolServices.Log.LogWarning("Mod impact save hook " + m.Key.Name + "." + m.Value + " failed: " + ex.Message); }
            }
        }

        private static void SaveStarting()
        {
            Off = false;
            LastSaveFrame = Time.frameCount;
            LastSaveTime = Time.realtimeSinceStartup;
        }

        private static bool GateVoid()
        {
            Calls++;
            return !Off;
        }

        // A gated bool prefix answers "run the original", as if the mod were not installed.
        private static bool GateBool(ref bool __result)
        {
            Calls++;
            if (!Off) return true;
            __result = true;
            return false;
        }

        private static void Touch() { }
    }
}
