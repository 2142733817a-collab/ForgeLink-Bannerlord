using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using TaleWorlds.Engine;
using Path = System.IO.Path;

namespace ForgeLink.TerrainEditorTrial
{
    // Product bridge validation on a newly generated test map only.
    internal sealed class AiFreshTerrainProductTrialDriver
    {
        private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        private readonly string root;
        private readonly Action<string> log;
        private float[] expected, baseBefore;
        private float[][] heights;
        private AiFreshPrefabCoreTrial.Expected expectedPrefabs;

        public AiFreshTerrainProductTrialDriver(string root, Action<string> log) { this.root = root; this.log = log; }

        public void Run(Scene scene)
        {
            var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
            var catalog = assembly.GetType("ForgeLink.Editor.AiTerrainTemplateCatalog", true);
            var found = (Array)catalog.GetMethod("Search", Flags).Invoke(null, new object[] { Path.Combine(root, "Modules"), "rock_cliff" });
            if (!found.Cast<object>().Any(item => (string)item.GetType().GetField("Name", Flags).GetValue(item) == "rock_cliff"))
                throw new InvalidOperationException("The ordinary rock template is unavailable in the fresh scene.");
            var bridge = assembly.GetType("ForgeLink.Editor.AiEditorBridge", true);
            bridge.GetMethod("Open", Flags).Invoke(null, null); bridge.GetMethod("Tick", Flags).Invoke(null, null);
            var model = bridge.GetField("model", Flags).GetValue(null) ?? throw new InvalidOperationException("The product AI dock did not open.");
            var type = model.GetType();
            var policy = bridge.GetField("Policy", Flags).GetValue(null);
            if (File.Exists(Path.Combine(root, "new-blank-whole-scope")))
            {
                object bounds = bridge.GetMethod("WholeTerrainBounds", Flags).Invoke(null, null) ?? throw new InvalidOperationException("The new scene has no whole-terrain bounds.");
                var bt = bounds.GetType();
                if ((double)bt.GetField("MinX", Flags).GetValue(bounds) != 0 || (double)bt.GetField("MinY", Flags).GetValue(bounds) != 0 ||
                    (double)bt.GetField("MaxX", Flags).GetValue(bounds) != 100 || (double)bt.GetField("MaxY", Flags).GetValue(bounds) != 100)
                    throw new InvalidOperationException("The whole-terrain bounds do not match the new map.");
                string sceneId = (string)bridge.GetMethod("SceneIdentity", Flags).Invoke(null, null);
                policy.GetType().GetMethod("SetWholeTerrain", Flags).Invoke(policy, new[] { (object)sceneId, bounds });
                if (!(bool)policy.GetType().GetMethod("Resume", Flags).Invoke(policy, new object[] { sceneId }))
                    throw new InvalidOperationException("Could not activate the test-only already-confirmed whole-terrain range.");
                log("test harness simulated a separately confirmed whole-terrain scope for the new 100x100 map");
            }
            else
            {
                type.GetProperty("BoxMin", Flags).SetValue(model, "0,40,-20"); type.GetProperty("BoxMax", Flags).SetValue(model, "100,130,90");
                type.GetMethod("SetBox", Flags).Invoke(model, null); type.GetMethod("Resume", Flags).Invoke(model, null);
            }
            var journalType = assembly.GetType("ForgeLink.Editor.AiTaskJournal", true);
            type.GetField("journal", Flags).SetValue(model, Activator.CreateInstance(journalType, Path.Combine(root, "terrain-product-journal"), scene.GetName(), "fresh terrain paint test", "trial"));
            object ticket = policy.GetType().GetMethod("Ticket", Flags).Invoke(policy, null);
            var execute = bridge.GetMethod("Execute", Flags);
            if (File.Exists(Path.Combine(root, "new-blank-whole-scope")))
            {
                var status = (JObject)execute.Invoke(null, new object[] { "forgelink_scene_status", new JObject(), ticket });
                if ((string)status["scope"] != "whole_terrain" || (bool?)status["paused"] != false)
                    throw new InvalidOperationException("The product bridge did not expose the confirmed whole-terrain scope.");
            }
            JObject Layer(double x) => new JObject { ["template"] = "rock_cliff", ["x"] = x, ["y"] = 80, ["radius"] = 8, ["strength"] = 0.6 };
            JObject Brush(double x) => new JObject { ["layer"] = "rock_cliff", ["x"] = x, ["y"] = 80, ["radius"] = 8, ["strength"] = 0.5 };
            var namesBefore = ForgeLink.Editor.NativePaintSurface.ReadLayerNames(scene);
            if (namesBefore.Length != 1) throw new InvalidOperationException("The new test map did not start with one layer.");
            baseBefore = NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, 1, _ => { });
            heights = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
            var denied = (JObject)execute.Invoke(null, new object[] { "forgelink_create_and_paint_terrain", Layer(5), ticket });
            if ((bool?)denied["ok"] == true || !ForgeLink.Editor.NativePaintSurface.ReadLayerNames(scene).SequenceEqual(namesBefore))
                throw new InvalidOperationException("An out-of-box new layer modified the test map.");
            var created = (JObject)execute.Invoke(null, new object[] { "forgelink_create_and_paint_terrain", Layer(50), ticket });
            if ((bool?)created["ok"] != true) throw new InvalidOperationException("New-scene material creation failed: " + created);
            string[] names = ForgeLink.Editor.NativePaintSurface.ReadLayerNames(scene);
            if (names.Length != 2 || names[1] != "rock_cliff") throw new InvalidOperationException("The new test layer is missing.");
            var painted = NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, 2, _ => { });
            denied = (JObject)execute.Invoke(null, new object[] { "forgelink_erase_terrain", Brush(5), ticket });
            if ((bool?)denied["ok"] == true || !painted.SequenceEqual(NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, 2, _ => { })))
                throw new InvalidOperationException("An out-of-box erase modified the test map.");
            var erased = (JObject)execute.Invoke(null, new object[] { "forgelink_erase_terrain", Brush(50), ticket });
            if ((bool?)erased["ok"] != true) throw new InvalidOperationException("New-scene terrain erase failed: " + erased);
            expected = NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, 2, _ => { });
            if (!baseBefore.SequenceEqual(NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, 1, _ => { })))
                throw new InvalidOperationException("Painting or erasing changed the unrelated base layer.");
            int side = (int)Math.Round(Math.Sqrt(expected.Length)), changed = 0;
            if (side * side != expected.Length || painted.Length != expected.Length) throw new InvalidOperationException("Unexpected test layer geometry.");
            for (int i = 0; i < expected.Length; i++)
            {
                double px = (i / side) * 100d / (side - 1), py = (i % side) * 100d / (side - 1);
                if (expected[i] > painted[i] + 0.000001f) throw new InvalidOperationException("Erasing increased a terrain weight.");
                if (Math.Abs(expected[i] - painted[i]) < 0.000001f) continue;
                if (Math.Sqrt((px - 50) * (px - 50) + (py - 80) * (py - 80)) > 8.001)
                    throw new InvalidOperationException("Erasing changed a sample outside the requested brush.");
                changed++;
            }
            if (changed == 0) throw new InvalidOperationException("Erasing changed no weights in the new test map.");
            log("product created and painted a layer, then erased " + changed + " bounded weights; unrelated base layer remained unchanged");
            var initialHeights = heights;
            JObject HeightArgs(double x, double y, double radius, double amount) => new JObject { ["x"] = x, ["y"] = y, ["radius"] = radius, ["amount"] = amount };
            var blockedHeight = (JObject)execute.Invoke(null, new object[] { "forgelink_raise_terrain", HeightArgs(2, 70, 4, 0.2), ticket });
            if ((bool?)blockedHeight["ok"] == true || !EqualHeights(initialHeights, NativeTerrainTrial.CaptureEditableHeights(scene, _ => { }), 0))
                throw new InvalidOperationException("An out-of-box height brush modified the new scene.");
            var raised = (JObject)execute.Invoke(null, new object[] { "forgelink_raise_terrain", HeightArgs(35, 70, 4, 0.2), ticket });
            var lowered = (JObject)execute.Invoke(null, new object[] { "forgelink_lower_terrain", HeightArgs(65, 70, 4, 0.2), ticket });
            var smooth = (JObject)execute.Invoke(null, new object[] { "forgelink_smooth_terrain",
                new JObject { ["x"] = 35, ["y"] = 70, ["radius"] = 4, ["strength"] = 0.2, ["passes"] = 2 }, ticket });
            var flatten = (JObject)execute.Invoke(null, new object[] { "forgelink_flatten_terrain",
                new JObject { ["x"] = 65, ["y"] = 70, ["radius"] = 4, ["strength"] = 0.2, ["passes"] = 2, ["target"] = 30 }, ticket });
            if ((bool?)raised["ok"] != true || (bool?)lowered["ok"] != true || (bool?)smooth["ok"] != true || (bool?)flatten["ok"] != true)
                throw new InvalidOperationException("A height editing tool failed on the new test scene: " + raised + " | " + lowered + " | " + smooth + " | " + flatten);
            heights = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
            if (heights.Length != 1 || initialHeights.Length != 1 || heights[0].Length != 129 * 129)
                throw new InvalidOperationException("Unexpected height layout in the new test scene.");
            int modified = 0;
            for (int i = 0; i < heights[0].Length; i++)
            {
                if (heights[0][i] == initialHeights[0][i]) continue;
                double px = (i / 129) * 100d / 128, py = (i % 129) * 100d / 128;
                if (px < 0 || px > 100 || py < 40 || py > 130) throw new InvalidOperationException("A height tool changed terrain outside the Box.");
                modified++;
            }
            if (modified == 0) throw new InvalidOperationException("The height tools made no verifiable change.");
            log("product raised, lowered, smoothed and flattened terrain; " + modified + " changed samples stayed in the Box");
            if (File.Exists(Path.Combine(root, "new-blank-prefab-core"))) expectedPrefabs = AiFreshPrefabCoreTrial.Run(scene, root, log);
        }

        private static bool EqualHeights(float[][] a, float[][] b, float tolerance)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int n = 0; n < a.Length; n++)
            {
                if (a[n].Length != b[n].Length) return false;
                for (int i = 0; i < a[n].Length; i++) if (Math.Abs(a[n][i] - b[n][i]) > tolerance) return false;
            }
            return true;
        }

        public void VerifySaved(Scene scene)
        {
            string[] names = ForgeLink.Editor.NativePaintSurface.ReadLayerNames(scene);
            if (names.Length != 2 || names[1] != "rock_cliff") throw new InvalidOperationException("The new layer did not survive reopening.");
            var now = NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, 2, _ => { });
            var baseNow = NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, 1, _ => { });
            var currentHeights = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
            if (now.Length != expected.Length || baseNow.Length != baseBefore.Length || currentHeights.Length != heights.Length)
                throw new InvalidOperationException("Reopened terrain dimensions changed.");
            for (int i = 0; i < now.Length; i++) if (Math.Abs(now[i] - expected[i]) > 0.01f) throw new InvalidOperationException("Erased terrain weights did not survive reopening.");
            for (int i = 0; i < baseNow.Length; i++) if (Math.Abs(baseNow[i] - baseBefore[i]) > 0.01f) throw new InvalidOperationException("An unrelated terrain layer changed after reopening.");
            for (int n = 0; n < heights.Length; n++)
            {
                if (heights[n].Length != currentHeights[n].Length) throw new InvalidOperationException("Terrain height layout changed.");
                for (int i = 0; i < heights[n].Length; i++) if (Math.Abs(heights[n][i] - currentHeights[n][i]) > 0.05f)
                    throw new InvalidOperationException("Terrain painting changed the ground height.");
            }
            if (expectedPrefabs != null) AiFreshPrefabCoreTrial.VerifySaved(scene, expectedPrefabs, log);
            log("product bounded material and height edits persisted after reopening the new test map");
        }
    }
}
