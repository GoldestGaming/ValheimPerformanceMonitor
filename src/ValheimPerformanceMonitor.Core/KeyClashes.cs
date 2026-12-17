using System;
using System.Collections.Generic;
using System.Linq;

namespace ValheimPerformanceMonitor.Core
{
    // One key setting from a mod's config.
    public struct KeyBinding
    {
        public string Owner;      // mod name
        public string Setting;    // section and key, "Controls / StartStop"
        public string Key;        // main key, "F8"
        public string[] Modifiers; // held keys, "LeftControl"; empty for none
        // A plain key setting (no modifiers in its type) is usually read with GetKeyDown, which also
        // fires while Ctrl or Shift is held, so it meets every combination on its key.
        public bool AnyModifiers;

        public KeyBinding(string owner, string setting, string key, string[] modifiers, bool anyModifiers)
        {
            Owner = owner; Setting = setting; Key = key; Modifiers = modifiers ?? new string[0]; AnyModifiers = anyModifiers;
        }
    }

    // A key combination that two or more mods react to.
    public sealed class KeyClash
    {
        public string Combo { get; internal set; }
        public List<KeyBinding> Bindings { get; internal set; }
        public string[] Owners { get; internal set; }
        public bool Involves(string owner) { return Owners.Contains(owner, StringComparer.Ordinal); }
    }

    public static class KeyClashes
    {
        private static readonly HashSet<string> NoKey = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "", "None" };

        public static string Combo(string key, IEnumerable<string> modifiers)
        {
            string[] held = (modifiers ?? Enumerable.Empty<string>()).Where(m => !string.IsNullOrEmpty(m)).Distinct(StringComparer.Ordinal).OrderBy(m => m, StringComparer.Ordinal).ToArray();
            return held.Length == 0 ? key : string.Join(" + ", held) + " + " + key;
        }

        // Shift, Ctrl and Alt set as a main key are held-key settings (sprint, fine placement, show
        // tooltips); mods share them on purpose, so they would bury the real clashes.
        private static readonly HashSet<string> Held = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "LeftShift", "RightShift", "LeftControl", "RightControl", "LeftAlt", "RightAlt", "AltGr",
            "LeftCommand", "RightCommand", "LeftApple", "RightApple", "LeftWindows", "RightWindows", "LeftMeta", "RightMeta"
        };

        public static bool Bound(KeyBinding b) { return b.Key != null && !NoKey.Contains(b.Key); }

        public static bool IsHeldKey(string key) { return key != null && Held.Contains(key); }

        // Combinations used by more than one mod. A mod using one key for two of its own settings is
        // left out (it decides between them itself), and so are held keys used as main keys. Clashes with
        // firstOwner come first, then the ones shared by the most mods.
        public static List<KeyClash> Find(IEnumerable<KeyBinding> bindings, string firstOwner)
        {
            var result = new List<KeyClash>();
            foreach (IGrouping<string, KeyBinding> byKey in bindings.Where(b => Bound(b) && !IsHeldKey(b.Key)).GroupBy(b => b.Key, StringComparer.OrdinalIgnoreCase))
            {
                List<KeyBinding> any = byKey.Where(b => b.AnyModifiers).ToList();
                var combos = byKey.Where(b => !b.AnyModifiers).GroupBy(b => Combo(byKey.Key, b.Modifiers), StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
                if (any.Count > 0 && !combos.ContainsKey(byKey.Key)) combos[byKey.Key] = new List<KeyBinding>();
                foreach (KeyValuePair<string, List<KeyBinding>> combo in combos)
                {
                    List<KeyBinding> members = combo.Value.Concat(any).ToList();
                    string[] owners = members.Select(b => b.Owner).Distinct(StringComparer.Ordinal).OrderBy(o => o, StringComparer.OrdinalIgnoreCase).ToArray();
                    if (owners.Length < 2) continue;
                    result.Add(new KeyClash { Combo = combo.Key, Bindings = members, Owners = owners });
                }
            }
            return result
                .OrderByDescending(c => firstOwner != null && c.Involves(firstOwner))
                .ThenByDescending(c => c.Owners.Length)
                .ThenBy(c => c.Combo, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }
}
