using System;
using System.IO;
using System.Linq;
using ForgeLink.Editor;
using ForgeLink.Protocol;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;
using Vec2 = TaleWorlds.Library.Vec2;
using Path = System.IO.Path;

namespace ForgeLink.TerrainEditorTrial
{
    internal sealed partial class LanSurfaceTrial
    {
        private readonly bool heightProbe, receiveOnly;
        private TerrainPaintSnapshot originalHeight, referenceHeight;
        private TerrainPaintFrame raised;
        private float[] heightBuffer;
        private int heightStage;
        private float[] initialPhysical, brushPhysical;
        private string HeightFile => Path.Combine(root, "Modules", "ForgeLinkTerrainTrial", "SceneEditData", Name, "terrain_ed.bin");
        private TerrainPaintSnapshot Heights(Scene scene) => NativePaintSurface.CaptureHeights(scene, schema, null, ref heightBuffer);
        private void HeightStroke(Scene scene, int action)
        {
            var bounds = Activator.CreateInstance(product.GetType("ForgeLink.Editor.AiBounds", true),
                new object[] { 0d, 0d, -80d, 200d, 200d, 120d });
            var before = Call("NativeTerrainHeight", "Capture", scene);
            double at = action == 1 ? 150d : action == 3 ? 100d : 50d;
            object plan = action == 2
                ? Call("AiTerrainSmoothPlan", "Create", before, at, at, 6d, .2d, 3, bounds)
                : Call("AiTerrainHeightPlan", "Create", before, at, at, 8d, .2d, bounds, action == 1);
            var previous = Heights(scene);
            int changes = (int)Call("NativeTerrainHeight", action == 2 ? "ApplySmooth" : "Apply", scene, plan);
            var actual = Heights(scene);
            log("HEIGHT stroke=" + action + " changed=" + changes + " nodes=" +
                TerrainPaintPatchSet.Difference(previous, actual).Count + " hash=" + actual.Fingerprint());
            if (changes == 0 || actual.Fingerprint() == previous.Fingerprint()) throw new InvalidOperationException("No native brush height change.");
            previous.ValidateHeightUpdate(actual);
            if (role == "probe")
            {
                // A headless peer can replay only these edits to the generated fixture.
                string fixture = Path.Combine(root, "surface-fixture");
                foreach (var patch in TerrainPaintPatchSet.Difference(previous, actual).Items)
                    File.WriteAllBytes(Path.Combine(fixture, "stroke-" + action + "-" + patch.NodeX + "-" + patch.NodeY + ".bin"), patch.Encode());
                File.WriteAllText(Path.Combine(fixture, "stroke-" + action + ".txt"), actual.Fingerprint());
            }
        }
        private void CheckTerrain(Scene scene, TerrainPaintSnapshot expectedHeights, string stageName)
        {
            var actual = Heights(scene);
            if (actual.Fingerprint() != expectedHeights.Fingerprint()) throw new InvalidOperationException("Height mismatch during " + stageName);
            var samples = new[] { 50f, 100f, 150f };
            var physical = samples.Select(v => scene.GetTerrainHeight(new Vec2(v, v))).ToArray();
            var deltas = samples.Select((v, i) =>
            {
                int node = v >= 100 ? 1 : 0;
                int index = (int)((v - node * 100) * 128 / 100);
                return physical[i] - actual.BorrowNode(node, node).At(0, index * 129 + index);
            }).ToArray();
            log("HEIGHT " + stageName + " hash=" + actual.Fingerprint() +
                " physical=" + string.Join(",", physical.Select(v => v.ToString("R"))) +
                " sceneHeightErrors=" + string.Join(",", deltas.Select(v => v.ToString("R"))));
            if (stageName == "initial") initialPhysical = physical;
            if (stageName == "original brush") brushPhysical = physical;
            var expectedPhysical = stageName == "restored" ? initialPhysical : brushPhysical;
            if (deltas.Any(d => float.IsNaN(d) || Math.Abs(d) > .04f) ||
                (expectedPhysical != null && physical.Where((h, i) => Math.Abs(h - expectedPhysical[i]) > .001f).Any()))
                throw new InvalidOperationException("Physical terrain diverged from editable heights after " + stageName);
        }
        // The next operation is gated only by the received native samples.
        // No control message or test marker supplies heights to either editor.
        private bool ExchangeHeights(Scene scene)
        {
            bool guest = role == "guest";
            const int center = 64 * 129 + 64;
            var live = Heights(scene);
            originalHeight.ValidateHeightUpdate(live);
            float Rise(int node, int index) => live.BorrowNode(node, node).At(0, index) -
                originalHeight.BorrowNode(node, node).At(0, index);
            if (heightStage == 0)
            {
                if (guest) { HeightStroke(scene, 0); live = Heights(scene); }
                if (Rise(0, center) < .1f) return false;
                raised = live.BorrowNode(0, 0);
                log("HEIGHT raised=" + live.Fingerprint());
                heightStage++; return false;
            }
            if (heightStage == 1)
            {
                if (!guest && !receiveOnly) { HeightStroke(scene, 1); live = Heights(scene); }
                if (Rise(1, center) > -.1f) return false;
                log("HEIGHT lowered=" + live.Fingerprint());
                heightStage++; return false;
            }
            if (heightStage == 2)
            {
                if (guest) { HeightStroke(scene, 2); live = Heights(scene); }
                if (live.BorrowNode(0, 0).LayerEquals(raised, 0)) return false;
                log("HEIGHT smoothed=" + live.Fingerprint());
                heightStage++; return false;
            }
            if (!guest && !receiveOnly) { HeightStroke(scene, 3); live = Heights(scene); }
            if (Rise(1, 0) < .1f) return false;
            if (Rise(0, center) < .1f || Rise(1, center) > -.1f ||
                live.BorrowNode(0, 0).LayerEquals(raised, 0) || TerrainPaintPatchSet.Difference(originalHeight, live).Count != 4)
                throw new InvalidOperationException("A height stroke disappeared before final synchronization.");
            originalHeight.ValidateHeightUpdate(live);
            referenceHeight = live;
            log("HEIGHT seam=" + live.Fingerprint());
            return true;
        }
        private bool ProbeHeights(Scene scene)
        {
            if (heightStage < 4) { HeightStroke(scene, heightStage++); next += 450; return false; }
            if (heightStage == 4)
            {
                referenceHeight = Heights(scene);
                CheckTerrain(scene, referenceHeight, "original brush");
                if (!MBTestRun.SaveScene()) throw new IOException("Native brush reference save failed.");
                heightStage++; next += 3000; return false;
            }
            if (heightStage == 5)
            {
                string sceneDir = Path.Combine(root, "Modules", "ForgeLinkTerrainTrial", "SceneObj", Name);
                using (var input = File.OpenRead(HeightFile))
                    if (TerrainPaintSaved.Read(input, referenceHeight).Fingerprint() != referenceHeight.Fingerprint())
                        throw new InvalidDataException("Brush reference not saved.");
                File.Copy(HeightFile, Path.Combine(root, "reference-terrain_ed.bin"));
                File.Copy(Path.Combine(sceneDir, "terrain.bin"), Path.Combine(root, "reference-terrain.bin"));
                File.Copy(Path.Combine(sceneDir, "scene.xscene"), Path.Combine(root, "reference-scene.xscene"));
                NativePaintSurface.ApplyHeights(scene, referenceHeight, originalHeight);
                heightStage++; next += 900; return false;
            }
            if (heightStage == 6)
            {
                CheckTerrain(scene, originalHeight, "restored");
                if (!MBTestRun.SaveScene()) throw new IOException("Native restored grid save failed.");
                heightStage++; next += 3000; return false;
            }
            if (heightStage == 7)
            {
                using (var input = File.OpenRead(HeightFile))
                    if (TerrainPaintSaved.Read(input, originalHeight).Fingerprint() != originalHeight.Fingerprint())
                        throw new InvalidDataException("Restored grid did not reach native file.");
                CopyHeightResults("restored");
                NativePaintSurface.ApplyHeights(scene, originalHeight, referenceHeight);
                heightStage++; next += 900; return false;
            }
            CheckTerrain(scene, referenceHeight, "replicated");
            return true;
        }
        private void CopyHeightResults(string prefix)
        {
            string sceneDir = Path.Combine(root, "Modules", "ForgeLinkTerrainTrial", "SceneObj", Name);
            File.Copy(HeightFile, Path.Combine(root, prefix + "-terrain_ed.bin"));
            File.Copy(Path.Combine(sceneDir, "terrain.bin"), Path.Combine(root, prefix + "-terrain.bin"));
            File.Copy(Path.Combine(sceneDir, "scene.xscene"), Path.Combine(root, prefix + "-scene.xscene"));
        }
        private void VerifySavedHeights(Scene scene, string module, bool reopened)
        {
            var actual = Heights(scene);
            using (var input = File.OpenRead(HeightFile))
            {
                string saved = TerrainPaintSaved.Read(input, actual).Fingerprint();
                if (saved != actual.Fingerprint()) throw new InvalidOperationException("Native height file differs from the live grid.");
            }
            if (!Finishing) originalHeight = actual;
            if (!Finishing && role == "probe") CopyHeightResults("initial");
            CheckTerrain(scene, Finishing ? referenceHeight : originalHeight, !Finishing ? "initial" : reopened ? "reopened" : "saved");
        }
    }
}
