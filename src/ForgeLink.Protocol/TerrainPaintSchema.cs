#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace ForgeLink.Protocol
{
    // Fingerprints the ordered, saved layer definitions. It cannot observe
    // unsaved editor state or prove that named assets have identical content.
    internal static class TerrainPaintSchema
    {
        public static string Fingerprint(Stream sceneXml)
        {
            XmlNode layers = ReadLayers(sceneXml, out _);
            using (var bytes = new MemoryStream())
            {
                using (var writer = new BinaryWriter(bytes, Encoding.UTF8, true)) WriteElement(writer, layers, 0);
                if (bytes.Length > 4 * 1024 * 1024) throw new InvalidDataException("Terrain layer definitions exceed the limit.");
                bytes.Position = 0;
                using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
            }
        }
        public static string[] LayerNames(Stream sceneXml)
        {
            ReadLayers(sceneXml, out var names);
            return names.ToArray();
        }
        private static XmlNode ReadLayers(Stream sceneXml, out List<string> orderedNames)
        {
            if (sceneXml == null || !sceneXml.CanRead) throw new ArgumentException("Scene XML must be readable.");
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = 64L * 1024 * 1024, CloseInput = false };
            var document = new XmlDocument { XmlResolver = null, PreserveWhitespace = false };
            try { using (var reader = XmlReader.Create(sceneXml, settings)) document.Load(reader); }
            catch (XmlException ex) { throw new InvalidDataException("Invalid or unsafe scene XML.", ex); }
            var layersNodes = document.SelectNodes("/scene/terrain/layers");
            if (layersNodes == null || layersNodes.Count != 1) throw new InvalidDataException("Expected one terrain layer collection.");
            var layers = layersNodes[0];
            var names = new HashSet<string>(StringComparer.Ordinal);
            orderedNames = new List<string>();
            foreach (XmlNode node in layers.ChildNodes)
            {
                if (node.NodeType != XmlNodeType.Element) continue;
                if (node.LocalName != "layer" || node.NamespaceURI.Length != 0) throw new InvalidDataException("Unsupported layer definition.");
                string name = node.Attributes?["name"]?.Value;
                if (string.IsNullOrWhiteSpace(name) || name.Length > 256 || !names.Add(name) || orderedNames.Count >= 32)
                    throw new InvalidDataException("Invalid or duplicate terrain layer name.");
                orderedNames.Add(name);
            }
            if (orderedNames.Count == 0) throw new InvalidDataException("No terrain layers found.");
            return layers;
        }
        private static void WriteElement(BinaryWriter writer, XmlNode element, int depth)
        {
            if (depth > 64) throw new InvalidDataException("Terrain layer definition is nested too deeply.");
            writer.Write((byte)1); writer.Write(element.NamespaceURI); writer.Write(element.LocalName);
            var attributes = new List<XmlAttribute>();
            if (element.Attributes != null)
                foreach (XmlAttribute attribute in element.Attributes)
                    if (attribute.NamespaceURI != "http://www.w3.org/2000/xmlns/") attributes.Add(attribute);
            if (attributes.Count > 256) throw new InvalidDataException("Terrain layer has too many attributes.");
            attributes.Sort((a, b) =>
            {
                int comparison = string.CompareOrdinal(a.NamespaceURI, b.NamespaceURI);
                return comparison != 0 ? comparison : string.CompareOrdinal(a.LocalName, b.LocalName);
            });
            writer.Write(attributes.Count);
            foreach (var attribute in attributes) { writer.Write(attribute.NamespaceURI); writer.Write(attribute.LocalName); writer.Write(attribute.Value); }
            foreach (XmlNode child in element.ChildNodes)
            {
                if (child.NodeType == XmlNodeType.Element) WriteElement(writer, child, depth + 1);
                else if (child.NodeType == XmlNodeType.Text || child.NodeType == XmlNodeType.CDATA || child.NodeType == XmlNodeType.SignificantWhitespace)
                { writer.Write((byte)2); writer.Write(child.Value ?? ""); }
            }
            writer.Write((byte)0);
        }
    }
}
