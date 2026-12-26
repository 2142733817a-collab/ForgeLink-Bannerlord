using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace ForgeLink.Editor
{
    // Use only the saved season to select the geometry. Time of day, fog and
    // the current sky colour belong to the runtime environment, not PRT4.
    internal static class PrtVegetation
    {
        internal static string Season(string folder, XElement scene = null, string[] modules = null)
        {
            var reference = PrtAtmosphere.Reference(scene?.Element("environment_properties"));
            var preset = PrtAtmosphere.Preset(reference, modules);
            string file = preset ?? Path.Combine(folder, "atmosphere.xml");
            if (!File.Exists(file)) return "summer";
            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("大气文件不能是链接。");
            var settings = new XmlReaderSettings
            {
                XmlResolver = null,
                DtdProcessing = DtdProcessing.Prohibit,
                MaxCharactersInDocument = 4 * 1024 * 1024
            };
            try
            {
                using (var stream = File.OpenRead(file))
                using (var reader = XmlReader.Create(stream, settings))
                {
                    var xml = XElement.Load(reader);
                    if (xml.Name != "atmosphere") throw new InvalidDataException("大气文件根节点无效 " + file);
                    string season = (string)xml.Descendants("value").FirstOrDefault(v =>
                        string.Equals((string)v.Attribute("name"), "season", StringComparison.OrdinalIgnoreCase))?.Attribute("value");
                    switch (season?.Trim().ToLowerInvariant())
                    {
                        case "winter": return "winter";
                        case "spring": return "spring";
                        case "autumn":
                        case "fall": return "fall";
                        default: return "summer";
                    }
                }
            }
            catch (XmlException e)
            {
                throw new InvalidDataException("无法读取地图大气中的植被季节，请检查 " + file, e);
            }
        }

        // FLR2 stores an index per kind. Seasonal lists can differ in length.
        // Never shift an index when a variation is missing. Later modules
        // take priority, as in the original summer-only resolver.
        internal static void Collect(XElement xml, string season, IDictionary<string, string> variants,
            IDictionary<string, string> summer)
        {
            foreach (var kind in xml.DescendantsAndSelf("flora_kind"))
            {
                string name = (string)kind.Attribute("name");
                if (string.IsNullOrWhiteSpace(name)) continue;
                var groups = kind.Elements("seasonal_kind");
                var fallback = groups.FirstOrDefault(x => string.Equals((string)x.Attribute("season"), "summer", StringComparison.OrdinalIgnoreCase));
                var chosen = groups.FirstOrDefault(x => string.Equals((string)x.Attribute("season"), season, StringComparison.OrdinalIgnoreCase));
                if (fallback == null && chosen == null) continue;
                // Prefer a matching seasonal entry, even when the summer
                // palette has no variation with the same index.
                int i = 0;
                if (fallback != null)
                    foreach (var part in fallback.Descendants("flora_variation"))
                    {
                        string key = name + "#" + i++;
                        string model = (string)part.Attribute("name");
                        if (string.IsNullOrWhiteSpace(model)) continue;
                        summer[key] = model;
                        variants[key] = model;
                    }
                i = 0;
                if (chosen != null && chosen != fallback)
                    foreach (var part in chosen.Descendants("flora_variation"))
                    {
                        string key = name + "#" + i++;
                        string model = (string)part.Attribute("name");
                        if (!string.IsNullOrWhiteSpace(model)) variants[key] = model;
                    }
            }
        }
    }
}
