using System;
using System.IO;
using System.Linq;
using System.Text;
using ForgeLink.Protocol;
using TaleWorlds.Engine;
using TaleWorlds.ModuleManager;

namespace TaleWorlds.ModuleManager
{
    internal sealed class ModuleInfo
    {
        public string Id, FolderPath;
        public bool IsActive = true;
    }

    internal static class ModuleHelper
    {
        internal static ModuleInfo[] Loaded = Array.Empty<ModuleInfo>();
        internal static ModuleInfo[] GetActiveModules() => Loaded.Where(m => m.IsActive).ToArray();
    }
}

namespace ForgeLink.Editor
{
    internal static partial class Program
    {
        private static void VerifyMissionAtmosphere()
        {
            const string temp = PrtScenePath.Preview, local = "scene_atmosphere";
            const string atmosphere = "<atmosphere>\r\n<values><value name=\"name\" value=\"scene_atmosphere\"/>" +
                "<value name=\"global_envmap_color_factor\" value=\".431,.659,1\"/></values>" +
                "<fog><value name=\"fog_color\" value=\"0.619, 0.836, 1.000\"/><value name=\"fog_density\" value=\"4\"/></fog>" +
                "<global_ambient fog_ambient_color=\"1, .652, .511\"/><sun><value name=\"sun_color\" value=\".812,.812,.812\"/></sun>" +
                "<new_property v=\"保留新字段\"/><!-- editor -->\r\n</atmosphere>";
            var saved = new UTF8Encoding(true).GetPreamble().Concat(Bytes(atmosphere)).ToArray();
            var edited = Bytes(atmosphere.Replace("0.619, 0.836, 1.000", "1.000, 0.177, 0.700"));
            string modules = PrtScenePath.Modules;
            string native = Path.Combine(modules, "Native");
            string assets = Path.Combine(modules, "第三方 物件包");
            string outside = Path.Combine(Config.DirectoryName, "workshop", "content", "261550", "9876543");
            string other = Path.Combine(modules, "DifferentMap");
            string inactive = Path.Combine(modules, "Inactive");
            string PathOf(string dir, string file) => Path.Combine(dir, "SceneObj", temp, file);
            string SceneFile(string dir) => PathOf(dir, "scene.xscene");
            string Light(string dir) => PathOf(dir, "prt_data.bin");
            string Weather(string dir) => PathOf(dir, "atmosphere.xml");
            string oldModule = module;
            module = Path.Combine(modules, "雪村 Project");
            Init(On, 1);
            string original = Path.Combine(folder, "atmosphere.xml");
            File.WriteAllBytes(original, saved);
            string token = Guid.NewGuid().ToString("B");
            string body = On.Replace("下雪的村庄\"", scene + "\" unique_token=\"" + token + "\"")
                .Replace("</environment_properties>", "<atmosphere_properties><property name=\"atmosphere_name\"" +
                    " value=\"scene_atmosphere\"/></atmosphere_properties></environment_properties>");
            string copy = body.Replace(scene, temp).Replace("箱子", "未保存的灯");
            File.WriteAllText(xml, body);
            foreach (var dir in new[] { native, assets, module, other, inactive, outside })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SceneFile(dir)));
                File.WriteAllText(SceneFile(dir), copy);
            }
            ModuleHelper.Loaded = new[]
            {
                new ModuleInfo { Id = "Native", FolderPath = "$BASE/Modules/Native/" },
                new ModuleInfo { Id = "SnowAssets", FolderPath = "../../Modules/第三方 物件包/" },
                new ModuleInfo { Id = "Village01", FolderPath = module },
                new ModuleInfo { Id = "Inactive", FolderPath = inactive, IsActive = false },
                new ModuleInfo { Id = "WorkshopWorld", FolderPath = outside },
                new ModuleInfo { Id = "AnotherMap", FolderPath = other }
            };
            Utilities.CommandLine = new[] { "Native", "Inactive", "SnowAssets", "../", "Other" };
            Utilities.Indexed = xml;
            void Saved(string path) => File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddSeconds(2));
            void Start(bool save = true)
            {
                if (save && Utilities.Preview != null) Saved(Utilities.Preview);
                PrtMissionLighting.Prepare(temp, false);
            }
            void End() => PrtMissionLighting.Release();
            bool Empty(string dir) => !File.Exists(Light(dir)) && !File.Exists(Weather(dir));
            bool Matches(string file, byte[] bytes) => File.Exists(file) && File.ReadAllBytes(file).SequenceEqual(bytes);
            bool Ready(string dir) => Matches(Light(dir), Data(1)) && Matches(Weather(dir), saved);
            try
            {
                Check(PrtModules.ResourceRoots(module).SequenceEqual(new[] { native, assets, module, outside, other }),
                    "Physical folders, priority, inactive module filtering or workshop resolution lost");
                var map = PrtScenePath.Direct(scene, "Village01");
                Check(map != null && map.Is(module, scene) && PrtScenePath.Direct(scene, "SnowAssets") == null,
                    "Bare module ID did not match actual scene index");
                PrtMissionLighting.Remember(map);
                Utilities.Preview = SceneFile(module);
                Start(false);
                Check(Empty(module) && Empty(native), "Trusted a stale index with duplicate tokens and no save");
                End();
                // Actual editor trace: global index still points at the map
                // module but Start Mission wrote and then read Native.
                Saved(SceneFile(native));
                Start(false);
                Check(Ready(native) && Empty(module) && PrtMissionLighting.AwaitingScene, "Stale project index won over Native save");
                PrtMissionLighting.Observe(new Scene { Name = scene, Module = module });
                Check(PrtMissionLighting.AwaitingScene, "Observed the editor map as a live mission");
                PrtMissionLighting.Observe(new Scene { Name = temp, Module = "$BASE/Modules/Native/" });
                Check(!PrtMissionLighting.AwaitingScene, "Runtime directory not checked");
                End();
                Utilities.Preview = SceneFile(native);
                Saved(SceneFile(module));
                Start(false);
                Check(Ready(module) && Empty(native), "Stale Native index won over project save");
                End();
                Saved(SceneFile(module));
                Saved(SceneFile(native));
                Start(false);
                Check(Empty(module) && Empty(native), "Chose among simultaneous preview writes");
                End();
                File.WriteAllBytes(Light(native), Data(9));
                File.WriteAllBytes(Weather(native), edited);
                foreach (var dir in new[] { module, assets, outside, module })
                {
                    Utilities.Preview = SceneFile(dir);
                    Start();
                    Check(Ready(dir), "Incomplete handoff to " + dir);
                    Check(File.ReadAllText(SceneFile(dir)) == copy, "Replaced live scene");
                    Check(Matches(Light(native), Data(9)) && Matches(Weather(native), edited),
                        "Touched a non-selected Native copy with identical token");
                    Check(SceneWriteGate.TryEnter(dir, temp) == null, "No lock held for selected module");
                    Utilities.Preview = SceneFile(native);
                    End();
                    Check(Empty(dir), "Release followed the new index or left temporary files");
                    using (var released = SceneWriteGate.TryEnter(dir, temp)) Check(released != null, "Preview lock leaked");
                }
                Utilities.Preview = SceneFile(inactive);
                Start(); End();
                Check(Empty(inactive), "Inactive module accepted");
                Utilities.Preview = null;
                Start(); End();
                Check(Matches(Light(native), Data(9)), "Fell back to the wrong preview without an index");
                Utilities.Preview = SceneFile(assets);
                File.WriteAllText(SceneFile(assets), copy.Replace(token, Guid.NewGuid().ToString("B")));
                Start();
                Check(Empty(assets), "Another active module's unrelated scene modified");
                End();
                File.WriteAllText(SceneFile(assets), copy);
                using (SceneWriteGate.TryEnter(assets, temp))
                {
                    Start();
                    Check(Empty(assets), "Another module's in-use preview modified");
                    End();
                }
                string duplicate = Path.Combine(other, "SceneObj", scene, "scene.xscene");
                Directory.CreateDirectory(Path.GetDirectoryName(duplicate));
                Utilities.Indexed = duplicate;
                File.WriteAllText(duplicate, body);
                Start();
                Check(Empty(assets), "Duplicate source with same token and name accepted");
                End();
                Utilities.Indexed = xml;
                Utilities.Preview = SceneFile(module);
                File.WriteAllBytes(Weather(module), edited);
                Start();
                Check(Matches(Weather(module), edited) && Matches(Light(module), Data(1)), "Unsaved atmosphere lost");
                End();
                Check(Matches(Weather(module), edited) && !File.Exists(Light(module)), "Removed live atmosphere");
                File.Delete(Weather(module));
                Start();
                File.WriteAllBytes(Weather(module), edited);
                End();
                Check(Matches(Weather(module), edited) && !File.Exists(Light(module)), "Deleted an external atmosphere change");
                File.Delete(Weather(module));
                Start();
                File.WriteAllBytes(Light(module), Data(3));
                End();
                Check(Matches(Light(module), Data(3)) && !File.Exists(Weather(module)), "Cleanup was not independent");
                Start();
                Check(Matches(Light(module), Data(3)) && Matches(Weather(module), saved), "Pre-existing PRT overwritten");
                End();
                File.Delete(Light(module));
                File.WriteAllText(SceneFile(module), copy.Replace("value=\"true\"", "value=\"false\""));
                Start();
                Check(Matches(Weather(module), saved) && !File.Exists(Light(module)), "GI gate interfered with atmosphere");
                End();
                File.WriteAllText(SceneFile(module), copy.Replace(local, "WinterPreset"));
                Start();
                Check(!File.Exists(Weather(module)) && Matches(Light(module), Data(1)), "Overrode named weather preset");
                End();
                File.WriteAllText(SceneFile(module), copy);
                File.WriteAllText(xml, body.Replace(local, "WinterPreset"));
                Start();
                Check(!File.Exists(Weather(module)), "Stale atmosphere from a named source preset copied");
                End();
                File.WriteAllText(xml, body);
                foreach (var broken in new[] { "", "<atmosphere>", "<invalid/>", "<!DOCTYPE atmosphere>" + atmosphere,
                    atmosphere.Replace(local, "other_preset"), new string(' ', 4194305) + atmosphere })
                {
                    File.WriteAllText(original, broken);
                    Start();
                    Check(!File.Exists(Weather(module)) && Matches(Light(module), Data(1)), "Invalid atmosphere affected PRT");
                    End();
                }
                File.WriteAllBytes(original, saved);
                File.Delete(prt);
                Start();
                Check(Matches(Weather(module), saved) && !File.Exists(Light(module)), "Missing PRT blocked local weather");
                End();
                Check(Empty(module) && Matches(original, saved) && File.ReadAllText(xml) == body, "Source files changed");
                ModuleHelper.Loaded = Array.Empty<ModuleInfo>();
                Check(PrtScenePath.FromIndex(temp, SceneFile(outside)) == null, "Unregistered external folder accepted");
                Utilities.CommandLine = new[] { "Native", "第三方 物件包", "../", "NotInstalled", "Native" };
                Check(PrtModules.ResourceRoots(module).SequenceEqual(new[] { native, assets, module }),
                    "Legacy resource fallback lost or external path accepted");
            }
            finally
            {
                End();
                PrtMissionLighting.Remember(null);
                Utilities.Indexed = Utilities.Preview = null;
                Utilities.CommandLine = null;
                ModuleHelper.Loaded = Array.Empty<ModuleInfo>();
                module = oldModule;
            }
        }
    }
}
