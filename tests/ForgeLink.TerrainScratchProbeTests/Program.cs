using System.Reflection;
using ForgeLink.TerrainScratchProbe;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;

var flags = BindingFlags.NonPublic | BindingFlags.Static;
var scratchField = typeof(ScratchTest).GetField("scratch", flags);
var phaseField = typeof(ScratchTest).GetField("phase", flags);
var pointerField = typeof(ScratchTest).GetField("editorPointer", flags);
var nextField = typeof(ScratchTest).GetField("nextStep", flags);
var editor = new Scene { Pointer = (UIntPtr)1, Name = "real_authored_map" };
MBEditor._editorScene = editor;
try { ScratchTest.Start(); throw new Exception("Authored scene was accepted"); }
catch (InvalidOperationException) { }
Assert(Scene.CreatedCount == 0 && editor.Cleared == 0, "authored scene rejected before creating or clearing any scene");

scratchField.SetValue(null, editor);
ScratchTest.Cancel();
Assert(editor.Cleared == 0, "cleanup refuses to clear the active editor scene");

var scratch = new Scene { Pointer = (UIntPtr)2, Name = "scratch" };
scratchField.SetValue(null, scratch);
ScratchTest.Cancel();
Assert(scratch.Cleared == 1 && editor.Cleared == 0, "only an independent scratch scene is cleared");

scratch = new Scene { Pointer = (UIntPtr)3, Name = "scratch" };
scratchField.SetValue(null, scratch); phaseField.SetValue(null, 1); nextField.SetValue(null, 0L); pointerField.SetValue(null, (UIntPtr)99);
try { ScratchTest.Tick(); throw new Exception("Changed editor scene was accepted"); }
catch (InvalidOperationException) { ScratchTest.Cancel(); }
Assert(scratch.Cleared == 1 && editor.Cleared == 0, "scene change aborts without clearing the active scene");

editor.Name = "__default_new_editor_scene_";
editor.ModulePath = "$BASE/Modules/Native";
try { ScratchTest.Start(); throw new Exception("Missing native binary was accepted"); }
catch (FileNotFoundException) { }
Assert(Scene.CreatedCount == 0 && editor.Cleared == 0, "native binary guard runs before scratch scene creation");
Console.WriteLine("PASS: scratch probe guards authored scenes, active-scene cleanup, scene changes and missing native binaries");
static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }

namespace HarmonyLib
{
    public sealed class Harmony { public Harmony(string name) { } public Processor CreateClassProcessor(Type type) => new(); }
    public sealed class Processor { public void Patch() { } }
    [AttributeUsage(AttributeTargets.Class)] public sealed class HarmonyPatch : Attribute { public HarmonyPatch(Type type, string name) { } }
}
namespace TaleWorlds.Engine
{
    public sealed class Scene
    {
        public static int CreatedCount;
        public UIntPtr Pointer;
        public string Name = "";
        public string ModulePath = "";
        public int Cleared;
        public string GetName() => Name;
        public string GetModulePath() => ModulePath;
        public static Scene CreateNewScene(bool physics, bool decals, string sceneName = "") { CreatedCount++; return new Scene { Pointer = (UIntPtr)100, Name = sceneName }; }
        public float[] GetTerrainHeightData(int x, int y) => new float[129 * 129];
        public void ClearAll() => Cleared++;
    }
    public sealed class TerrainEditContext
    {
        public TerrainEditContext(Scene scene, int x, int y, float size, float min, float max, int detail, string layer) { }
        public void SetHeightData(int x, int y, float[] data) { }
        public void FinalizeEditing() { }
    }
}
namespace TaleWorlds.Library { }
namespace TaleWorlds.InputSystem
{
    public enum InputKey { F11 }
    public static class Input { public static bool IsKeyPressed(InputKey key) => false; }
}
namespace TaleWorlds.MountAndBlade
{
    public class MBSubModuleBase { protected virtual void OnSubModuleLoad() { } }
    public static class MBEditor
    {
        public static bool IsEditModeOn = true;
        public static TaleWorlds.Engine.Scene _editorScene;
        public static bool IsEditorMissionOn() => false;
        public static void TickSceneEditorPresentation() { }
    }
}
namespace ForgeLink.TerrainScratchProbe
{
    internal static class ScratchLog { public static void Write(string value) { } }
}
