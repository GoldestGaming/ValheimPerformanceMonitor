using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace ValheimPerformanceMonitor
{
    // Crash guard shared by Diagnose and Mod impact, which both patch other mods' methods. A method that
    // cannot be compiled (for example one that needs a mod that is not installed) can close the game inside
    // Mono, where no exception handler runs. The method about to be patched is written to a guard file first;
    // a guard file still there at the next patching pass means the game closed on it, and its type is skipped
    // from then on.
    internal static class PatchGuard
    {
        private static readonly string GuardPath = Path.Combine(Plugin.OutputRoot, "diagnose-patching.txt");
        internal static readonly string SkipPath = Path.Combine(Plugin.OutputRoot, "diagnose-skip.txt");
        private static FileStream guard;

        // The keys to skip. newlySkipped and newlySkippedType name a method the game closed on last time.
        internal static HashSet<string> LoadSkips(out string newlySkipped, out string newlySkippedType)
        {
            newlySkipped = newlySkippedType = null;
            var keys = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                if (guard == null && File.Exists(GuardPath))
                {
                    string[] crashed = File.ReadAllLines(GuardPath);
                    File.Delete(GuardPath);
                    if (crashed.Length > 0 && crashed[0].Trim().Length > 0)
                    {
                        if (!File.Exists(SkipPath))
                            File.WriteAllText(SkipPath, "# Types VPM will not patch for Diagnose or Mod impact (mod assembly|type): the game closed while one of their methods was being patched.\n# Delete a line to try that type again.\n");
                        string typeKey = TypeKey(crashed[0].Trim());
                        File.AppendAllText(SkipPath, typeKey + "\n");
                        string[] parts = typeKey.Split('|');
                        newlySkipped = crashed.Length > 1 ? crashed[1].Trim() : crashed[0].Trim();
                        newlySkippedType = parts.Length == 2 ? parts[1] + " in " + parts[0] : typeKey;
                    }
                }
                if (File.Exists(SkipPath))
                    foreach (string line in File.ReadAllLines(SkipPath))
                        if (line.Trim().Length > 0 && !line.StartsWith("#", StringComparison.Ordinal)) keys.Add(line.Trim());
            }
            catch (Exception) { }
            return keys;
        }

        internal static bool Skipped(HashSet<string> keys, string methodKey)
        {
            return keys.Contains(methodKey) || keys.Contains(TypeKey(methodKey));
        }

        internal static void Write(string key, string name)
        {
            try
            {
                if (guard == null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(GuardPath));
                    guard = new FileStream(GuardPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                }
                byte[] bytes = System.Text.Encoding.UTF8.GetBytes(key + "\n" + name);
                guard.SetLength(0);
                guard.Write(bytes, 0, bytes.Length);
                // To the operating system, so it survives the game process dying.
                guard.Flush();
            }
            catch (Exception) { }
        }

        internal static void Clear()
        {
            try
            {
                if (guard != null) { guard.Dispose(); guard = null; }
                if (File.Exists(GuardPath)) File.Delete(GuardPath);
            }
            catch (Exception) { }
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
    }
}
