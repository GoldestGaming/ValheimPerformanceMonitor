using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using UnityEngine;
using UnityEngine.Profiling;

namespace ValheimPerformanceMonitor
{
    // Estimates each mod's asset memory from its loaded asset bundles. Bundles are matched to mods by
    // file name inside the plugins folder (first subfolder is the mod), or by embedded resource name.
    // Textures, meshes and audio clips are matched to bundles by unique asset name. All figures are estimates.
    internal static class AssetMemory
    {
        private sealed class Row
        {
            public string Owner, Bundle;
            public double FileMb;
            public int Assets, Textures, Meshes, Audio;
            public double TextureMb, MeshMb, AudioMb;
        }

        public static void Estimate(CollectionExport export, Dictionary<string, object> diagnose, List<string> lines)
        {
            string plugins = Paths.PluginPath;
            var files = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(plugins))
                foreach (string file in Directory.GetFiles(plugins, "*", SearchOption.AllDirectories))
                {
                    string ext = Path.GetExtension(file).ToLowerInvariant();
                    if (ext == ".dll" || ext == ".pdb" || ext == ".md" || ext == ".json" || ext == ".cfg" || ext == ".txt" || ext == ".png") continue;
                    string name = Path.GetFileName(file);
                    List<string> list;
                    if (!files.TryGetValue(name, out list)) files[name] = list = new List<string>();
                    list.Add(file);
                }
            var resources = new List<KeyValuePair<string, Assembly>>();
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.IsDynamic) continue;
                string location;
                try { location = assembly.Location; } catch (Exception) { continue; }
                if (string.IsNullOrEmpty(location) || !location.StartsWith(plugins, StringComparison.OrdinalIgnoreCase)) continue;
                try { foreach (string r in assembly.GetManifestResourceNames()) resources.Add(new KeyValuePair<string, Assembly>(r, assembly)); }
                catch (Exception) { }
            }

            var rows = new List<Row>();
            var nameOwner = new Dictionary<string, Row>(StringComparer.OrdinalIgnoreCase);
            var ambiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (AssetBundle bundle in AssetBundle.GetAllLoadedAssetBundles())
            {
                if (bundle == null) continue;
                string bundleName = bundle.name ?? "";
                var row = new Row { Bundle = bundleName };
                List<string> matches;
                if (files.TryGetValue(Path.GetFileName(bundleName), out matches) && matches.Count == 1)
                {
                    row.Owner = OwnerFromPath(plugins, matches[0]);
                    try { row.FileMb = new FileInfo(matches[0]).Length / 1048576.0; } catch (Exception) { }
                }
                else if (bundleName.Length > 0)
                {
                    var resource = resources.FirstOrDefault(r => r.Key.EndsWith(bundleName, StringComparison.OrdinalIgnoreCase));
                    if (resource.Value != null) row.Owner = OwnerFromPath(plugins, resource.Value.Location);
                }
                string[] assets;
                try { assets = bundle.isStreamedSceneAssetBundle ? bundle.GetAllScenePaths() : bundle.GetAllAssetNames(); }
                catch (Exception) { assets = new string[0]; }
                if (row.Owner == null)
                {
                    // Vanilla or unattributed bundle: its asset names cannot identify a mod's assets.
                    foreach (string asset in assets)
                    {
                        string baseName = Path.GetFileNameWithoutExtension(asset);
                        nameOwner.Remove(baseName);
                        ambiguous.Add(baseName);
                    }
                    continue;
                }
                row.Assets = assets.Length;
                foreach (string asset in assets)
                {
                    string baseName = Path.GetFileNameWithoutExtension(asset);
                    if (ambiguous.Contains(baseName)) continue;
                    Row existing;
                    if (nameOwner.TryGetValue(baseName, out existing) && existing != row) { nameOwner.Remove(baseName); ambiguous.Add(baseName); }
                    else nameOwner[baseName] = row;
                }
                rows.Add(row);
            }
            if (rows.Count == 0)
            {
                diagnose["assetMemory"] = new Dictionary<string, object> { { "note", "No mod asset bundles found." } };
                return;
            }

            foreach (Texture2D texture in Resources.FindObjectsOfTypeAll<Texture2D>())
            {
                Row row;
                if (texture == null || !nameOwner.TryGetValue(texture.name, out row)) continue;
                row.Textures++;
                row.TextureMb += Size(texture, () => TextureBytes(texture)) / 1048576.0;
            }
            foreach (Mesh mesh in Resources.FindObjectsOfTypeAll<Mesh>())
            {
                Row row;
                if (mesh == null || !nameOwner.TryGetValue(mesh.name, out row)) continue;
                row.Meshes++;
                row.MeshMb += Size(mesh, () => (long)mesh.vertexCount * 32) / 1048576.0;
            }
            foreach (AudioClip clip in Resources.FindObjectsOfTypeAll<AudioClip>())
            {
                Row row;
                if (clip == null || !nameOwner.TryGetValue(clip.name, out row)) continue;
                row.Audio++;
                row.AudioMb += Size(clip, () => (long)clip.samples * clip.channels * 2) / 1048576.0;
            }

            var byOwner = rows.GroupBy(r => r.Owner).Select(g => new
            {
                Owner = g.Key, Bundles = g.Count(), FileMb = g.Sum(r => r.FileMb),
                Estimated = g.Sum(r => r.TextureMb + r.MeshMb + r.AudioMb)
            }).OrderByDescending(o => o.Estimated).ToList();
            diagnose["assetMemory"] = new Dictionary<string, object>
            {
                { "note", "Estimates: textures by format and size, meshes at 32 bytes per vertex, audio as 16-bit samples. Assets matched by unique name; shared names are skipped." },
                { "mods", byOwner.Select(o => new Dictionary<string, object> { { "mod", o.Owner }, { "bundles", o.Bundles }, { "fileMb", Math.Round(o.FileMb, 2) }, { "estimatedMb", Math.Round(o.Estimated, 2) } }).ToArray() }
            };
            export.Files.Add(new ExtraFile("assets.csv", w =>
            {
                w.WriteLine("mod,bundle,file_mb,assets,textures,texture_mb,meshes,mesh_mb,audio,audio_mb");
                foreach (Row r in rows.OrderBy(r => r.Owner))
                    w.WriteLine(string.Join(",", new[]
                    {
                        CollectionSession.Csv(r.Owner), CollectionSession.Csv(r.Bundle), CollectionSession.Cell(r.FileMb), r.Assets.ToString(CultureInfo.InvariantCulture),
                        r.Textures.ToString(CultureInfo.InvariantCulture), CollectionSession.Cell(r.TextureMb), r.Meshes.ToString(CultureInfo.InvariantCulture),
                        CollectionSession.Cell(r.MeshMb), r.Audio.ToString(CultureInfo.InvariantCulture), CollectionSession.Cell(r.AudioMb)
                    }));
            }));
            lines.Add("Asset memory (estimate): " + string.Join(", ", byOwner.Take(3).Select(o => o.Owner + " " + o.Estimated.ToString("F1", CultureInfo.InvariantCulture) + " MB").ToArray()));
        }

        private static string OwnerFromPath(string plugins, string file)
        {
            string relative = file.Substring(plugins.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            int slash = relative.IndexOfAny(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar });
            return slash > 0 ? relative.Substring(0, slash) : Path.GetFileNameWithoutExtension(relative);
        }

        // Unity's own size where the player reports it; otherwise the estimate.
        private static long Size(UnityEngine.Object obj, Func<long> estimate)
        {
            long size = 0;
            try { size = Profiler.GetRuntimeMemorySizeLong(obj); } catch (Exception) { }
            return size > 0 ? size : estimate();
        }

        private static long TextureBytes(Texture2D t)
        {
            double bitsPerPixel;
            switch (t.format)
            {
                case TextureFormat.DXT1: case TextureFormat.BC4: case TextureFormat.ETC_RGB4: case TextureFormat.ETC2_RGB:
                case TextureFormat.EAC_R: case TextureFormat.DXT1Crunched:
                    bitsPerPixel = 4; break;
                case TextureFormat.DXT5: case TextureFormat.BC5: case TextureFormat.BC6H: case TextureFormat.BC7:
                case TextureFormat.ETC2_RGBA8: case TextureFormat.ASTC_4x4: case TextureFormat.DXT5Crunched:
                case TextureFormat.Alpha8: case TextureFormat.R8:
                    bitsPerPixel = 8; break;
                case TextureFormat.R16: case TextureFormat.RHalf: case TextureFormat.RGB565: case TextureFormat.ARGB4444: case TextureFormat.RGBA4444: case TextureFormat.RG16:
                    bitsPerPixel = 16; break;
                case TextureFormat.RGB24:
                    bitsPerPixel = 24; break;
                case TextureFormat.RGBAHalf: case TextureFormat.RGFloat:
                    bitsPerPixel = 64; break;
                case TextureFormat.RGBAFloat:
                    bitsPerPixel = 128; break;
                default:
                    bitsPerPixel = 32; break;
            }
            double bytes = (double)t.width * t.height * bitsPerPixel / 8;
            if (t.mipmapCount > 1) bytes *= 4.0 / 3;
            return (long)bytes;
        }
    }
}
