using System;
using System.IO;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;

// Only the clock, path and PRT checks use real files. The integration trial
// exercises the real application. These doubles target its failure paths.
namespace TaleWorlds.Engine
{
    internal static class Utilities
    {
        public static string[] CommandLine;
        public static string[] GetCommandLineModuleNames() => CommandLine;
        public static string Indexed, Preview;
        public static bool TryGetFullFilePathOfScene(string name, out string path)
        {
            path = name == "temp_mission_scene" ? Preview : Indexed;
            return path != null;
        }
    }
    internal sealed class Scene
    {
        public string Name, Module;
        public UIntPtr Pointer = (UIntPtr)2;
        public string GetName() => Name;
        public string GetModulePath() => Module;
    }
    internal sealed class SceneView
    {
        public UIntPtr Pointer = (UIntPtr)1;
        public Scene Current;
        public Scene GetScene() => Current ?? MBEditor._editorScene;
    }
}
namespace TaleWorlds.MountAndBlade
{
    internal static class MBEditor
    {
        public static Scene _editorScene;
        public static SceneView View = new SceneView();
        public static SceneView GetEditorSceneView() => View;
        public static bool IsEditModeOn = true;
        public static bool Playing;
        public static bool IsEditorMissionOn() => Playing;
    }
    internal static class MBTestRun
    {
        public static Func<bool> Save, Open;
        public static bool SaveScene() => Save();
        public static bool OpenScene(string scene) => Open();
    }
}
namespace ForgeLink.Editor
{
    internal static partial class Program
    {
        private static void VerifyReload()
        {
            const string bin = @"E:\test\bin\Win64_Shipping_wEditor";
            const string file = @"E:\test\Modules\retreat_mod\SceneObj\snow\scene.xscene";
            foreach (var path in new[] { file, "$BASE/Modules/retreat_mod/SceneObj/snow/",
                "../../Modules/retreat_mod/SceneObj/snow/scene.xscene", @"E:\test\modules\RETREAT_MOD\SceneObj\snow\" })
                Check(PrtReload.Matches(path, file, bin), "Incorrect scene path: " + path);
            foreach (var path in new[] { "../../Modules/ExtractionMP/SceneObj/snow/scene.xscene",
                "$BASE/Modules/retreat_mod/SceneObj/snow2", file + ".tmp" })
                Check(!PrtReload.Matches(path, file, bin), "Accepted wrong module or file");
            Init(Off, 4);
            var map = MBEditor._editorScene = new Scene { Name = scene, Module = module };
            int opened = 0, saves = 0;
            string original = PrtFiles.Digest(Data(4));
            bool busy = false;
            Action apply = () => PrtReload.Apply(module, scene, map.Pointer, true, original, () => busy);
            void Denied(string label)
            {
                try { apply(); }
                catch (Exception ex) when (ex is InvalidOperationException || ex is IOException || ex is InvalidDataException)
                { Check(opened == 0, label); return; }
                throw new Exception("Did not stop before reload: " + label);
            }
            void SaveFile(string content)
            {
                var before = File.GetLastWriteTimeUtc(xml);
                File.WriteAllText(xml, content);
                File.SetLastWriteTimeUtc(xml, before.AddSeconds(5));
            }
            MBTestRun.Open = () => { opened++; return true; };
            MBTestRun.Save = () => { saves++; return false; };
            Utilities.Indexed = null;
            Denied("Not registered");
            Utilities.Indexed = Path.Combine(module + "_other", "SceneObj", scene, "scene.xscene");
            Denied("Different module, same name");
            Utilities.Indexed = xml;
            busy = true;
            Denied("Busy");
            busy = false;
            using (ForgeLink.Protocol.SceneWriteGate.TryEnter(module, scene)) Denied("Concurrent transfer");
            File.WriteAllBytes(prt, Data(1));
            Denied("PRT changed since baking");
            File.WriteAllBytes(prt, Data(4));
            Check(saves == 0, "Saved wrong map");
            Denied("Editor declined save");
            Check(saves == 1, "Save not attempted");
            MBTestRun.Save = () => true;
            Denied("No observed write");
            MBTestRun.Save = () => { SaveFile(Off); return true; };
            Denied("Still off after save");
            MBTestRun.Save = () => { SaveFile(On); File.WriteAllBytes(prt, Data(5)); return true; };
            Denied("PRT changed during save");
            File.WriteAllBytes(prt, Data(4));
            MBTestRun.Save = () => { SaveFile(On); busy = true; return true; };
            Denied("Room activated during save");
            busy = false;
            MBTestRun.Save = () => { SaveFile(On); map.Pointer = (UIntPtr)3; return true; };
            Denied("Scene switched while saving");
            MBTestRun.Save = () => { SaveFile(On); return true; };
            apply();
            Check(opened == 1, "Expected a single verified reload");
        }
    }
}
