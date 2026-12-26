using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;

namespace ForgeLink.Editor
{
    // XML is an availability hint only. The engine must still confirm that a
    // prefab is loaded before it is instantiated. Restrict initial creation to
    // simple static objects with one mesh and no scripts or child entities.
    internal static class AiPrefabCatalog
    {
        internal sealed class Entry
        {
            public string Name, Mesh, Module, File;
            public long Length, ModifiedUtc;
        }

        private static readonly object Gate = new object();
        private static string cachedRoot;
        private static Dictionary<string, Entry> cached;

        public static Entry[] Search(string modulesRoot, string query, int limit = 30)
        {
            query = (query ?? "").Trim();
            if (query.Length < 2 || query.Length > 80 || query.Any(char.IsControl))
                throw new ArgumentException("素材关键词应为 2 到 80 个字符。");
            return Load(modulesRoot).Values.Where(value => value.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                value.Mesh.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(value => value.Name, StringComparer.OrdinalIgnoreCase).Take(Math.Max(1, Math.Min(limit, 50))).ToArray();
        }

        public static Entry Find(string modulesRoot, string name)
        {
            if (!ValidName(name)) return null;
            string root = Path.GetFullPath(modulesRoot ?? "");
            Dictionary<string, Entry> all;
            lock (Gate) all = cached != null && string.Equals(root, cachedRoot, StringComparison.OrdinalIgnoreCase) ? cached : null;
            // Creation runs on the editor thread. Building the XML index there
            // would freeze the user's editing, so require a prior search.
            if (all == null) return null;
            if (!all.TryGetValue(name, out var entry)) return null;
            var file = new FileInfo(entry.File); file.Refresh();
            if (!file.Exists || file.Length != entry.Length || file.LastWriteTimeUtc.Ticks != entry.ModifiedUtc)
            {
                lock (Gate) { if (ReferenceEquals(cached, all)) { cached = null; cachedRoot = null; } }
                throw new InvalidOperationException("素材目录已发生变化，请重新搜索。");
            }
            return entry;
        }

        private static Dictionary<string, Entry> Load(string modulesRoot)
        {
            string root = Path.GetFullPath(modulesRoot ?? "");
            lock (Gate)
            {
                if (cached != null && string.Equals(root, cachedRoot, StringComparison.OrdinalIgnoreCase)) return cached;
                if (!Directory.Exists(root)) throw new DirectoryNotFoundException("未找到游戏素材目录。");
                var entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
                // The engine can resolve a name to a different definition than
                // the one we inspected. Count every definition, including ones
                // rejected below, before deciding whether it is safe to create.
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int modules = 0, files = 0; long bytes = 0;
                foreach (string module in Directory.EnumerateDirectories(root))
                {
                    if (++modules > 512) throw new InvalidDataException("素材模块过多。");
                    string prefabRoot = Path.Combine(module, "Prefabs");
                    if (!Directory.Exists(prefabRoot)) continue;
                    foreach (string path in Directory.EnumerateFiles(prefabRoot, "*.xml", SearchOption.TopDirectoryOnly))
                    {
                        var file = new FileInfo(path);
                        if (++files > 4096 || file.Length > 64L * 1024 * 1024 || (bytes += file.Length) > 512L * 1024 * 1024)
                            throw new InvalidDataException("素材目录超出安全读取范围。");
                        var doc = new XmlDocument { XmlResolver = null };
                        using (var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit,
                            XmlResolver = null, MaxCharactersInDocument = 64L * 1024 * 1024 })) doc.Load(reader);
                        var definitions = doc.SelectNodes("/prefabs/game_entity[@name]");
                        if (definitions == null) continue;
                        foreach (XmlElement element in definitions)
                        {
                            string name = element.GetAttribute("name");
                            if (!ValidName(name)) continue;
                            if (!seen.Add(name)) { entries.Remove(name); continue; }
                            if (element.SelectSingleNode(".//script | .//children | .//game_entity") != null) continue;
                            bool safe = true;
                            foreach (XmlNode child in element.ChildNodes)
                                if (child is XmlElement && child.Name != "components" && child.Name != "physics" && child.Name != "transform") safe = false;
                            var components = element.SelectNodes("./components/*");
                            if (!safe || components == null || components.Count != 1 || components[0].Name != "meta_mesh_component") continue;
                            string mesh = ((XmlElement)components[0]).GetAttribute("name");
                            if (!ValidName(mesh)) continue;
                            var entry = new Entry { Name = name, Mesh = mesh, Module = Path.GetFileName(module), File = path,
                                Length = file.Length, ModifiedUtc = file.LastWriteTimeUtc.Ticks };
                            entries.Add(name, entry);
                            if (entries.Count > 50000) throw new InvalidDataException("可用素材过多。");
                        }
                    }
                }
                cachedRoot = root; cached = entries; return entries;
            }
        }

        private static bool ValidName(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 128 &&
            value.All(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.');
    }
}
