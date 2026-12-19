using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Bootstrap;
using HarmonyLib;
using ValheimPerformanceMonitor.Core;
using UnityEngine;

namespace ValheimPerformanceMonitor
{
    // Per-mod self time. Wraps every other mod's Harmony prefix, postfix and finalizer, each mod
    // MonoBehaviour's Update, LateUpdate, FixedUpdate and OnGUI, and mod coroutine MoveNext methods,
    // with a timing prefix and finalizer. Main thread only. Probe cost is calibrated and subtracted.
    internal sealed class DiagnoseProfiler : IDisposable
    {
        public const string HarmonyId = "GoodEnoughForNow.ValheimPerformanceMonitor.diagnose";
        private const int MaxDepth = 256;
        private const int CalibrationDummy = 0, CalibrationOuter = 1, FirstTarget = 2;

        // Probe state is static: Harmony patches call static methods.
        private static bool recording, measureAlloc;
        private static int mainThread;
        private static Dictionary<IntPtr, int> ids = new Dictionary<IntPtr, int>();
        private static long[] selfTicks = new long[0], calls = new long[0], childCalls = new long[0], selfAlloc = new long[0];
        private static int[] methodOwner = new int[0];
        private static long[] bucketSelf = new long[0], bucketCalls = new long[0], bucketChildCalls = new long[0];
        private static int buckets, bucket;
        private static int depth;
        private static readonly int[] stackMethod = new int[MaxDepth];
        private static readonly long[] stackStart = new long[MaxDepth], stackChild = new long[MaxDepth], stackChildCalls = new long[MaxDepth],
            stackAlloc = new long[MaxDepth], stackChildAlloc = new long[MaxDepth];
        private static int sink;

        private readonly Harmony harmony = new Harmony(HarmonyId);
        private readonly HarmonyMethod prefix, finalizer;
        private readonly List<Target> targets = new List<Target>();
        private readonly List<string> owners = new List<string>();
        private readonly Dictionary<string, int> transpilers = new Dictionary<string, int>();
        private readonly List<MethodBase> patched = new List<MethodBase>();
        private int nextPatch, failures, nextUnpatch;
        private string firstFailure;
        private bool collected, calibrated, prepared, disposed;
        private double selfBias, outsideBias, biasSpread, allocBias, fullCallTicks;
        private readonly int[] bucketFrames;
        private double bucketElapsed;
        private long frames;
        private long frameAlloc, lastAllocRead;
        private int lastGcCount;
        private readonly Func<Assembly, bool> isModAssembly;

        // Crash guard. A method that cannot be compiled (for example one that needs a mod that is not
        // installed) closes the game inside Harmony.Patch, where no exception can be caught. The method
        // being patched is written to a file first; if the game dies, the next Diagnose finds the file,
        // adds the method to the skip list and leaves it alone from then on.
        private static readonly string GuardPath = Path.Combine(Plugin.OutputRoot, "diagnose-patching.txt");
        internal static readonly string SkipPath = Path.Combine(Plugin.OutputRoot, "diagnose-skip.txt");
        private HashSet<string> skipKeys = new HashSet<string>(StringComparer.Ordinal);
        private int skippedAfterCrash, skippedUnresolved, skippedMenuOnly;
        private string newlySkipped, newlySkippedType;
        private FileStream guard;

        private struct Target { public MethodBase Method; public string Name; public int Owner; public string Kind; public string Key; }

        public DiagnoseProfiler(double requestedSeconds, Func<Assembly, bool> isModAssembly)
        {
            this.isModAssembly = isModAssembly;
            mainThread = Environment.CurrentManagedThreadId;
            prefix = new HarmonyMethod(typeof(DiagnoseProfiler).GetMethod(nameof(Prefix), BindingFlags.Static | BindingFlags.NonPublic)) { priority = Priority.First };
            finalizer = new HarmonyMethod(typeof(DiagnoseProfiler).GetMethod(nameof(Finalizer), BindingFlags.Static | BindingFlags.NonPublic)) { priority = Priority.Last };
            buckets = (int)Math.Ceiling(requestedSeconds) + 8;
            bucketFrames = new int[buckets];
            // Static probe state from an earlier run must not index into this run's smaller arrays.
            bucket = 0; depth = 0; recording = false;
        }

