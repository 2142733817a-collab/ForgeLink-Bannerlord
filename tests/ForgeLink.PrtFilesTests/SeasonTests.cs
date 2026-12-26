using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace ForgeLink.Editor
{
    internal static partial class Program
    {
        static void VerifySeasonalInputs()
        {
            Init(On, 1);
            string path = Path.Combine(folder, "atmosphere.xml");
            string Atmosphere(string season) => "<atmosphere><values><value name='season' value='" + season +
                "'/><value name='time_of_day' value='23.000'/></values></atmosphere>";
            Check(PrtVegetation.Season(folder) == "summer", "Maps without a custom atmosphere must still work");
            foreach (string season in new[] { "summer", "fall", "winter", "spring" })
            {
                File.WriteAllText(path, Atmosphere(" " + season.ToUpperInvariant() + " "));
                Check(PrtVegetation.Season(folder) == season, "Wrong saved season " + season);
            }
            File.WriteAllText(path, Atmosphere("autumn"));
            Check(PrtVegetation.Season(folder) == "fall", "Autumn alias");
            File.WriteAllText(path, Atmosphere("unknown"));
            Check(PrtVegetation.Season(folder) == "summer", "Unrecognized season");
            File.WriteAllText(path, "<!DOCTYPE atmosphere><atmosphere/>");
            Refuse(() => PrtVegetation.Season(folder), "Doctype in atmosphere");
            File.WriteAllText(path, "<atmosphere><values>");
            Refuse(() => PrtVegetation.Season(folder), "Incomplete atmosphere");

            var project = Path.Combine(Path.GetDirectoryName(module), "雪季预设包");
            var dependencies = new[] { module, project };
            string NamedPath(string root) => Path.Combine(root, "Atmospheres", "snow_at_dusk.xml");
            XElement Settings(string reference) => XElement.Parse("<scene><environment_properties><atmosphere_properties>" +
                "<property name='atmosphere_name' value='" + reference + "'/></atmosphere_properties></environment_properties></scene>");
            var named = Settings("snow_at_dusk");
            File.WriteAllText(path, Atmosphere("summer"));
            foreach (var root in dependencies) Directory.CreateDirectory(Path.Combine(root, "Atmospheres"));
            File.WriteAllText(NamedPath(module), Atmosphere("spring"));
            File.WriteAllText(NamedPath(project), Atmosphere("winter"));
            Check(PrtVegetation.Season(folder, named, dependencies) == "winter", "Loaded stale local atmosphere instead of named preset");
            Check(PrtVegetation.Season(folder, named, new[] { module }) == "spring", "Used disabled preset");
            Check(PrtVegetation.Season(folder, Settings("scene_atmosphere"), dependencies) == "summer", "Preset shadowed scene atmosphere");
            Check(PrtVegetation.Season(folder, Settings("unknown_preset"), dependencies) == "summer", "Missing preset fallback");
            Check(PrtAtmosphere.Preset("../snow_at_dusk", dependencies) == null &&
                PrtAtmosphere.Preset(NamedPath(module), dependencies) == null, "Accepted a preset outside an active module");
            File.Delete(path);
            Check(PrtVegetation.Season(folder, named, dependencies) == "winter", "Required a local file for a named atmosphere");
            File.WriteAllText(NamedPath(project), Atmosphere("fall"));
            Check(PrtVegetation.Season(folder, named, dependencies) == "fall", "Ignored preset edit before commit");
            File.WriteAllText(NamedPath(project), "<!DOCTYPE atmosphere><atmosphere/>");
            Refuse(() => PrtVegetation.Season(folder, named, dependencies), "Doctype in preset");

            var xml = XElement.Parse("<flora_kinds><flora_kind name='tree'>" +
                "<seasonal_kind season='summer'><flora_variation name='leaf'/><flora_variation name='leaf_2'/>" +
                "<flora_variation name='leaf_3'/></seasonal_kind>" +
                "<seasonal_kind season='winter'><flora_variation name='bare'/><flora_variation/>" +
                "<flora_variation name='bare_3'/><flora_variation name='bare_4'/></seasonal_kind></flora_kind>" +
                "<flora_kind name='rock'><seasonal_kind season='summer'><flora_variation name='stone'/></seasonal_kind></flora_kind></flora_kinds>");
            var variants = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            var fallback = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            PrtVegetation.Collect(xml, "winter", variants, fallback);
            Check(variants["tree#0"] == "bare" && fallback["tree#0"] == "leaf", "Season selection");
            Check(variants["tree#1"] == "leaf_2" && variants["tree#2"] == "bare_3", "No index shifting");
            Check(variants["tree#3"] == "bare_4" && variants["rock#0"] == "stone", "Different variation counts");
            PrtVegetation.Collect(XElement.Parse("<flora_kind name='tree'><seasonal_kind season='winter'>" +
                "<flora_variation name='modded'/></seasonal_kind></flora_kind>"), "winter", variants, fallback);
            Check(variants["TREE#0"] == "modded" && fallback["tree#0"] == "leaf", "Module priority");
            File.WriteAllText(path, Atmosphere("winter"));
            var pending = Prepare(2);
            Check(File.ReadAllText(Path.Combine(pending.Job, "atmosphere.xml")) == Atmosphere("winter"), "Missing atmosphere snapshot");
            var stamp = File.GetLastWriteTimeUtc(path);
            File.WriteAllText(path, Atmosphere("summer"));
            File.SetLastWriteTimeUtc(path, stamp);
            Refuse(pending.Commit, "Season changed with an identical timestamp");
            Check(File.ReadAllBytes(prt).SequenceEqual(Data(1)) && File.ReadAllText(path) == Atmosphere("summer"), "Overwrote changed map");
            pending.Finish(false);
            Commit(Prepare(3));
            Undo();
            Check(File.ReadAllText(path) == Atmosphere("summer"), "Undo rewrote the atmosphere");
        }

        static void VerifyTextureMips()
        {
            bool Pick(int x, int y, int unit, int mips, long size, int w, int h, int offset, int len) =>
                TextureMips.Pick(x, y, unit, mips, size, out int a, out int b, out int c, out int d) &&
                a == w && b == h && c == offset && d == len;
            Check(Pick(2048, 2048, 16, 5, 344064, 128, 128, 327680, 16384), "Winter shrub BC7 partial tail");
            Check(Pick(2048, 2048, 16, 12, 349552, 128, 128, 327680, 16384), "Complete BC7 tail");
            Check(Pick(2048, 2048, 16, 0, 349552, 128, 128, 327680, 16384), "Implicit chain");
            Check(Pick(256, 128, 8, 2, 20480, 128, 64, 16384, 4096), "Non-square BC1");
            Check(Pick(256, 256, 4, 2, 327680, 128, 128, 262144, 65536), "Uncompressed RGBA");
            Check(Pick(2048, 2048, 16, 5, 262144, 512, 512, 0, 262144), "Single stored level");
            Check(Pick(5, 9, 16, 1, 96, 5, 9, 0, 96), "Partial blocks");
            Check(TextureMips.Pick(2048, 2048, 16, 12, 349552, out int width, out int height,
                out int offset, out int length, 64) && width == 64 && height == 64 &&
                offset == 344064 && length == 4096, "Winter cutout level");
            Check(TextureMips.Pick(2048, 2048, 16, 5, 344064, out width, out height,
                out offset, out length, 64) && width == 128 && height == 128 &&
                offset == 327680 && length == 16384, "Do not read beyond a short pyramid");
            foreach (int bad in new[] { -1, 0, 344063, 344065 })
                Check(!TextureMips.Pick(2048, 2048, 16, 5, bad, out _, out _, out _, out _), "Invalid length");
            Check(!TextureMips.Pick(16384, 16384, 4, 1, 1073741824, out _, out _, out _, out _), "Oversized image");
        }
    }
}
