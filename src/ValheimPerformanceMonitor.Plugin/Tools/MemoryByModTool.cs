using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using BepInEx;
using BepInEx.Bootstrap;
using ValheimPerformanceMonitor.Api;
using ValheimPerformanceMonitor.Core;
using UnityEngine;
using UnityEngine.Profiling;

namespace ValheimPerformanceMonitor.Tools
{
    // Managed memory each mod keeps alive: what its static fields and its components reach, stopping at
    // game and Unity objects. A large live heap makes every garbage collection pause longer.
    // Static fields are read on the main thread a few types per frame (reading one can run the type's
    // static constructor); the object crawl then runs on a background thread.
    internal sealed class MemoryByModTool : VpmTool
    {
        private const long MaxObjects = 3000000;
        private const double SliceSeconds = 0.004;
        private enum State { Idle, Reading, Crawling }

        private State state;
        private MemoryCrawl crawl;
        private Thread worker;
        private volatile bool crawlDone;
        private List<string> owners;
        private Dictionary<Assembly, int> ownerOf;
        private List<Type> pendingTypes;
        private List<KeyValuePair<int, KeyValuePair<string, object>>> laterRoots;
        private HashSet<int> libraries;
        private int nextType;
        private string result = "", lastFile;
        private Exception workerError;

        public override string Id { get { return "memorybymod"; } }
        public override string Label { get { return "Memory by mod"; } }
        public override string Description { get { return "Estimates the managed memory each mod keeps alive (a large live heap makes GC pauses longer)."; } }
        public override bool HasCollector { get { return false; } }
        public override bool WantsTick { get { return true; } }

        public override IList<VpmAction> Actions
        {
            get
            {
                return new[]
                {
                    new VpmAction("Measure now", Start, () => state == State.Idle && !VpmApi.IsRecording && Player.m_localPlayer != null),
                    new VpmAction("Open folder", () => ToolServices.OpenFolder(ToolServices.Folder("memory-by-mod")), () => lastFile != null)
                };
            }
        }

        public override string Activity
        {
            get
            {
                if (state == State.Reading) return "Reading mod fields: " + nextType + "/" + pendingTypes.Count + " types";
                if (state == State.Crawling) return "Measuring mod memory: " + ToolServices.N(crawl.Visited) + " objects";
                return null;
            }
        }

        public override string PageText()
        {
            if (state != State.Idle) return Activity;
            if (result.Length == 0)
                return "Press Measure now in a loaded world. Takes a few seconds to a minute and briefly adds load and memory; results are estimates (64-bit object sizes, shared data counted once, for the first mod that reaches it).";
            return result;
        }

        private void Start()
        {
            owners = new List<string>();
            ownerOf = new Dictionary<Assembly, int>();
            var pluginNames = new Dictionary<Assembly, string>();
            foreach (PluginInfo info in Chainloader.PluginInfos.Values)
                if (info.Instance != null && !pluginNames.ContainsKey(info.Instance.GetType().Assembly))
                    pluginNames[info.Instance.GetType().Assembly] = info.Metadata.Name;
            Assembly self = typeof(MemoryByModTool).Assembly;
            List<Assembly> mods = AppDomain.CurrentDomain.GetAssemblies().Where(a => a != self && Plugin.IsModAssembly(a)).ToList();
            foreach (Assembly a in mods)
            {
                string name;
                ownerOf[a] = owners.Count;
                owners.Add(pluginNames.TryGetValue(a, out name) ? name : a.GetName().Name);
            }
            // A mod assembly that other mods reference is a library; its roots go last so data a mod
            // shares with it is charged to the mod.
            var names = new HashSet<string>(mods.Select(a => a.GetName().Name), StringComparer.OrdinalIgnoreCase);
            libraries = new HashSet<int>();
            foreach (Assembly a in mods)
            {
                try
                {
                    foreach (AssemblyName r in a.GetReferencedAssemblies())
                        if (names.Contains(r.Name))
                        {
                            Assembly lib = mods.First(m => string.Equals(m.GetName().Name, r.Name, StringComparison.OrdinalIgnoreCase));
                            if (lib != a) libraries.Add(ownerOf[lib]);
                        }
                }
                catch (Exception) { }
            }
            crawl = new MemoryCrawl(owners.Count, TypeOwner, MaxObjects);
            laterRoots = new List<KeyValuePair<int, KeyValuePair<string, object>>>();
            pendingTypes = mods.OrderBy(a => libraries.Contains(ownerOf[a]) ? 1 : 0).SelectMany(SafeTypes).Where(t => !t.ContainsGenericParameters).ToList();
            nextType = 0;
            state = State.Reading;
        }

        private int TypeOwner(Type type)
        {
            Assembly a = type.Assembly;
            int owner;
            if (ownerOf.TryGetValue(a, out owner)) return owner;
            if (a == typeof(MemoryByModTool).Assembly) return MemoryCrawl.Stop;
            string name = a.GetName().Name;
            if (name.StartsWith("assembly_", StringComparison.OrdinalIgnoreCase) || name.StartsWith("UnityEngine", StringComparison.Ordinal) || name.StartsWith("Unity.", StringComparison.Ordinal))
                return MemoryCrawl.Stop;
            return MemoryCrawl.Neutral;
        }

