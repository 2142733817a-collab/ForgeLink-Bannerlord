using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using Path = System.IO.Path;

namespace ForgeLink.TerrainEditorTrial
{
    // Product object tools on a new throwaway map; no existing map is opened.
    internal static class AiFreshPrefabCoreTrial
    {
        private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        internal sealed class Expected { internal MatrixFrame Rock, Barrel, Sentinel; }

        internal static Expected Run(Scene scene, string root, Action<string> log)
        {
            if (scene == null || scene.GetName() != "forgelink_trial_scene" ||
                !File.Exists(Path.Combine(root, "new-blank-prefab-core")))
                throw new InvalidOperationException("The prefab core test requires the isolated new scene.");
            var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
            var bridge = assembly.GetType("ForgeLink.Editor.AiEditorBridge", true);
            var catalog = assembly.GetType("ForgeLink.Editor.AiPrefabCatalog", true);
            string modules = Path.Combine(root, "Modules");
            void RequirePrefab(string name)
            {
                var entries = (Array)catalog.GetMethod("Search", Flags).Invoke(null, new object[] { modules, name, 50 });
                if (!entries.Cast<object>().Any(value => (string)value.GetType().GetField("Name", Flags).GetValue(value) == name) ||
                    !GameEntity.PrefabExists(name)) throw new InvalidOperationException("The isolated test prefab is not loaded: " + name);
            }
            RequirePrefab("cave_rock_small_a"); RequirePrefab("bd_barrel_f");
            float Ground(float x, float y) => scene.GetTerrainHeight(new Vec2(x, y));
            var frame = MatrixFrame.Identity; frame.origin = new Vec3(10, 20, Ground(10, 20));
            var sentinel = GameEntity.Instantiate(scene, "bd_barrel_f", frame, true);
            if (sentinel == null || sentinel.Pointer == UIntPtr.Zero) throw new InvalidOperationException("Could not create the outside-Box test object.");
            var sentinelBefore = sentinel.GetGlobalFrame();
            var initialHeights = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
            string schema = new string('a', 64);
            string initialPaint = ForgeLink.Editor.NativePaintSurface.Capture(scene, schema).Fingerprint();
            object policy = bridge.GetField("Policy", Flags).GetValue(null);
            object ticket = policy.GetType().GetMethod("Ticket", Flags).Invoke(policy, null);
            var execute = bridge.GetMethod("Execute", Flags);
            JObject Call(string name, JObject args) => (JObject)execute.Invoke(null, new object[] { name, args, ticket });
            JObject Create(string prefab, float x, float y) => new JObject { ["prefab"] = prefab, ["x"] = x, ["y"] = y, ["z"] = Ground(x, y) };
            var refused = Call("forgelink_create_prefab", Create("cave_rock_small_a", 5, 20));
            if ((bool?)refused["ok"] == true) throw new InvalidOperationException("The product created a test prefab outside the Box.");
            var rock = Call("forgelink_create_prefab", Create("cave_rock_small_a", 45, 75));
            if ((bool?)rock["ok"] != true) throw new InvalidOperationException("The product could not place a test rock: " + rock);
            string id = (string)rock["id"], revision = (string)rock["revision"];
            GameEntity Find(string target)
            {
                var all = new List<GameEntity>(); scene.GetEntities(ref all);
                return all.SingleOrDefault(value => value != null && value.Pointer != UIntPtr.Zero &&
                    value.Pointer.ToUInt64().ToString("x", CultureInfo.InvariantCulture) == target);
            }
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(revision) || Find(id) == null)
                throw new InvalidOperationException("The newly placed rock is not in the editor scene.");
            JObject Move(string version, float x) => new JObject { ["id"] = id, ["expectedRevision"] = version,
                ["x"] = x, ["y"] = 75, ["z"] = Ground(x, 75) };
            if ((bool?)Call("forgelink_move_object", Move("stale", 50))["ok"] == true ||
                (bool?)Call("forgelink_move_object", Move(revision, 99.999f))["ok"] == true)
                throw new InvalidOperationException("The product accepted a stale or out-of-Box rock move.");
            var moved = Call("forgelink_move_object", Move(revision, 53));
            if ((bool?)moved["ok"] != true || Math.Abs(Find(id).GetGlobalFrame().origin.x - 53) > .001f)
                throw new InvalidOperationException("The bounded rock move failed: " + moved);
            var transformed = Call("forgelink_transform_object", new JObject { ["id"] = id, ["expectedRevision"] = moved["revision"],
                ["rotateDegrees"] = 20, ["scaleFactor"] = 1.1 });
            if ((bool?)transformed["ok"] != true) throw new InvalidOperationException("The bounded rock transform failed: " + transformed);
            var copy = Call("forgelink_duplicate_object", new JObject { ["id"] = id, ["expectedRevision"] = transformed["revision"],
                ["x"] = 61, ["y"] = 75, ["z"] = Ground(61, 75) });
            string copyId = (string)copy["id"];
            if ((bool?)copy["ok"] != true || string.IsNullOrEmpty(copyId) || copyId == id || Find(copyId) == null)
                throw new InvalidOperationException("The bounded rock copy failed: " + copy);
            var removed = Call("forgelink_delete_object", new JObject { ["id"] = copyId, ["expectedRevision"] = copy["revision"] });
            if ((bool?)removed["ok"] != true || Find(copyId) != null) throw new InvalidOperationException("The test rock copy was not removed: " + removed);
            var barrel = Call("forgelink_create_prefab", Create("bd_barrel_f", 40, 85));
            if ((bool?)barrel["ok"] != true || Find((string)barrel["id"]) == null)
                throw new InvalidOperationException("The product could not place a common prop: " + barrel);
            var sentinelAfter = sentinel.GetGlobalFrame();
            if (Find(sentinel.Pointer.ToUInt64().ToString("x", CultureInfo.InvariantCulture)) == null ||
                sentinelBefore.origin.x != sentinelAfter.origin.x || sentinelBefore.origin.y != sentinelAfter.origin.y || sentinelBefore.origin.z != sentinelAfter.origin.z ||
                sentinelBefore.rotation.s.x != sentinelAfter.rotation.s.x || sentinelBefore.rotation.f.y != sentinelAfter.rotation.f.y)
                throw new InvalidOperationException("The outside-Box test object changed during AI object operations.");
            var heights = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
            if (heights.Length != initialHeights.Length || heights.Where((value, index) => !value.SequenceEqual(initialHeights[index])).Any() ||
                ForgeLink.Editor.NativePaintSurface.Capture(scene, schema).Fingerprint() != initialPaint)
                throw new InvalidOperationException("Object placement unexpectedly changed the terrain.");
            log("PASS: new-map product placed rock and barrel, transformed and copied the rock, and preserved the outside-Box object and terrain");
            return new Expected { Rock = Find(id).GetGlobalFrame(), Barrel = Find((string)barrel["id"]).GetGlobalFrame(), Sentinel = sentinelAfter };
        }