        // Prepared: warm-up work is finished (successfully or not). Calibrated: probes can record.
        public bool Prepared { get { return prepared || disposed; } }
        public int TargetCount { get { return Math.Max(0, targets.Count - FirstTarget); } }
        public int PatchedCount { get { return Math.Max(0, nextPatch - FirstTarget); } }
        public int ProbesLeft { get { return disposed ? 0 : Math.Max(0, patched.Count - nextUnpatch); } }

        // Warm-up work in time slices. Returns true once targets are patched and probes calibrated.
        public bool PrepareStep(double budgetSeconds)
        {
            if (Prepared) return true;
            double end = Clock + budgetSeconds;
            if (!collected)
            {
                collected = true;
                try { CollectTargets(); }
                catch (Exception ex)
                {
                    firstFailure = "Could not list mod methods: " + ex.GetType().Name + " " + ex.Message;
                    targets.Clear();
                    prepared = true;
                    return true;
                }
                return false;
            }
            while (nextPatch < targets.Count)
            {
                Target target = targets[nextPatch++];
                if (nextPatch > FirstTarget && !MethodScan.Resolvable(target.Method))
                {
                    // Uses a type the game cannot load (usually an optional mod that is not installed).
                    skippedUnresolved++;
                    ids.Remove(target.Method.MethodHandle.Value);
                }
                else
                {
                    try
                    {
                        WriteGuard(target.Key + "\n" + target.Name);
                        harmony.Patch(target.Method, prefix: prefix, finalizer: finalizer);
                        patched.Add(target.Method);
                    }
                    catch (Exception ex)
                    {
                        failures++;
                        if (firstFailure == null) firstFailure = target.Name + ": " + ex.GetType().Name + " " + ex.Message;
                        ids.Remove(target.Method.MethodHandle.Value);
                    }
                }
                if (Clock >= end) return false;
            }
            ClearGuard();
            calibrated = Calibrate();
            prepared = true;
            return true;
        }

        // Called when a preparation step throws: probes stop recording and the run goes ahead without per-mod data.
        public void Abort(Exception ex)
        {
            ClearGuard();
            recording = false;
            calibrated = false;
            prepared = true;
            if (firstFailure == null) firstFailure = "Preparation failed: " + ex.GetType().Name + " " + ex.Message;
        }

