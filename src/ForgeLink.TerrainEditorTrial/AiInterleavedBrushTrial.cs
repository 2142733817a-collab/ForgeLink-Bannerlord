using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using TaleWorlds.Engine;
using Path = System.IO.Path;

namespace ForgeLink.TerrainEditorTrial
{
    // Research only. This interleaves two engine calls on one editor thread in
    // a new empty scene; it does not emulate the user's real mouse or permit
    // concurrent editing in the product.
    internal static class AiInterleavedBrushTrial
    {
        private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        internal static void Run(Scene scene, string root, Action<string> log)
        {
            var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
            var bridge = assembly.GetType("ForgeLink.Editor.AiEditorBridge", true);
            bridge.GetMethod("Open", Flags).Invoke(null, null);
            bridge.GetMethod("Tick", Flags).Invoke(null, null);
            var hub = bridge.GetField("hub", Flags).GetValue(null);
            var model = hub.GetType().GetProperty("ActiveModel", Flags).GetValue(hub);
            var type = model.GetType();
            type.GetProperty("BoxMin", Flags).SetValue(model, "60,60,-20");
            type.GetProperty("BoxMax", Flags).SetValue(model, "100,100,90");
            type.GetMethod("SetBox", Flags).Invoke(model, null);
            type.GetMethod("Resume", Flags).Invoke(model, null);
            var policy = bridge.GetField("Policy", Flags).GetValue(null);
            if ((bool)policy.GetType().GetProperty("Paused", Flags).GetValue(policy))
                throw new InvalidOperationException("The isolated AI Box did not activate.");
            var journal = assembly.GetType("ForgeLink.Editor.AiTaskJournal", true);
            type.GetField("journal", Flags).SetValue(model,
                Activator.CreateInstance(journal, Path.Combine(root, "interleaved-brush-journal"), scene.GetName(), "interleaved isolated trial", "trial"));

            var before = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { })[0];
            NativeTerrainTrial.RaiseAt(scene, 25, 75, _ => { });
            var control = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { })[0];
            bool invoked = false;
            NativeTerrainTrial.RaiseInterleaved(scene, 25, 25, () => {
                var prior = ForgeLink.Editor.NativePaintSurface.ObserveBrush(scene);
                var args = new JObject { ["x"] = 75, ["y"] = 75, ["radius"] = 4, ["amount"] = 0.2 };
                var task = (Task<JObject>)type.GetMethod("QueueTool", Flags).Invoke(model, new object[] { "forgelink_raise_terrain", args });
                bridge.GetMethod("Tick", Flags).Invoke(null, null);
                if (!task.IsCompleted || !(bool)task.Result["success"]) throw new InvalidOperationException("The isolated AI brush did not apply during the test dab.");
                var after = ForgeLink.Editor.NativePaintSurface.ObserveBrush(scene);
                if (prior.Tool != after.Tool || prior.Mode != after.Mode || prior.Radius != after.Radius ||
                    prior.Strength != after.Strength || prior.SelectedLayer != after.SelectedLayer)
                    throw new InvalidOperationException("The AI brush did not restore the simulated user's brush settings.");
                invoked = true;
            }, _ => { });
            if (!invoked) throw new InvalidOperationException("The interleaved action was not invoked.");
            var actual = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { })[0];
            int side = (int)Math.Round(Math.Sqrt(actual.Length));
            if (side != 129 || before.Length != actual.Length || control.Length != actual.Length)
                throw new InvalidOperationException("The isolated terrain sample grid changed.");
            int humanSamples = 0, aiSamples = 0;
            for (int x = 0; x < side; x++) for (int y = 0; y < side; y++)
            {
                int index = x * side + y; double wx = x * 100d / (side - 1), wy = y * 100d / (side - 1);
                bool human = Math.Abs(wx - 25) <= 8.1 && Math.Abs(wy - 25) <= 8.1;
                bool ai = Math.Abs(wx - 75) <= 4.1 && Math.Abs(wy - 75) <= 4.1;
                float delta = actual[index] - control[index];
                if (Math.Abs(delta) > 0.0001f)
                {
                    if (human) humanSamples++;
                    else if (ai) aiSamples++;
                    else throw new InvalidOperationException("An interleaved brush affected an unrelated location.");
                }
                if (human)
                {
                    int reference = x * side + y + 64;
                    if (reference >= control.Length || Math.Abs(delta - (control[reference] - before[reference])) > 0.001f)
                        throw new InvalidOperationException("The interleaved human stroke differed from its non-interleaved control.");
                }
            }
            if (humanSamples == 0 || aiSamples == 0) throw new InvalidOperationException("One of the interleaved brushes did not change terrain.");
            log("isolated brush experiment: simulated user samples=" + humanSamples + "; AI samples=" + aiSamples + "; input detection remains untested");
            log("PASS: isolated interleaved brush experiment preserved both local edits and brush settings");
        }
    }
}
