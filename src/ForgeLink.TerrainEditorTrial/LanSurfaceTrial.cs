using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using MatrixFrame = TaleWorlds.Library.MatrixFrame;
using Vec2 = TaleWorlds.Library.Vec2;
using Vec3 = TaleWorlds.Library.Vec3;
using ForgeLink.Editor;
using ForgeLink.Protocol;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;
using Path = System.IO.Path;

namespace ForgeLink.TerrainEditorTrial
{
    // No shared marker directory: the only way a peer can advance this test
    // is for the real Session to deliver its brush stroke to the other editor.
    internal sealed partial class LanSurfaceTrial
    {
        private const BindingFlags Static = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;
        private const string Name = "forgelink_trial_scene";
        private readonly string root, role;
        private readonly Action<string> log;
        private readonly Assembly product;
        private readonly Type session;
        private readonly Stopwatch time = Stopwatch.StartNew();
        private TerrainEditContext context;
        private int phase, layer, lastRound = -1;
        private long next, finish, report;
        private string schema, expected;
        private TerrainPaintSnapshot initial;
        private byte[] flora;
        private LanSurfaceGuest nativeGuest;
        public bool Finishing { get; private set; }
        internal LanSurfaceTrial(string root, Action<string> log)
        {
            this.root = root; this.log = log;
            role = Environment.GetEnvironmentVariable("FORGELINK_TRIAL_PAIR_ROLE");
            heightProbe = File.Exists(Path.Combine(root, "height-sync-probe"));
            SteamRoom = File.Exists(Path.Combine(root, "steam-terrain-trial"));
            SteamCheck = File.Exists(Path.Combine(root, "steam-host-check"));
            navigationProbe = File.Exists(Path.Combine(root, "nav-sync-probe"));
            receiveOnly = File.Exists(Path.Combine(root, "height-receive-only"));
            if (SteamRoom && (role == "probe" || !heightProbe || receiveOnly || File.Exists(Path.Combine(root, "surface-file-guest")) ||
                !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOM_PORT")) ||
                !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FORGELINK_ROOM_KEY"))))
                throw new InvalidOperationException("Steam test cannot use a LAN harness.");
            if (receiveOnly && (!heightProbe || role != "owner")) throw new InvalidOperationException("Only the host may passively check heights.");
            if (role != "owner" && role != "guest" && role != "probe") throw new InvalidOperationException("Invalid LAN role.");
            product = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "ForgeTools.Editor");
            session = product.GetType("ForgeLink.Editor.Session", true);
            log("LAN role=" + role + " product=" + product.GetName().Version);
        }
        private object Call(string type, string method, params object[] args) =>
            product.GetType("ForgeLink.Editor." + type, true).GetMethod(method, Static).Invoke(null, args);
        private T Read<T>(string property) => (T)session.GetProperty(property, Static).GetValue(null);
        private void Guard(Scene scene)
        {
            string module = downloaded == null ? "ForgeLinkTerrainTrial" : "ForgeTools";
            string sceneName = downloaded ?? Name;
            if (!MBEditor.IsEditModeOn || scene == null || scene != MBEditor._editorScene || scene.Pointer == UIntPtr.Zero ||
                scene.GetName() != sceneName || (scene.GetModulePath() ?? "").Replace('\\', '/').TrimEnd('/') != "$BASE/Modules/" + module ||
                !string.Equals(Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Utilities.GetFullFilePathOfScene(sceneName))),
                    Path.Combine(root, "Modules", module, "SceneObj", sceneName, "scene.xscene"), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("LAN trial requires its generated scene in the isolated module.");
        }
        public bool Tick(Scene scene)
        {
            if (nativeGuest != null) { Guard(scene); nativeGuest.Tick(); }
            if (time.ElapsedMilliseconds < next) return false;
            next = time.ElapsedMilliseconds + 200;
            if (SteamRoom && phase >= 2)
            {
                scene = MBEditor._editorScene;
                if (!SteamTick(scene)) return false;
                if (SteamDone) return true;
            }
            Guard(scene);
            if (phase == 0)
            {
                if (scene.ContainsTerrain) throw new InvalidOperationException("Refusing to replace an existing terrain.");
                context = new TerrainEditContext(scene, 2, 2, 100f, 0f, 90f, 7, "desert_a");
                // Continuous seams and a nonzero height range after native save.
                for (int x = 0; x < 2; x++) for (int y = 0; y < 2; y++)
                {
                    var heights = new float[129 * 129];
                    for (int i = 0; i < heights.Length; i++)
                        heights[i] = 28f + (x * 128 + i / 129) * .01f + (y * 128 + i % 129) * .006f;
                    context.SetHeightData(x, y, heights);
                }
                context.FinalizeEditing();
                log("LAN generated 2x2 terrain"); next += 1200; phase = 1; return false;
            }
            if (phase == 1)
            {
                // This Kit saves a truncated FLR2 file on a fresh procedural
                // terrain without an initialized native flora renderer.
                var point = MatrixFrame.Identity;
                point.origin = new Vec3(8, 8, scene.GetTerrainHeight(new Vec2(8, 8)));
                context.AddPlacedFlora("flora_grass_b", ref point);
                context.FinalizeFlora();
                int count = NativePaintSurface.ReadLayerNames(scene).Length;
                var material = Call("NativeTerrainLayer", "AddEmpty", scene, "rock_cliff", count);
                Call("NativeTerrainBlend", "ApplyNewLayerDefaults", scene, count, material);
                layer = count + 1;
                log("LAN created layer " + layer); phase = 2; return true;
            }
            if (phase == 2)
            {
                if (role == "probe")
                {
                    if (navigationProbe) ProbeNavigation(scene);
                    Brush(scene, 0);
                    if (heightProbe) for (int stepIndex = 1; stepIndex < 4; stepIndex++) Brush(scene, stepIndex);
                    phase = 6; return false;
                }
                if (role == "guest" && File.Exists(Path.Combine(root, "surface-file-guest")))
                {
                    nativeGuest = new LanSurfaceGuest(root, log, heightProbe); phase = 3; return false;
                }
                var key = Environment.GetEnvironmentVariable("FORGELINK_ROOM_KEY");
                var token = role == "owner" ? Environment.GetEnvironmentVariable("FORGELINK_OWNER_TOKEN") : null;
                int port = int.Parse(Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOM_PORT"));
                if (string.IsNullOrEmpty(key) || (role == "owner" && string.IsNullOrEmpty(token))) throw new InvalidOperationException("No LAN test key.");
                Call("Session", "Connect", "127.0.0.1", port, key, Name, token);
                log("LAN connecting"); phase = 3; return false;
            }
            if (phase == 6)
            {
                if (heightProbe && !ProbeHeights(scene)) return false;
                var snapshot = NativePaintSurface.Capture(scene, schema);
                if (Count(snapshot, 0) == 0) throw new InvalidOperationException("Native brush left no paint.");
                expected = snapshot.Fingerprint(); Finishing = true; return true;
            }
            if (SteamRoom && finish > 0) return FinishSteamTrial(scene);
            if (finish > 0)
            {
                if (time.ElapsedMilliseconds < finish || (nativeGuest?.Busy ?? Read<bool>("PaintBusy"))) return false;
                var final = NativePaintSurface.Capture(scene, schema);
                if (Enumerable.Range(0, 4).Any(i => Count(final, i) == 0)) throw new InvalidOperationException("Paint disappeared before saving.");
                expected = final.Fingerprint(); log("LAN live=" + expected);
                if (heightProbe) CheckTerrain(scene, referenceHeight, "live");
                if (nativeGuest == null) Call("Session", "Stop", "End isolated LAN trial");
                else nativeGuest.Finish(expected, referenceHeight?.Fingerprint());
                Finishing = true; return true;
            }
            bool ready = nativeGuest?.Ready ?? Read<bool>("IsReady"), paint = nativeGuest?.Ready ?? Read<bool>("PaintReady");
            bool busy = nativeGuest?.Busy ?? Read<bool>("PaintBusy");
            bool heightReady = !heightProbe || (nativeGuest?.Ready ?? Read<bool>("HeightReady"));
            int round = nativeGuest?.Rounds ?? Read<int>("PaintCompletedRounds");
            if (round != lastRound || time.ElapsedMilliseconds >= report)
            {
                report = time.ElapsedMilliseconds + 5000; lastRound = round;
                log("LAN round=" + round + " ready=" + ready + " paint=" + paint + " busy=" + busy +
                    " heights=" + heightReady + " heightRound=" + (nativeGuest?.HeightRounds ?? Read<int>("HeightCompletedRounds")));
            }
            if (!ready || !paint || !heightReady || (busy && !receiveOnly)) return false;
            var now = NativePaintSurface.Capture(scene, schema);
            int[] samples = Enumerable.Range(0, 4).Select(i => Count(now, i)).ToArray();
            int step = Array.FindIndex(samples, value => value == 0);
            if (step < 0)
            {
                if (heightProbe && !ExchangeHeights(scene)) return false;
                log("LAN samples=" + string.Join(",", samples));
                finish = time.ElapsedMilliseconds + (role == "guest" ? 2200 : 4500);
            }
            else if (!busy && (step % 2 == 0) == (role == "guest"))
            {
                Brush(scene, step);
                if (Count(NativePaintSurface.Capture(scene, schema), step) == 0) throw new InvalidOperationException("Unexpected brush dimensions.");
            }
            return false;
        }
        private void Brush(Scene scene, int step)
        {
            Call("NativeTerrainMaterialBrush", "PaintNewLayer", scene, layer,
                40f + 100 * (step % 2), 40f + 100 * (step / 2), 6f + step, .65f);
            log("LAN brush=" + step + " t=" + time.ElapsedMilliseconds);
        }
        private int Count(TerrainPaintSnapshot snapshot, int step) =>
            snapshot.BorrowNode(step % 2, step / 2).CopyLayer(layer - 1).Count(v => v > 0f);
        public void VerifySaved(Scene scene, bool reopened = true)
        {
            Guard(scene);
            string module = Path.Combine(root, "Modules", "ForgeLinkTerrainTrial");
            using (var xml = File.OpenRead(Path.Combine(module, "SceneObj", Name, "scene.xscene"))) schema = TerrainPaintSchema.Fingerprint(xml);
            var savedFlora = File.ReadAllBytes(Path.Combine(module, "SceneObj", Name, "flora.bin"));
            if (savedFlora.Length < 12 || BitConverter.ToUInt32(savedFlora, 0) != 0x32524C46 ||
                BitConverter.ToInt32(savedFlora, 4) != savedFlora.Length - 8 || BitConverter.ToInt32(savedFlora, 8) < 1)
                throw new InvalidDataException("Native trial did not persist its sentinel plant, flora bytes=" + savedFlora.Length);
            if (flora != null && !flora.SequenceEqual(savedFlora)) throw new InvalidDataException("Terrain paint changed placed flora.");
            if (flora == null) { flora = savedFlora; log("LAN flora bytes=" + flora.Length); }
            var current = NativePaintSurface.Capture(scene, schema);
            if (Finishing && navigationProbe && (role == "probe" || SteamRoom))
                LogNavigation(scene, reopened ? "reopened" : "saved");
            if (heightProbe) VerifySavedHeights(scene, module, reopened);
            if (!Finishing)
            {
                initial = current;
                float[] scratch = null;
                var same = NativePaintSurface.CaptureAgainst(scene, schema, current, ref scratch);
                if (!ReferenceEquals(same, current)) throw new InvalidOperationException("Unchanged terrain allocated a new snapshot.");
                const int iterations = 12;
                var watch = Stopwatch.StartNew();
                for (int i = 0; i < iterations; i++)
                    if (TerrainPaintPatchSet.Difference(current, NativePaintSurface.Capture(scene, schema)).Count != 0)
                        throw new InvalidOperationException("Baseline changed during native test.");
                double full = watch.Elapsed.TotalMilliseconds;
                watch.Restart();
                for (int i = 0; i < iterations; i++)
                    if (TerrainPaintPatchSet.Difference(current, NativePaintSurface.CaptureAgainst(scene, schema, current, ref scratch)).Count != 0)
                        throw new InvalidOperationException("Incremental capture produced a phantom stroke.");
                log("LAN idle scan x" + iterations + " full_ms=" + full.ToString("F2") + " incremental_ms=" + watch.Elapsed.TotalMilliseconds.ToString("F2"));
            }
            else
            {
                float[] scratch = null;
                var delta = NativePaintSurface.CaptureAgainst(scene, schema, initial, ref scratch);
                if (current.Fingerprint() != delta.Fingerprint() || TerrainPaintPatchSet.Difference(initial, delta).Count != (role == "probe" && !heightProbe ? 1 : 4))
                    throw new InvalidOperationException("Incremental and full captures differ.");
            }
            TerrainPaintSnapshot saved;
            using (var stream = File.OpenRead(Path.Combine(module, "SceneEditData", Name, "terrain_ed.bin")))
                saved = TerrainPaintSaved.Read(stream, current);
            log("LAN " + (Finishing ? (reopened ? "reopened" : "saved") : "initial") + "=" + current.Fingerprint() + " file=" + saved.Fingerprint());
            if (current.Fingerprint() != saved.Fingerprint() || (Finishing && current.Fingerprint() != expected) ||
                (!Finishing && Enumerable.Range(0, 4).Any(i => Count(current, i) != 0)))
                throw new InvalidOperationException("LAN in-memory, saved and reloaded weights differ.");
            if (role == "probe" && (!Finishing || !reopened))
            {
                // Only this freshly generated two-layer terrain can seed a peer.
                string fixture = Path.Combine(root, "surface-fixture");
                if (!Finishing)
                {
                    if (Directory.Exists(fixture)) throw new IOException("Test fixture path already exists.");
                    Directory.CreateDirectory(fixture);
                    File.Copy(Path.Combine(module, "SceneObj", Name, "scene.xscene"), Path.Combine(fixture, "scene.xscene"));
                }
                File.Copy(Path.Combine(module, "SceneEditData", Name, "terrain_ed.bin"),
                    Path.Combine(fixture, Finishing ? "brush.bin" : "terrain_ed.bin"));
            }
        }
    }
}
