using System;
using System.Linq;
using System.Reflection;
using TaleWorlds.Engine;
using TaleWorlds.Library;

namespace ForgeLink.TerrainEditorTrial
{
    // Test-only cross-node version of the sparse paint inverse experiment.
    internal static class AiPaintUndoSeamTrial
    {
        private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        internal static float[][] Run(Scene scene, Action<string> log)
        {
            if (NativeTerrainTrial.InvestigateEditorLayerAddition(scene, "rock_cliff", true, log) != 1)
                throw new InvalidOperationException("The seam test layer index differs.");
            var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
            var surface = assembly.GetType("ForgeLink.Editor.NativePaintSurface", true);
            var planType = assembly.GetType("ForgeLink.Editor.AiTerrainPaintPlan", true);
            var undoType = assembly.GetType("ForgeLink.Editor.AiTerrainPaintUndo", true);
            var bounds = assembly.GetType("ForgeLink.Editor.AiBounds", true);
            object box = Activator.CreateInstance(bounds, new object[] { 60d, 40d, -20d, 130d, 110d, 90d });
            Func<double, double, double> ground = (x, y) => scene.GetTerrainHeight(new Vec2((float)x, (float)y));
            const string schema = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
            object Capture() => surface.GetMethod("CaptureSelected", Flags).Invoke(null, new object[] { scene, schema, 2 });
            void Apply(object a, object b) => surface.GetMethod("ApplySelectedSnapshot", Flags).Invoke(null, new object[] { scene, a, b, 2 });
            float[][] Layers(int slot) => Enumerable.Range(0, 4).Select(n => NativeTerrainTrial.CaptureNodeLayer(scene, n / 2, n % 2, slot, _ => { })).ToArray();
            object before = Capture();
            object plan = planType.GetMethod("Create", Flags).Invoke(null, new object[] { before, 2, 100d, 75d, 8d, 0.4d, box, ground, false });
            object proposed = planType.GetProperty("Proposed", Flags).GetValue(plan);
            object undo = undoType.GetMethod("Capture", Flags).Invoke(null, new object[] { before, proposed, 2, "rock_cliff", box, planType.GetProperty("Affected", Flags).GetValue(plan) });
            var initial = Layers(2); var baseWeights = Layers(1);
            Apply(before, proposed);
            NativeTerrainTrial.PaintAt(scene, 160, 75, 2, _ => { });
            var later = Layers(2); object live = Capture();
            object restored = undoType.GetMethod("Prepare", Flags).Invoke(undo, new[] { live, box, (object)ground });
            Apply(live, restored);
            var actual = Layers(2); var baseAfter = Layers(1);
            int restoredSamples = 0, retainedSamples = 0; bool leftSeam = false, rightSeam = false;
            for (int n = 0; n < actual.Length; n++)
            {
                if (!baseWeights[n].SequenceEqual(baseAfter[n])) throw new InvalidOperationException("The seam undo changed another material layer.");
                int side = (int)Math.Round(Math.Sqrt(actual[n].Length));
                if (side < 2 || side * side != actual[n].Length || initial[n].Length != actual[n].Length || later[n].Length != actual[n].Length)
                    throw new InvalidOperationException("The seam paint grid layout changed.");
                for (int i = 0; i < actual[n].Length; i++)
                {
                    double x = (n / 2) * 100d + (i / side) * 100d / (side - 1);
                    double y = (n % 2) * 100d + (i % side) * 100d / (side - 1);
                    if (Math.Abs(x - 100) <= 8.1 && Math.Abs(y - 75) <= 8.1)
                    {
                        if (actual[n][i] != initial[n][i]) throw new InvalidOperationException("A seam-side paint sample was not restored.");
                        if (later[n][i] != initial[n][i]) { restoredSamples++; if (n / 2 == 0) leftSeam = true; else rightSeam = true; }
                    }
                    else
                    {
                        if (actual[n][i] != later[n][i]) throw new InvalidOperationException("The seam undo changed unrelated later work.");
                        if (later[n][i] != initial[n][i]) retainedSamples++;
                    }
                }
            }
            if (!leftSeam || !rightSeam || restoredSamples == 0 || retainedSamples == 0)
                throw new InvalidOperationException("The seam trial did not establish both seam sides and a later edit.");
            log("trial-only seam paint undo restored " + restoredSamples + " samples across two nodes and retained " + retainedSamples + " later samples");
            return actual;
        }
    }
}