        private void CollectTargets()
        {
            LoadSkips();
            ids = new Dictionary<IntPtr, int>();
            owners.Clear();
            targets.Clear();
            var seen = new HashSet<MethodBase>();
            var pluginNames = new Dictionary<Assembly, string>();
            foreach (PluginInfo info in Chainloader.PluginInfos.Values)
                if (info.Instance != null && !pluginNames.ContainsKey(info.Instance.GetType().Assembly))
                    pluginNames[info.Instance.GetType().Assembly] = info.Metadata.Name;
            Assembly self = typeof(DiagnoseProfiler).Assembly;
            Func<Assembly, string, string> ownerName = (assembly, fallback) =>
            {
                string name;
                return pluginNames.TryGetValue(assembly, out name) ? name : fallback ?? assembly.GetName().Name;
            };

            // Calibration methods take the first two ids.
            AddTarget(seen, typeof(DiagnoseProfiler).GetMethod(nameof(CalibrationTarget), BindingFlags.Static | BindingFlags.NonPublic), "VPM calibration", "calibration", "(calibration)");
            AddTarget(seen, typeof(DiagnoseProfiler).GetMethod(nameof(CalibrationOuterTarget), BindingFlags.Static | BindingFlags.NonPublic), "VPM calibration", "calibration", "(calibration)");

            // Main-menu patches cannot run once a world is loaded, so they cost nothing there. Probing
            // them only adds risk: patching blaxxun ItemManager/PieceManager FejdStartup prefixes
            // closed the game inside Mono (12/07), which no managed check can catch.
            bool menuGone = UnityEngine.Object.FindAnyObjectByType<FejdStartup>() == null;
            foreach (MethodBase original in Harmony.GetAllPatchedMethods().ToList())
            {
                Patches info = Harmony.GetPatchInfo(original);
                if (info == null) continue;
                if (menuGone && original.DeclaringType == typeof(FejdStartup))
                {
                    skippedMenuOnly += info.Prefixes.Count + info.Postfixes.Count + info.Finalizers.Count;
                    continue;
                }
                foreach (Patch patch in info.Prefixes.Concat(info.Postfixes).Concat(info.Finalizers))
                {
                    if (patch.owner == null || patch.owner.StartsWith("GoodEnoughForNow.ValheimPerformanceMonitor", StringComparison.Ordinal)) continue;
                    MethodInfo method = patch.PatchMethod;
                    if (method == null || method.DeclaringType == null || method.DeclaringType.Assembly == self || !isModAssembly(method.DeclaringType.Assembly)) continue;
                    string kind = info.Prefixes.Contains(patch) ? "prefix" : info.Postfixes.Contains(patch) ? "postfix" : "finalizer";
                    AddTarget(seen, method, ownerName(method.DeclaringType.Assembly, patch.owner), kind,
                        method.DeclaringType.FullName + "." + method.Name + " (" + kind + " on " + Describe(original) + ")");
                }
                foreach (Patch patch in info.Transpilers)
                {
                    if (patch.owner == null || patch.owner.StartsWith("GoodEnoughForNow.ValheimPerformanceMonitor", StringComparison.Ordinal)) continue;
                    MethodInfo method = patch.PatchMethod;
                    string owner = method == null || method.DeclaringType == null ? patch.owner : ownerName(method.DeclaringType.Assembly, patch.owner);
                    int count;
                    transpilers.TryGetValue(owner, out count);
                    transpilers[owner] = count + 1;
                }
            }

            string[] unityMessages = { "Update", "LateUpdate", "FixedUpdate", "OnGUI" };
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly == self || !isModAssembly(assembly)) continue;
                string owner = ownerName(assembly, null);
                foreach (Type type in SafeTypes(assembly))
                {
                    if (type.ContainsGenericParameters) continue;
                    try
                    {
                        if (typeof(MonoBehaviour).IsAssignableFrom(type))
                            foreach (string message in unityMessages)
                            {
                                MethodInfo method = type.GetMethod(message, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                                if (method != null) AddTarget(seen, method, owner, message, type.FullName + "." + message);
                            }
                        if (type.IsDefined(typeof(CompilerGeneratedAttribute), false) && typeof(System.Collections.IEnumerator).IsAssignableFrom(type))
                        {
                            MethodInfo method = type.GetMethod("MoveNext", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                            if (method != null) AddTarget(seen, method, owner, "coroutine", (type.DeclaringType != null ? type.DeclaringType.FullName + "." : "") + CoroutineName(type.Name) + " (coroutine)");
                        }
                    }
                    catch (Exception) { }
                }
            }
            foreach (string owner in transpilers.Keys) OwnerIndex(owner);

            int n = targets.Count;
            selfTicks = new long[n]; calls = new long[n]; childCalls = new long[n]; selfAlloc = new long[n];
            methodOwner = targets.Select(t => t.Owner).ToArray();
            bucketSelf = new long[owners.Count * buckets]; bucketCalls = new long[owners.Count * buckets]; bucketChildCalls = new long[owners.Count * buckets];
            measureAlloc = AllocationCounter.Detect() != AllocationCounter.Kind.None;
        }

        private void AddTarget(HashSet<MethodBase> seen, MethodBase method, string owner, string kind, string name)
        {
            if (method == null || !seen.Add(method)) return;
            if (method.IsAbstract || method.ContainsGenericParameters || (method.DeclaringType != null && method.DeclaringType.ContainsGenericParameters)) return;
            if ((method.GetMethodImplementationFlags() & (MethodImplAttributes.InternalCall | MethodImplAttributes.Native | MethodImplAttributes.Runtime)) != 0) return;
            if ((method.Attributes & MethodAttributes.PinvokeImpl) != 0) return;
            try { if (method.GetMethodBody() == null) return; } catch (Exception) { return; }
            IntPtr handle = method.MethodHandle.Value;
            if (ids.ContainsKey(handle)) return;
            string key = MethodKey(method);
            if (key == null) { skippedUnresolved++; return; }
            if (skipKeys.Contains(key) || skipKeys.Contains(TypeKey(key))) { skippedAfterCrash++; return; }
            ids[handle] = targets.Count;
            targets.Add(new Target { Method = method, Name = name, Owner = OwnerIndex(owner), Kind = kind, Key = key });
        }

