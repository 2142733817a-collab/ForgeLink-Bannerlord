using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Diagnostics;
using System.Threading.Tasks;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using Path = System.IO.Path;

namespace ForgeLink.TerrainEditorTrial
{
    // Development-only probe. SubModule ensures this runs against a copied scene.
    internal sealed class AiPlacedFloraTrialDriver
    {
        private const BindingFlags Flags = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private readonly Action<string> log;
        private readonly string root;
        private readonly bool visual;
        private readonly Stopwatch wait = Stopwatch.StartNew();
        private Task capture;
        private int stage;
        private string paintFingerprint;
        private float[][] heights;
        private int initialCount, expectedCount;
        private readonly string kind;

        public AiPlacedFloraTrialDriver(string root, Action<string> log)
        {
            this.root = root; this.log = log;
            visual = File.Exists(Path.Combine(root, "ai-placed-flora-visual"));
            kind = visual ? "tree_high_a" : "flora_grass_b";
        }

        public bool Tick(Scene scene)
        {
            if (!visual) { Run(scene); return true; }
            if (stage == 0)
            {
                TrialCamera.PositionAboveTerrain(scene, 130, 245, log);
                wait.Restart(); stage = 1; return false;
            }
            if (stage == 1)
            {
                if (wait.ElapsedMilliseconds < 8000) return false;
                TrialCamera.VerifyAboveTerrain(scene, 130, 245, log);
                capture = Capture("placed-flora-before"); stage = 2; return false;
            }
            if (stage == 2)
            {
                if (!capture.IsCompleted) return false;
                log("placed-flora before image: " + CapturePath(capture));
                Run(scene); wait.Restart(); stage = 3; return false;
            }
            if (stage == 3)
            {
                if (wait.ElapsedMilliseconds < 5000) return false;
                capture = Capture("placed-flora-after"); stage = 4; return false;
            }
            if (!capture.IsCompleted) return false;
            log("placed-flora after image: " + CapturePath(capture));
            return true;
        }

        private Task Capture(string name)
        {
            var product = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
            var type = product.GetType("ForgeLink.Editor.AiScreenshot", true);
            return (Task)type.GetMethod("CaptureAsync", Flags).Invoke(null, new object[] { Path.Combine(root, name) });
        }

        private static string CapturePath(Task task)
        {
            if (task.IsFaulted) throw new InvalidOperationException("Copied-scene flora view capture failed.", task.Exception.GetBaseException());
            var result = task.GetType().GetProperty("Result").GetValue(task);
            return (string)result.GetType().GetField("Path").GetValue(result);
        }

        public void Run(Scene scene)
        {
            if (scene == null) throw new InvalidOperationException("Copied scene is not open.");
            ForgeLink.Editor.NativePaintSurface.AssertSceneAndThread(scene);
            string source = Path.Combine(root, "Modules", "ForgeLinkTerrainTrial", "SceneObj", "forgelink_trial_scene", "flora.bin");
            if (!File.Exists(source)) throw new InvalidOperationException("The copied scene has no placed flora file.");
            File.Copy(source, Path.Combine(root, "flora-before.bin"), false);
            paintFingerprint = ForgeLink.Editor.NativePaintSurface.Capture(scene, new string('a', 64)).Fingerprint();
            heights = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
            initialCount = scene.GetFloraInstanceCount();
            var engine = typeof(Scene).Assembly;
            var api = engine.GetType("TaleWorlds.Engine.EngineApplicationInterface", true);
            var service = api.GetField("ITerrainEdit", Flags)?.GetValue(null) ?? throw new InvalidOperationException("Native terrain service is unavailable.");
            var contract = engine.GetType("TaleWorlds.Engine.ITerrainEdit", true);
            var add = contract.GetMethod("AddPlacedFlora", Flags) ?? throw new InvalidOperationException("Native placed-flora API is unavailable.");
            var finalize = contract.GetMethod("FinalizeFlora", Flags) ?? throw new InvalidOperationException("Native flora finalizer is unavailable.");
            foreach (float x in new[] { 130f, 132f, 134f })
            {
                float z = scene.GetTerrainHeight(new Vec2(x, 245));
                if (float.IsNaN(z) || float.IsInfinity(z) || z < -100 || z > 100) throw new InvalidOperationException("Invalid copied-scene ground.");
                var frame = MatrixFrame.Identity; frame.origin = new Vec3(x, 245, z);
                add.Invoke(service, new object[] { scene, kind, frame });
                log("placed-flora API returned for " + kind + " at " + x + ",245," + z + "; current count=" + scene.GetFloraInstanceCount());
            }
            finalize.Invoke(service, new object[] { scene });
            int liveCount = scene.GetFloraInstanceCount(); expectedCount = initialCount + 3;
            log("placed-flora API before=" + initialCount + "; after finalization=" + liveCount +
                "; checking whether the copied scene persists the requests");
            VerifyTerrain(scene, false);
        }

        public void VerifySaved(Scene scene)
        {
            if (scene == null || scene.GetFloraInstanceCount() != expectedCount)
                throw new InvalidOperationException("The placed-flora count did not persist after reopening.");
            VerifyTerrain(scene, true);
            log("placed-flora count persisted after copied-scene save/reopen; binary instance comparison follows");
        }

        private void VerifyTerrain(Scene scene, bool reopened)
        {
            if (ForgeLink.Editor.NativePaintSurface.Capture(scene, new string('a', 64)).Fingerprint() != paintFingerprint)
                throw new InvalidOperationException("The placed-flora API changed material weights.");
            var now = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
            if (heights.Length != now.Length) throw new InvalidOperationException("Terrain layout changed.");
            for (int n = 0; n < heights.Length; n++)
            {
                if (heights[n].Length != now[n].Length) throw new InvalidOperationException("Terrain sample layout changed.");
                for (int i = 0; i < heights[n].Length; i++)
                    if (Math.Abs(heights[n][i] - now[n][i]) > (reopened ? 0.05f : 0))
                        throw new InvalidOperationException("The placed-flora API changed editable terrain heights.");
            }
        }
    }
}
