using System;
using System.Collections.Generic;
using System.Linq;

namespace ValheimPerformanceMonitor.Core
{
    public sealed class CensusRow
    {
        public string Name { get; internal set; }
        public int Count { get; internal set; }
        public int Near { get; internal set; }
    }

    // Counts objects by prefab, overall and within a radius of the player.
    public sealed class Census
    {
        private readonly Dictionary<string, CensusRow> rows = new Dictionary<string, CensusRow>(StringComparer.Ordinal);
        public int Total { get; private set; }
        public int NearTotal { get; private set; }

        public void Add(string name, bool near)
        {
            if (string.IsNullOrEmpty(name)) name = "(unnamed)";
            CensusRow row;
            if (!rows.TryGetValue(name, out row)) rows[name] = row = new CensusRow { Name = name };
            row.Count++;
            Total++;
            if (near) { row.Near++; NearTotal++; }
        }

        public int Kinds { get { return rows.Count; } }

        public List<CensusRow> Top(int count) { return rows.Values.OrderByDescending(r => r.Count).ThenBy(r => r.Name, StringComparer.Ordinal).Take(count).ToList(); }
        public List<CensusRow> TopNear(int count) { return rows.Values.Where(r => r.Near > 0).OrderByDescending(r => r.Near).ThenBy(r => r.Name, StringComparer.Ordinal).Take(count).ToList(); }
        public List<CensusRow> All() { return Top(int.MaxValue); }

        // Plain prefab name: Unity appends "(Clone)" to instantiated objects.
        public static string PrefabName(string objectName)
        {
            if (string.IsNullOrEmpty(objectName)) return objectName;
            int clone = objectName.IndexOf("(Clone)", StringComparison.Ordinal);
            return (clone >= 0 ? objectName.Substring(0, clone) : objectName).Trim();
        }
    }
}
