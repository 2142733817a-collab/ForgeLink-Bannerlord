using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using Newtonsoft.Json.Linq;

namespace ForgeLink.Editor
{
    // A read-only hint from the last saved scene. It is deliberately kept
    // separate from the editor's live layer names and never treated as proof
    // that the user has not changed a layer since that save.
    internal static class AiSavedTerrainMetadata
    {
        private const long MaxSceneBytes = 64L * 1024 * 1024;
        private const int MaxItems = 32, MaxAttributes = 48;
        private static readonly string[] Seasons = { "summer", "fall", "winter", "spring" };
        private const string Note = "以下仅为上次保存的场景定义，当前编辑器中未保存的贴图、植被或参数可能不同；不能单凭此处认定当前效果。";

        public static JObject Read(string sceneFile, string[] liveNames)
        {
            if (string.IsNullOrEmpty(sceneFile) || liveNames == null || liveNames.Length == 0)
                return Unavailable("当前场景没有可读取的已保存地表定义。 ");
            var file = new FileInfo(sceneFile);
            if (!file.Exists || file.Length <= 0 || file.Length > MaxSceneBytes)
                return Unavailable("已保存的场景文件不存在或超过读取上限。 ");
            long length = file.Length; DateTime writeTime = file.LastWriteTimeUtc;
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = MaxSceneBytes, IgnoreComments = true, IgnoreWhitespace = true };
            XmlDocument layers = null; int terrainCount = 0, collectionCount = 0; bool inTerrain = false, root = false;
            using (var stream = new FileStream(sceneFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = XmlReader.Create(stream, settings))
            {
                while (reader.Read())
                {
                    if (reader.NodeType == XmlNodeType.Element && reader.Depth == 0)
                        root = reader.LocalName == "scene" && reader.NamespaceURI.Length == 0;
                    else if (root && reader.NodeType == XmlNodeType.Element && reader.Depth == 1 &&
                        reader.LocalName == "terrain" && reader.NamespaceURI.Length == 0)
                    { terrainCount++; inTerrain = !reader.IsEmptyElement; }
                    else if (inTerrain && reader.NodeType == XmlNodeType.EndElement && reader.Depth == 1 && reader.LocalName == "terrain")
                        inTerrain = false;
                    else if (inTerrain && reader.NodeType == XmlNodeType.Element && reader.Depth == 2 &&
                        reader.LocalName == "layers" && reader.NamespaceURI.Length == 0)
                    {
                        collectionCount++;
                        if (collectionCount > 1) throw new InvalidDataException("Multiple saved terrain layer collections.");
                        layers = new XmlDocument { XmlResolver = null };
                        using (var subtree = reader.ReadSubtree()) layers.Load(subtree);
                    }
                }
            }
            file.Refresh();
            if (!file.Exists || file.Length != length || file.LastWriteTimeUtc != writeTime)
                return Unavailable("读取期间场景文件发生变化，请稍后重试。 ");
            if (!root || terrainCount != 1 || collectionCount != 1 || layers?.DocumentElement == null)
                return Unavailable("未找到唯一的已保存地表层集合。 ");
            var saved = layers.DocumentElement.ChildNodes.OfType<XmlElement>().ToArray();
            if (saved.Length != liveNames.Length || saved.Length > 32 ||
                saved.Where((layer, index) => layer.LocalName != "layer" || layer.NamespaceURI.Length != 0 ||
                    !string.Equals(Attr(layer, "name"), liveNames[index], StringComparison.Ordinal)).Any() ||
                liveNames.Distinct(StringComparer.Ordinal).Count() != liveNames.Length)
                return Unavailable("已保存层与当前编辑器中的层不一致，未使用旧定义。 ");
            var output = new JArray();
            foreach (var layer in saved)
            {
                var seasons = new JObject();
                foreach (string season in Seasons)
                {
                    var matching = layer.ChildNodes.OfType<XmlElement>().Where(value => value.LocalName == season && value.NamespaceURI.Length == 0).ToArray();
                    if (matching.Length > 1) throw new InvalidDataException("Duplicate saved terrain season.");
                    if (matching.Length == 0) continue;
                    XmlElement element = matching[0]; var textures = new JObject(); var flora = new JArray(); var flags = new JObject();
                    var textureNodes = element.SelectNodes("textures/texture").OfType<XmlElement>().Take(MaxItems + 1).ToArray();
                    var floraNodes = element.SelectNodes("meshes/mesh").OfType<XmlElement>().Take(MaxItems + 1).ToArray();
                    var flagNodes = element.SelectNodes("layer_flags/flag").OfType<XmlElement>().Take(MaxItems + 1).ToArray();
                    foreach (XmlElement texture in textureNodes.Take(MaxItems))
                    {
                        string type = Attr(texture, "type"), name = Attr(texture, "name");
                        if (!string.IsNullOrEmpty(type) && !string.IsNullOrEmpty(name) && textures[type] == null) textures[type] = name;
                    }
                    foreach (XmlElement mesh in floraNodes.Take(MaxItems))
                    {
                        string name = Attr(mesh, "name"); if (string.IsNullOrEmpty(name)) continue;
                        flora.Add(new JObject { ["name"] = name, ["density"] = Attr(mesh, "density"),
                            ["savedAttributes"] = Attributes(mesh), ["attributesTruncated"] = mesh.Attributes.Count > MaxAttributes });
                    }
                    foreach (XmlElement flag in flagNodes.Take(MaxItems))
                    {
                        string name = Attr(flag, "name"), value = Attr(flag, "value");
                        if (!string.IsNullOrEmpty(name) && flags[name] == null) flags[name] = value;
                    }
                    seasons[season] = new JObject { ["enabled"] = Attr(element, "is_enabled"),
                        ["floraLayer"] = Attr(element, "is_flora_layer"), ["physicsMaterial"] = Attr(element, "physics_material"),
                        ["textures"] = textures, ["texturesTruncated"] = textureNodes.Length > MaxItems,
                        ["flora"] = flora, ["floraTruncated"] = floraNodes.Length > MaxItems,
                        ["flags"] = flags, ["flagsTruncated"] = flagNodes.Length > MaxItems,
                        ["savedAttributes"] = Attributes(element), ["attributesTruncated"] = element.Attributes.Count > MaxAttributes };
                }
                output.Add(new JObject { ["name"] = Attr(layer, "name"), ["seasons"] = seasons });
            }
            return new JObject { ["available"] = true, ["note"] = Note, ["layers"] = output };
        }

        // Preserve explicit saved values exactly; absent fields may inherit or
        // use engine defaults and must not be invented by the reader.
        private static JObject Attributes(XmlElement element)
        {
            var result = new JObject();
            foreach (XmlAttribute attribute in element.Attributes.Cast<XmlAttribute>().Take(MaxAttributes))
            {
                if (attribute.NamespaceURI.Length != 0) continue;
                if (attribute.Name.Length > 128 || attribute.Value.Length > 256 || attribute.Value.IndexOf('\0') >= 0)
                    throw new InvalidDataException("Saved terrain attribute is too long.");
                result[attribute.Name] = attribute.Value;
            }
            return result;
        }

        private static string Attr(XmlElement element, string name)
        {
            string value = element.GetAttribute(name);
            if (value.Length > 256 || value.IndexOf('\0') >= 0) throw new InvalidDataException("Saved terrain attribute is too long.");
            return value;
        }

        internal static JObject Unavailable(string reason) => new JObject { ["available"] = false, ["note"] = reason + Note };
    }
}