        private static IEnumerable<Type> SafeTypes(Assembly assembly)
        {
            try { return assembly.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { return ex.Types.Where(t => t != null); }
            catch (Exception) { return new Type[0]; }
        }

        public override void Tick()
        {
            if (state == State.Crawling && VpmApi.IsRecording) crawl.Cancel();
            if (state == State.Crawling && crawlDone) Finish();
            if (state != State.Reading) return;
            if (VpmApi.IsRecording) { state = State.Idle; result = "Stopped: a benchmark run started. Measure again when it ends."; return; }
            double end = Time.realtimeSinceStartupAsDouble + SliceSeconds;
            while (nextType < pendingTypes.Count && Time.realtimeSinceStartupAsDouble < end) ReadStatics(pendingTypes[nextType++]);
            if (nextType < pendingTypes.Count) return;
            // Mod components: their fields are roots too (grouped by type in the results).
            foreach (MonoBehaviour b in Resources.FindObjectsOfTypeAll<MonoBehaviour>())
            {
                if (b == null) continue;
                int owner;
                Type t = b.GetType();
                if (ownerOf.TryGetValue(t.Assembly, out owner))
                    laterRoots.Add(new KeyValuePair<int, KeyValuePair<string, object>>(owner, new KeyValuePair<string, object>(t.FullName + " (components)", b)));
            }
            foreach (var root in laterRoots.OrderBy(r => libraries.Contains(r.Key) ? 1 : 0)) crawl.AddRoot(root.Key, root.Value.Key, root.Value.Value);
            laterRoots = null;
            pendingTypes = null;
            crawlDone = false;
            workerError = null;
            worker = new Thread(() =>
            {
                try { crawl.Run(); }
                catch (Exception ex) { workerError = ex; }
                crawlDone = true;
            }) { IsBackground = true, Name = "VPM memory by mod", Priority = System.Threading.ThreadPriority.BelowNormal };
            state = State.Crawling;
            worker.Start();
        }

        private void ReadStatics(Type type)
        {
            int owner = ownerOf[type.Assembly];
            FieldInfo[] fields;
            try { fields = type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly); }
            catch (Exception) { return; }
            foreach (FieldInfo f in fields)
            {
                if (f.IsLiteral || f.FieldType.IsPrimitive || f.FieldType.IsEnum || f.FieldType.IsPointer) continue;
                try
                {
                    object value = f.GetValue(null);
                    if (value != null) laterRoots.Add(new KeyValuePair<int, KeyValuePair<string, object>>(owner, new KeyValuePair<string, object>(type.FullName + "." + f.Name, value)));
                }
                catch (Exception) { }
            }
        }

        private void Finish()
        {
            state = State.Idle;
            worker = null;
            var text = new StringBuilder();
            if (workerError != null) { result = "Measurement failed: " + workerError.GetType().Name + " " + workerError.Message; crawl = null; return; }
            long total = crawl.OwnerBytes.Sum();
            List<int> order = Enumerable.Range(0, owners.Count).Where(i => crawl.OwnerBytes[i] > 0).OrderByDescending(i => crawl.OwnerBytes[i]).ToList();
            var byRoot = crawl.Roots.GroupBy(r => new { r.Owner, r.Name }).Select(g => new { g.Key.Owner, g.Key.Name, Bytes = g.Sum(r => r.Bytes), Objects = g.Sum(r => r.Objects) })
                .Where(r => r.Bytes > 0).OrderByDescending(r => r.Bytes).ToList();
            text.Append("Mods keep about ").Append(ToolServices.Mb(total)).Append(" of managed memory alive (GC heap ")
                .Append(ToolServices.Mb(Profiler.GetMonoUsedSizeLong())).Append(" in use; the rest is the game's, Unity's or not reachable from mod fields).");
            if (crawl.StoppedEarly) text.Append(" Stopped early at ").Append(ToolServices.N(crawl.Visited)).Append(" objects, so totals are low.");
            text.Append('\n');
            ToolServices.AppendTop(text, order, 10, i =>
            {
                var top = byRoot.Where(r => r.Owner == i).Take(2).Select(r => ShortRoot(r.Name) + " " + ToolServices.Mb(r.Bytes)).ToArray();
                return owners[i] + "  ·  " + ToolServices.Mb(crawl.OwnerBytes[i]) + "  ·  " + ToolServices.N(crawl.OwnerObjects[i]) + " objects" + (top.Length > 0 ? "  ·  " + string.Join(", ", top) : "");
            });
            try
            {
                lastFile = Path.Combine(ToolServices.Folder("memory-by-mod"), "memory-by-mod-" + ToolServices.Stamp() + ".csv");
                ToolServices.WriteFile(lastFile, w =>
                {
                    w.WriteLine("mod,root,objects,mb");
                    foreach (var r in byRoot)
                        w.WriteLine(ToolServices.Csv(owners[r.Owner]) + "," + ToolServices.Csv(r.Name) + "," + r.Objects + "," + ToolServices.Cell(r.Bytes / 1048576.0));
                });
                text.Append("Every field: ").Append(Path.GetFileName(lastFile)).Append(" (Open folder).");
            }
            catch (Exception ex) { text.Append("Could not save the list: ").Append(ex.Message); }
            result = text.ToString().TrimEnd();
            ToolServices.Log.LogInfo("Memory by mod: " + ToolServices.Mb(total) + " in " + order.Count + " mods; " + ToolServices.N(crawl.Visited) + " objects" + (crawl.Errors > 0 ? ", " + crawl.Errors + " read errors" : ""));
            crawl = null;
        }

        // "Namespace.Type.field" to "Type.field"; "Namespace.Type (components)" to "Type (components)".
        private static string ShortRoot(string name)
        {
            const string components = " (components)";
            if (name.EndsWith(components, StringComparison.Ordinal))
            {
                string type = name.Substring(0, name.Length - components.Length);
                return type.Substring(type.LastIndexOf('.') + 1) + components;
            }
            int dot = name.LastIndexOf('.');
            int prev = dot > 0 ? name.LastIndexOf('.', dot - 1) : -1;
            return name.Substring(prev + 1);
        }

        internal void Shutdown() { if (crawl != null) crawl.Cancel(); }
    }
}
