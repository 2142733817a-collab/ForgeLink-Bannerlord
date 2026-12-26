using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;

namespace ForgeLink.Editor
{
    // A catalog is only a hint about resources: the editor still has to check
    // each seasonal mesh and collision body before placing anything.
    internal static class AiFloraCatalog
    {
        internal sealed class Variant
        {
            public string Mesh, Body;
            public double Radius;
        }
        internal sealed class Entry
        {
            public string Name, Module, File;
            public long Length, ModifiedUtc;
            public bool AlignWithSlope;
            public Variant[] Variants;
        }

        private static readonly object Gate = new object();
        private static string cachedRoot;
        private static Dictionary<string, Entry> cached;
        private static Dictionary<string, Tuple<long, long>> files;

        public static Entry[] Search(string modulesRoot, string query)
        {
            query = (query ?? "").Trim();
            if (query.Length < 2 || query.Length > 80 || query.Any(char.IsControl))
                throw new ArgumentException("植被关键词应为 2 到 80 个字符。");
            return Load(modulesRoot).Values.Where(value => value.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                value.Variants.Any(variant => variant.Mesh.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0))
                .OrderBy(value => value.Name, StringComparer.OrdinalIgnoreCase).Take(50).ToArray();
        }

        public static Entry Find(string modulesRoot, string name)
        {
            return FindMany(modulesRoot, new[] { name })[0];
        }

        public static Entry[] FindMany(string modulesRoot, IEnumerable<string> names)
        {
            string[] requested = (names ?? throw new ArgumentNullException(nameof(names))).ToArray();
            if (requested.Length > 32) throw new ArgumentException("一次查询的植被种类过多。");
            string root = Path.GetFullPath(modulesRoot ?? "");
            lock (Gate)
            {
                if (cached == null || !string.Equals(root, cachedRoot, StringComparison.OrdinalIgnoreCase)) return new Entry[requested.Length];
                if (!Unchanged(root, files)) { cached = null; cachedRoot = null; files = null; throw new InvalidOperationException("植被目录已发生变化，请重新搜索。"); }
                return requested.Select(name => ValidName(name) && cached.TryGetValue(name, out var entry) ? entry : null).ToArray();
            }
        }

        private static Dictionary<string, Entry> Load(string modulesRoot)
        {
            string root = Path.GetFullPath(modulesRoot ?? "");
            lock (Gate)
            {
                if (cached != null && string.Equals(root, cachedRoot, StringComparison.OrdinalIgnoreCase) && Unchanged(root, files)) return cached;
                if (!Directory.Exists(root)) throw new DirectoryNotFoundException("未找到植被素材目录。");
                var result = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
                var ambiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var stamps = new Dictionary<string, Tuple<long, long>>(StringComparer.OrdinalIgnoreCase);
                int modules = 0, definitions = 0; long bytes = 0;
                foreach (string module in Directory.EnumerateDirectories(root))
                {
                    if (++modules > 512) throw new InvalidDataException("素材模块过多。");
                    string path = Path.Combine(module, "ModuleData", "flora_kinds.xml");
                    var file = new FileInfo(path); file.Refresh();
                    if (!file.Exists) continue;
                    if (file.Length < 1 || file.Length > 16L * 1024 * 1024 || (bytes += file.Length) > 128L * 1024 * 1024)
                        throw new InvalidDataException("植被目录超出安全读取范围。");
                    long length = file.Length, modified = file.LastWriteTimeUtc.Ticks;
                    var doc = new XmlDocument { XmlResolver = null };
                    using (var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit,
                        XmlResolver = null, MaxCharactersInDocument = 16L * 1024 * 1024 })) doc.Load(reader);
                    var kinds = doc.SelectNodes("/flora_kinds/flora_kind");
                    if (kinds == null || (definitions += kinds.Count) > 10000) throw new InvalidDataException("植被目录格式不受支持。");
                    foreach (XmlElement kind in kinds)
                    {
                        string name = kind.GetAttribute("name");
                        if (!ValidName(name) || ambiguous.Contains(name)) continue;
                        if (!seen.Add(name)) { result.Remove(name); ambiguous.Add(name); continue; }
                        var seasons = kind.SelectNodes("seasonal_kind");
                        if (seasons == null || seasons.Count != 4) continue;
                        var seasonNames = new HashSet<string>(StringComparer.Ordinal);
                        var variants = new Dictionary<string, Variant>(StringComparer.Ordinal);
                        bool valid = true;
                        foreach (XmlElement season in seasons)
                        {
                            string seasonName = season.GetAttribute("season");
                            if (!new[] { "summer", "fall", "winter", "spring" }.Contains(seasonName) || !seasonNames.Add(seasonName)) { valid = false; break; }
                            var items = season.SelectNodes("flora_variations/flora_variation");
                            if (items == null || items.Count < 1 || items.Count > 256) { valid = false; break; }
                            foreach (XmlElement item in items)
                            {
                                string mesh = item.GetAttribute("name"), body = item.GetAttribute("body_name");
                                if (!ValidName(mesh) || (body.Length != 0 && !ValidName(body)) ||
                                    !double.TryParse(item.GetAttribute("bb_radius"), NumberStyles.Float, CultureInfo.InvariantCulture, out double radius) ||
                                    double.IsNaN(radius) || double.IsInfinity(radius) || radius <= 0 || radius > 1000 ||
                                    item.SelectSingleNode("mesh") == null) { valid = false; break; }
                                string key = mesh + "\n" + body;
                                if (!variants.TryGetValue(key, out var existing)) variants.Add(key, new Variant { Mesh = mesh, Body = body, Radius = radius });
                                else existing.Radius = Math.Max(existing.Radius, radius);
                            }
                            if (!valid) break;
                        }
                        if (!valid || variants.Count == 0) continue;
                        bool slope = kind.SelectNodes("flags/flag[@name='align_with_slope']").Cast<XmlElement>()
                            .Any(flag => string.Equals(flag.GetAttribute("value"), "true", StringComparison.OrdinalIgnoreCase));
                        result.Add(name, new Entry { Name = name, Module = Path.GetFileName(module), File = path,
                            Length = length, ModifiedUtc = modified, AlignWithSlope = slope, Variants = variants.Values.ToArray() });
                    }
                    file.Refresh();
                    if (!file.Exists || file.Length != length || file.LastWriteTimeUtc.Ticks != modified)
                        throw new IOException("植被目录在读取期间发生变化。");
                    stamps.Add(path, Tuple.Create(length, modified));
                }
                cachedRoot = root; cached = result; files = stamps; return result;
            }
        }

        private static bool Unchanged(string root, Dictionary<string, Tuple<long, long>> stamps)
        {
            if (stamps == null || !Directory.Exists(root)) return false;
            int modules = 0, currentFiles = 0;
            foreach (string module in Directory.EnumerateDirectories(root))
            {
                if (++modules > 512) return false;
                string path = Path.Combine(module, "ModuleData", "flora_kinds.xml");
                if (!File.Exists(path)) continue;
                if (!stamps.ContainsKey(path)) return false;
                currentFiles++;
            }
            if (currentFiles != stamps.Count) return false;
            foreach (var pair in stamps)
            {
                var file = new FileInfo(pair.Key); file.Refresh();
                if (!file.Exists || file.Length != pair.Value.Item1 || file.LastWriteTimeUtc.Ticks != pair.Value.Item2) return false;
            }
            return true;
        }
        private static bool ValidName(string name) => !string.IsNullOrEmpty(name) && name.Length <= 128 && name.All(c =>
            (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-' || c == '.');
    }
}
