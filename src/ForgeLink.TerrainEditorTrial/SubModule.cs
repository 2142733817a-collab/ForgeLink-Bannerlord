using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using HarmonyLib;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.ScreenSystem;
using Path = System.IO.Path;

namespace ForgeLink.TerrainEditorTrial
{
    // Development-only, single-process experiment. The module and scene must
    // be fresh copies under a dedicated runtime; it refuses the normal game.
    public sealed class SubModule : MBSubModuleBase
    {
        private const string Module = "ForgeLinkTerrainTrial";
        private const string SceneName = "forgelink_trial_scene";
        private const string OtherSceneName = "forgelink_trial_reopen";
        private const string Marker = "forgelink_test_save_marker";
        private const string FreshSceneXml = "<?xml version=\"1.0\" encoding=\"utf-8\"?><scene name=\"forgelink_trial_scene\" version=\"2\"><terrain enabled=\"false\"/><entities /></scene>";
        private string root, log;
        private long waitUntil;
        private int stage;
        private bool enabled, paintTrial, applyTrial, twoWayTrial, fullCaptureTrial, multiNodeTrial;
        private float[] paintBefore, paintAfter, reverseAfter;
        private NativeTerrainTrial.FullCapture fullBefore, fullAfter;
        private string fullBeforeFingerprint, fullAfterFingerprint;
        private TrialRoomTransfer roomTransfer;
        private PairedTrialDriver pairedTrial;
        private PairedCoordinatorDriver pairedCoordinator;
        private PairedProductDriver pairedProduct;
        private PairedObjectDriver pairedObject;
        private PairedCloseDriver pairedClose;
        private object pairedSkippedReport;
        private EntityGuidProbe entityGuidProbe;
        private AiProductTrialDriver aiProductProbe;
        private AiBoxHandleTrialDriver aiBoxHandleProbe;
        private AiHeightTrialDriver aiHeightProbe;
        private AiSmoothTrialDriver aiSmoothProbe;
        private AiFlattenTrialDriver aiFlattenProbe;
        private AiPlacedFloraTrialDriver aiPlacedFloraProbe;
        private AiFreshTerrainTrialDriver aiFreshTerrainProbe;
        private LanSurfaceTrial lanSurface;
        private bool freshBlankScene;
        private float[] coordinatorExpected;
        private MultiNodeTrialDriver multiNodeDriver;
        private bool editorTickVerified;
        private string editorTickFailure;
        protected override void OnSubModuleLoad()
        {
            base.OnSubModuleLoad();
            string requested = Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOT");
            if (string.IsNullOrWhiteSpace(requested)) return;
            try
            {
                root = Path.GetFullPath(requested).TrimEnd(Path.DirectorySeparatorChar);
                string actualBin = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar);
                string expectedBin = Path.GetFullPath(Path.Combine(root, "bin", "Win64_Shipping_wEditor"));
                if (!string.Equals(actualBin, expectedBin, StringComparison.OrdinalIgnoreCase)) return;
                log = Path.Combine(root, "trial.log");
                VerifyIsolatedProfile();
                string moduleDir = Path.Combine(root, "Modules", Module);
                freshBlankScene = File.Exists(Path.Combine(root, "new-blank-scene"));
                string sceneDir = Path.Combine(moduleDir, "SceneObj", SceneName), dataDir = Path.Combine(moduleDir, "SceneEditData", SceneName);
                if (!freshBlankScene || !File.Exists(Path.Combine(root, "ai-fresh-terrain-probe")) ||
                    !Directory.Exists(sceneDir) || !Directory.Exists(dataDir) ||
                    (File.GetAttributes(sceneDir) & FileAttributes.ReparsePoint) != 0 || (File.GetAttributes(dataDir) & FileAttributes.ReparsePoint) != 0 ||
                    Directory.GetFiles(sceneDir).Length != 2 || !File.Exists(Path.Combine(sceneDir, "atmosphere.xml")) || Directory.GetFileSystemEntries(dataDir).Length != 0 ||
                    File.ReadAllText(Path.Combine(sceneDir, "scene.xscene")) != FreshSceneXml ||
                    (File.GetAttributes(moduleDir) & FileAttributes.ReparsePoint) != 0) return;
                TrialCrashPolicy.Ensure(); TrialCrashPolicy.Verify();
                enabled = true; Write("loaded; only a freshly generated empty test map and non-terrain startup previews are present");
                if (freshBlankScene || File.Exists(Path.Combine(root, "editor-tick-probe")) || File.Exists(Path.Combine(root, "ai-product-probe")) || File.Exists(Path.Combine(root, "ai-live-codex-probe")) || File.Exists(Path.Combine(root, "ai-assertion-probe")) || File.Exists(Path.Combine(root, "ai-dock-layout-probe")) || File.Exists(Path.Combine(root, "ai-box-handle-probe")) || File.Exists(Path.Combine(root, "ai-box-ui-probe")) || File.Exists(Path.Combine(root, "ai-height-probe")) || File.Exists(Path.Combine(root, "ai-smooth-probe")) || File.Exists(Path.Combine(root, "ai-flatten-probe")) || File.Exists(Path.Combine(root, "ai-placed-flora-probe")))
                    new Harmony("ForgeLink.TerrainEditorTrial").CreateClassProcessor(typeof(TrialEditorTick)).Patch();
                Pause(15000); // Let the initial screen and Qt finish startup.
            }
            catch (Exception ex) { if (log != null) try { Write("FAILED: isolated setup: " + ex); } catch { } enabled = false; }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHGetFolderPath(IntPtr owner, int folder, IntPtr token, uint flags, StringBuilder path);
        [DllImport("shell32.dll")]
        private static extern int SHGetKnownFolderPath(ref Guid folder, uint flags, IntPtr token, out IntPtr path);
        private void VerifyIsolatedProfile()
        {
            string profile = Environment.GetEnvironmentVariable("FORGELINK_TRIAL_PROFILE");
            string expected = Path.GetFullPath(Path.Combine(root, "profile")).TrimEnd(Path.DirectorySeparatorChar);
            if (string.IsNullOrEmpty(profile) || !string.Equals(Path.GetFullPath(profile).TrimEnd(Path.DirectorySeparatorChar), expected, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Environment.GetEnvironmentVariable("USERPROFILE"), expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("An isolated trial profile is required.");
            string documents = Path.Combine(expected, "Documents");
            var legacy = new StringBuilder(32768);
            if (SHGetFolderPath(IntPtr.Zero, 5, IntPtr.Zero, 0, legacy) != 0)
                throw new InvalidOperationException("Could not resolve the native Documents folder.");
            var id = new Guid("FDD39AD0-238F-46AF-ADB4-6C85480369C7");
            IntPtr native;
            if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out native) != 0 || native == IntPtr.Zero)
                throw new InvalidOperationException("Could not resolve the native known Documents folder.");
            string known;
            try { known = Marshal.PtrToStringUni(native); }
            finally { Marshal.FreeCoTaskMem(native); }
            foreach (string actual in new[] { Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), legacy.ToString(), known })
                if (!string.Equals(Path.GetFullPath(actual).TrimEnd(Path.DirectorySeparatorChar), documents, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The editor resolved the user's Documents instead of the isolated profile.");
            Write("verified isolated Documents through .NET and both native Windows folder APIs");
        }
        protected override void OnApplicationTick(float dt)
        {
            base.OnApplicationTick(dt);
            if (!enabled) return;
            try { TrialCrashPolicy.Ensure(); }
            catch (Exception ex) { Write("FAILED: isolated crash policy: " + ex.Message); enabled = false; Utilities.QuitGame(); return; }
            if (Stopwatch.GetTimestamp() < waitUntil) return;
            try { Advance(); }
            catch (Exception ex) { roomTransfer?.Dispose(); roomTransfer = null; pairedTrial?.Dispose(); pairedTrial = null; pairedCoordinator?.Dispose(); pairedCoordinator = null; pairedProduct?.Dispose(); pairedProduct = null; pairedObject?.Dispose(); pairedObject = null; pairedClose?.Dispose(); pairedClose = null; Write("FAILED: " + ex); enabled = false; Utilities.QuitGame(); }
        }
        private void Advance()
        {
            if (stage == 0)
            {
                if (!Utilities.EditModeEnabled) throw new InvalidOperationException("Editor support is unavailable.");
                if (!MBEditor.IsEditModeOn)
                {
                    if (ScreenManager.TopScreen == null) { Pause(500); return; }
                    Write("entering editor from initialized screen");
                    MBInitialScreenBase.OnEditModeEnterPress();
                }
                Write("requested editor mode"); stage = 1; Pause(1000); return;
            }
            if (stage == 1)
            {
                if (!MBEditor.IsEditModeOn) { Pause(500); return; }
                var current = MBEditor._editorScene;
                if (current != null && current.Pointer != UIntPtr.Zero && current.GetName() != "__default_new_editor_scene_")
                    throw new InvalidOperationException("An unexpected scene is open.");
                if (freshBlankScene)
                {
                    if (current == null || current.Pointer == UIntPtr.Zero) { Pause(500); return; }
                    Utilities.PairSceneNameToModuleName(SceneName, Module);
                    if (!MBTestRun.OpenScene(SceneName)) throw new InvalidOperationException("Could not open the newly generated empty test map.");
                    Write("requested only the newly generated empty test map");
                    stage = 215; Pause(1000); return;
                }
                if (File.Exists(Path.Combine(root, "resource-paired-trial")) &&
                    Environment.GetEnvironmentVariable("FORGELINK_TRIAL_PAIR_ROLE") == "guest")
                    pairedSkippedReport = ResourceProbe.PrepareSkippedOriginal(root, Write);
                if (!MBTestRun.OpenScene(SceneName)) throw new InvalidOperationException("The editor refused to open the copied scene.");
                Write("requested copied scene"); stage = 2; Pause(1000); return;
            }
            if (stage == 2)
            {
                var scene = TrialScene();
                if (scene == null) { Pause(500); return; }
                if (File.Exists(Path.Combine(root, "ai-baseline-probe")))
                {
                    Write("baseline scene opened; no AI dock or object operations requested"); stage = 120; Pause(20000); return;
                }
                if (File.Exists(Path.Combine(root, "ai-dock-layout-probe")))
                {
                    var driver = new AiDockLayoutTrialDriver(Write);
                    TrialEditorTick.Probe = () =>
                    {
                        try { if (driver.Tick()) { TrialEditorTick.Probe = null; editorTickVerified = true; } }
                        catch (Exception ex) { TrialEditorTick.Probe = null; editorTickFailure = ex.ToString(); }
                    };
                    stage = 140; Pause(250); return;
                }
                if (File.Exists(Path.Combine(root, "ai-box-handle-probe")))
                {
                    aiBoxHandleProbe = new AiBoxHandleTrialDriver(root, Write);
                    TrialEditorTick.Probe = () =>
                    {
                        try { if (aiBoxHandleProbe.Tick(TrialScene())) { TrialEditorTick.Probe = null; editorTickVerified = true; } }
                        catch (Exception ex) { TrialEditorTick.Probe = null; editorTickFailure = ex.ToString(); }
                    };
                    stage = 150; Pause(250); return;
                }
                if (File.Exists(Path.Combine(root, "ai-box-ui-probe")))
                {
                    var driver = new AiBoxUiTrialDriver(Write);
                    TrialEditorTick.Probe = () =>
                    {
                        try { if (driver.Tick(TrialScene())) { TrialEditorTick.Probe = null; editorTickVerified = true; } }
                        catch (Exception ex) { TrialEditorTick.Probe = null; editorTickFailure = ex.ToString(); }
                    };
                    stage = 160; Pause(250); return;
                }
                if (File.Exists(Path.Combine(root, "ai-placed-flora-probe")))
                {
                    aiPlacedFloraProbe = new AiPlacedFloraTrialDriver(root, Write);
                    TrialEditorTick.Probe = () =>
                    {
                        try { if (aiPlacedFloraProbe.Tick(TrialScene())) { TrialEditorTick.Probe = null; editorTickVerified = true; } }
                        catch (Exception ex) { TrialEditorTick.Probe = null; editorTickFailure = ex.ToString(); }
                    };
                    stage = 200; Pause(250); return;
                }
                if (File.Exists(Path.Combine(root, "ai-flatten-probe")))
                {
                    aiFlattenProbe = new AiFlattenTrialDriver(Write);
                    TrialEditorTick.Probe = () =>
                    {
                        try { if (aiFlattenProbe.Tick(TrialScene())) { TrialEditorTick.Probe = null; editorTickVerified = true; } }
                        catch (Exception ex) { TrialEditorTick.Probe = null; editorTickFailure = ex.ToString(); }
                    };
                    stage = 190; Pause(250); return;
                }
                if (File.Exists(Path.Combine(root, "ai-smooth-probe")))
                {
                    aiSmoothProbe = new AiSmoothTrialDriver(Write);
                    TrialEditorTick.Probe = () =>
                    {
                        try { if (aiSmoothProbe.Tick(TrialScene())) { TrialEditorTick.Probe = null; editorTickVerified = true; } }
                        catch (Exception ex) { TrialEditorTick.Probe = null; editorTickFailure = ex.ToString(); }
                    };
                    stage = 180; Pause(250); return;
                }
                if (File.Exists(Path.Combine(root, "ai-height-probe")))
                {
                    aiHeightProbe = new AiHeightTrialDriver(Write);
                    TrialEditorTick.Probe = () =>
                    {
                        try { if (aiHeightProbe.Tick(TrialScene())) { TrialEditorTick.Probe = null; editorTickVerified = true; } }
                        catch (Exception ex) { TrialEditorTick.Probe = null; editorTickFailure = ex.ToString(); }
                    };
                    stage = 170; Pause(250); return;
                }
                if (File.Exists(Path.Combine(root, "ai-assertion-probe")))
                {
                    var driver = new AiAssertionTrialDriver(root, Write);
                    TrialEditorTick.Probe = () =>
                    {
                        try { if (driver.Tick(TrialScene())) { TrialEditorTick.Probe = null; editorTickVerified = true; } }
                        catch (Exception ex) { TrialEditorTick.Probe = null; editorTickFailure = ex.ToString(); }
                    };
                    stage = 130; Pause(250); return;
                }
                if (File.Exists(Path.Combine(root, "ai-live-codex-probe")))
                {
                    var driver = new AiLiveCodexTrialDriver(root, Write);
                    Action cycle = null;
                    cycle = () =>
                    {
                        try { if (driver.Tick(TrialScene())) { TrialEditorTick.Probe = null; editorTickVerified = true; } }
                        catch (Exception ex) { TrialEditorTick.Probe = null; editorTickFailure = ex.ToString(); }
                    };
                    TrialEditorTick.Probe = cycle; stage = 110; Pause(250); return;
                }
                if (File.Exists(Path.Combine(root, "ai-product-probe")))
                {
                    aiProductProbe = new AiProductTrialDriver(root, Write);
                    TrialEditorTick.Probe = () =>
                    {
                        TrialEditorTick.Probe = null;
                        try { aiProductProbe.Run(TrialScene()); editorTickVerified = true; }
                        catch (Exception ex) { editorTickFailure = ex.ToString(); }
                    };
                    stage = 100; Pause(250); return;
                }
                if (File.Exists(Path.Combine(root, "resource-probe")))
                {
                    ResourceProbe.Run(scene, root, Write);
                    Write("PASS: real editor resource checks and downloaded-copy filtering");
                    enabled = false; Utilities.QuitGame(); return;
                }
                if (File.Exists(Path.Combine(root, "entity-guid-probe")))
                {
                    entityGuidProbe = new EntityGuidProbe(scene);
                    if (!MBTestRun.OpenScene(OtherSceneName)) throw new InvalidOperationException("Could not open the second copied scene for the GUID probe.");
                    Write("entity GUID probe captured first scene and requested the second copy"); stage = 70; Pause(1000); return;
                }
                if (File.Exists(Path.Combine(root, "native-probe")))
                {
                    NativeTerrainTrial.Inspect(scene, Write);
                    Write("native profile inspection completed without modifying the scene");
                    enabled = false; Utilities.QuitGame(); return;
                }
                if (File.Exists(Path.Combine(root, "layer-schema-probe")))
                {
                    string sceneFile = Path.Combine(root, "Modules", Module, "SceneObj", SceneName, "scene.xscene");
                    string[] saved; using (var file = File.OpenRead(sceneFile)) saved = ForgeLink.Protocol.TerrainPaintSchema.LayerNames(file);
                    var live = ForgeLink.Editor.NativePaintSurface.ReadLayerNames(scene);
                    Write("saved ordered layer names: " + string.Join(" | ", saved));
                    Write("live ordered layer names: " + string.Join(" | ", live));
                    if (!saved.SequenceEqual(live, StringComparer.Ordinal)) throw new InvalidOperationException("Live and saved layer names differ.");
                    Write("PASS: read-only live layer identifiers match the copied scene");
                    enabled = false; Utilities.QuitGame(); return;
                }
                if (File.Exists(Path.Combine(root, "saved-live-comparison-probe")))
                {
                    var captured = NativeTerrainTrial.CaptureAllTestLayers(scene, Write);
                    var liveSnapshot = captured.ToSnapshot();
                    string terrainFile = Path.Combine(root, "Modules", Module, "SceneEditData", SceneName, "terrain_ed.bin");
                    using (var terrain = File.OpenRead(terrainFile))
                        if (ForgeLink.Protocol.TerrainPaintSaved.Read(terrain, liveSnapshot).Fingerprint() != liveSnapshot.Fingerprint())
                            throw new InvalidOperationException("Saved-terrain reader differs from the live editor snapshot.");
                    Write("PASS: .NET Framework saved-terrain reader matches live editor snapshot");
                    string dump = Path.Combine(root, "live-layer-weights.bin");
                    using (var stream = new FileStream(dump, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    using (var writer = new System.IO.BinaryWriter(stream))
                    {
                        writer.Write(0x31565046); writer.Write(captured.NodesX); writer.Write(captured.NodesY);
                        writer.Write(captured.NodeSize); writer.Write(captured.LayerCount); writer.Write(captured.Layers.Count);
                        foreach (var layer in captured.Layers)
                        {
                            writer.Write(layer.X); writer.Write(layer.Y); writer.Write(layer.Slot); writer.Write(layer.Width); writer.Write(layer.Height);
                            var bytes = new byte[checked(layer.Values.Length * sizeof(float))];
                            Buffer.BlockCopy(layer.Values, 0, bytes, 0, bytes.Length); writer.Write(bytes);
                        }
                    }
                    Write("PASS: live layer dump created inside isolated trial for saved-file comparison");
                    enabled = false; Utilities.QuitGame(); return;
                }
                if (File.Exists(Path.Combine(root, "editor-tick-probe")))
                {
                    TrialEditorTick.Probe = () =>
                    {
                        TrialEditorTick.Probe = null;
                        try
                        {
                            var active = TrialScene() ?? throw new InvalidOperationException("Copied scene is not active during editor tick.");
                            NativeTerrainTrial.CaptureTestLayer(active, Write); editorTickVerified = true;
                        }
                        catch (Exception ex) { editorTickFailure = ex.ToString(); }
                    };
                    Write("armed editor presentation tick thread probe"); stage = 50; Pause(250); return;
                }
                if (File.Exists(Path.Combine(root, "paint-paired-trial")))
                {
                    pairedTrial = new PairedTrialDriver(scene, root, Write);
                    stage = 30; Pause(250); return;
                }
                if (File.Exists(Path.Combine(root, "paint-coordinator-paired-trial")))
                {
                    pairedCoordinator = new PairedCoordinatorDriver(scene, root, TrialScene, Write);
                    stage = 44; Pause(250); return;
                }
                if (File.Exists(Path.Combine(root, "close-paired-trial")))
                {
                    pairedClose = new PairedCloseDriver(scene, root, Write);
                    stage = 90; Pause(25); return;
                }
                if (File.Exists(Path.Combine(root, "object-paired-trial")))
                {
                    pairedObject = new PairedObjectDriver(scene, root, Write, pairedSkippedReport);
                    stage = 80; Pause(25); return;
                }
                if (File.Exists(Path.Combine(root, "paint-product-paired-trial")))
                {
                    pairedProduct = new PairedProductDriver(scene, root, Write);
                    stage = 60; Pause(25); return;
                }
                twoWayTrial = File.Exists(Path.Combine(root, "paint-two-way-trial"));
                fullCaptureTrial = File.Exists(Path.Combine(root, "paint-full-capture-trial"));
                multiNodeTrial = File.Exists(Path.Combine(root, "paint-multi-node-trial"));
                applyTrial = twoWayTrial || File.Exists(Path.Combine(root, "paint-apply-trial"));
                paintTrial = applyTrial || File.Exists(Path.Combine(root, "paint-trial"));
                if ((fullCaptureTrial ? 1 : 0) + (multiNodeTrial ? 1 : 0) + (paintTrial ? 1 : 0) > 1)
                    throw new InvalidOperationException("Choose only one isolated paint trial mode.");
                if (multiNodeTrial && (!File.Exists(Path.Combine(root, "paint-direct-refresh-trial")) ||
                    string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOM_PORT"))))
                    throw new InvalidOperationException("Multi-node trial requires direct-refresh mode and its isolated room.");
                if (fullCaptureTrial || multiNodeTrial)
                {
                    fullBefore = NativeTerrainTrial.CaptureAllTestLayers(scene, Write);
                    if (multiNodeTrial)
                    {
                        NativeTerrainTrial.PaintAt(scene, 50, 50, 2, Write);
                        NativeTerrainTrial.PaintAt(scene, 350, 250, 4, Write);
                    }
                    else NativeTerrainTrial.PaintOne(scene, Write);
                }
                if (paintTrial)
                {
                    paintBefore = NativeTerrainTrial.CaptureTestLayer(scene, Write);
                    NativeTerrainTrial.PaintOne(scene, Write);
                }
                var marker = GameEntity.CreateEmpty(scene, true, false, false);
                if (marker == null || marker.Pointer == UIntPtr.Zero) throw new InvalidOperationException("Could not create a test entity.");
                marker.Name = Marker;
                marker.AddTag(Marker);
                MBEditor.UpdateSceneTree(true);
                Write("created a marker entity only in the copied scene");
                stage = 3; Pause(1500); return;
            }
            if (stage == 70)
            {
                var other = MBEditor._editorScene;
                if (other == null || other.Pointer == UIntPtr.Zero || other.GetName() != OtherSceneName) { Pause(500); return; }
                entityGuidProbe.Compare(other, Write);
                Write("PASS: read-only existing-entity GUID probe completed");
                enabled = false; Utilities.QuitGame(); return;
            }
            if (stage == 3)
            {
                var scene = TrialScene() ?? throw new InvalidOperationException("Copied scene is no longer active.");
                if (!ContainsMarker(scene)) throw new InvalidOperationException("Test entity was not found before save.");
                if (fullCaptureTrial || multiNodeTrial)
                {
                    fullAfter = NativeTerrainTrial.CaptureAllTestLayers(scene, Write);
                    int changedNodes; long changed = fullBefore.CountDifferences(fullAfter, out changedNodes);
                    Write("full unsaved capture changed nodes=" + changedNodes + "; layer samples=" + changed);
                    if (changed == 0 || (multiNodeTrial && changedNodes < 2)) throw new InvalidOperationException("Full capture did not detect the expected test brushes.");
                    var hashTimer = Stopwatch.StartNew();
                    fullBeforeFingerprint = fullBefore.ToSnapshot().Fingerprint();
                    fullAfterFingerprint = fullAfter.ToSnapshot().Fingerprint();
                    hashTimer.Stop(); Write("full snapshot fingerprints calculated in " + hashTimer.ElapsedMilliseconds + "ms");
                    if (fullBeforeFingerprint == fullAfterFingerprint) throw new InvalidOperationException("Full snapshot fingerprint missed the test brush.");
                }
                if (paintTrial)
                {
                    paintAfter = NativeTerrainTrial.CaptureTestLayer(scene, Write);
                    int changed = CountChanged(paintBefore, paintAfter);
                    Write("live unsaved layer samples changed: " + changed);
                    if (changed == 0) throw new InvalidOperationException("The selected live layer did not change; nothing was saved.");
                }
                if (!MBTestRun.SaveScene()) throw new InvalidOperationException("The editor refused the save request.");
                Write("save requested"); stage = 4; Pause(8000); return;
            }
            if (stage == 4)
            {
                if (TrialScene() == null) throw new InvalidOperationException("Copied scene is no longer active.");
                if (!MBTestRun.OpenScene(OtherSceneName)) throw new InvalidOperationException("The editor refused to open the other copied scene.");
                Write("switch to second copied scene requested"); stage = 5; Pause(3000); return;
            }
            if (stage == 5)
            {
                var secondScene = SceneNamed(OtherSceneName);
                if (secondScene == null) { Pause(500); return; }
                if (multiNodeTrial)
                {
                    var current = NativeTerrainTrial.CaptureAllTestLayers(secondScene, Write);
                    if (current.ToSnapshot().Fingerprint() != fullBeforeFingerprint) throw new InvalidOperationException("Multi-node target baseline differs.");
                    multiNodeDriver = new MultiNodeTrialDriver(fullBefore.ToSnapshot(), fullAfter.ToSnapshot(), Write);
                    stage = 40; Pause(250); return;
                }
                if (applyTrial)
                {
                    roomTransfer = NativeTerrainTrial.ApplyToCopiedScene(secondScene, OtherSceneName, paintBefore, paintAfter, Write);
                    stage = 10; Pause(2000); return;
                }
                if (!MBTestRun.OpenScene(SceneName)) throw new InvalidOperationException("The editor refused to reopen the copied scene.");
                Write("reopen requested"); stage = 6; Pause(3000); return;
            }
            if (stage == 6)
            {
                var scene = TrialScene();
                if (scene == null) { Pause(500); return; }
                if (!ContainsMarker(scene)) throw new InvalidOperationException("The editor did not persist the test entity.");
                if (fullCaptureTrial)
                {
                    var reopened = NativeTerrainTrial.CaptureAllTestLayers(scene, Write);
                    int changedNodes; long changed = fullAfter.CountDifferences(reopened, out changedNodes);
                    Write("full capture after reopen differs: nodes=" + changedNodes + "; layer samples=" + changed);
                    if (changed != 0 || reopened.ToSnapshot().Fingerprint() != fullAfterFingerprint)
                        throw new InvalidOperationException("Reopened full terrain capture does not match the unsaved state.");
                    Write("full-layer capture trial finished; concurrent real editing remains unverified");
                    enabled = false; Utilities.QuitGame(); return;
                }
                if (paintTrial)
                {
                    float[] reopened = NativeTerrainTrial.CaptureTestLayer(scene, Write);
                    int different = CountChanged(paintAfter, reopened);
                    Write("layer sample differences after reopen: " + different);
                    if (different != 0) throw new InvalidOperationException("The reopened layer differs from the saved live state.");
                    if (!MBTestRun.SaveScene()) throw new InvalidOperationException("The editor refused the post-reopen save.");
                    Write("post-reopen save requested"); stage = 7; Pause(8000); return;
                }
                Write("PASS: native save persisted an entity after reopening the copied test scene; terrain synchronization remains unverified.");
                enabled = false; Utilities.QuitGame();
            }
            if (stage == 7)
            {
                if (TrialScene() == null) throw new InvalidOperationException("Copied scene changed after reopening.");
                if (applyTrial)
                {
                    if (!MBTestRun.OpenScene(OtherSceneName)) throw new InvalidOperationException("The editor refused to reopen the second copied scene.");
                    Write("second copied scene reopen requested"); stage = 12; Pause(3000); return;
                }
                Write("paint trial finished; saved terrain must be compared independently");
                enabled = false; Utilities.QuitGame();
            }
            if (stage == 10)
            {
                var scene = SceneNamed(OtherSceneName) ?? throw new InvalidOperationException("Second copied scene is no longer active.");
                float[] received = NativeTerrainTrial.CaptureTestLayer(scene, Write);
                int different = CountChanged(paintAfter, received);
                Write("second copied scene differs from source by " + different + " live samples");
                if (different != 0) throw new InvalidOperationException("Applying the test samples did not reproduce the source.");
                if (roomTransfer != null)
                {
                    roomTransfer.ConfirmApplied(); roomTransfer.Dispose(); roomTransfer = null;
                    Write("real loopback room confirmed the editor apply");
                }
                if (twoWayTrial)
                {
                    NativeTerrainTrial.EraseOne(scene, Write);
                    Write("second copied scene performed a new erase stroke"); stage = 20; Pause(2000); return;
                }
                if (!MBTestRun.SaveScene()) throw new InvalidOperationException("The editor refused to save the second copied scene.");
                Write("second copied scene save requested"); stage = 11; Pause(8000); return;
            }
            if (stage == 11)
            {
                if (SceneNamed(OtherSceneName) == null) throw new InvalidOperationException("Second copied scene changed before reopening source.");
                if (!MBTestRun.OpenScene(SceneName)) throw new InvalidOperationException("The editor refused to reopen the source copied scene.");
                Write("source copied scene reopen requested"); stage = 6; Pause(3000); return;
            }
            if (stage == 12)
            {
                var scene = SceneNamed(OtherSceneName);
                if (scene == null) { Pause(500); return; }
                float[] reopened = NativeTerrainTrial.CaptureTestLayer(scene, Write);
                int different = CountChanged(paintAfter, reopened);
                Write("second scene after reopen differs from source by " + different + " live samples");
                if (different != 0) throw new InvalidOperationException("The applied test layer did not survive reopening.");
                Write("paint apply trial finished; complete saved terrain must be compared independently");
                enabled = false; Utilities.QuitGame();
            }
            if (stage == 20)
            {
                var scene = SceneNamed(OtherSceneName) ?? throw new InvalidOperationException("Second copied scene is no longer active.");
                reverseAfter = NativeTerrainTrial.CaptureTestLayer(scene, Write);
                int changed = CountChanged(paintAfter, reverseAfter);
                Write("reverse-direction source changed samples: " + changed);
                if (changed == 0) throw new InvalidOperationException("The reverse test stroke did not change the test layer.");
                if (!MBTestRun.SaveScene()) throw new InvalidOperationException("The editor refused to save the reverse source scene.");
                Write("reverse source copied scene save requested"); stage = 21; Pause(8000); return;
            }
            if (stage == 21)
            {
                if (SceneNamed(OtherSceneName) == null) throw new InvalidOperationException("Reverse source scene changed unexpectedly.");
                if (!MBTestRun.OpenScene(SceneName)) throw new InvalidOperationException("The editor refused to reopen the reverse target.");
                Write("reverse target copied scene open requested"); stage = 22; Pause(3000); return;
            }
            if (stage == 22)
            {
                var scene = TrialScene(); if (scene == null) { Pause(500); return; }
                roomTransfer = NativeTerrainTrial.ApplyToCopiedScene(scene, SceneName, paintAfter, reverseAfter, Write);
                stage = 23; Pause(2000); return;
            }
            if (stage == 23)
            {
                var scene = TrialScene() ?? throw new InvalidOperationException("Reverse target scene is no longer active.");
                int different = CountChanged(reverseAfter, NativeTerrainTrial.CaptureTestLayer(scene, Write));
                Write("reverse target differs from source by " + different + " live samples");
                if (different != 0) throw new InvalidOperationException("Reverse target samples do not match.");
                if (roomTransfer != null)
                {
                    roomTransfer.ConfirmApplied(); roomTransfer.Dispose(); roomTransfer = null;
                    Write("real loopback room confirmed the reverse editor apply");
                }
                if (!MBTestRun.SaveScene()) throw new InvalidOperationException("The editor refused to save the reverse target scene.");
                Write("reverse target copied scene save requested"); stage = 24; Pause(8000); return;
            }
            if (stage == 24)
            {
                if (TrialScene() == null) throw new InvalidOperationException("Reverse target scene changed unexpectedly.");
                if (!MBTestRun.OpenScene(OtherSceneName)) throw new InvalidOperationException("The editor refused to reopen the reverse source.");
                Write("reverse source scene reopen requested"); stage = 25; Pause(3000); return;
            }
            if (stage == 25)
            {
                var scene = SceneNamed(OtherSceneName); if (scene == null) { Pause(500); return; }
                int different = CountChanged(reverseAfter, NativeTerrainTrial.CaptureTestLayer(scene, Write));
                Write("reverse source after reopen differs by " + different + " samples");
                if (different != 0) throw new InvalidOperationException("The reverse source did not survive reopening.");
                if (!MBTestRun.OpenScene(SceneName)) throw new InvalidOperationException("The editor refused to reopen the reverse target.");
                Write("reverse target scene reopen requested"); stage = 26; Pause(3000); return;
            }
            if (stage == 26)
            {
                var scene = TrialScene(); if (scene == null) { Pause(500); return; }
                int different = CountChanged(reverseAfter, NativeTerrainTrial.CaptureTestLayer(scene, Write));
                Write("reverse target after reopen differs by " + different + " samples");
                if (different != 0) throw new InvalidOperationException("The reverse target did not survive reopening.");
                Write("two-way copied-scene trial finished; compare saved terrain independently");
                enabled = false; Utilities.QuitGame();
            }
            if (stage == 30)
            {
                var scene = TrialScene(); if (scene == null) throw new InvalidOperationException("Paired trial scene changed unexpectedly.");
                if (!pairedTrial.Tick(scene)) { Pause(250); return; }
                if (!MBTestRun.SaveScene()) throw new InvalidOperationException("The editor refused to save the paired test scene.");
                Write("paired test completed both unsaved transfers; copied scene save requested"); stage = 31; Pause(8000); return;
            }
            if (stage == 31)
            {
                if (TrialScene() == null) throw new InvalidOperationException("Paired test scene changed before reopening.");
                if (!MBTestRun.OpenScene(OtherSceneName)) throw new InvalidOperationException("The editor refused to open the paired verification scene.");
                Write("paired verification scene open requested"); stage = 32; Pause(3000); return;
            }
            if (stage == 32)
            {
                if (SceneNamed(OtherSceneName) == null) { Pause(500); return; }
                if (!MBTestRun.OpenScene(SceneName)) throw new InvalidOperationException("The editor refused to reopen the paired test scene.");
                Write("paired test scene reopen requested"); stage = 33; Pause(3000); return;
            }
            if (stage == 33)
            {
                var scene = TrialScene(); if (scene == null) { Pause(500); return; }
                int different = CountChanged(pairedTrial.Expected, NativeTerrainTrial.CaptureTestLayer(scene, Write));
                Write("paired scene after reopen differs by " + different + " samples");
                if (different != 0) throw new InvalidOperationException("Paired test samples did not survive reopening.");
                pairedTrial.Dispose(); pairedTrial = null;
                Write("paired editor trial finished; compare saved terrain independently");
                enabled = false; Utilities.QuitGame();
            }
            if (stage == 40)
            {
                var scene = SceneNamed(OtherSceneName) ?? throw new InvalidOperationException("Multi-node target scene changed unexpectedly.");
                if (!multiNodeDriver.Tick(scene)) { Pause(500); return; }
                if (multiNodeDriver.AppliedNodes < 2) throw new InvalidOperationException("Multi-node trial did not apply both nodes.");
                var current = NativeTerrainTrial.CaptureAllTestLayers(scene, Write);
                int changedNodes; long changed = fullAfter.CountDifferences(current, out changedNodes);
                Write("multi-node target differs after apply: nodes=" + changedNodes + "; samples=" + changed);
                if (changed != 0 || current.ToSnapshot().Fingerprint() != fullAfterFingerprint)
                    throw new InvalidOperationException("Multi-node target does not match source.");
                if (!MBTestRun.SaveScene()) throw new InvalidOperationException("The editor refused to save the multi-node target.");
                Write("multi-node target copied scene save requested"); stage = 41; Pause(8000); return;
            }
            if (stage == 41)
            {
                if (SceneNamed(OtherSceneName) == null) throw new InvalidOperationException("Multi-node target scene changed unexpectedly.");
                if (!MBTestRun.OpenScene(SceneName)) throw new InvalidOperationException("The editor refused to reopen the multi-node source.");
                Write("multi-node source reopen requested"); stage = 42; Pause(3000); return;
            }
            if (stage == 42)
            {
                var scene = TrialScene(); if (scene == null) { Pause(500); return; }
                var current = NativeTerrainTrial.CaptureAllTestLayers(scene, Write);
                int changedNodes; long changed = fullAfter.CountDifferences(current, out changedNodes);
                Write("multi-node source after reopen differs: nodes=" + changedNodes + "; samples=" + changed);
                if (changed != 0 || current.ToSnapshot().Fingerprint() != fullAfterFingerprint)
                    throw new InvalidOperationException("Multi-node source did not survive reopening.");
                if (!MBTestRun.OpenScene(OtherSceneName)) throw new InvalidOperationException("The editor refused to reopen the multi-node target.");
                Write("multi-node target reopen requested"); stage = 43; Pause(3000); return;
            }
            if (stage == 43)
            {
                var scene = SceneNamed(OtherSceneName); if (scene == null) { Pause(500); return; }
                var current = NativeTerrainTrial.CaptureAllTestLayers(scene, Write);
                int changedNodes; long changed = fullAfter.CountDifferences(current, out changedNodes);
                Write("multi-node target after reopen differs: nodes=" + changedNodes + "; samples=" + changed);
                if (changed != 0 || current.ToSnapshot().Fingerprint() != fullAfterFingerprint)
                    throw new InvalidOperationException("Multi-node target did not survive reopening.");
                Write("multi-node trial finished; compare saved terrain independently"); enabled = false; Utilities.QuitGame();
            }
            if (stage == 44)
            {
                var scene = TrialScene() ?? throw new InvalidOperationException("Coordinator trial scene changed unexpectedly.");
                // Poll at an ordinary editor-like cadence. A 250 ms test loop
                // adds artificial delay to every acknowledged network chunk.
                if (!pairedCoordinator.Tick(scene)) { Pause(25); return; }
                coordinatorExpected = pairedCoordinator.Expected; pairedCoordinator.Dispose(); pairedCoordinator = null;
                if (!MBTestRun.SaveScene()) throw new InvalidOperationException("The editor refused to save the coordinator test scene.");
                Write("coordinator test completed both unsaved rounds; copied scene save requested"); stage = 45; Pause(8000); return;
            }
            if (stage == 45)
            {
                if (TrialScene() == null) throw new InvalidOperationException("Coordinator test scene changed unexpectedly.");
                if (!MBTestRun.OpenScene(OtherSceneName)) throw new InvalidOperationException("The editor refused to open the coordinator verification scene.");
                Write("coordinator verification scene open requested"); stage = 46; Pause(3000); return;
            }
            if (stage == 46)
            {
                if (SceneNamed(OtherSceneName) == null) { Pause(500); return; }
                if (!MBTestRun.OpenScene(SceneName)) throw new InvalidOperationException("The editor refused to reopen the coordinator test scene.");
                Write("coordinator test scene reopen requested"); stage = 47; Pause(3000); return;
            }
            if (stage == 47)
            {
                var scene = TrialScene(); if (scene == null) { Pause(500); return; }
                int different = CountChanged(coordinatorExpected, NativeTerrainTrial.CaptureTestLayer(scene, Write));
                Write("coordinator scene after reopen differs by " + different + " samples");
                if (different != 0) throw new InvalidOperationException("Coordinator test samples did not survive reopening.");
                Write("paired coordinator editor trial finished; compare saved terrain independently");
                enabled = false; Utilities.QuitGame();
            }
            if (stage == 50)
            {
                if (editorTickFailure != null) throw new InvalidOperationException("Editor tick thread probe failed: " + editorTickFailure);
                if (!editorTickVerified) { Pause(250); return; }
                Write("editor presentation tick passed native scene and Qt-thread checks");
                enabled = false; Utilities.QuitGame();
            }
            if (stage == 60)
            {
                var scene = TrialScene() ?? throw new InvalidOperationException("Product trial scene changed unexpectedly.");
                if (!pairedProduct.Tick(scene)) { Pause(25); return; }
                coordinatorExpected = pairedProduct.Expected; pairedProduct.Dispose(); pairedProduct = null;
                if (!MBTestRun.SaveScene()) throw new InvalidOperationException("The editor refused to save the product test scene.");
                Write("product session completed both unsaved rounds; copied scene save requested"); stage = 45; Pause(8000); return;
            }
            if (stage == 80)
            {
                var scene = TrialScene() ?? throw new InvalidOperationException("Object trial scene changed unexpectedly.");
                if (!pairedObject.Tick(scene)) { Pause(25); return; }
                pairedObject.Dispose();
                if (!MBTestRun.SaveScene()) throw new InvalidOperationException("The editor refused to save the object test scene.");
                Write("object session completed; copied scene save requested"); stage = 81; Pause(8000); return;
            }
            if (stage == 81)
            {
                if (!MBTestRun.OpenScene(OtherSceneName)) throw new InvalidOperationException("Could not open the object verification scene.");
                stage = 82; Pause(3000); return;
            }
            if (stage == 82)
            {
                if (SceneNamed(OtherSceneName) == null) { Pause(500); return; }
                if (!MBTestRun.OpenScene(SceneName)) throw new InvalidOperationException("Could not reopen the object test scene.");
                stage = 83; Pause(3000); return;
            }
            if (stage == 83)
            {
                var scene = TrialScene(); if (scene == null) { Pause(500); return; }
                pairedObject.VerifySaved(scene); pairedObject = null; enabled = false; Utilities.QuitGame(); return;
            }
            if (stage == 90)
            {
                var scene = TrialScene() ?? throw new InvalidOperationException("Close trial scene changed unexpectedly.");
                if (!pairedClose.Tick(scene)) { Pause(25); return; }
                pairedClose.Dispose(); pairedClose = null;
                Write("PASS: paired close trial completed"); enabled = false; Utilities.QuitGame(); return;
            }
            if (stage == 100)
            {
                if (editorTickFailure != null) throw new InvalidOperationException("AI editor probe failed: " + editorTickFailure);
                if (!editorTickVerified) { Pause(250); return; }
                if (!aiProductProbe.VerifyCapture()) { Pause(250); return; }
                if (!MBTestRun.SaveScene()) throw new InvalidOperationException("Could not save AI trial copied scene.");
                Write("AI object trial saved copied scene"); stage = 101; Pause(8000); return;
            }
            if (stage == 110)
            {
                if (editorTickFailure != null) throw new InvalidOperationException("Live AI editor probe failed: " + editorTickFailure);
                if (!editorTickVerified) { Pause(250); return; }
                Write("PASS: live Codex edited the isolated editor scene through the AI panel"); enabled = false; Utilities.QuitGame(); return;
            }
            if (stage == 120)
            {
                if (TrialScene() == null) throw new InvalidOperationException("Baseline scene changed unexpectedly.");
                Write("PASS: baseline copied scene stayed open without AI operations"); enabled = false; Utilities.QuitGame(); return;
            }
            if (stage == 130)
            {
                if (editorTickFailure != null) throw new InvalidOperationException("AI assertion investigation failed: " + editorTickFailure);
                if (!editorTickVerified) { Pause(250); return; }
                Write("PASS: staged AI assertion investigation completed"); enabled = false; Utilities.QuitGame(); return;
            }
            if (stage == 140)
            {
                if (editorTickFailure != null) throw new InvalidOperationException("AI dock layout probe failed: " + editorTickFailure);
                if (!editorTickVerified) { Pause(250); return; }
                Write("PASS: AI dock shares the full right-side editor tab group"); enabled = false; Utilities.QuitGame(); return;
            }
            if (stage == 150)
            {
                if (editorTickFailure != null) throw new InvalidOperationException("AI box handle probe failed: " + editorTickFailure);
                if (!editorTickVerified) { Pause(250); return; }
                if (!MBTestRun.SaveScene()) throw new InvalidOperationException("Could not save the copied scene with the AI box present.");
                stage = 151; Pause(8000); return;
            }
            if (stage == 151)
            {
                string path = Path.Combine(root, "Modules", Module, "SceneObj", SceneName, "scene.xscene");
                if (File.ReadAllText(path).Contains("ForgeLink_AI_Box")) throw new InvalidOperationException("The temporary AI box was saved in the copied scene.");
                TrialEditorTick.Probe = () => {
                    TrialEditorTick.Probe = null;
                    try { aiBoxHandleProbe.Remove(TrialScene()); editorTickVerified = true; }
                    catch (Exception ex) { editorTickFailure = ex.ToString(); }
                };
                editorTickVerified = false; stage = 152; Pause(250); return;
            }
            if (stage == 152)
            {
                if (editorTickFailure != null) throw new InvalidOperationException("AI box cleanup failed: " + editorTickFailure);
                if (!editorTickVerified) { Pause(250); return; }
                Write("PASS: editor-only AI box handle supports transform and is not saved"); enabled = false; Utilities.QuitGame(); return;
            }
            if (stage == 160)
            {
                if (editorTickFailure != null) throw new InvalidOperationException("AI box UI probe failed: " + editorTickFailure);
                if (!editorTickVerified) { Pause(250); return; }
                Write("PASS: mouse placement and gizmo scaling update the AI box"); enabled = false; Utilities.QuitGame(); return;
            }
            if (stage == 215)
            {
                if (TrialScene() == null) { Pause(500); return; }
                if (File.Exists(Path.Combine(root, "lan-surface-trial"))) lanSurface = new LanSurfaceTrial(root, Write);
                else aiFreshTerrainProbe = new AiFreshTerrainTrialDriver(root, Write);
                StartFreshTick();
                Write("newly generated empty test map is active"); stage = 210; Pause(250); return;
            }
            if (stage == 216)
            {
                if (editorTickFailure != null) throw new InvalidOperationException("LAN initial save failed: " + editorTickFailure);
                if (!editorTickVerified) { Pause(250); return; }
                StartFreshTick(); stage = 210; Pause(250); return;
            }
            void StartFreshTick()
            {
                editorTickVerified = false;
                TrialEditorTick.Probe = () =>
                {
                    try { if (lanSurface != null ? lanSurface.Tick(TrialScene()) : aiFreshTerrainProbe.Tick(TrialScene())) { TrialEditorTick.Probe = null; editorTickVerified = true; } }
                    catch (Exception ex) { TrialEditorTick.Probe = null; editorTickFailure = ex.ToString(); }
                };
            }
            if (stage == 210)
            {
                if (editorTickFailure != null) throw new InvalidOperationException("Fresh terrain probe failed: " + editorTickFailure);
                if (!editorTickVerified) { Pause(250); return; }
                if (lanSurface != null && lanSurface.SteamRoom && lanSurface.SteamDone)
                {
                    if (lanSurface.SteamCheck || lanSurface.SteamGuest)
                    {
                        Write(lanSurface.SteamCheck ? "PASS: Steam host ready and closed" : "PASS: Steam guest verified live terrain and disconnected");
                        enabled = false;
                        return;
                    }
                    // Validate the actual host departure checkpoint. An extra manual save
                    // could mask an unsuccessful checkpoint and invalidate the test.
                    if (!lanSurface.Finishing || TrialScene() == null) throw new InvalidOperationException("No Steam checkpoint to verify.");
                    stage = 211; Pause(500); return;
                }
                if (File.Exists(Path.Combine(root, "new-blank-save-probe")))
                {
                    var current = MBEditor._editorScene;
                    if (current == null || current.GetName() != SceneName ||
                        (File.GetAttributes(Path.Combine(root, "Modules", "Native", "SceneObj")) & FileAttributes.ReparsePoint) != 0 ||
                        (File.GetAttributes(Path.Combine(root, "Modules", Module, "SceneObj")) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidOperationException("The new test scene is not isolated for saving.");
                    if (!MBTestRun.SaveScene()) throw new InvalidOperationException("The editor refused to save the new test scene.");
                    Write("requested save of the newly created isolated test scene"); stage = 211; Pause(8000); return;
                }
                Write("PASS: newly created blank scene generated and sampled its own terrain"); enabled = false; Utilities.QuitGame(); return;
            }
            if (stage == 211)
            {
                string custom = Path.Combine(root, "Modules", Module, "SceneObj", SceneName, "scene.xscene");
                string native = Path.Combine(root, "Modules", "Native", "SceneObj", SceneName, "scene.xscene");
                bool customExists = File.Exists(custom), nativeExists = File.Exists(native);
                if (customExists == nativeExists || (customExists && File.ReadAllText(custom) == FreshSceneXml))
                    throw new InvalidOperationException("The new test scene did not save to exactly one isolated module.");
                string module = customExists ? Module : "Native";
                Utilities.PairSceneNameToModuleName(SceneName, module);
                Write("new test scene saved inside the isolated " + module + " module");
                if (lanSurface != null)
                {
                    // Adopt the saved baseline without re-opening, as an editor
                    // user can host immediately after creating and saving a map.
                    if (!lanSurface.Finishing) { stage = 213; Pause(250); return; }
                    editorTickVerified = false;
                    TrialEditorTick.Probe = () =>
                    {
                        TrialEditorTick.Probe = null;
                        try
                        {
                            lanSurface.VerifySaved(MBEditor._editorScene, false);
                            Write("LAN reopening the saved trial from the editor tick");
                            if (!MBTestRun.OpenScene(SceneName)) throw new InvalidOperationException("Editor refused the saved surface trial.");
                            editorTickVerified = true;
                        }
                        catch (Exception ex) { editorTickFailure = ex.ToString(); }
                    };
                    stage = 217; Pause(250); return;
                }
                stage = 217;
            }
            if (stage == 217)
            {
                if (editorTickFailure != null) throw new InvalidOperationException("LAN file verification failed: " + editorTickFailure);
                if (!editorTickVerified) { Pause(250); return; }
                if (lanSurface == null && !MBTestRun.OpenScene(SceneName)) throw new InvalidOperationException("Could not reopen the same newly created test scene.");
                Write("requested reopening only the newly created test scene"); stage = 213; Pause(2500); return;
            }
            if (stage == 213)
            {
                var scene = MBEditor._editorScene;
                if (scene == null || scene.Pointer == UIntPtr.Zero || scene.GetName() != SceneName) { Pause(500); return; }
                string raw = (scene.GetModulePath() ?? "").Replace('\\', '/').TrimEnd('/');
                if (raw != "$BASE/Modules/Native" && raw != "$BASE/Modules/" + Module)
                    throw new InvalidOperationException("The reopened test scene is outside the isolated modules.");
                editorTickVerified = false;
                TrialEditorTick.Probe = () =>
                {
                    TrialEditorTick.Probe = null;
                    try {
                        if (lanSurface != null) lanSurface.VerifySaved(MBEditor._editorScene);
                        else aiFreshTerrainProbe.VerifySaved(MBEditor._editorScene);
                        editorTickVerified = true;
                    }
                    catch (Exception ex) { editorTickFailure = ex.ToString(); }
                };
                stage = lanSurface != null && !lanSurface.Finishing ? 216 : 214; Pause(250); return;
            }
            if (stage == 214)
            {
                if (editorTickFailure != null) throw new InvalidOperationException("Fresh-scene reopen probe failed: " + editorTickFailure);
                if (!editorTickVerified) { Pause(250); return; }
                if (lanSurface != null)
                {
                    Write(lanSurface.SteamRoom ? "PASS: Steam host departure save and reopen" : "PASS: LAN surface save and reopen");
                    enabled = false; return;
                }
                if (File.Exists(Path.Combine(root, "new-blank-flora-ui-save")))
                {
                    Write("PASS: custom flora kinds, density, repeated brush and unrelated layer survived save and reopen");
                    enabled = false;
                    if (File.Exists(Path.Combine(root, "new-blank-flora-normal-exit"))) Utilities.QuitGame();
                    return;
                }
                if (File.Exists(Path.Combine(root, "new-blank-prefab-save")))
                {
                    Write("PASS: isolated new scene saved and reopened with bounded terrain and placed objects");
                    enabled = false; return;
                }
                Write(File.Exists(Path.Combine(root, "new-blank-terrain-product")) ?
                    "PASS: newly created test scene saved and reopened with bounded terrain paint and erase" :
                    "PASS: newly created test scene saved and reopened with terrain and placed flora");
                enabled = false; Utilities.QuitGame(); return;
            }
            if (stage == 200)
            {
                if (editorTickFailure != null) throw new InvalidOperationException("Placed-flora probe failed: " + editorTickFailure);
                if (!editorTickVerified) { Pause(250); return; }
                if (!MBTestRun.SaveScene()) throw new InvalidOperationException("Could not save copied flora trial scene.");
                Write("placed-flora probe requested copied-scene save"); stage = 201; Pause(8000); return;
            }
            if (stage == 201)
            {
                if (!MBTestRun.OpenScene(OtherSceneName)) throw new InvalidOperationException("Could not open flora verification scene.");
                stage = 202; Pause(3000); return;
            }
            if (stage == 202)
            {
                if (SceneNamed(OtherSceneName) == null) { Pause(500); return; }
                if (!MBTestRun.OpenScene(SceneName)) throw new InvalidOperationException("Could not reopen the copied flora scene.");
                stage = 203; Pause(3000); return;
            }
            if (stage == 203)
            {
                if (TrialScene() == null) { Pause(500); return; }
                editorTickVerified = false;
                TrialEditorTick.Probe = () => {
                    TrialEditorTick.Probe = null;
                    try { aiPlacedFloraProbe.VerifySaved(TrialScene()); editorTickVerified = true; }
                    catch (Exception ex) { editorTickFailure = ex.ToString(); }
                };
                stage = 204; Pause(250); return;
            }
            if (stage == 204)
            {
                if (editorTickFailure != null) throw new InvalidOperationException("Placed-flora reopen probe failed: " + editorTickFailure);
                if (!editorTickVerified) { Pause(250); return; }
                Write("PASS: placed-flora count survived copied-scene save and reopen"); enabled = false; Utilities.QuitGame(); return;
            }
            if (stage == 190)
            {
                if (editorTickFailure != null) throw new InvalidOperationException("Flatten investigation failed: " + editorTickFailure);
                if (!editorTickVerified) { Pause(250); return; }
                if (!MBTestRun.SaveScene()) throw new InvalidOperationException("Could not save copied flatten trial scene.");
                stage = 191; Pause(8000); return;
            }
            if (stage == 191)
            {
                if (!MBTestRun.OpenScene(OtherSceneName)) throw new InvalidOperationException("Could not open verification scene.");
                stage = 192; Pause(3000); return;
            }
            if (stage == 192)
            {
                if (SceneNamed(OtherSceneName) == null) { Pause(500); return; }
                if (!MBTestRun.OpenScene(SceneName)) throw new InvalidOperationException("Could not reopen the copied flatten scene.");
                stage = 193; Pause(3000); return;
            }
            if (stage == 193)
            {
                if (TrialScene() == null) { Pause(500); return; }
                editorTickVerified = false;
                TrialEditorTick.Probe = () => {
                    TrialEditorTick.Probe = null;
                    try { aiFlattenProbe.VerifySaved(TrialScene()); editorTickVerified = true; }
                    catch (Exception ex) { editorTickFailure = ex.ToString(); }
                };
                stage = 194; Pause(250); return;
            }
            if (stage == 194)
            {
                if (editorTickFailure != null) throw new InvalidOperationException("Flatten reopen probe failed: " + editorTickFailure);
                if (!editorTickVerified) { Pause(250); return; }
                Write("PASS: trial mode three moved both test areas toward their target and survived reopen"); enabled = false; Utilities.QuitGame(); return;
            }
            if (stage == 180)
            {
                if (editorTickFailure != null) throw new InvalidOperationException("AI smoothing probe failed: " + editorTickFailure);
                if (!editorTickVerified) { Pause(250); return; }
                if (!MBTestRun.SaveScene()) throw new InvalidOperationException("Could not save the copied smoothing trial scene.");
                Write("smoothing probe requested copied-scene save"); stage = 181; Pause(8000); return;
            }
            if (stage == 181)
            {
                if (!MBTestRun.OpenScene(OtherSceneName)) throw new InvalidOperationException("Could not open smoothing verification scene.");
                stage = 182; Pause(3000); return;
            }
            if (stage == 182)
            {
                if (SceneNamed(OtherSceneName) == null) { Pause(500); return; }
                if (!MBTestRun.OpenScene(SceneName)) throw new InvalidOperationException("Could not reopen the copied smoothing scene.");
                stage = 183; Pause(3000); return;
            }
            if (stage == 183)
            {
                if (TrialScene() == null) { Pause(500); return; }
                editorTickVerified = false;
                TrialEditorTick.Probe = () => {
                    TrialEditorTick.Probe = null;
                    try { aiSmoothProbe.VerifySaved(TrialScene()); editorTickVerified = true; }
                    catch (Exception ex) { editorTickFailure = ex.ToString(); }
                };
                stage = 184; Pause(250); return;
            }
            if (stage == 184)
            {
                if (editorTickFailure != null) throw new InvalidOperationException("AI smoothing reopen probe failed: " + editorTickFailure);
                if (!editorTickVerified) { Pause(250); return; }
                Write("PASS: bounded smoothing reduced an isolated peak and survived copied-scene save and reopen"); enabled = false; Utilities.QuitGame(); return;
            }
            if (stage == 170)
            {
                if (editorTickFailure != null) throw new InvalidOperationException("AI height probe failed: " + editorTickFailure);
                if (!editorTickVerified) { Pause(250); return; }
                if (!MBTestRun.SaveScene()) throw new InvalidOperationException("Could not save the copied height trial scene.");
                Write("height probe requested copied-scene save"); stage = 171; Pause(8000); return;
            }
            if (stage == 171)
            {
                if (!MBTestRun.OpenScene(OtherSceneName)) throw new InvalidOperationException("Could not open height verification scene.");
                stage = 172; Pause(3000); return;
            }
            if (stage == 172)
            {
                if (SceneNamed(OtherSceneName) == null) { Pause(500); return; }
                if (!MBTestRun.OpenScene(SceneName)) throw new InvalidOperationException("Could not reopen the copied height scene.");
                stage = 173; Pause(3000); return;
            }
            if (stage == 173)
            {
                if (TrialScene() == null) { Pause(500); return; }
                editorTickVerified = false;
                TrialEditorTick.Probe = () => {
                    TrialEditorTick.Probe = null;
                    try { aiHeightProbe.VerifySaved(TrialScene()); editorTickVerified = true; }
                    catch (Exception ex) { editorTickFailure = ex.ToString(); }
                };
                stage = 174; Pause(250); return;
            }
            if (stage == 174)
            {
                if (editorTickFailure != null) throw new InvalidOperationException("AI height reopen probe failed: " + editorTickFailure);
                if (!editorTickVerified) { Pause(250); return; }
                Write("PASS: bounded height samples survived copied-scene save and reopen"); enabled = false; Utilities.QuitGame(); return;
            }
            if (stage == 101)
            {
                if (!MBTestRun.OpenScene(OtherSceneName)) throw new InvalidOperationException("Could not open AI verification scene.");
                stage = 102; Pause(3000); return;
            }
            if (stage == 102)
            {
                if (SceneNamed(OtherSceneName) == null) { Pause(500); return; }
                if (!MBTestRun.OpenScene(SceneName)) throw new InvalidOperationException("Could not reopen AI trial scene.");
                stage = 103; Pause(3000); return;
            }
            if (stage == 103)
            {
                if (TrialScene() == null) { Pause(500); return; }
                editorTickVerified = false;
                TrialEditorTick.Probe = () => {
                    TrialEditorTick.Probe = null;
                    try { aiProductProbe.VerifySaved(TrialScene()); editorTickVerified = true; }
                    catch (Exception ex) { editorTickFailure = ex.ToString(); }
                };
                stage = 104; Pause(250); return;
            }
            if (stage == 104)
            {
                if (editorTickFailure != null) throw new InvalidOperationException("AI object/paint reopen probe failed: " + editorTickFailure);
                if (!editorTickVerified) { Pause(250); return; }
                Write("PASS: real editor AI object edits persisted after reopen"); enabled = false; Utilities.QuitGame(); return;
            }
        }
        private static int CountChanged(float[] first, float[] second)
        {
            if (first == null || second == null || first.Length != second.Length)
                throw new InvalidOperationException("Live trial layer sizes differ.");
            int changed = 0;
            for (int i = 0; i < first.Length; i++) if (first[i] != second[i]) changed++;
            return changed;
        }
        private static bool ContainsMarker(Scene scene)
        {
            var entities = new List<GameEntity>(); scene.GetEntities(ref entities);
            return entities.Exists(entity => entity != null && entity.Pointer != UIntPtr.Zero && entity.Name == Marker);
        }
        private Scene TrialScene()
        {
            return SceneNamed(SceneName);
        }
        private Scene SceneNamed(string expectedName)
        {
            if (!MBEditor.IsEditModeOn) return null;
            var scene = MBEditor._editorScene;
            if (scene == null || scene.Pointer == UIntPtr.Zero || scene.GetName() != expectedName) return null;
            string raw = (scene.GetModulePath() ?? "").Replace('\\', '/').TrimEnd('/');
            string expected = "$BASE/Modules/" + Module;
            if (!string.Equals(raw, expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Scene module path is not the isolated test module: " + raw);
            return scene;
        }
        private void Pause(int ms) { waitUntil = Stopwatch.GetTimestamp() + Stopwatch.Frequency * ms / 1000; }
        private void Write(string text) { File.AppendAllText(log, DateTime.UtcNow.ToString("O") + " " + text + Environment.NewLine); }
    }
    [HarmonyPatch(typeof(MBEditor), nameof(MBEditor.TickSceneEditorPresentation))]
    internal static class TrialEditorTick
    {
        public static Action Probe;
        public static void Postfix() { Probe?.Invoke(); }
    }
}