        // Stable across game starts: assembly, type, name and parameter types.
        internal static string MethodKey(MethodBase method)
        {
            try
            {
                Type type = method.DeclaringType;
                string args = string.Join(",", method.GetParameters().Select(p => p.ParameterType.FullName ?? p.ParameterType.Name).ToArray());
                return (type != null ? type.Assembly.GetName().Name + "|" + type.FullName : "?") + "|" + method.Name + "(" + args + ")";
            }
            catch (Exception) { return null; }
        }

        // "assembly|type" of a method key. The crash comes from a class-level failure in Mono, so
        // every method of that type in that mod would close the game the same way.
        internal static string TypeKey(string methodKey)
        {
            int first = methodKey.IndexOf('|');
            int second = first < 0 ? -1 : methodKey.IndexOf('|', first + 1);
            return second < 0 ? methodKey : methodKey.Substring(0, second);
        }

        private void LoadSkips()
        {
            skipKeys = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                if (File.Exists(GuardPath))
                {
                    // The last Diagnose never finished patching: the game closed on this method.
                    string[] crashed = File.ReadAllLines(GuardPath);
                    File.Delete(GuardPath);
                    if (crashed.Length > 0 && crashed[0].Trim().Length > 0)
                    {
                        if (!File.Exists(SkipPath))
                            File.WriteAllText(SkipPath, "# Types Diagnose will not probe (mod assembly|type): the game closed while one of their methods was being patched.\n# Delete a line to try that type again.\n");
                        string typeKey = TypeKey(crashed[0].Trim());
                        File.AppendAllText(SkipPath, typeKey + "\n");
                        string[] parts = typeKey.Split('|');
                        newlySkipped = crashed.Length > 1 ? crashed[1].Trim() : crashed[0].Trim();
                        newlySkippedType = parts.Length == 2 ? parts[1] + " in " + parts[0] : typeKey;
                    }
                }
                if (File.Exists(SkipPath))
                    foreach (string line in File.ReadAllLines(SkipPath))
                        if (line.Trim().Length > 0 && !line.StartsWith("#", StringComparison.Ordinal)) skipKeys.Add(line.Trim());
            }
            catch (Exception) { }
        }

        private void WriteGuard(string text)
        {
            try
            {
                if (guard == null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(GuardPath));
                    guard = new FileStream(GuardPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                }
                byte[] bytes = System.Text.Encoding.UTF8.GetBytes(text);
                guard.SetLength(0);
                guard.Write(bytes, 0, bytes.Length);
                // To the operating system, so it survives the game process dying.
                guard.Flush();
            }
            catch (Exception) { }
        }

        private void ClearGuard()
        {
            try
            {
                if (guard != null) { guard.Dispose(); guard = null; }
                if (File.Exists(GuardPath)) File.Delete(GuardPath);
            }
            catch (Exception) { }
        }

        private int OwnerIndex(string owner)
        {
            int index = owners.IndexOf(owner);
            if (index >= 0) return index;
            owners.Add(owner);
            return owners.Count - 1;
        }