        internal static void VerifySaved(Scene scene, Expected expected, Action<string> log)
        {
            if (scene == null || expected == null || scene.GetName() != "forgelink_trial_scene")
                throw new InvalidOperationException("The reopened prefab test scene is unavailable.");
            var all = new List<GameEntity>(); scene.GetEntities(ref all);
            bool Near(float a, float b) => Math.Abs(a - b) <= .02f;
            void Check(string prefab, MatrixFrame frame)
            {
                var matches = all.Where(value => value != null && value.Pointer != UIntPtr.Zero && value.GetPrefabName() == prefab)
                    .Where(value => { var p = value.GetGlobalFrame().origin; return Near(p.x, frame.origin.x) && Near(p.y, frame.origin.y) && Near(p.z, frame.origin.z); }).ToArray();
                if (matches.Length != 1) throw new InvalidOperationException("A saved test prefab did not reopen at its expected position: " + prefab);
                var actual = matches[0].GetGlobalFrame();
                if (!Near(actual.rotation.s.x, frame.rotation.s.x) || !Near(actual.rotation.s.y, frame.rotation.s.y) || !Near(actual.rotation.s.z, frame.rotation.s.z) ||
                    !Near(actual.rotation.f.x, frame.rotation.f.x) || !Near(actual.rotation.f.y, frame.rotation.f.y) || !Near(actual.rotation.f.z, frame.rotation.f.z) ||
                    !Near(actual.rotation.u.x, frame.rotation.u.x) || !Near(actual.rotation.u.y, frame.rotation.u.y) || !Near(actual.rotation.u.z, frame.rotation.u.z))
                    throw new InvalidOperationException("A saved test prefab did not retain its rotation and scale: " + prefab);
            }
            Check("cave_rock_small_a", expected.Rock); Check("bd_barrel_f", expected.Barrel); Check("bd_barrel_f", expected.Sentinel);
            if (all.Any(value => value != null && value.Pointer != UIntPtr.Zero && value.GetPrefabName() == "cave_rock_small_a" &&
                Near(value.GetGlobalFrame().origin.x, 61) && Near(value.GetGlobalFrame().origin.y, 75)))
                throw new InvalidOperationException("A removed test prefab reappeared after reopening.");
            log("isolated saved scene retained the placed and transformed objects and the outside-Box object");
        }
    }
}
