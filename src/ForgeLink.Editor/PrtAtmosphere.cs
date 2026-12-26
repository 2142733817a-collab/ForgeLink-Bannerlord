using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace ForgeLink.Editor
{
    // PRT stores transport. Sky colour, fog, scattering, sun and grading are
    // evaluated by the game from the live atmosphere, in every bake mode.
    internal static class PrtAtmosphere
    {
        private const string FileName = "atmosphere.xml";
        private const string Local = "scene_atmosphere";
        private const int Limit = 4 * 1024 * 1024;

        internal static string Reference(XElement environment) =>
            (string)environment?.Element("atmosphere_properties")?.Elements("property")
                .SingleOrDefault(p => (string)p.Attribute("name") == "atmosphere_name")?.Attribute("value");

        private static string Reference(string scene)
        {
            using (var r = XmlReader.Create(scene, new XmlReaderSettings
                { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = Limit }))
            {
                if (r.MoveToContent() != XmlNodeType.Element || r.Name != "scene") return null;
                while (r.Read())
                {
                    if (r.Depth != 1 || r.NodeType != XmlNodeType.Element) continue;
                    if (r.Name == "entities") break;
                    if (r.Name != "environment_properties") continue;
                    return Reference((XElement)XNode.ReadFrom(r));
                }
                return null;
            }
        }

        internal static string Preset(string name, string[] modules)
        {
            if (modules == null || !PrtScenePath.Valid(name) || PrtScenePath.Same.Equals(name, Local)) return null;
            // Only the named file in a loaded module. No directory traversal,
            // no partial file matches and no lookup in disabled modules.
            foreach (var module in modules.Reverse())
            {
                var file = Path.Combine(module, "Atmospheres", name + ".xml");
                if (File.Exists(file)) return file;
            }
            return null;
        }

        private static byte[] Read(string path)
        {
            if (!File.Exists(path)) return null;
            var f = new FileInfo(path);
            if ((f.Attributes & FileAttributes.ReparsePoint) != 0 || f.Length <= 0 || f.Length > Limit)
                throw new InvalidDataException("大气文件无效或为链接。");
            return File.ReadAllBytes(path);
        }

        private static string Value(XElement root, string section, string name) =>
            (string)root.Element(section)?.Elements("value")
                .SingleOrDefault(v => (string)v.Attribute("name") == name)?.Attribute("value");

        // Only for the log. The editor's colour picker shows gamma-encoded
        // channels. Never round or convert values in the actual atmosphere.
        private static string DisplayColor(string text)
        {
            var raw = text?.Split(',');
            if (raw == null || raw.Length != 3) return "默认";
            var rgb = new int[3];
            for (int i = 0; i < 3; i++)
            {
                if (!double.TryParse(raw[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
                    || !(n >= 0 && n <= 1)) return "超出显示范围";
                rgb[i] = (int)Math.Round(Math.Pow(n, 1.0 / 2.2) * 255);
            }
            return "[" + string.Join(", ", rgb) + "]";
        }

        // The engine's temporary file may contain unsaved edits. It wins even
        // when it differs from the map. Fill an empty slot only for an explicit
        // per-scene atmosphere, with a separate receipt for cleanup on return.
        internal static bool PreparePreview(PrtScenePath source, PrtScenePath preview, string receipt)
        {
            try
            {
                var original = Path.Combine(source.Folder, FileName);
                var target = Path.Combine(preview.Folder, FileName);
                var reference = Reference(preview.Xml);
                if (!string.IsNullOrWhiteSpace(reference) && !PrtScenePath.Same.Equals(reference, Local))
                {
                    var preset = Preset(reference, PrtModules.ResourceRoots(source.Module));
                    Log.FileOnly("任务大气引用预设 " + (preset ?? reference) + "，由原版加载。");
                    return false;
                }
                var saved = Read(original);
                var live = Read(target);
                if (live == null && (saved == null || !PrtScenePath.Same.Equals(reference, Local)
                    || !PrtScenePath.Same.Equals(Reference(source.Xml), Local)))
                {
                    Log.FileOnly("任务大气沿用原版预设，未写入。");
                    return false;
                }
                var bytes = live ?? saved;
                XElement xml;
                using (var stream = new MemoryStream(bytes, false))
                using (var reader = XmlReader.Create(stream, new XmlReaderSettings
                    { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = Limit }))
                    xml = XElement.Load(reader);
                if (xml.Name != "atmosphere") throw new InvalidDataException("大气文件根节点无效。");
                var hash = PrtFiles.Digest(bytes);
                string colors = "雾色 " + DisplayColor(Value(xml, "fog", "fog_color")) +
                    " · 散射附加色 " + DisplayColor((string)xml.Element("global_ambient")?.Attribute("fog_ambient_color")) +
                    " · 太阳色 " + DisplayColor(Value(xml, "sun", "sun_color")) +
                    " · 环境色 " + DisplayColor(Value(xml, "values", "global_envmap_color_factor")) +
                    " · SHA256 " + hash;
                if (live != null)
                {
                    string state = saved != null && saved.SequenceEqual(live) ? "与地图一致" : "保留编辑器当前副本";
                    Log.FileOnly("任务大气" + state + " · " + colors);
                    return false;
                }
                if (Value(xml, "values", "name") != Local) return false;
                Directory.CreateDirectory(Config.DirectoryName);
                PrtFiles.CopyPreview(original, target, hash, receipt);
                Log.FileOnly("任务大气已补齐地图副本 · " + colors);
                return true;
            }
            catch (Exception ex)
            {
                // Atmosphere diagnostics must not block a valid lighting handoff.
                Log.FileOnly("任务大气保持原样，文件核对失败 " + ex.Message);
                return false;
            }
        }
    }
}
