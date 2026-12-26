using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using Path = System.IO.Path;

namespace ForgeLink.TerrainEditorTrial
{
    // This probes an unconfirmed brush mode on the copied scene only.
    internal sealed class AiFlattenTrialDriver
    {
        private const BindingFlags Flags = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private readonly Action<string> log;
        private readonly Stopwatch wait = Stopwatch.StartNew();
        private float[][] original, first, second, expected;
        private float[][] publicOriginal, publicExpected;
        private float targetUp, targetDown, targetSeam;
        private int nodesX, nodesY;
        private float nodeSize;
        private string paintFingerprint;
        private int stage;
        public AiFlattenTrialDriver(Action<string> log) { this.log = log; }

        public bool Tick(Scene scene)
        {
            if (scene == null) throw new InvalidOperationException("The copied scene is not open.");
            if (stage == 0)
            {
                Vec2i nodes; int layers, version;
                scene.GetTerrainData(out nodes, out nodeSize, out layers, out version);
                nodesX = nodes.X; nodesY = nodes.Y;
                if (nodesX < 2 || nodesY < 3 || nodeSize <= 0) throw new InvalidOperationException("Unsupported copied terrain.");
                original = NativeTerrainTrial.CaptureEditableHeights(scene, log);
                publicOriginal = CapturePublic(scene);
                paintFingerprint = ForgeLink.Editor.NativePaintSurface.Capture(scene, new string('a', 64)).Fingerprint();
                var assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(value => value.GetName().Name == "ForgeLink.Editor")
                    ?? throw new InvalidOperationException("The isolated product assembly is not loaded.");
                var bridge = assembly.GetType("ForgeLink.Editor.AiEditorBridge", true);
                bridge.GetMethod("Open", Flags).Invoke(null, null);
                bridge.GetMethod("Tick", Flags).Invoke(null, null);
                var model = bridge.GetField("model", Flags).GetValue(null) ?? throw new InvalidOperationException("AI panel did not open.");
                model.GetType().GetProperty("BoxMin", Flags).SetValue(model, "120,235,-100");
                model.GetType().GetProperty("BoxMax", Flags).SetValue(model, "210,255,100");
                model.GetType().GetMethod("SetBox", Flags).Invoke(model, null);
                model.GetType().GetMethod("Resume", Flags).Invoke(model, null);
                var journalType = assembly.GetType("ForgeLink.Editor.AiTaskJournal", true);
                var journal = Activator.CreateInstance(journalType, Path.Combine(Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOT"), "flatten-journal"), scene.GetName(), "isolated flatten test", "trial");
                model.GetType().GetField("journal", Flags).SetValue(model, journal);
                var policy = bridge.GetField("Policy", Flags).GetValue(null);
                object ticket = policy.GetType().GetMethod("Ticket", Flags).Invoke(policy, null);
                var execute = bridge.GetMethod("Execute", Flags);
                JObject Args(double x, double target) => new JObject { ["x"] = x, ["y"] = 245, ["radius"] = 8, ["strength"] = 0.25, ["passes"] = 4, ["target"] = target };
                NativeTerrainTrial.VerifyGlobalHeightBounds(scene, 130, 245, 8, 1, log);
                targetUp = scene.GetTerrainHeight(new Vec2(130, 245)) + 0.5f;
                var denied = (JObject)execute.Invoke(null, new object[] { "forgelink_flatten_terrain", Args(125, targetUp), ticket });
                if ((bool?)denied["ok"] == true) throw new InvalidOperationException("Out-of-box flattening was accepted.");
                var untouched = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
                for (int n = 0; n < original.Length; n++)
                    if (!original[n].SequenceEqual(untouched[n])) throw new InvalidOperationException("Rejected flattening changed terrain.");
                var upward = (JObject)execute.Invoke(null, new object[] { "forgelink_flatten_terrain", Args(130, targetUp), ticket });
                if ((bool?)upward["ok"] != true || (int?)upward["changedSamples"] <= 0) throw new InvalidOperationException("Product upward flattening failed: " + upward);
                first = NativeTerrainTrial.CaptureEditableHeights(scene, log);
                NativeTerrainTrial.VerifyGlobalHeightBounds(scene, 150, 245, 8, -1, log);
                targetDown = scene.GetTerrainHeight(new Vec2(150, 245)) - 0.5f;
                var downward = (JObject)execute.Invoke(null, new object[] { "forgelink_flatten_terrain", Args(150, targetDown), ticket });
                if ((bool?)downward["ok"] != true || (int?)downward["changedSamples"] <= 0) throw new InvalidOperationException("Product downward flattening failed: " + downward);
                second = NativeTerrainTrial.CaptureEditableHeights(scene, log);
                NativeTerrainTrial.VerifyGlobalHeightBounds(scene, 200, 245, 8, 1, log);
                targetSeam = scene.GetTerrainHeight(new Vec2(200, 245)) + 0.5f;
                var seam = (JObject)execute.Invoke(null, new object[] { "forgelink_flatten_terrain", Args(200, targetSeam), ticket });
                if ((bool?)seam["ok"] != true || (int?)seam["changedSamples"] <= 0) throw new InvalidOperationException("Product seam flattening failed: " + seam);
                wait.Restart(); stage = 1; return false;
            }
            if (stage == 1)
            {
                if (wait.ElapsedMilliseconds < 1000) return false;
                expected = NativeTerrainTrial.CaptureEditableHeights(scene, log);
                publicExpected = CapturePublic(scene);
                if (ForgeLink.Editor.NativePaintSurface.Capture(scene, new string('a', 64)).Fingerprint() != paintFingerprint ||
                    !publicOriginal.Where((values, index) => !values.SequenceEqual(publicExpected[index])).Any())
                    throw new InvalidOperationException("Flattening changed material weights or failed to update public heights.");
                VerifyDirection(original, first, 130, 245, targetUp);
                VerifyDirection(first, second, 150, 245, targetDown);
                VerifyDirection(second, expected, 200, 245, targetSeam);
                int leftNode = 1 * nodesY + 2, rightNode = 2 * nodesY + 2;
                if (second[leftNode].SequenceEqual(expected[leftNode]) || second[rightNode].SequenceEqual(expected[rightNode]))
                    throw new InvalidOperationException("A boundary brush did not update both adjacent terrain nodes.");
                log("PASS: the bounded flatten brush updated both sides of a terrain-node seam");
                stage = 2; return true;
            }
            return true;
        }

        private void VerifyDirection(float[][] before, float[][] after, double centerX, double centerY, double target)
        {
            int changes = 0, away = 0, outside = 0; double oldError = 0, newError = 0, min = double.PositiveInfinity, max = double.NegativeInfinity;
            for (int n = 0; n < before.Length; n++)
            {
                int side = (int)Math.Round(Math.Sqrt(before[n].Length));
                if (side * side != before[n].Length || before[n].Length != after[n].Length) throw new InvalidOperationException("Unsupported trial grid.");
                double spacing = nodeSize / (side - 1);
                for (int i = 0; i < before[n].Length; i++)
                {
                    double delta = after[n][i] - before[n][i]; if (Math.Abs(delta) < 0.000001) continue;
                    double x = (n / nodesY) * nodeSize + (i / side) * spacing, y = (n % nodesY) * nodeSize + (i % side) * spacing;
                    if (Math.Abs(x - centerX) > 8 + 2 * spacing || Math.Abs(y - centerY) > 8 + 2 * spacing) outside++;
                    if (Math.Abs(after[n][i] - target) > Math.Abs(before[n][i] - target) + 0.00001) away++;
                    oldError += Math.Pow(before[n][i] - target, 2); newError += Math.Pow(after[n][i] - target, 2);
                    min = Math.Min(min, delta); max = Math.Max(max, delta); changes++;
                }
            }
            log("HEIGHT_MODE_THREE: target=" + target.ToString("R") + "; changed=" + changes + "; outside=" + outside + "; away=" + away +
                "; delta=" + min.ToString("R") + ".." + max.ToString("R") + "; error=" + oldError.ToString("R") + " -> " + newError.ToString("R"));
            if (changes == 0 || outside != 0 || away != 0 || newError >= oldError)
                throw new InvalidOperationException("Mode three is not a verified bounded flatten brush.");
        }

        public void VerifySaved(Scene scene)
        {
            var actual = NativeTerrainTrial.CaptureEditableHeights(scene, log); int changed = 0;
            var publicActual = CapturePublic(scene);
            for (int n = 0; n < actual.Length; n++)
            {
                if (actual[n].Length != expected[n].Length) throw new InvalidOperationException("Reopened layout changed.");
                for (int i = 0; i < actual[n].Length; i++)
                {
                    if (Math.Abs(actual[n][i] - expected[n][i]) > 0.05) throw new InvalidOperationException("Flatten result did not persist.");
                    if (Math.Abs(actual[n][i] - original[n][i]) > 0.0001) changed++;
                }
                if (publicActual[n].Length != publicExpected[n].Length) throw new InvalidOperationException("Reopened public layout changed.") ;
                for (int i = 0; i < publicActual[n].Length; i++)
                    if (Math.Abs(publicActual[n][i] - publicExpected[n][i]) > 0.05) throw new InvalidOperationException("Public flattened height did not persist.");
            }
            if (changed == 0 || ForgeLink.Editor.NativePaintSurface.Capture(scene, new string('a', 64)).Fingerprint() != paintFingerprint)
                throw new InvalidOperationException("No flatten result persisted or material weights changed.");
        }

        private float[][] CapturePublic(Scene scene)
        {
            var result = new float[nodesX * nodesY][];
            for (int x = 0; x < nodesX; x++) for (int y = 0; y < nodesY; y++)
                result[x * nodesY + y] = (float[])scene.GetTerrainHeightData(x, y).Clone();
            return result;
        }
    }
}
