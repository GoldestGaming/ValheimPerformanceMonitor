using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using ValheimPerformanceMonitor.Api;
using ValheimPerformanceMonitor.Core;

namespace ValheimPerformanceMonitor.Tools
{
    // Which mods patch which game methods, and where patches from different mods meet on one method
    // (the usual source of mod conflicts).
    internal sealed class PatchesTool : VpmTool
    {
        private List<PatchedMethod> methods;
        private List<PatchOverlap> overlaps = new List<PatchOverlap>();
        private List<PatchOwner> owners = new List<PatchOwner>();
        private DateTime scannedAt;
        private double scanMs;
        private string lastSaved = "";

        public override string Id { get { return "patches"; } }
        public override string Label { get { return "Mod patches"; } }
        public override string Description { get { return "Which mods patch which game methods, and where two mods change the same method."; } }
        public override VpmPresets DefaultIn { get { return VpmPresets.Full | VpmPresets.Diagnose; } }

        public override IList<VpmAction> Actions
        {
            get
            {
                return new[]
                {
                    new VpmAction("Scan now", Scan),
                    new VpmAction("Save list", () => Save(), () => methods != null)
                };
            }
        }

        private static bool Ignored(string owner) { return owner == null || owner.StartsWith("GoodEnoughForNow.ValheimPerformanceMonitor", StringComparison.OrdinalIgnoreCase); }

        internal static string Describe(MethodBase m)
        {
            string type = m.DeclaringType != null ? m.DeclaringType.FullName : "?";
            string args = string.Join(",", m.GetParameters().Select(p => p.ParameterType.Name).ToArray());
            return type + "." + m.Name + "(" + args + ")";
        }

        internal void Scan()
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var list = new List<PatchedMethod>();
            foreach (MethodBase m in Harmony.GetAllPatchedMethods())
            {
                Patches info;
                try { info = Harmony.GetPatchInfo(m); } catch { continue; }
                if (info == null) continue;
                var pm = new PatchedMethod { Method = Describe(m) };
                Add(pm, info.Prefixes, PatchKind.Prefix);
                Add(pm, info.Postfixes, PatchKind.Postfix);
                Add(pm, info.Transpilers, PatchKind.Transpiler);
                Add(pm, info.Finalizers, PatchKind.Finalizer);
                if (pm.Patches.Count > 0) list.Add(pm);
            }
            methods = list;
            overlaps = PatchReport.Overlaps(list, Ignored);
            owners = PatchReport.Owners(list, Ignored);
            scannedAt = DateTime.Now;
            scanMs = watch.Elapsed.TotalMilliseconds;
        }

        private static void Add(PatchedMethod pm, IEnumerable<Patch> patches, PatchKind kind)
        {
            if (patches == null) return;
            foreach (Patch p in patches)
            {
                bool canSkip = kind == PatchKind.Prefix && p.PatchMethod != null && p.PatchMethod.ReturnType == typeof(bool);
                pm.Patches.Add(new PatchEntry(p.owner, kind, canSkip, p.priority));
            }
        }

        private int Count(PatchRisk risk) { return overlaps.Count(o => o.Risk == risk); }

