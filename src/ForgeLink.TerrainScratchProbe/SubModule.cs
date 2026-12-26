using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using FilePath = System.IO.Path;
using HarmonyLib;
using TaleWorlds.Engine;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace ForgeLink.TerrainScratchProbe
{
    // A separate opt-in development module. It never writes a scene to disk and
    // never writes to the editor's scene. Native code can still crash the process;
    // use only with a fresh default scene after saving all real work.
    public sealed class SubModule : MBSubModuleBase
    {
        protected override void OnSubModuleLoad()
        {
            base.OnSubModuleLoad();
            try
            {
                new Harmony("ForgeLink.TerrainScratchProbe").CreateClassProcessor(typeof(EditorTick)).Patch();
                ScratchLog.Write("Loaded. In the fresh default scene press F11 to test a separate in-memory scene.");
            }
            catch (Exception ex) { ScratchLog.Write("Patch failed: " + ex); }
        }
    }

    [HarmonyPatch(typeof(MBEditor), nameof(MBEditor.TickSceneEditorPresentation))]
    public static class EditorTick
    {
        public static void Postfix()
        {
            if (!MBEditor.IsEditModeOn) { ScratchTest.Cancel(); return; }
            try
            {
                ScratchTest.Tick();
                if (Input.IsKeyPressed(InputKey.F11)) ScratchTest.Start();
            }
            catch (Exception ex) { ScratchLog.Write("Scratch probe failed: " + ex); ScratchTest.Cancel(); }
        }
    }

    internal static class ScratchTest
    {
        private const string NativeHash = "E9A298ECCCEB32B795E0DD17A752F99E29FA45E8F85511CBA7E07080E0B88A9E";
        private const int VertexCount = 129;
        private const int Center = 64 * VertexCount + 64;
        private static Scene scratch;
        private static TerrainEditContext context;
        private static UIntPtr editorPointer;
        private static long nextStep;
        private static int phase;
        private static float initialCenter;

        public static void Start()
        {
            if (phase != 0) { ScratchLog.Write("Scratch probe already running."); return; }
            Scene editor = MBEditor._editorScene;
            if (editor == null || editor.Pointer == UIntPtr.Zero || MBEditor.IsEditorMissionOn() ||
                editor.GetName() != "__default_new_editor_scene_" ||
                editor.GetModulePath().Replace('\\', '/').TrimEnd('/') != "$BASE/Modules/Native")
                throw new InvalidOperationException("Use a fresh default scene, not a saved or authored map.");
            string nativePath = FilePath.Combine(AppDomain.CurrentDomain.BaseDirectory, "TaleWorlds.Native.dll");
            using (var file = File.OpenRead(nativePath))
            using (var sha = SHA256.Create())
                if (BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "") != NativeHash)
                    throw new InvalidOperationException("The editor native binary is not the checked version.");
            editorPointer = editor.Pointer;
            ScratchLog.Write("Scratch probe: creating a separate in-memory scene.");
            scratch = Scene.CreateNewScene(true, false, sceneName: "forgelink_scratch_" + Guid.NewGuid().ToString("N"));
            if (scratch != null && scratch.Pointer == editorPointer)
            {
                // Never let failure cleanup clear the editor's actual scene.
                scratch = null;
                throw new InvalidOperationException("The engine returned the active editor scene as the scratch scene.");
            }
            if (scratch == null || scratch.Pointer == UIntPtr.Zero)
                throw new InvalidOperationException("The scratch scene could not be isolated from the editor scene.");
            ScratchLog.Write("Scratch probe: creating one procedural node in scratch only.");
            context = new TerrainEditContext(scratch, 1, 1, 100f, 0f, 90f, 7, "desert_a");
            var heights = new float[VertexCount * VertexCount];
            for (int i = 0; i < heights.Length; i++) heights[i] = 30f;
            context.SetHeightData(0, 0, heights);
            ScratchLog.Write("Scratch probe: finalizing initial scratch terrain.");
            context.FinalizeEditing();
            phase = 1;
            nextStep = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 2;
        }

        public static void Tick()
        {
            if (phase == 0 || Stopwatch.GetTimestamp() < nextStep) return;
            Scene editor = MBEditor._editorScene;
            if (editor == null || editor.Pointer != editorPointer) throw new InvalidOperationException("Editor scene changed during the scratch test.");
            float[] samples = scratch.GetTerrainHeightData(0, 0);
            if (samples == null || samples.Length != VertexCount * VertexCount)
                throw new InvalidOperationException("Scratch terrain returned an unexpected sample count.");
            foreach (float sample in samples)
                if (float.IsNaN(sample) || float.IsInfinity(sample)) throw new InvalidOperationException("Scratch terrain returned a non-finite height.");
            if (phase == 1)
            {
                initialCenter = samples[Center];
                if (initialCenter < 1f || initialCenter > 88f) throw new InvalidOperationException("Unexpected initial scratch height.");
                samples[Center] = initialCenter + 1f;
                ScratchLog.Write("Scratch probe: updating one sample on the existing scratch terrain.");
                context.SetHeightData(0, 0, samples);
                context.FinalizeEditing();
                phase = 2;
                nextStep = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 2;
                return;
            }
            float difference = samples[Center] - initialCenter;
            if (difference < 0.9f || difference > 1.1f) throw new InvalidOperationException("Scratch height did not round-trip as expected: " + difference);
            ScratchLog.Write("Scratch probe: PASS; one changed sample was read back from the separate procedural scene. This does not prove editor-scene save/reload safety.");
            Cancel();
        }

        public static void Cancel()
        {
            phase = 0; nextStep = 0; editorPointer = UIntPtr.Zero; context = null;
            var previous = scratch; scratch = null;
            if (previous != null && previous.Pointer != UIntPtr.Zero)
            {
                var currentEditor = MBEditor._editorScene;
                if (currentEditor != null && currentEditor.Pointer == previous.Pointer)
                { ScratchLog.Write("Scratch cleanup skipped: the scene is now the active editor scene."); return; }
                try { previous.ClearAll(); }
                catch (Exception ex) { ScratchLog.Write("Scratch cleanup failed: " + ex.Message); }
            }
        }
    }

}
