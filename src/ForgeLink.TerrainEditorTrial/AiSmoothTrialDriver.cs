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
    // Tests an unreleased native smoothing candidate only in the verified copied scene.
    internal sealed class AiSmoothTrialDriver
    {
        private const BindingFlags Flags = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private const float Y = 245, Radius = 8;
        private readonly float X;
        private readonly bool seam;
        private readonly Action<string> log;
        private readonly Stopwatch wait = Stopwatch.StartNew();
        private float[][] original, before, expected, publicBefore, publicExpected;
        private int nodesX, nodesY;
        private float nodeSize;
        private string paintFingerprint;
        private int stage;

        public AiSmoothTrialDriver(Action<string> log)
        {
            this.log = log;
            seam = System.IO.File.Exists(Path.Combine(Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOT"), "ai-smooth-seam"));
            X = seam ? 200 : 130;
        }

        public bool Tick(Scene scene)
        {
            if (scene == null) throw new InvalidOperationException("The copied scene is not open.");
            if (stage == 0)
            {
                Vec2i nodes; int layers, version;
                scene.GetTerrainData(out nodes, out nodeSize, out layers, out version);
                nodesX = nodes.X; nodesY = nodes.Y;
                if (nodesX < 2 || nodesY < 3 || nodeSize <= 0 || X + Radius >= nodesX * nodeSize || Y + Radius >= nodesY * nodeSize)
                    throw new InvalidOperationException("Unexpected copied terrain dimensions.");
                original = NativeTerrainTrial.CaptureEditableHeights(scene, log);
                NativeTerrainTrial.VerifyGlobalHeightBounds(scene, X, Y, Radius, 1, log);
                NativeTerrainTrial.RaiseSmoothTrialPeak(scene, X, Y, log);
                before = NativeTerrainTrial.CaptureEditableHeights(scene, log);
                publicBefore = CapturePublic(scene);
                paintFingerprint = ForgeLink.Editor.NativePaintSurface.Capture(scene, new string('a', 64)).Fingerprint();
                double beforeEnergy = ResidualEnergy(original, before);
                if (beforeEnergy < 0.0001) throw new InvalidOperationException("The trial peak did not create measurable local detail.");

                var assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(value => value.GetName().Name == "ForgeLink.Editor")
                    ?? throw new InvalidOperationException("The isolated product assembly is not loaded.");
                var bridge = assembly.GetType("ForgeLink.Editor.AiEditorBridge", true);
                bridge.GetMethod("Open", Flags).Invoke(null, null);
                bridge.GetMethod("Tick", Flags).Invoke(null, null);
                var model = bridge.GetField("model", Flags).GetValue(null) ?? throw new InvalidOperationException("AI panel did not open.");
                model.GetType().GetProperty("BoxMin", Flags).SetValue(model, seam ? "190,235,-100" : "120,235,-100");
                model.GetType().GetProperty("BoxMax", Flags).SetValue(model, seam ? "210,255,100" : "140,255,100");
                model.GetType().GetMethod("SetBox", Flags).Invoke(model, null);
                model.GetType().GetMethod("Resume", Flags).Invoke(model, null);
                var journalType = assembly.GetType("ForgeLink.Editor.AiTaskJournal", true);
                var journal = Activator.CreateInstance(journalType, Path.Combine(Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOT"), "smooth-journal"), scene.GetName(), "isolated smoothing test", "trial");
                model.GetType().GetField("journal", Flags).SetValue(model, journal);
                var policy = bridge.GetField("Policy", Flags).GetValue(null);
                object ticket = policy.GetType().GetMethod("Ticket", Flags).Invoke(policy, null);
                var execute = bridge.GetMethod("Execute", Flags);
                JObject Args(double centerX) => new JObject { ["x"] = centerX, ["y"] = Y, ["radius"] = Radius, ["strength"] = 0.25, ["passes"] = 4 };
                var denied = (JObject)execute.Invoke(null, new object[] { "forgelink_smooth_terrain", Args(X + 8), ticket });
                if ((bool?)denied["ok"] == true) throw new InvalidOperationException("Out-of-box smoothing was accepted.");
                var untouched = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
                for (int n = 0; n < before.Length; n++)
                    if (!before[n].SequenceEqual(untouched[n])) throw new InvalidOperationException("Rejected smoothing changed terrain.");
                var result = (JObject)execute.Invoke(null, new object[] { "forgelink_smooth_terrain", Args(X), ticket });
                if ((bool?)result["ok"] != true) throw new InvalidOperationException("Product smoothing failed: " + result);
                int changed = (int)result["changedSamples"];
                log("candidate smoothing changed editable samples=" + changed + "; trial peak residual energy before=" + beforeEnergy.ToString("R"));
                if (changed <= 0) throw new InvalidOperationException("Candidate smoothing changed no editable samples.");
                wait.Restart(); stage = 1; return false;
            }
            if (stage == 1)
            {
                if (wait.ElapsedMilliseconds < 1500) return false;
                expected = NativeTerrainTrial.CaptureEditableHeights(scene, log);
                publicExpected = CapturePublic(scene);
                if (ForgeLink.Editor.NativePaintSurface.Capture(scene, new string('a', 64)).Fingerprint() != paintFingerprint)
                    throw new InvalidOperationException("The candidate changed material weights.");
                int changes = 0, publicChanges = 0;
                for (int n = 0; n < before.Length; n++)
                {
                    if (before[n].Length != expected[n].Length || publicBefore[n].Length != publicExpected[n].Length)
                        throw new InvalidOperationException("Terrain sample layout changed.");
                    int side = (int)Math.Round(Math.Sqrt(before[n].Length));
                    if (side * side != before[n].Length) throw new InvalidOperationException("Expected square trial grids.");
                    double spacing = nodeSize / (side - 1);
                    for (int i = 0; i < before[n].Length; i++)
                    {
                        if (Math.Abs(before[n][i] - expected[n][i]) < 0.000001) continue;
                        double px = (n / nodesY) * nodeSize + (i / side) * spacing;
                        double py = (n % nodesY) * nodeSize + (i % side) * spacing;
                        if (Math.Abs(px - X) > Radius + 2 * spacing || Math.Abs(py - Y) > Radius + 2 * spacing)
                            throw new InvalidOperationException("The smoothing candidate changed a sample outside its bounded footprint.");
                        changes++;
                    }
                    for (int i = 0; i < publicBefore[n].Length; i++)
                        if (Math.Abs(publicBefore[n][i] - publicExpected[n][i]) >= 0.000001) publicChanges++;
                }
                double beforeEnergy = ResidualEnergy(original, before), afterEnergy = ResidualEnergy(original, expected);
                log("candidate smoothing: editable=" + changes + "; public=" + publicChanges + "; trial peak residual energy=" +
                    beforeEnergy.ToString("R") + " -> " + afterEnergy.ToString("R"));
                if (changes == 0 || publicChanges == 0 || afterEnergy >= beforeEnergy)
                    throw new InvalidOperationException("The candidate did not measurably smooth the test peak in both terrain representations.");
                if (seam)
                {
                    int leftNode = 1 * nodesY + 2, rightNode = 2 * nodesY + 2;
                    if (before[leftNode].SequenceEqual(expected[leftNode]) || before[rightNode].SequenceEqual(expected[rightNode]))
                        throw new InvalidOperationException("Smoothing across a node boundary did not update both nodes.");
                    log("PASS: the bounded smoothing brush updated both sides of a terrain-node seam");
                }
                stage = 2; return true;
            }
            return true;
        }

        public void VerifySaved(Scene scene)
        {
            var actual = NativeTerrainTrial.CaptureEditableHeights(scene, log);
            var publicActual = CapturePublic(scene);
            int persisted = 0;
            for (int n = 0; n < expected.Length; n++)
            {
                if (actual[n].Length != expected[n].Length || publicActual[n].Length != publicExpected[n].Length)
                    throw new InvalidOperationException("Reopened smoothing layout changed.");
                for (int i = 0; i < actual[n].Length; i++)
                {
                    if (Math.Abs(actual[n][i] - expected[n][i]) > 0.05f) throw new InvalidOperationException("Smoothed height did not persist.");
                    if (Math.Abs(actual[n][i] - before[n][i]) > 0.0001f) persisted++;
                }
                for (int i = 0; i < publicActual[n].Length; i++)
                    if (Math.Abs(publicActual[n][i] - publicExpected[n][i]) > 0.05f) throw new InvalidOperationException("Public smoothed height did not persist.");
            }
            if (persisted == 0 || ForgeLink.Editor.NativePaintSurface.Capture(scene, new string('a', 64)).Fingerprint() != paintFingerprint)
                throw new InvalidOperationException("Reopened smoothing or material weights differ.");
            log("PASS: smoothing persisted in " + persisted + " editable samples and did not change material weights");
        }

        private double ResidualEnergy(float[][] baseline, float[][] values)
        {
            int nx = (int)(X / nodeSize), ny = (int)(Y / nodeSize), node = nx * nodesY + ny;
            int side = (int)Math.Round(Math.Sqrt(values[node].Length));
            if (side * side != values[node].Length || baseline[node].Length != values[node].Length) throw new InvalidOperationException("Invalid roughness grid.");
            double step = nodeSize / (side - 1), sum = 0;
            for (int row = 1; row < side - 1; row++) for (int col = 1; col < side - 1; col++)
            {
                double dx = nx * nodeSize + row * step - X, dy = ny * nodeSize + col * step - Y;
                if (dx * dx + dy * dy > 4 * 4) continue;
                int i = row * side + col;
                double d = values[node][i] - baseline[node][i];
                double right = values[node][i + 1] - baseline[node][i + 1];
                double down = values[node][i + side] - baseline[node][i + side];
                sum += (d - right) * (d - right) + (d - down) * (d - down);
            }
            return sum;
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