        public override string PageText()
        {
            if (methods == null) return "Not scanned yet. Press Scan now (or run Full or Diagnose) to list every mod patch.";
            var text = new StringBuilder();
            text.Append(ToolServices.N(methods.Count)).Append(" methods (game and mod code) patched by ").Append(owners.Count).Append(" mods (scanned ")
                .Append(scannedAt.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)).Append(", ").Append(ToolServices.F(scanMs, 0)).Append(" ms).\n");
            text.Append("Shared by more than one mod: ").Append(overlaps.Count).Append("  ·  two or more transpilers: ").Append(Count(PatchRisk.Transpilers))
                .Append("  ·  skipping prefix: ").Append(Count(PatchRisk.SkippingPrefix)).Append('\n');
            text.Append("Most patches:\n");
            ToolServices.AppendTop(text, owners.OrderByDescending(o => o.Methods).ToList(), 3, o => o.Owner + "  ·  " + o.Methods + " methods" + (o.Transpilers > 0 ? ", " + o.Transpilers + " transpilers" : ""));
            List<PatchOverlap> worst = overlaps.Where(o => o.Risk != PatchRisk.Shared).ToList();
            if (worst.Count > 0)
            {
                text.Append("Riskiest:\n");
                ToolServices.AppendTop(text, worst, 2, o => ShortMethod(o.Method) + "  ·  " + PatchReport.RiskLabel(o.Risk) + "  ·  " + OwnerList(o.Owners));
                text.Append("Save list writes every patch and owner.\n");
            }
            if (lastSaved.Length > 0) text.Append("Saved: ").Append(lastSaved);
            return text.ToString().TrimEnd();
        }

        // The page has room for a few owners per method; the saved list has them all.
        private static string OwnerList(IList<string> owners)
        {
            if (owners.Count <= 3) return string.Join(", ", owners.ToArray());
            return owners.Count + " mods: " + string.Join(", ", owners.Take(3).ToArray()) + " and " + (owners.Count - 3) + " more";
        }

        private static string ShortMethod(string method)
        {
            int paren = method.IndexOf('(');
            string head = paren >= 0 ? method.Substring(0, paren) : method;
            int dot = head.LastIndexOf('.', Math.Max(0, head.LastIndexOf('.') - 1));
            return dot >= 0 ? head.Substring(dot + 1) : head;
        }

        internal string Summary()
        {
            if (methods == null) Scan();
            return ToolServices.N(methods.Count) + " patched methods, " + owners.Count + " mods, " + overlaps.Count + " shared, " + Count(PatchRisk.Transpilers) + " with two or more transpilers";
        }

        internal void WriteCsv(System.IO.TextWriter w)
        {
            w.WriteLine("method,owner,kind,priority,can_skip,risk");
            var risk = overlaps.GroupBy(o => o.Method).ToDictionary(g => g.Key, g => PatchReport.RiskLabel(g.Max(o => o.Risk)));
            foreach (PatchedMethod m in methods.OrderBy(x => x.Method, StringComparer.Ordinal))
            {
                string r;
                risk.TryGetValue(m.Method, out r);
                foreach (PatchEntry p in m.Patches)
                    w.WriteLine(ToolServices.Csv(m.Method) + "," + ToolServices.Csv(p.Owner) + "," + p.Kind.ToString().ToLowerInvariant() + "," + p.Priority + "," + (p.CanSkip ? "1" : "0") + "," + ToolServices.Csv(r ?? ""));
            }
        }

        internal string Save()
        {
            if (methods == null) Scan();
            string path = System.IO.Path.Combine(ToolServices.Folder("patches"), "patches-" + ToolServices.Stamp() + ".csv");
            ToolServices.WriteFile(path, WriteCsv);
            lastSaved = System.IO.Path.GetFileName(path);
            return path;
        }

        public override VpmCollector CreateCollector(VpmRunContext context) { return new Collector(this); }

        private sealed class Collector : VpmCollector
        {
            private readonly PatchesTool tool;
            public Collector(PatchesTool tool) { this.tool = tool; }

            public override void Finish(VpmReport report)
            {
                tool.Scan();
                report.Set("patchedMethods", tool.methods.Count);
                report.Set("mods", tool.owners.Count);
                report.Set("shared", tool.overlaps.Count);
                report.Set("transpilerOverlaps", tool.Count(PatchRisk.Transpilers));
                report.Set("skippingPrefixOverlaps", tool.Count(PatchRisk.SkippingPrefix));
                report.AddLine("Patches: " + tool.methods.Count + " methods (game and mod code) patched by " + tool.owners.Count + " mods; " + tool.overlaps.Count + " shared, "
                    + tool.Count(PatchRisk.Transpilers) + " with two or more transpilers, " + tool.Count(PatchRisk.SkippingPrefix) + " with a skipping prefix.");
                List<PatchOverlap> transpilers = tool.overlaps.Where(o => o.Risk == PatchRisk.Transpilers).ToList();
                if (transpilers.Count > 0)
                    report.AddFinding(VpmSeverity.Notice, transpilers.Count + " game " + (transpilers.Count == 1 ? "method is" : "methods are") + " rewritten by more than one mod (two or more transpilers), for example "
                        + ShortMethod(transpilers[0].Method) + " by " + ToolServices.Names(transpilers[0].RiskOwners) + ". If those mods misbehave together, this is the first place to look.");
                report.AddFile("patches.csv", tool.WriteCsv);
            }
        }
    }
}
