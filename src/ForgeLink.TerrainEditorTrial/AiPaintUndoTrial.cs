using System;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using TaleWorlds.Engine;
using TaleWorlds.Library;

namespace ForgeLink.TerrainEditorTrial
{
    // Development-only test of the sparse inverse plan on a fresh scene.
    // It is not an exposed undo command.
    internal static class AiPaintUndoTrial
    {
        private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        internal static float[] Run(Scene scene, bool guard, Action<string> log)
        {
            int slot = guard ? 3 : 2;
            var floraBefore = guard ? NativeTerrainTrial.CaptureFloraDraw(scene).Where(item => item.Layer == 1).ToArray() : null;
            if (guard && floraBefore.Length == 0) throw new InvalidOperationException("The paint undo guard flora is unavailable.");
            if (NativeTerrainTrial.InvestigateEditorLayerAddition(scene, "rock_cliff", true, log) != slot - 1)
                throw new InvalidOperationException("The isolated paint undo test layer has an unexpected index.");
            var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
            var surface = assembly.GetType("ForgeLink.Editor.NativePaintSurface", true);
            var planType = assembly.GetType("ForgeLink.Editor.AiTerrainPaintPlan", true);
            var undoType = assembly.GetType("ForgeLink.Editor.AiTerrainPaintUndo", true);
            var bounds = assembly.GetType("ForgeLink.Editor.AiBounds", true);
            object box = Activator.CreateInstance(bounds, new object[] { 0d, 40d, -20d, 50d, 100d, 90d });
            Func<double, double, double> ground = (x, y) => scene.GetTerrainHeight(new Vec2((float)x, (float)y));
            const string schema = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
            object Capture() => surface.GetMethod("CaptureSelected", Flags).Invoke(null, new object[] { scene, schema, slot });
            void Apply(object before, object after) => surface.GetMethod("ApplySelectedSnapshot", Flags).Invoke(null, new object[] { scene, before, after, slot });
            (object before, object after, object undo) Plan()
            {
                object before = Capture();
                object plan = planType.GetMethod("Create", Flags).Invoke(null, new object[] { before, slot, 25d, 75d, 8d, 0.4d, box, ground, false });
                object after = planType.GetProperty("Proposed", Flags).GetValue(plan);
                object affected = planType.GetProperty("Affected", Flags).GetValue(plan);
                object undo = undoType.GetMethod("Capture", Flags).Invoke(null, new object[] { before, after, slot, "rock_cliff", box, affected });
                return (before, after, undo);
            }
            float[] baseWeights = NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, 1, _ => { });
            float[] guardWeights = guard ? NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, 2, _ => { }) : null;
            float[] initial = NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, slot, _ => { });
            var first = Plan(); Apply(first.before, first.after);
            NativeTerrainTrial.PaintAt(scene, 75, 75, slot, _ => { });
            float[] userLater = NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, slot, _ => { });
            object live = Capture();
            object restored = undoType.GetMethod("Prepare", Flags).Invoke(first.undo, new[] { live, box, (object)ground });
            Apply(live, restored);
            float[] actual = NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, slot, _ => { });
            int side = (int)Math.Round(Math.Sqrt(actual.Length)); int restoredCount = 0, retainedCount = 0;
            if (side < 2 || side * side != actual.Length || initial.Length != actual.Length || userLater.Length != actual.Length)
                throw new InvalidOperationException("The trial paint grid layout changed.");
            for (int i = 0; i < actual.Length; i++)
            {
                double x = (i / side) * 100d / (side - 1), y = (i % side) * 100d / (side - 1);
                if (Math.Abs(x - 25) <= 8.1 && Math.Abs(y - 75) <= 8.1)
                {
                    if (actual[i] != initial[i]) throw new InvalidOperationException("The AI paint was not restored at a target sample.");
                    if (userLater[i] != initial[i]) restoredCount++;
                }
                else
                {
                    if (actual[i] != userLater[i]) throw new InvalidOperationException("Undo changed a later edit outside its target.");
                    if (userLater[i] != initial[i]) retainedCount++;
                }
            }
            if (restoredCount == 0 || retainedCount == 0 || !baseWeights.SequenceEqual(NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, 1, _ => { })))
                throw new InvalidOperationException("The paint undo test did not retain the other edit and base layer.");
            var second = Plan(); Apply(second.before, second.after);
            NativeTerrainTrial.PaintAt(scene, 25, 75, slot, _ => { });
            float[] conflictBefore = NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, slot, _ => { });
            bool rejected = false;
            try { undoType.GetMethod("Prepare", Flags).Invoke(second.undo, new[] { Capture(), box, (object)ground }); }
            catch (TargetInvocationException ex) when (ex.InnerException is InvalidOperationException) { rejected = true; }
            if (!rejected || !conflictBefore.SequenceEqual(NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, slot, _ => { })))
                throw new InvalidOperationException("A later overlapping user edit was not rejected without mutation.");
            if (guard)
            {
                string Key(NativeTerrainTrial.FloraDrawRecord item) => Convert.ToBase64String(item.Bytes, 0, 40) + "/" +
                    BitConverter.ToInt32(item.Bytes, 48) + "/" + BitConverter.ToInt32(item.Bytes, 52);
                var beforeFlora = floraBefore.Select(Key).OrderBy(value => value, StringComparer.Ordinal).ToArray();
                var afterFlora = NativeTerrainTrial.CaptureFloraDraw(scene).Where(item => item.Layer == 1).Select(Key).OrderBy(value => value, StringComparer.Ordinal).ToArray();
                if (!beforeFlora.SequenceEqual(afterFlora) || !guardWeights.SequenceEqual(NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, 2, _ => { })))
                    throw new InvalidOperationException("The paint undo trial changed unrelated flora or its weights.");
                log("trial-only paint undo retained " + beforeFlora.Length + " existing flora records and its layer weights before save");
            }
            log("trial-only paint undo restored " + restoredCount + " samples, retained " + retainedCount + " later samples, and rejected an overlapping edit");
            return conflictBefore;
        }
    }
}
