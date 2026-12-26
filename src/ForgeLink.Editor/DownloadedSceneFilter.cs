using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Xml;
using Newtonsoft.Json;
using ForgeLink.Protocol;

namespace ForgeLink.Editor
{
    internal sealed class MissingPrefabReport
    {
        public int SkippedObjects;
        public string[] MissingPrefabs = Array.Empty<string>();
        public string[] MissingScripts = Array.Empty<string>();
        public string[] MissingMeshes = Array.Empty<string>();
        public SkippedSceneEntity[] SkippedEntities = Array.Empty<SkippedSceneEntity>();
    }

    // Runs on the editor thread after a verified map download and before the
    // new local copy is opened. The host's scene is never modified. If the
    // local copy has changed since download, it is never silently replaced.
    internal static class DownloadedSceneFilter
    {
        private sealed class FilterRecord
        {
            public int Version = 3;
            public string OriginalHash, FilteredHash;
            public int SkippedObjects;
            public string[] MissingPrefabs, MissingScripts, MissingMeshes;
            public SkippedSceneEntity[] SkippedEntities;
        }

        public static MissingPrefabReport Prepare(PublishedMap map, Func<string, bool> prefabExists, bool allowWrite = true,
            Func<string, bool> managedScriptExists = null, Func<string, bool> meshExists = null)
        {
            if (map == null || prefabExists == null || string.IsNullOrEmpty(map.SceneFile) ||
                string.IsNullOrEmpty(map.OriginalSceneFile) || string.IsNullOrEmpty(map.OriginalSceneSha256))
                throw new InvalidOperationException("地图缺少完整原始副本记录，请重新下载地图。");
            CheckFile(map.SceneFile); CheckFile(map.OriginalSceneFile);
            string originalHash = HashFile(map.OriginalSceneFile);
            if (!string.Equals(originalHash, map.OriginalSceneSha256, StringComparison.Ordinal))
                throw new InvalidDataException("下载地图的原始副本校验失败，请重新下载。");
            string currentHash = HashFile(map.SceneFile);
            string recordPath = map.OriginalSceneFile + ".filter.json";
            if (File.Exists(recordPath))
            {
                CheckFile(recordPath);
                var record = JsonConvert.DeserializeObject<FilterRecord>(File.ReadAllText(recordPath));
                if (record == null || record.Version != 3 || record.OriginalHash != originalHash ||
                    record.SkippedObjects < 0 || record.MissingPrefabs == null || record.MissingPrefabs.Length > 5000 ||
                    record.MissingPrefabs.Any(value => string.IsNullOrWhiteSpace(value) || value.Length > 256) ||
                    record.MissingScripts == null || record.MissingScripts.Length > 5000 ||
                    record.MissingScripts.Any(value => string.IsNullOrWhiteSpace(value) || value.Length > 128) ||
                    record.MissingMeshes == null || record.MissingMeshes.Length > 5000 ||
                    record.MissingMeshes.Any(value => string.IsNullOrWhiteSpace(value) || value.Length > 128) ||
                    record.SkippedEntities == null || record.SkippedEntities.Length > 100000 || record.SkippedEntities.Any(InvalidSkipped) ||
                    record.FilteredHash == null || record.FilteredHash.Length != 64)
                    throw new InvalidDataException("地图缺失资源记录无效，请重新下载。");
                if (currentHash == record.FilteredHash)
                    return new MissingPrefabReport { SkippedObjects = record.SkippedObjects, MissingPrefabs = record.MissingPrefabs,
                        MissingScripts = record.MissingScripts, MissingMeshes = record.MissingMeshes, SkippedEntities = record.SkippedEntities };
                if (currentHash != originalHash)
                    throw new InvalidOperationException("下载地图已被修改，已保留本地内容；请重新下载后再跳过缺失物件。");
            }
            else if (currentHash != originalHash)
                throw new InvalidOperationException("下载地图已被修改，已保留本地内容；请重新下载后再跳过缺失物件。");

            var doc = new XmlDocument { XmlResolver = null };
            using (var reader = XmlReader.Create(map.OriginalSceneFile, new XmlReaderSettings {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 64L * 1024 * 1024 })) doc.Load(reader);
            if (doc.DocumentElement == null || doc.DocumentElement.Name != "scene" ||
                doc.DocumentElement.GetAttribute("name") != map.LocalScene)
                throw new InvalidDataException("下载地图名称无效。");
            var available = new Dictionary<string, bool>(StringComparer.Ordinal);
            var missing = new HashSet<string>(StringComparer.Ordinal);
            var missingScripts = new HashSet<string>(StringComparer.Ordinal);
            var missingMeshes = new HashSet<string>(StringComparer.Ordinal);
            var skippedEntities = new List<SkippedSceneEntity>();
            var hostScripts = map.ManagedScripts == null ? null : new HashSet<string>(map.ManagedScripts, StringComparer.Ordinal);
            if (hostScripts != null && managedScriptExists == null) throw new InvalidOperationException("无法检查地图脚本依赖。");
            PrefabResourceIndex.Validate(map.PrefabResources);
            var prefabResources = (map.PrefabResources ?? Array.Empty<PrefabResourceInfo>()).ToDictionary(item => item.Prefab, StringComparer.Ordinal);
            if (prefabResources.Values.Any(item => item.ManagedScripts != null &&
                (hostScripts == null || item.ManagedScripts.Any(name => !hostScripts.Contains(name)))))
                throw new InvalidDataException("预制体脚本与房主脚本清单不一致。");
            var availableMeshes = new Dictionary<string, bool>(StringComparer.Ordinal);
            int count = 0, visited = 0;
            var entities = doc.SelectSingleNode("/scene/entities");
            if (entities != null) FilterChildren(entities, prefabExists, managedScriptExists, meshExists, hostScripts, prefabResources,
                available, availableMeshes, missing, missingScripts, missingMeshes, skippedEntities, ref count, ref visited);
            if (count == 0) return new MissingPrefabReport();
            if (!allowWrite) throw new InvalidOperationException("下载地图已经打开，无法在不影响当前编辑的情况下跳过缺失物件；请先保存工作并重新下载地图。");

            byte[] filtered;
            using (var output = new MemoryStream()) { doc.Save(output); filtered = output.ToArray(); }
            if (filtered.LongLength > 64L * 1024 * 1024) throw new InvalidDataException("过滤后的地图过大。");
            var result = new MissingPrefabReport { SkippedObjects = count, MissingPrefabs = missing.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
                MissingScripts = missingScripts.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
                MissingMeshes = missingMeshes.OrderBy(x => x, StringComparer.Ordinal).ToArray(), SkippedEntities = skippedEntities.ToArray() };
            var save = new FilterRecord { OriginalHash = originalHash, FilteredHash = HashBytes(filtered),
                SkippedObjects = count, MissingPrefabs = result.MissingPrefabs, MissingScripts = result.MissingScripts,
                MissingMeshes = result.MissingMeshes, SkippedEntities = result.SkippedEntities };
            string temporary = map.SceneFile + ".forgelink-filter-" + Guid.NewGuid().ToString("N") + ".tmp";
            string recordTemp = recordPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) file.Write(filtered, 0, filtered.Length);
                using (var file = new FileStream(recordTemp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(file)) writer.Write(JsonConvert.SerializeObject(save));
                if (File.Exists(recordPath)) File.Replace(recordTemp, recordPath, null); else File.Move(recordTemp, recordPath);
                if (HashFile(map.SceneFile) != originalHash) throw new IOException("下载地图正在被修改，已停止过滤。");
                File.Replace(temporary, map.SceneFile, null);
            }
            finally { TryDelete(temporary); TryDelete(recordTemp); }
            return result;
        }