        private static IEnumerable<Type> SafeTypes(Assembly assembly)
        {
            try { return assembly.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { return ex.Types.Where(t => t != null); }
            catch (Exception) { return new Type[0]; }
        }

        private static string CoroutineName(string generated)
        {
            int open = generated.IndexOf('<'), close = generated.IndexOf('>');
            return open >= 0 && close > open ? generated.Substring(open + 1, close - open - 1) : generated;
        }

        private static string Describe(MethodBase method)
        {
            return (method.DeclaringType == null ? "" : method.DeclaringType.Name + ".") + method.Name;
        }

        private static double Clock { get { return (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency; } }

        // ---- Probes ----

        private static void Prefix(MethodBase __originalMethod, out long __state)
        {
            __state = 0;
            if (!recording || depth >= MaxDepth || Environment.CurrentManagedThreadId != mainThread) return;
            int id;
            if (!ids.TryGetValue(__originalMethod.MethodHandle.Value, out id)) return;
            int d = depth++;
            stackMethod[d] = id;
            stackChild[d] = 0;
            stackChildCalls[d] = 0;
            stackChildAlloc[d] = 0;
            if (measureAlloc) stackAlloc[d] = AllocationCounter.Read();
            stackStart[d] = Stopwatch.GetTimestamp();
            __state = d + 1;
        }

        private static void Finalizer(long __state)
        {
            if (__state <= 0) return;
            long now = Stopwatch.GetTimestamp();
            int d = (int)__state - 1;
            long elapsed = now - stackStart[d];
            // The heap counter drops when a collection runs inside the call.
            long allocated = measureAlloc ? Math.Max(0, AllocationCounter.Read() - stackAlloc[d]) : 0;
            int id = stackMethod[d];
            long self = elapsed - stackChild[d];
            selfTicks[id] += self;
            calls[id]++;
            childCalls[id] += stackChildCalls[d];
            selfAlloc[id] += Math.Max(0, allocated - stackChildAlloc[d]);
            int b = methodOwner[id] * buckets + bucket;
            bucketSelf[b] += self;
            bucketCalls[b]++;
            bucketChildCalls[b] += stackChildCalls[d];
            depth = d;
            if (d > 0)
            {
                stackChild[d - 1] += elapsed;
                stackChildCalls[d - 1]++;
                stackChildAlloc[d - 1] += allocated;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CalibrationTarget() { sink++; }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CalibrationOuterTarget() { for (int i = 0; i < 10; i++) CalibrationTarget(); }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void UnpatchedTarget() { sink++; }

        // Measures what a probe adds to a call: the part recorded as the method's own time,
        // the part that lands in the caller, and the allocation it reports.
        private bool Calibrate()
        {
            if (!patched.Contains(targets[CalibrationDummy].Method) || !patched.Contains(targets[CalibrationOuter].Method))
            {
                firstFailure = firstFailure ?? "Calibration methods could not be patched.";
                return false;
            }
            const int batches = 10, perBatch = 2000, outerPerBatch = 200, inner = 10;
            var selfPerCall = new double[batches];
            var allocPerCall = new double[batches];
            var outsidePerCall = new double[batches];
            bucket = 0;
            depth = 0;
            recording = true;
            for (int b = 0; b < batches; b++)
            {
                Reset();
                for (int i = 0; i < perBatch; i++) CalibrationTarget();
                selfPerCall[b] = (double)selfTicks[CalibrationDummy] / Math.Max(1, calls[CalibrationDummy]);
                allocPerCall[b] = (double)selfAlloc[CalibrationDummy] / Math.Max(1, calls[CalibrationDummy]);
            }
            Array.Sort(selfPerCall);
            selfBias = (selfPerCall[batches / 2 - 1] + selfPerCall[batches / 2]) / 2;
            double mean = selfPerCall.Average();
            biasSpread = Math.Sqrt(selfPerCall.Sum(v => (v - mean) * (v - mean)) / (batches - 1));
            allocBias = allocPerCall.Min();
            for (int b = 0; b < batches; b++)
            {
                Reset();
                for (int i = 0; i < outerPerBatch; i++) CalibrationOuterTarget();
                double outerSelf = (double)selfTicks[CalibrationOuter] / Math.Max(1, calls[CalibrationOuter]);
                outsidePerCall[b] = Math.Max(0, (outerSelf - selfBias) / inner);
            }
            Array.Sort(outsidePerCall);
            outsideBias = (outsidePerCall[batches / 2 - 1] + outsidePerCall[batches / 2]) / 2;
            // Full added cost per probed call, for the overhead estimate. Both targets run once first so
            // the unpatched one's JIT compile is not timed (that made the cost read 0).
            CalibrationTarget(); UnpatchedTarget();
            var fullPerCall = new double[batches];
            for (int b = 0; b < batches; b++)
            {
                long t0 = Stopwatch.GetTimestamp();
                for (int i = 0; i < perBatch; i++) CalibrationTarget();
                long t1 = Stopwatch.GetTimestamp();
                for (int i = 0; i < perBatch; i++) UnpatchedTarget();
                long t2 = Stopwatch.GetTimestamp();
                fullPerCall[b] = ((t1 - t0) - (t2 - t1)) / (double)perBatch;
            }
            Array.Sort(fullPerCall);
            fullCallTicks = Math.Max(0, (fullPerCall[batches / 2 - 1] + fullPerCall[batches / 2]) / 2);
            recording = false;
            Reset();
            return true;
        }

        private static void Reset()
        {
            Array.Clear(selfTicks, 0, selfTicks.Length); Array.Clear(calls, 0, calls.Length);
            Array.Clear(childCalls, 0, childCalls.Length); Array.Clear(selfAlloc, 0, selfAlloc.Length);
            Array.Clear(bucketSelf, 0, bucketSelf.Length); Array.Clear(bucketCalls, 0, bucketCalls.Length);
            Array.Clear(bucketChildCalls, 0, bucketChildCalls.Length);
        }

        // ---- Run ----

        public void Begin()
        {
            if (!calibrated) return;
            Reset();
            Array.Clear(bucketFrames, 0, bucketFrames.Length);
            bucket = 0; bucketElapsed = 0; frames = 0; depth = 0;
            frameAlloc = 0; lastAllocRead = AllocationCounter.Read(); lastGcCount = GC.CollectionCount(0);
            recording = true;
        }

        public void OnFrame(double ms)
        {
            if (!recording) return;
            frames++;
            bucketFrames[bucket]++;
            if (measureAlloc)
            {
                long read = AllocationCounter.Read();
                int gc = GC.CollectionCount(0);
                if (read > lastAllocRead && (gc == lastGcCount || AllocationCounter.Mode == AllocationCounter.Kind.Thread)) frameAlloc += read - lastAllocRead;
                lastAllocRead = read; lastGcCount = gc;
            }
            bucketElapsed += ms / 1000;
            if (bucketElapsed >= bucket + 1 && bucket < buckets - 1) bucket++;
        }

        public void OnSample() { }

        public void Stop() { recording = false; }

        public void Export(CollectionExport export, Dictionary<string, object> summary, List<string> lines, ref string flags)
        {
            recording = false;
            flags += "diagnose_mode;";
            var d = new Dictionary<string, object>
            {
                { "targets", targets.Count - FirstTarget }, { "patched", Math.Max(0, patched.Count - FirstTarget) }, { "patchFailures", failures },
                { "firstFailure", firstFailure }, { "calibrated", calibrated }
            };
            summary["diagnose"] = d;
            d["skippedMissingDependency"] = skippedUnresolved;
            d["skippedAfterCrash"] = skippedAfterCrash;
            d["skippedMainMenuOnly"] = skippedMenuOnly;
            if (newlySkipped != null) { d["newlySkipped"] = newlySkipped; d["newlySkippedType"] = newlySkippedType; }
            if (newlySkipped != null)
                lines.Add("Diagnose: the game closed while the last Diagnose was patching " + newlySkipped + ". Every method of " + newlySkippedType + " is now skipped (list in diagnose-skip.txt in the VPM folder).");
            else if (skippedAfterCrash > 0)
                lines.Add("Diagnose: " + skippedAfterCrash + (skippedAfterCrash == 1 ? " method is" : " methods are") + " skipped because the game closed before while patching a method of the same type (diagnose-skip.txt in the VPM folder).");
            if (!calibrated || frames == 0)
            {
                d["reason"] = !calibrated ? "Probes were not ready when recording started." : "No frames recorded.";
                lines.Add("Diagnose: no per-mod data (" + d["reason"] + ")");
                return;
            }
            double freq = Stopwatch.Frequency;
            var input = new DiagnoseInput
            {
                Owners = owners.ToArray(),
                OwnerTranspilers = owners.Select(o => { int c; return transpilers.TryGetValue(o, out c) ? c : 0; }).ToArray(),
                MethodNames = targets.Select(t => t.Name).ToArray(),
                MethodOwner = (int[])methodOwner.Clone(),
                MethodSelfTicks = (long[])selfTicks.Clone(), MethodCalls = (long[])calls.Clone(),
                MethodChildCalls = (long[])childCalls.Clone(), MethodSelfAlloc = (long[])selfAlloc.Clone(),
                Buckets = buckets, BucketSelfTicks = (long[])bucketSelf.Clone(), BucketCalls = (long[])bucketCalls.Clone(),
                BucketChildCalls = (long[])bucketChildCalls.Clone(), BucketFrames = (int[])bucketFrames.Clone(),
                TotalFrames = frames, TickFrequency = freq,
                SelfBiasTicks = selfBias, OutsideBiasTicks = outsideBias, SelfBiasSpreadTicks = biasSpread, AllocBiasBytes = allocBias
            };
            // Calibration rows are not a mod.
            input.MethodCalls[CalibrationDummy] = input.MethodCalls[CalibrationOuter] = 0;
            input.MethodSelfTicks[CalibrationDummy] = input.MethodSelfTicks[CalibrationOuter] = 0;
            List<OwnerRank> ranks = DiagnoseRanking.Rank(input).Where(r => r.Owner != "VPM calibration").ToList();
            long totalCalls = calls.Skip(FirstTarget).Sum();
            double probeMs = totalCalls * fullCallTicks * 1000 / freq / frames;
            d["calibration"] = new Dictionary<string, object>
            {
                { "selfBiasUs", Math.Round(selfBias * 1e6 / freq, 4) }, { "outsideBiasUs", Math.Round(outsideBias * 1e6 / freq, 4) },
                { "spreadUs", Math.Round(biasSpread * 1e6 / freq, 4) }, { "allocBiasBytes", Math.Round(allocBias, 1) },
                { "fullCallUs", Math.Round(fullCallTicks * 1e6 / freq, 4) }
            };
            d["probeCallsPerFrame"] = Math.Round((double)totalCalls / frames, 1);
            d["estimatedProbeMsPerFrame"] = Math.Round(probeMs, 3);
            d["allocationMeasured"] = measureAlloc;
            if (measureAlloc) d["allocationSource"] = AllocationCounter.Source;
            d["mods"] = ranks.Select(r => new Dictionary<string, object>
            {
                { "mod", r.Owner }, { "selfMsPerFrame", Math.Round(r.SelfMsPerFrame, 4) }, { "confidence", r.Confidence },
                { "noiseFloorMs", Math.Round(r.NoiseFloorMs, 4) }, { "callsPerFrame", Math.Round(r.CallsPerFrame, 1) },
                { "allocKbPerFrame", measureAlloc ? (object)Math.Round(r.AllocKbPerFrame, 3) : null }, { "methods", r.Methods }, { "transpilers", r.Transpilers },
                { "suggestion", r.Transpilers > 0 ? "Has " + r.Transpilers + " transpiler(s), which rewrite game code and cannot be timed here. Run an A/B comparison with and without this mod." : null },
                { "topMethods", r.TopMethods.Select(m => new Dictionary<string, object> { { "method", m.Method }, { "selfMsPerFrame", Math.Round(m.SelfMsPerFrame, 4) }, { "calls", m.Calls } }).ToArray() }
            }).ToArray();
            d["notes"] = new[]
            {
                "Self time excludes time in other probed methods. Probe cost is calibrated and subtracted; results under the noise floor read 'too small to tell'.",
                "Main thread only. Very small methods the JIT already inlined into their callers cannot be timed.",
                "A mod that replaces game code (a prefix that skips the original, or a transpiler) is charged for that work; vanilla time it saves is not credited. Compare normal runs with and without the mod for net impact.",
                "Probes add the estimated probe cost to each frame; compare mods by the ranking, not by this run's FPS."
            };
            export.Files.Add(new ExtraFile("diagnose.csv", w => WriteMethods(w, input)));
            lines.Add(string.Format(CultureInfo.InvariantCulture, "Diagnose: {0} methods probed in {1} mods, probe cost about {2:F2} ms/frame", patched.Count - FirstTarget, ranks.Count, probeMs)
                + (skippedUnresolved > 0 ? "; " + skippedUnresolved + " skipped because they need a mod that is not installed" : "")
                + (skippedMenuOnly > 0 ? "; " + skippedMenuOnly + " main-menu patches not probed (they do not run in a world)" : ""));
            if (ranks.Count > 0) lines.Add("Time in mod code (cost only; time a mod saves by skipping or rewriting game code is not counted):");
            foreach (OwnerRank r in ranks.Take(5))
                lines.Add(string.Format(CultureInfo.InvariantCulture, "  {0}: {1} ms/frame ({2}){3}", r.Owner,
                    r.Confidence == DiagnoseRanking.TooSmall ? "<" + r.NoiseFloorMs.ToString("F3", CultureInfo.InvariantCulture) : r.SelfMsPerFrame.ToString("F3", CultureInfo.InvariantCulture), r.Confidence,
                    r.Transpilers > 0 ? ", rewrites " + r.Transpilers + (r.Transpilers == 1 ? " game method" : " game methods") : ""));
            if (measureAlloc) AllocationLines(d, ranks, lines);

            try { AssetMemory.Estimate(export, d, lines); }
            catch (Exception ex) { d["assetMemoryError"] = ex.GetType().Name + ": " + ex.Message; }
        }

        // Allocation drives how often the GC runs, so the heaviest allocators are the GC stutter suspects.
        private void AllocationLines(Dictionary<string, object> d, List<OwnerRank> ranks, List<string> lines)
        {
            double total = frameAlloc / 1024.0 / frames;
            double inMods = ranks.Sum(r => r.AllocKbPerFrame);
            bool heap = AllocationCounter.Mode == AllocationCounter.Kind.Heap;
            d["allocKbPerFrameTotal"] = Math.Round(total, 2);
            d["allocKbPerFrameInMods"] = Math.Round(inMods, 2);
            List<OwnerRank> top = ranks.Where(r => r.AllocKbPerFrame >= 0.05).OrderByDescending(r => r.AllocKbPerFrame).Take(5).ToList();
            lines.Add(string.Format(CultureInfo.InvariantCulture, "Diagnose allocation{0}: {1:F1} KB/frame {2}, {3:F1} KB/frame of it in probed mod code{4}",
                heap ? " (GC heap growth, approximate)" : " (main thread)", total, heap ? "on all threads" : "in total", inMods,
                top.Count == 0 ? "; no mod above 0.05 KB/frame" : ". Top allocators: " + string.Join(", ", top.Select(r => r.Owner + " " + r.AllocKbPerFrame.ToString("F1", CultureInfo.InvariantCulture)).ToArray())));
        }

        private void WriteMethods(TextWriter writer, DiagnoseInput input)
        {
            double msPerTick = 1000.0 / input.TickFrequency;
            writer.WriteLine("mod,kind,method,calls,calls_per_frame,self_ms_per_frame,alloc_kb_per_frame");
            for (int m = FirstTarget; m < targets.Count; m++)
            {
                if (input.MethodCalls[m] == 0) continue;
                double self = (input.MethodSelfTicks[m] - input.MethodCalls[m] * input.SelfBiasTicks - input.MethodChildCalls[m] * input.OutsideBiasTicks) * msPerTick / input.TotalFrames;
                double alloc = Math.Max(0, input.MethodSelfAlloc[m] - input.MethodCalls[m] * input.AllocBiasBytes) / 1024.0 / input.TotalFrames;
                writer.WriteLine(string.Join(",", new[]
                {
                    CollectionSession.Csv(owners[targets[m].Owner]), targets[m].Kind, CollectionSession.Csv(targets[m].Name),
                    input.MethodCalls[m].ToString(CultureInfo.InvariantCulture),
                    CollectionSession.Cell((double)input.MethodCalls[m] / input.TotalFrames), CollectionSession.Cell(self), measureAlloc ? CollectionSession.Cell(alloc) : ""
                }));
            }
        }

        // Removes probes a few methods at a time after a run. Returns true when finished.
        public bool UnpatchStep(double budgetSeconds)
        {
            recording = false;
            double end = Clock + budgetSeconds;
            while (nextUnpatch < patched.Count)
            {
                MethodBase method = patched[nextUnpatch++];
                try { harmony.Unpatch(method, HarmonyPatchType.All, HarmonyId); } catch (Exception) { unpatchFailed = true; }
                if (Clock >= end) return nextUnpatch >= patched.Count;
            }
            return true;
        }

        // Immediate removal: scene changes, plugin disable and shutdown.
        public void Dispose()
        {
            if (disposed) return;
            ClearGuard();
            recording = false;
            disposed = true;
            bool failed = false;
            for (; nextUnpatch < patched.Count; nextUnpatch++)
            {
                try { harmony.Unpatch(patched[nextUnpatch], HarmonyPatchType.All, HarmonyId); }
                catch (Exception) { failed = true; }
            }
            if (failed || unpatchFailed)
                try { harmony.UnpatchSelf(); } catch (Exception) { }
        }

        private bool unpatchFailed;
    }
}
