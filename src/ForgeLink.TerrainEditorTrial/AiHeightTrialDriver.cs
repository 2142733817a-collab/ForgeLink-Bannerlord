using System;
using System.Diagnostics;
using System.IO;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using Path = System.IO.Path;

namespace ForgeLink.TerrainEditorTrial
{
    // Runs only in the verified copied-scene trial. It exercises the native
    // height brush and compares every public height sample after save/reopen.
    internal sealed class AiHeightTrialDriver
    {
        private const float CenterX = 130, CenterY = 245, Radius = 8;
        private readonly Action<string> log;
        private readonly Stopwatch wait = Stopwatch.StartNew();
        private readonly bool lower = File.Exists(Path.Combine(Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOT"), "test-height-lower"));
        private float[][] before, expected, editableBefore, editableExpected;
        private int nodesX, nodesY;
        private float nodeSize;
        private string paintFingerprint;
        private int stage;
        public AiHeightTrialDriver(Action<string> log) { this.log = log; }

        public bool Tick(Scene scene)
        {
            if (scene == null) throw new InvalidOperationException("Copied terrain scene changed.");
            if (stage == 0)
            {
                Vec2i nodes; int layers, version;
                scene.GetTerrainData(out nodes, out nodeSize, out layers, out version);
                nodesX = nodes.X; nodesY = nodes.Y;
                if (nodesX < 1 || nodesY < 1 || nodesX > 16 || nodesY > 16 || float.IsNaN(nodeSize) ||
                    float.IsInfinity(nodeSize) || nodeSize <= 0 || nodesX * nodeSize <= CenterX + Radius || nodesY * nodeSize <= CenterY + Radius)
                    throw new InvalidOperationException("Unexpected copied terrain dimensions.");
                before = Capture(scene);
                editableBefore = NativeTerrainTrial.CaptureEditableHeights(scene, log);
                paintFingerprint = ForgeLink.Editor.NativePaintSurface.Capture(scene, new string('a', 64)).Fingerprint();
                NativeTerrainTrial.VerifyGlobalHeightBounds(scene, CenterX, CenterY, Radius, lower ? -1 : 1, log);
                if (lower) NativeTerrainTrial.LowerAt(scene, CenterX, CenterY, log);
                else NativeTerrainTrial.RaiseAt(scene, CenterX, CenterY, log);
                wait.Restart(); stage = 1; return false;
            }
            if (stage == 1)
            {
                if (wait.ElapsedMilliseconds < 2500) return false;
                expected = Capture(scene);
                editableExpected = NativeTerrainTrial.CaptureEditableHeights(scene, log);
                NativeTerrainTrial.VerifyGlobalHeightBounds(scene, CenterX, CenterY, Radius, 0, log);
                if (ForgeLink.Editor.NativePaintSurface.Capture(scene, new string('a', 64)).Fingerprint() != paintFingerprint)
                    throw new InvalidOperationException("Height brush unexpectedly changed material weights.");
                int editableChanges = 0; double maximumRaise = 0, maximumLower = 0;
                for (int n = 0; n < editableExpected.Length; n++)
                {
                    if (editableBefore[n].Length != editableExpected[n].Length) throw new InvalidOperationException("Editable height layout changed.");
                    int side = (int)Math.Round(Math.Sqrt(editableExpected[n].Length));
                    if (side < 2 || side * side != editableExpected[n].Length) throw new InvalidOperationException("Unexpected editable height grid.");
                    int nodeX = n / nodesY, nodeY = n % nodesY; double spacing = nodeSize / (side - 1);
                    for (int i = 0; i < editableExpected[n].Length; i++)
                    {
                        double delta = editableExpected[n][i] - editableBefore[n][i];
                        if (Math.Abs(delta) > 0.0001)
                        {
                            double x = nodeX * nodeSize + (i / side) * spacing, y = nodeY * nodeSize + (i % side) * spacing;
                            if (Math.Abs(x - CenterX) > Radius + 2 * spacing || Math.Abs(y - CenterY) > Radius + 2 * spacing)
                                throw new InvalidOperationException("Editable height changed outside the expected brush footprint: node=" + nodeX + "," + nodeY + " sample=" + (i % side) + "," + (i / side) + " world=" + x.ToString("0.###") + "," + y.ToString("0.###") + " delta=" + delta.ToString("0.###"));
                            editableChanges++;
                        }
                        maximumRaise = Math.Max(maximumRaise, delta); maximumLower = Math.Min(maximumLower, delta);
                    }
                }
                log("editable height samples changed=" + editableChanges + "; maximum raise=" + maximumRaise.ToString("0.###") + "; maximum lower=" + maximumLower.ToString("0.###"));
                int changed = 0; double maxDelta = 0;
                for (int nodeX = 0; nodeX < nodesX; nodeX++) for (int nodeY = 0; nodeY < nodesY; nodeY++)
                {
                    int node = nodeX * nodesY + nodeY;
                    if (before[node].Length != expected[node].Length) throw new InvalidOperationException("Height sample layout changed.");
                    int side = (int)Math.Round(Math.Sqrt(before[node].Length));
                    if (side < 2 || side * side != before[node].Length) throw new InvalidOperationException("Unexpected height sample grid.");
                    double spacing = nodeSize / (side - 1);
                    for (int i = 0; i < before[node].Length; i++)
                    {
                        double delta = Math.Abs(expected[node][i] - before[node][i]);
                        if (delta <= 0.0001) continue;
                        int col = i % side, row = i / side;
                        double x = nodeX * nodeSize + row * spacing, y = nodeY * nodeSize + col * spacing;
                        if (Math.Abs(x - CenterX) > Radius + 2 * spacing || Math.Abs(y - CenterY) > Radius + 2 * spacing)
                            throw new InvalidOperationException("Height brush changed samples outside its expected footprint: node=" + nodeX + "," + nodeY + " sample=" + col + "," + row + " world=" + x.ToString("0.###") + "," + y.ToString("0.###") + " delta=" + delta.ToString("0.###"));
                        changed++; maxDelta = Math.Max(maxDelta, delta);
                    }
                }
                if (editableChanges == 0 || maxDelta > 10 ||
                    (lower ? maximumLower >= 0 || maximumLower < -10 || maximumRaise > 0.001 : maximumRaise <= 0 || maximumRaise > 10 || maximumLower < -0.001))
                    throw new InvalidOperationException("Height brush produced no bounded " + (lower ? "lower" : "raise") + ".");
                log("public height samples changed=" + changed + "; maximum delta=" + maxDelta.ToString("0.###") + "; checking save and reload");
                stage = 2; return true;
            }
            return true;
        }

        public void VerifySaved(Scene scene)
        {
            var actual = Capture(scene);
            var editable = NativeTerrainTrial.CaptureEditableHeights(scene, log);
            int persisted = 0, publicChanged = 0;
            for (int n = 0; n < actual.Length; n++)
            {
                if (expected[n].Length != actual[n].Length || editable[n].Length != editableExpected[n].Length)
                    throw new InvalidOperationException("Reopened height layout changed.");
                for (int i = 0; i < actual[n].Length; i++)
                    if (Math.Abs(actual[n][i] - before[n][i]) > 0.0001f) publicChanged++;
                for (int i = 0; i < editable[n].Length; i++)
                {
                    if (Math.Abs(editable[n][i] - editableExpected[n][i]) > 0.05f)
                        throw new InvalidOperationException("An editable height sample did not survive save and reopen.");
                    if (Math.Abs(editable[n][i] - editableBefore[n][i]) > 0.0001f) persisted++;
                }
            }
            log("after reopen: changed editable samples=" + persisted + "; changed public height samples=" + publicChanged + "; rendered textures need independent validation");
            if (persisted == 0 || publicChanged == 0) throw new InvalidOperationException("Reopened terrain height/collision did not both update.");
        }

        private float[][] Capture(Scene scene)
        {
            var result = new float[checked(nodesX * nodesY)][];
            for (int x = 0; x < nodesX; x++) for (int y = 0; y < nodesY; y++)
            {
                float[] samples = scene.GetTerrainHeightData(x, y);
                if (samples == null || samples.Length < 4 || samples.Length > 1025 * 1025)
                    throw new InvalidOperationException("Terrain returned unsupported height samples.");
                foreach (float sample in samples)
                    if (float.IsNaN(sample) || float.IsInfinity(sample) || Math.Abs(sample) > 10000)
                        throw new InvalidOperationException("Terrain returned invalid height samples.");
                result[x * nodesY + y] = (float[])samples.Clone();
            }
            return result;
        }
    }
}
