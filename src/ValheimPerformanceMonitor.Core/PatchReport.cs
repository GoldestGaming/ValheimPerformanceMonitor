using System;
using System.Collections.Generic;
using System.Linq;

namespace ValheimPerformanceMonitor.Core
{
    public enum PatchKind { Prefix, Postfix, Transpiler, Finalizer }

    public struct PatchEntry
    {
        public string Owner;
        public PatchKind Kind;
        // A prefix that returns bool can skip the original method and later prefixes.
        public bool CanSkip;
        public int Priority;
        public PatchEntry(string owner, PatchKind kind, bool canSkip, int priority) { Owner = owner; Kind = kind; CanSkip = canSkip; Priority = priority; }
    }

    public sealed class PatchedMethod
    {
        public string Method;
        public List<PatchEntry> Patches = new List<PatchEntry>();
    }

    public enum PatchRisk { Shared, SkippingPrefix, Transpilers }

    public sealed class PatchOverlap
    {
        public string Method { get; internal set; }
        public PatchRisk Risk { get; internal set; }
        public string[] Owners { get; internal set; }
        public string Detail { get; internal set; }
        // The mods behind the risk: the transpilers, the skipping prefixes, or every owner when plainly shared.
        public string[] RiskOwners { get; internal set; }
    }

    public sealed class PatchOwner
    {
        public string Owner { get; internal set; }
        public int Methods { get; internal set; }
        public int Prefixes { get; internal set; }
        public int Postfixes { get; internal set; }
        public int Transpilers { get; internal set; }
        public int Finalizers { get; internal set; }
        public int Shared { get; internal set; }
    }

    // Where Harmony patches from different mods meet on the same game method. Two transpilers on one
    // method rewrite the same code (the likeliest to break each other), a skipping prefix can stop
    // another mod's patches or the original from running, and plain sharing is listed for context.
    public static class PatchReport
    {
        public static List<PatchOverlap> Overlaps(IEnumerable<PatchedMethod> methods, Func<string, bool> ignoreOwner)
        {
            var list = new List<PatchOverlap>();
            foreach (PatchedMethod m in methods)
            {
                List<PatchEntry> patches = m.Patches.Where(p => !Ignored(p.Owner, ignoreOwner)).ToList();
                string[] owners = patches.Select(p => p.Owner).Distinct(StringComparer.Ordinal).OrderBy(o => o, StringComparer.Ordinal).ToArray();
                if (owners.Length < 2) continue;
                string[] transpilers = patches.Where(p => p.Kind == PatchKind.Transpiler).Select(p => p.Owner).Distinct(StringComparer.Ordinal).OrderBy(o => o, StringComparer.Ordinal).ToArray();
                string[] skippers = patches.Where(p => p.Kind == PatchKind.Prefix && p.CanSkip).Select(p => p.Owner).Distinct(StringComparer.Ordinal).OrderBy(o => o, StringComparer.Ordinal).ToArray();
                var overlap = new PatchOverlap { Method = m.Method, Owners = owners };
                if (transpilers.Length >= 2) { overlap.Risk = PatchRisk.Transpilers; overlap.RiskOwners = transpilers; overlap.Detail = transpilers.Length + " transpilers: " + string.Join(", ", transpilers); }
                else if (skippers.Length > 0) { overlap.Risk = PatchRisk.SkippingPrefix; overlap.RiskOwners = skippers; overlap.Detail = "can skip: " + string.Join(", ", skippers); }
                else { overlap.Risk = PatchRisk.Shared; overlap.RiskOwners = owners; overlap.Detail = owners.Length + " mods"; }
                list.Add(overlap);
            }
            return list.OrderByDescending(o => o.Risk).ThenByDescending(o => o.Owners.Length).ThenBy(o => o.Method, StringComparer.Ordinal).ToList();
        }

        public static List<PatchOwner> Owners(IEnumerable<PatchedMethod> methods, Func<string, bool> ignoreOwner)
        {
            var owners = new Dictionary<string, PatchOwner>(StringComparer.Ordinal);
            foreach (PatchedMethod m in methods)
            {
                List<PatchEntry> patches = m.Patches.Where(p => !Ignored(p.Owner, ignoreOwner)).ToList();
                bool shared = patches.Select(p => p.Owner).Distinct(StringComparer.Ordinal).Count() > 1;
                foreach (IGrouping<string, PatchEntry> group in patches.GroupBy(p => p.Owner, StringComparer.Ordinal))
                {
                    PatchOwner o;
                    if (!owners.TryGetValue(group.Key, out o)) owners[group.Key] = o = new PatchOwner { Owner = group.Key };
                    o.Methods++;
                    if (shared) o.Shared++;
                    foreach (PatchEntry p in group)
                    {
                        if (p.Kind == PatchKind.Prefix) o.Prefixes++;
                        else if (p.Kind == PatchKind.Postfix) o.Postfixes++;
                        else if (p.Kind == PatchKind.Transpiler) o.Transpilers++;
                        else o.Finalizers++;
                    }
                }
            }
            return owners.Values.OrderByDescending(o => o.Methods).ThenBy(o => o.Owner, StringComparer.Ordinal).ToList();
        }

        public static string RiskLabel(PatchRisk risk)
        {
            switch (risk)
            {
                case PatchRisk.Transpilers: return "several transpilers";
                case PatchRisk.SkippingPrefix: return "skipping prefix";
                default: return "shared";
            }
        }

        private static bool Ignored(string owner, Func<string, bool> ignore) { return string.IsNullOrEmpty(owner) || (ignore != null && ignore(owner)); }
    }
}
