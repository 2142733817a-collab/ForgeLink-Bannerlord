using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Xml;
using ForgeLink.Protocol;
using GameEntity = TaleWorlds.Engine.GameEntity;

namespace ForgeLink.Editor
{
    // The editor returns some UTF-8 strings through an ANSI callback. An odd
    // trailing byte can already be lost. Recreate the callback's output from
    // known XML names instead of guessing the missing byte.
    internal sealed class PrefabNames
    {
        private readonly Dictionary<string, List<string>> aliases = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> resolved = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Encoding ansi;
        private static readonly Lazy<Task<PrefabNames>> catalog = new Lazy<Task<PrefabNames>>(() =>
            Task.Run(() => Read(Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "Modules")), Encoding.Default)));
        internal static void WarmUp() { _ = catalog.Value; }
        internal static void StartSession() => catalog.Value.GetAwaiter().GetResult().resolved.Clear();
        internal static string Get(GameEntity entity)
        {
            string raw = entity.GetPrefabName();
            if (string.IsNullOrEmpty(raw) || !NeedsCheck(raw)) return raw;
            return catalog.Value.GetAwaiter().GetResult().Resolve(raw, GameEntity.PrefabExists);
        }

        private static bool NeedsCheck(string value)
        {
            foreach (char ch in value) if (ch >= 128 || ch == '?') return true;
            return false;
        }

        internal PrefabNames(Encoding encoding) { ansi = encoding; }

        internal void Add(string name)
        {
            if (!ManagedScriptCatalogWire.ValidPrefabName(name) || !NeedsCheck(name)) return;
            string alias = ansi.GetString(Encoding.UTF8.GetBytes(name));
            if (alias == name) return;
            AddAlias(alias, name);
            if (alias.Contains("\uFFFD")) AddAlias(alias.Replace('\uFFFD', '?'), name);
            if (alias.Contains("?")) AddAlias(alias.Replace('?', '\uFFFD'), name);
        }

        private void AddAlias(string alias, string name)
        {
            if (!aliases.TryGetValue(alias, out var names)) aliases.Add(alias, names = new List<string>());
            if (!names.Contains(name)) names.Add(name);
        }

        internal string Resolve(string raw, Func<string, bool> exists)
        {
            if (resolved.TryGetValue(raw, out var result)) return result;
            if (ManagedScriptCatalogWire.ValidPrefabName(raw) && exists(raw)) return resolved[raw] = raw;
            if (aliases.TryGetValue(raw, out var choices))
            {
                foreach (var name in choices)
                {
                    if (!exists(name)) continue;
                    if (result != null) return resolved[raw] = null; // Ambiguous, never substitute another object.
                    result = name;
                }
            }
            // Reversible names can also come from workshop modules outside Modules.
            if (result == null && !raw.Contains("\uFFFD") && !raw.Contains("?"))
            {
                try
                {
                    string candidate = new UTF8Encoding(false, true).GetString(ansi.GetBytes(raw));
                    if (candidate != raw && ManagedScriptCatalogWire.ValidPrefabName(candidate) &&
                        ansi.GetString(Encoding.UTF8.GetBytes(candidate)) == raw && exists(candidate)) result = candidate;
                }
                catch (DecoderFallbackException) { }
            }
            return resolved[raw] = result;
        }

        internal static PrefabNames Read(string modules, Encoding encoding)
        {
            var result = new PrefabNames(encoding);
            if (encoding.CodePage == Encoding.UTF8.CodePage || !Directory.Exists(modules)) return result;
            try
            {
                int files = 0, folders = 0;
                long bytes = 0;
                foreach (var module in Directory.EnumerateDirectories(modules))
                {
                    if (Linked(module)) continue;
                    string root = Path.Combine(module, "Prefabs");
                    if (!Directory.Exists(root)) continue;
                    var stack = new Stack<string>();
                    stack.Push(root);
                    while (stack.Count != 0)
                    {
                        string directory = stack.Pop();
                        if (Linked(directory)) continue;
                        if (++folders > 8192) throw new IOException("Prefab directory limit");
                        foreach (var child in Directory.EnumerateDirectories(directory)) stack.Push(child);
                        foreach (var file in Directory.EnumerateFiles(directory, "*.xml"))
                        {
                            if (Linked(file)) continue;
                            long size = new FileInfo(file).Length;
                            if (size > 64L * 1024 * 1024) continue;
                            if (++files > 8192 || (bytes += size) > 512L * 1024 * 1024) throw new IOException("Prefab index limit");
                            try
                            {
                                using (var reader = XmlReader.Create(file, new XmlReaderSettings { XmlResolver = null,
                                    DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 64L * 1024 * 1024 }))
                                    while (reader.Read())
                                        if (reader.Depth == 1 && reader.NodeType == XmlNodeType.Element && reader.Name == "game_entity")
                                            result.Add(reader.GetAttribute("name"));
                            }
                            catch (Exception ex) when (ex is IOException || ex is XmlException || ex is UnauthorizedAccessException)
                            { Log.FileOnly("跳过无法读取的预制体文件：" + ex.GetType().Name); }
                        }
                    }
                }
            }
            catch (Exception ex) { Log.FileOnly("预制体名称索引未完成：" + ex.GetType().Name); }
            return result;
        }

        private static bool Linked(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    }
}
