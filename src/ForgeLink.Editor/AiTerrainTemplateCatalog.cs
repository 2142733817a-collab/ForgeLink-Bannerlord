using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;

namespace ForgeLink.Editor
{
    // Only Native's ordinary, texture-only material templates are eligible.
    // Search happens on a worker; creation may use the cached result only while
    // the source file is unchanged.
    internal static class AiTerrainTemplateCatalog
    {
        internal sealed class Entry
        {
            public string Name, Diffuse, Physics, File;
            public long Length, ModifiedUtc;
        }
        private static readonly object Gate = new object();
        private static string cachedRoot;
        private static Dictionary<string, Entry> cached;
        private static long cachedLength, cachedModifiedUtc;

        public static Entry[] Search(string modulesRoot, string query)
        {
            query = (query ?? "").Trim();
            if (query.Length > 80 || query.Any(char.IsControl)) throw new ArgumentException("地表模板关键词无效。");
            return Load(modulesRoot).Values.Where(item => query.Length == 0 || item.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    item.Diffuse.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 || item.Physics.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).Take(50).ToArray();
        }

        public static Entry Find(string modulesRoot, string name)
        {
            if (!ValidName(name)) return null;
            string root = Path.GetFullPath(modulesRoot ?? ""); Dictionary<string, Entry> all;
            lock (Gate) all = cached != null && string.Equals(root, cachedRoot, StringComparison.OrdinalIgnoreCase) ? cached : null;
            if (all == null || !all.TryGetValue(name, out var item)) return null;
            var file = new FileInfo(item.File); file.Refresh();
            if (!file.Exists || file.Length != item.Length || file.LastWriteTimeUtc.Ticks != item.ModifiedUtc)
            {
                lock (Gate) { if (ReferenceEquals(cached, all)) { cached = null; cachedRoot = null; } }
                throw new InvalidOperationException("原版地表模板目录已改变，请重新搜索。");
            }
            return item;
        }

        private static Dictionary<string, Entry> Load(string modulesRoot)
        {
            string root = Path.GetFullPath(modulesRoot ?? "");
            string path = Path.Combine(root, "Native", "ModuleData", "terrain_materials.xml");
            var file = new FileInfo(path); file.Refresh();
            if (!file.Exists || file.Length < 1 || file.Length > 4L * 1024 * 1024)
                throw new InvalidDataException("原版地表模板目录不可读取或过大。");
            lock (Gate)
            {
                if (cached != null && string.Equals(root, cachedRoot, StringComparison.OrdinalIgnoreCase) &&
                    cachedLength == file.Length && cachedModifiedUtc == file.LastWriteTimeUtc.Ticks) return cached;
                long length = file.Length, modified = file.LastWriteTimeUtc.Ticks;
                var document = new XmlDocument { XmlResolver = null };
                using (var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null, MaxCharactersInDocument = 4L * 1024 * 1024 })) document.Load(reader);
                var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
                var ambiguous = new HashSet<string>(StringComparer.Ordinal);
                var nodes = document.SelectNodes("/terrain_materials/terrain_material");
                if (nodes == null || nodes.Count > 4096) throw new InvalidDataException("原版地表模板目录格式不受支持。");
                foreach (XmlElement element in nodes)
                {
                    string name = element.GetAttribute("name"), physics = element.GetAttribute("physics_material");
                    string diffuse = ((XmlElement)element.SelectSingleNode("textures/texture[@type='diffusemap']"))?.GetAttribute("name") ?? "";
                    if (!ValidName(name) || physics.Length > 128 || diffuse.Length > 128 ||
                        string.Equals(element.GetAttribute("is_enabled"), "false", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(element.GetAttribute("is_flora_layer"), "true", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(element.GetAttribute("is_mesh_blend_layer"), "true", StringComparison.OrdinalIgnoreCase) ||
                        element.SelectSingleNode("meshes/mesh") != null || string.IsNullOrWhiteSpace(diffuse) ||
                        string.Equals(diffuse, "none", StringComparison.OrdinalIgnoreCase) ||
                        diffuse.StartsWith("editor_", StringComparison.OrdinalIgnoreCase) || ambiguous.Contains(name)) continue;
                    if (entries.ContainsKey(name)) { entries.Remove(name); ambiguous.Add(name); continue; }
                    entries.Add(name, new Entry { Name = name, Diffuse = diffuse, Physics = physics, File = path,
                        Length = length, ModifiedUtc = modified });
                }
                file.Refresh();
                if (!file.Exists || file.Length != length || file.LastWriteTimeUtc.Ticks != modified)
                    throw new IOException("地表模板目录在读取期间发生变化。");
                cachedRoot = root; cachedLength = length; cachedModifiedUtc = modified; cached = entries; return entries;
            }
        }

        private static bool ValidName(string name) => !string.IsNullOrEmpty(name) && name.Length <= 128 &&
            ((name[0] >= 'A' && name[0] <= 'Z') || (name[0] >= 'a' && name[0] <= 'z')) &&
            name.All(value => (value >= 'A' && value <= 'Z') || (value >= 'a' && value <= 'z') ||
                (value >= '0' && value <= '9') || value == '_');
    }
}
