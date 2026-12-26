using System;
using System.IO;
using System.Text;
using System.Xml;

namespace ForgeLink.Editor
{
    // Bannerlord skips the runtime probe file on scene load when this property
    // is false. Locate the real, direct property with the XML reader, then edit
    // only its value. Serializing an entire user map would rewrite unrelated XML.
    internal static class PrtSceneFlag
    {
        private const string Key = "gi_data_exists";
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        private sealed class Location
        {
            internal readonly int Line, Column;
            internal readonly string Value;
            internal Location(XmlReader reader, string value)
            {
                var p = (IXmlLineInfo)reader;
                Line = p.LineNumber;
                Column = p.LinePosition;
                Value = value;
            }
            internal int Offset(string text)
            {
                int i = text.Length > 0 && text[0] == '\ufeff' ? 1 : 0;
                for (int line = 1; line < Line && i < text.Length; line++)
                {
                    while (i < text.Length && text[i] != '\r' && text[i] != '\n') i++;
                    if (i < text.Length && text[i++] == '\r' && i < text.Length && text[i] == '\n') i++;
                }
                return checked(i + Column - 1);
            }
        }

        private static InvalidDataException Invalid() =>
            new InvalidDataException("无法安全定位地图的 gi_data_exists，请先用编辑器保存地图。");

        private static Location Locate(Stream input, bool verifyDocument)
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using (var reader = XmlReader.Create(input, settings))
            {
                if (reader.MoveToContent() != XmlNodeType.Element || reader.Name != "scene") throw Invalid();
                bool inside = false;
                Location result = null;
                while (reader.Read())
                {
                    if (reader.Depth == 1 && reader.Name == "environment_properties")
                    {
                        if (reader.NodeType == XmlNodeType.Element)
                        {
                            if (result != null || reader.IsEmptyElement) throw Invalid();
                            inside = true;
                        }
                        else if (reader.NodeType == XmlNodeType.EndElement)
                        {
                            if (result == null) result = new Location(reader, null);
                            if (!verifyDocument) break;
                            inside = false;
                        }
                    }
                    if (!inside || reader.Depth != 2 || reader.NodeType != XmlNodeType.Element ||
                        reader.Name != "property" || reader.GetAttribute("name") != Key) continue;
                    if (result != null || !reader.MoveToAttribute("value")) throw Invalid();
                    if (reader.Value != "true" && reader.Value != "false") throw Invalid();
                    result = new Location(reader, reader.Value);
                    reader.MoveToElement();
                }
                return result ?? throw Invalid();
            }
        }

        internal static bool Enabled(string path, bool verifyDocument = false)
        {
            using (var file = File.OpenRead(path)) return Locate(file, verifyDocument).Value == "true";
        }

        internal static byte[] Set(byte[] original, bool enabled)
        {
            Location where;
            using (var data = new MemoryStream(original, false)) where = Locate(data, true);
            if ((where.Value == "true") == enabled) return original;
            string text = Utf8.GetString(original);
            int p = where.Offset(text);
            if (where.Value == null)
            {
                p -= 2; // XmlReader reports the name after "</".
                const string end = "</environment_properties";
                if (p < 0 || p > text.Length - end.Length || string.CompareOrdinal(text, p, end, 0, end.Length) != 0) throw Invalid();
                text = text.Insert(p, "<property name=\"" + Key + "\" value=\"true\"/>");
            }
            else
            {
                // The reader reports the start of the attribute name.
                if (p < 0 || p > text.Length - 5 || string.CompareOrdinal(text, p, "value", 0, 5) != 0) throw Invalid();
                p += 5;
                while (p < text.Length && char.IsWhiteSpace(text[p])) p++;
                if (p >= text.Length || text[p++] != '=') throw Invalid();
                while (p < text.Length && char.IsWhiteSpace(text[p])) p++;
                if (p >= text.Length || (text[p] != '"' && text[p] != '\'')) throw Invalid();
                char quote = text[p++];
                if (p + where.Value.Length >= text.Length || text[p + where.Value.Length] != quote ||
                    string.CompareOrdinal(text, p, where.Value, 0, where.Value.Length) != 0) throw Invalid();
                text = text.Remove(p, where.Value.Length).Insert(p, enabled ? "true" : "false");
            }
            byte[] result = Utf8.GetBytes(text);
            using (var check = new MemoryStream(result, false))
                if (Locate(check, true).Value != (enabled ? "true" : "false")) throw Invalid();
            return result;
        }
    }
}
