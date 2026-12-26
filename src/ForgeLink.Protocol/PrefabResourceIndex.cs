#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;

namespace ForgeLink.Protocol
{
    internal sealed class PrefabResourceInfo
    {
        public string Prefab { get; set; }
        public List<string> Meshes { get; set; }
        public List<string> ManagedScripts { get; set; }
    }

    // Reads only the host map module's prefab XML; no other module or file is
    // transferred. Missing definitions are deliberately left unknown.
    internal static class PrefabResourceIndex
    {
        public static List<PrefabResourceInfo> Discover(string moduleDirectory, string scene, IEnumerable<string> managedScripts)
        {
            MapTransfer.ValidateScene(scene);
            string scenePath = Path.Combine(moduleDirectory, "SceneObj", scene, "scene.xscene");
            var sceneDoc = Load(scenePath);
            var used = new HashSet<string>(sceneDoc.SelectNodes("/scene/entities//game_entity[@prefab]").Cast<XmlElement>()
                .Select(e => e.GetAttribute("prefab")).Where(ManagedScriptCatalogWire.ValidName), StringComparer.Ordinal);
            if (used.Count > 5000) throw new InvalidDataException("地图预制体种类过多，无法检查资源。");
            string prefabRoot = Path.Combine(moduleDirectory, "Prefabs");
            if (!Directory.Exists(prefabRoot) || used.Count == 0) return new List<PrefabResourceInfo>();
            var scripts = managedScripts == null ? null : new HashSet<string>(managedScripts, StringComparer.Ordinal);
            var indexed = new Dictionary<string, PrefabResourceInfo>(StringComparer.Ordinal);
            var pending = new Stack<string>(); pending.Push(prefabRoot); int files = 0, directories = 0; long bytes = 0;
            while (pending.Count != 0)
            {
                if (++directories > 4096) throw new IOException("预制体目录过多，无法安全检查。");
                string directory = pending.Pop();
                if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) throw new IOException("预制体目录不能是链接。");
                foreach (var child in Directory.EnumerateDirectories(directory)) pending.Push(child);
                foreach (var file in Directory.EnumerateFiles(directory, "*.xml"))
                {
                    var info = new FileInfo(file);
                    if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || ++files > 4096 || info.Length > 64L * 1024 * 1024 ||
                        (bytes += info.Length) > 256L * 1024 * 1024) throw new IOException("预制体文件无法安全检查。");
                    var doc = Load(file);
                    foreach (XmlElement prefab in doc.SelectNodes("/prefabs/game_entity[@name]"))
                    {
                        string name = prefab.GetAttribute("name");
                        if (!used.Contains(name)) continue;
                        if (!indexed.TryGetValue(name, out var item))
                        { item = new PrefabResourceInfo { Prefab = name, Meshes = new List<string>(), ManagedScripts = scripts == null ? null : new List<string>() }; indexed.Add(name, item); }
                        foreach (XmlElement mesh in prefab.SelectNodes(".//meta_mesh_component[@name]"))
                        {
                            string meshName = mesh.GetAttribute("name");
                            if (!string.IsNullOrWhiteSpace(meshName) && !item.Meshes.Contains(meshName)) item.Meshes.Add(meshName);
                        }
                        if (scripts != null)
                            foreach (XmlElement script in prefab.SelectNodes(".//script[@name]"))
                            {
                                string scriptName = script.GetAttribute("name");
                                if (scripts.Contains(scriptName) && !item.ManagedScripts.Contains(scriptName)) item.ManagedScripts.Add(scriptName);
                            }
                    }
                }
            }
            var result = indexed.Values.OrderBy(value => value.Prefab, StringComparer.Ordinal).ToList();
            Validate(result); return result;
        }
        public static void Validate(IEnumerable<PrefabResourceInfo> values)
        {
            if (values == null) return;
            int count = 0, requirements = 0; var prefabs = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in values)
            {
                if (item == null || !ManagedScriptCatalogWire.ValidName(item.Prefab) || !prefabs.Add(item.Prefab) || ++count > 5000 ||
                    item.Meshes == null || item.Meshes.Count > 256 || (item.ManagedScripts != null && item.ManagedScripts.Count > 64))
                    throw new InvalidDataException("预制体资源清单无效。");
                ManagedScriptCatalogWire.Validate(item.Meshes);
                if (item.ManagedScripts != null) ManagedScriptCatalogWire.Validate(item.ManagedScripts);
                requirements += item.Meshes.Count + (item.ManagedScripts?.Count ?? 0);
                if (requirements > 8192) throw new InvalidDataException("预制体资源清单过大。");
            }
        }
        private static XmlDocument Load(string path)
        {
            var info = new FileInfo(path);
            if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0 || info.Length > 64L * 1024 * 1024)
                throw new InvalidDataException("地图或预制体文件无效。");
            var doc = new XmlDocument { XmlResolver = null };
            try
            {
                using (var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null, MaxCharactersInDocument = 64L * 1024 * 1024 })) doc.Load(reader);
            }
            catch (XmlException ex) { throw new InvalidDataException("地图或预制体 XML 无效。", ex); }
            return doc;
        }
    }
}