        private static void FilterChildren(XmlNode parent, Func<string, bool> exists, Func<string, bool> scriptExists, Func<string, bool> meshExists,
            HashSet<string> hostScripts, Dictionary<string, PrefabResourceInfo> prefabResources,
            Dictionary<string, bool> available, Dictionary<string, bool> availableMeshes, HashSet<string> missing,
            HashSet<string> missingScripts, HashSet<string> missingMeshes, List<SkippedSceneEntity> skippedEntities, ref int count, ref int visited)
        {
            // A root prefab is the unit of live synchronization. If one of
            // its children needs an unavailable resource, omitting only the
            // child would leave a partially loaded root that later conflicts
            // with the host's complete object. Skip that root as a unit.
            var pending = new Stack<(XmlNode Node, XmlElement Root)>();
            var removedRoots = new HashSet<XmlElement>();
            foreach (XmlNode node in parent.ChildNodes.Cast<XmlNode>().Reverse())
            {
                var root = node as XmlElement;
                if (root == null || root.Name != "game_entity" || string.IsNullOrWhiteSpace(root.GetAttribute("prefab"))) root = null;
                pending.Push((node, root));
            }
            int processed = 0;
            while (pending.Count != 0)
            {
                if (++processed > 1000000) throw new InvalidDataException("地图结构过大，无法安全检查缺失资源。");
                var next = pending.Pop();
                var child = next.Node;
                if (next.Root != null && removedRoots.Contains(next.Root)) continue;
                if (child is XmlElement entity && entity.Name == "game_entity")
                {
                    if (++visited > 100000) throw new InvalidDataException("地图物件过多，无法安全检查缺失资源。");
                    string prefab = entity.GetAttribute("prefab");
                    bool omit = false;
                    if (!string.IsNullOrWhiteSpace(prefab))
                    {
                        if (prefab.Length > 256) throw new InvalidDataException("地图预制体名称过长。");
                        if (!available.TryGetValue(prefab, out bool found))
                        {
                            if (available.Count >= 5000) throw new InvalidDataException("地图预制体种类过多。");
                            found = exists(prefab); available.Add(prefab, found);
                        }
                        if (!found) { missing.Add(prefab); omit = true; }
                    }
                    if (!omit && !string.IsNullOrWhiteSpace(prefab) && prefabResources.TryGetValue(prefab, out var requirements))
                    {
                        foreach (string mesh in requirements.Meshes)
                            if (!MeshAvailable(mesh, meshExists, availableMeshes)) { missingMeshes.Add(mesh); omit = true; }
                        if (requirements.ManagedScripts != null)
                            foreach (string script in requirements.ManagedScripts)
                                if (!scriptExists(script)) { missingScripts.Add(script); omit = true; }
                    }
                    if (hostScripts != null)
                        foreach (XmlElement script in entity.SelectNodes("./scripts/script"))
                        {
                            string name = script.GetAttribute("name");
                            if (hostScripts.Contains(name) && !scriptExists(name)) { missingScripts.Add(name); omit = true; }
                        }
                    if (!omit)
                        foreach (XmlElement mesh in entity.SelectNodes("./components/meta_mesh_component[@name]"))
                        {
                            string name = mesh.GetAttribute("name");
                            if (!string.IsNullOrWhiteSpace(name) && !MeshAvailable(name, meshExists, availableMeshes))
                            { missingMeshes.Add(name); omit = true; }
                        }
                    if (omit)
                    {
                        if (next.Root != null)
                        {
                            skippedEntities.Add(Describe(next.Root, next.Root.GetAttribute("prefab")));
                            removedRoots.Add(next.Root); next.Root.ParentNode.RemoveChild(next.Root);
                        }
                        else child.ParentNode.RemoveChild(child);
                        count++; continue;
                    }
                }
                foreach (XmlNode node in child.ChildNodes.Cast<XmlNode>().Reverse()) pending.Push((node, next.Root));
            }
        }
        private static bool MeshAvailable(string name, Func<string, bool> exists, Dictionary<string, bool> cache)
        {
            if (!ManagedScriptCatalogWire.ValidName(name) || exists == null) throw new InvalidOperationException("无法检查地图模型资源。");
            if (!cache.TryGetValue(name, out bool available))
            {
                if (cache.Count >= 8192) throw new InvalidDataException("地图模型种类过多。");
                available = exists(name); cache.Add(name, available);
            }
            return available;
        }
        private static SkippedSceneEntity Describe(XmlElement entity, string prefab)
        {
            string id = null;
            foreach (XmlElement tag in entity.SelectNodes("./tags/tag"))
            {
                string value = tag.GetAttribute("name");
                if (value.StartsWith("forgelink_", StringComparison.Ordinal) && Guid.TryParseExact(value.Substring(10), "D", out _))
                { id = value.Substring(10); break; }
            }
            float[] position = null;
            var transform = entity.SelectSingleNode("./transform") as XmlElement;
            string raw = transform?.GetAttribute("position");
            var parts = raw?.Split(',');
            if (parts != null && parts.Length == 3)
            {
                var values = new float[3]; bool ok = true;
                for (int i = 0; i < 3; i++)
                    if (!float.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]) ||
                        float.IsNaN(values[i]) || float.IsInfinity(values[i]) || Math.Abs(values[i]) > 1000000) ok = false;
                if (ok) position = values;
            }
            if (id == null && position == null) throw new InvalidDataException("缺失物件没有可确认的身份或位置，已保留原地图。");
            return new SkippedSceneEntity { Id = id, Prefab = prefab, Position = position };
        }
        private static bool InvalidSkipped(SkippedSceneEntity value) => value == null || string.IsNullOrWhiteSpace(value.Prefab) || value.Prefab.Length > 256 ||
            (value.Id == null && value.Position == null) || (value.Id != null && !Guid.TryParseExact(value.Id, "D", out _)) ||
            (value.Position != null && (value.Position.Length != 3 || value.Position.Any(x => float.IsNaN(x) || float.IsInfinity(x) || Math.Abs(x) > 1000000)));
        private static void CheckFile(string path)
        {
            var file = new FileInfo(path);
            if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0 || file.Length > 64L * 1024 * 1024)
                throw new InvalidDataException("下载地图文件不存在、过大或为链接。");
        }
        private static string HashFile(string path) { using (var stream = File.OpenRead(path)) return Hash(stream); }
        private static string HashBytes(byte[] data) { using (var stream = new MemoryStream(data, false)) return Hash(stream); }
        private static string Hash(Stream stream) { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant(); }
        private static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }
    }
}
