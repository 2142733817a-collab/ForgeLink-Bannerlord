using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using Path = System.IO.Path;

namespace ForgeLink.TerrainEditorTrial
{
    // The guard scatter exists outside the chat Box on a disposable new scene.
    // Exercise both the actual product adapter and a legacy queued tool call.
    internal static class FloraPlacementBlockTrial
    {
        private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        internal static void Run(Scene scene, string root, Action<string> log)
        {
            string[] Guard() => NativeTerrainTrial.CaptureFloraDraw(scene).Where(item => item.Layer == 1)
                .Select(item => Convert.ToBase64String(item.Bytes, 0, 40) + "/" + BitConverter.ToInt32(item.Bytes, 48) + "/" + BitConverter.ToInt32(item.Bytes, 52))
                .OrderBy(value => value, StringComparer.Ordinal).ToArray();
            var before = Guard();
            if (before.Length == 0) throw new InvalidOperationException("The outside-Box flora guard was empty.");
            var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
            var reader = assembly.GetType("ForgeLink.Editor.NativeFloraObservation", true);
            var expectedPlaced = NativeTerrainTrial.CaptureFloraDraw(scene).Count(item => item.Layer == -1 &&
                BitConverter.ToInt32(item.Bytes, 48) == 0 && BitConverter.ToInt32(item.Bytes, 52) == 128);
            for (int i = 0; i < 8; i++)
            {
                var captured = (Array)reader.GetMethod("Capture", Flags).Invoke(null, new object[] { scene });
                if (captured == null || captured.Length != expectedPlaced || captured.Length == 0)
                    throw new InvalidOperationException("The safe flora reader included scatter or missed the placed-flora sentinel.");
            }
            var terrainContract = typeof(Scene).Assembly.GetType("TaleWorlds.Engine.ITerrainEdit", true);
            log("trial-only flora interface methods: " + string.Join(", ", terrainContract.GetMethods(Flags)
                .Where(value => value.Name.IndexOf("flora", StringComparison.OrdinalIgnoreCase) >= 0).Select(value => value.Name)));
            log("safe flora reader separated " + expectedPlaced + " placed records from " + before.Length + " scatter records across repeated samples");
            var native = assembly.GetType("ForgeLink.Editor.NativePlacedFlora", true);
            bool nativeRejected = false;
            try
            {
                native.GetMethod("Add", Flags).Invoke(null, new object[] { scene, "tree_high_a", 60f, 60f,
                    scene.GetTerrainHeight(new Vec2(60, 60)), 1f, 0f });
            }
            catch (TargetInvocationException ex) when (ex.InnerException is InvalidOperationException && ex.InnerException.Message.Contains("Box 外"))
            { nativeRejected = true; }
            if (!nativeRejected || !before.SequenceEqual(Guard())) throw new InvalidOperationException("Native placement was not blocked before touching scatter.");

            var bridge = assembly.GetType("ForgeLink.Editor.AiEditorBridge", true);
            bridge.GetMethod("Open", Flags).Invoke(null, null);
            bridge.GetMethod("Tick", Flags).Invoke(null, null);
            var hub = bridge.GetField("hub", Flags).GetValue(null);
            var model = hub.GetType().GetProperty("ActiveModel", Flags).GetValue(hub);
            var modelType = model.GetType();
            modelType.GetProperty("BoxMin", Flags).SetValue(model, "40,40,-20");
            modelType.GetProperty("BoxMax", Flags).SetValue(model, "90,90,90");
            modelType.GetMethod("SetBox", Flags).Invoke(model, null);
            modelType.GetMethod("Resume", Flags).Invoke(model, null);
            var journalType = assembly.GetType("ForgeLink.Editor.AiTaskJournal", true);
            modelType.GetField("journal", Flags).SetValue(model, Activator.CreateInstance(journalType,
                Path.Combine(root, "flora-block-journal"), scene.GetName(), "isolated block trial", "trial"));
            var task = (Task<JObject>)modelType.GetMethod("QueueTool", Flags).Invoke(model, new object[] {
                "forgelink_place_flora", new JObject { ["kind"] = "tree_high_a", ["x"] = 60, ["y"] = 60 } });
            bridge.GetMethod("Tick", Flags).Invoke(null, null);
            if (!task.IsCompleted || (bool)task.Result["success"] || !task.Result.ToString().Contains("Box 外") || !before.SequenceEqual(Guard()))
                throw new InvalidOperationException("The legacy tool request was not safely rejected with its reason.");
            log("outside-Box guard retained " + before.Length + " scatter records after both rejected paths");
            log("PASS: unsafe flora placement was rejected without changing outside scatter");
        }
    }
}
