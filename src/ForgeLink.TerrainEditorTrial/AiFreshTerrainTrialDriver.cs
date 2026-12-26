using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace ForgeLink.TerrainEditorTrial
{
    // This opt-in development probe operates only on a newly generated empty
    // test map and creates its terrain in the isolated editor process.
    internal sealed class AiFreshTerrainTrialDriver
    {
        private readonly Action<string> log;
        private readonly string root;
        private readonly bool floraVisual;
        private readonly bool namedProbe;
        private readonly bool saveProbe;
        private readonly bool floraProduct;
        private readonly bool terrainProduct;
        private readonly bool layerScatterProbe;
        private readonly bool regenerateScatter;
        private readonly bool guardScatter;
        private readonly bool targetScatterOnly;
        private readonly bool filteredScatter;
        private readonly bool scatterProduct;
        private readonly bool scatterSeam;
        private readonly bool scatterWide;
        private readonly bool scatterFlag;
        private readonly bool recordingProbeEnabled;
        private readonly bool floraConfigApi;
        private readonly bool floraConfigInspect;
        private readonly bool floraConfigFinalize;
        private readonly bool floraGuardFinalize;
        private readonly bool floraUiGuard;
        private byte[] guardFloraFlags;
        private RecordingTrialProbe recordingProbe;
        private AiFreshMockAgentTrialDriver mockAgentProbe;
        private AiFreshBoxChatTrialDriver boxChatProbe;
        private AiIndependentViewTrial independentViewProbe;
        private AiBoxObservationProductTrial boxObservationProductProbe;
        private FloraObservationTrial floraObservationProbe;
        private readonly Stopwatch wait = Stopwatch.StartNew();
        private UIntPtr original;
        private int stage;
        private TerrainEditContext context;
        private Task capture;
        private string paintFingerprint;
        private float[][] heightsBefore;
        private float[][] heightUndoExpected;
        private float[][] heightUndoGuardWeights;
        private float[] paintUndoExpected;
        private float[] paintUndoGuardWeights;
        private float[][] paintUndoSeamExpected;
        private float[] baseBeforeScatter, guardWeightsBeforeScatter;
        private float[] laterLayerWeights;
        private float[][] scatterWeights;
        private NativeTerrainTrial.FloraDrawRecord[] floraBeforeScatter;
        private NativeTerrainTrial.FloraDrawRecord[] floraAfterScatter;
        private JObject guardFloraBefore;
        private NativeTerrainTrial.FloraDrawRecord[] existingLayerFloraBefore;
        private NativeTerrainTrial.FloraDrawRecord[] existingLayerBeforeGeneration;
        private NativeTerrainTrial.ScratchFloraCounts scratchFloraCounts;
        private float[] existingLayerWeightsBefore, existingBaseWeightsBefore;
        private float[][] existingLayerHeightsBefore;
        private bool missingScatterGuardBaseline;
        private bool densityChanged;
        private bool extraFloraAdded;
        private bool zeroDensityApplied;
        private string TrialFloraLayerName => File.Exists(System.IO.Path.Combine(root, "new-blank-flora-product-call")) ? "forgelink_local_flora" : "rock_cliff";
        private AiFreshTerrainProductTrialDriver terrainProductDriver;

        internal AiFreshTerrainTrialDriver(string root, Action<string> log)
        {
            this.root = root; this.log = log;
            floraVisual = File.Exists(System.IO.Path.Combine(root, "new-blank-flora-visual"));
            namedProbe = File.Exists(System.IO.Path.Combine(root, "new-blank-name-probe"));
            saveProbe = File.Exists(System.IO.Path.Combine(root, "new-blank-save-probe"));
            floraProduct = File.Exists(System.IO.Path.Combine(root, "new-blank-flora-product"));
            terrainProduct = File.Exists(System.IO.Path.Combine(root, "new-blank-terrain-product"));
            layerScatterProbe = File.Exists(System.IO.Path.Combine(root, "new-blank-layer-scatter-probe"));
            regenerateScatter = File.Exists(System.IO.Path.Combine(root, "new-blank-regenerate-layer"));
            guardScatter = File.Exists(System.IO.Path.Combine(root, "new-blank-scatter-guard-probe"));
            targetScatterOnly = File.Exists(System.IO.Path.Combine(root, "new-blank-target-scatter"));
            filteredScatter = File.Exists(System.IO.Path.Combine(root, "new-blank-filtered-scatter"));
            scatterProduct = File.Exists(System.IO.Path.Combine(root, "new-blank-scatter-product"));
            scatterSeam = File.Exists(System.IO.Path.Combine(root, "new-blank-scatter-seam"));
            scatterWide = File.Exists(System.IO.Path.Combine(root, "new-blank-scatter-wide"));
            scatterFlag = File.Exists(System.IO.Path.Combine(root, "new-blank-scatter-flag"));
            recordingProbeEnabled = File.Exists(System.IO.Path.Combine(root, "new-blank-record-ui-probe"));
            floraConfigApi = File.Exists(System.IO.Path.Combine(root, "new-blank-flora-config-api"));
            floraConfigInspect = File.Exists(System.IO.Path.Combine(root, "new-blank-flora-config-inspect"));
            floraConfigFinalize = File.Exists(System.IO.Path.Combine(root, "new-blank-flora-config-finalize"));
            floraGuardFinalize = File.Exists(System.IO.Path.Combine(root, "new-blank-flora-guard-finalize"));
            floraUiGuard = File.Exists(System.IO.Path.Combine(root, "new-blank-flora-ui-guard"));
            if (floraVisual && namedProbe) throw new InvalidOperationException("Choose one fresh-scene probe mode.");
            if (floraProduct && !floraVisual) throw new InvalidOperationException("The flora product probe requires visual validation.");
            if (terrainProduct && (floraVisual || namedProbe)) throw new InvalidOperationException("Choose one fresh-scene product probe.");
            if (layerScatterProbe && (!floraVisual || floraProduct || terrainProduct)) throw new InvalidOperationException("The scatter probe requires its own visual test.");
            if (regenerateScatter && !layerScatterProbe) throw new InvalidOperationException("Scatter regeneration is restricted to the test layer.");
            if (guardScatter && !regenerateScatter) throw new InvalidOperationException("Scatter guard verification requires regeneration.");
            if (targetScatterOnly && !guardScatter) throw new InvalidOperationException("Target-only scatter investigation requires the outside-Box guard.");
            if (filteredScatter && !targetScatterOnly) throw new InvalidOperationException("Filtered scatter investigation requires the target-only probe.");
            if (scatterProduct && !targetScatterOnly) throw new InvalidOperationException("Scatter product verification requires the target-only guard.");
            if (scatterSeam && !scatterProduct && !floraConfigApi) throw new InvalidOperationException("The seam probe requires a scatter product or configuration test.");
            if (scatterWide && !scatterSeam) throw new InvalidOperationException("The wide scatter probe requires the seam test.");
            if (scatterFlag && (!filteredScatter || scatterProduct)) throw new InvalidOperationException("The flora flag probe requires its own filtered trial.");
            if (recordingProbeEnabled && (floraVisual || namedProbe || terrainProduct || saveProbe)) throw new InvalidOperationException("The recording UI probe requires its own new test scene.");
            if (floraConfigApi && (!filteredScatter || scatterProduct || scatterFlag)) throw new InvalidOperationException("The layer flora API probe requires its own filtered test.");
            if ((floraConfigInspect || floraConfigFinalize) && !floraConfigApi) throw new InvalidOperationException("The flora API inspection markers require the API probe.");
            if (floraGuardFinalize && !floraConfigApi && !floraUiGuard) throw new InvalidOperationException("The flora guard finalization requires a configuration test.");
            if (floraUiGuard && (!filteredScatter || floraConfigApi || scatterProduct || scatterSeam || !floraGuardFinalize ||
                !File.Exists(System.IO.Path.Combine(root, "new-blank-flora-ui-add"))))
                throw new InvalidOperationException("The flora UI guard requires its own filtered, single-node test.");
        }

        internal bool Tick(Scene scene)
        {
            if (scene == null || scene.Pointer == UIntPtr.Zero || !MBEditor.IsEditModeOn ||
                scene != MBEditor._editorScene || scene.GetName() != "forgelink_trial_scene" ||
                !string.Equals((scene.GetModulePath() ?? "").Replace('\\', '/').TrimEnd('/'), "$BASE/Modules/ForgeLinkTerrainTrial", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Only the newly generated isolated test map may be used.");
            if (stage == 0)
            {
                if (scene.ContainsTerrain) throw new InvalidOperationException("The editor scene already contains terrain; refusing to replace it.");
                original = scene.Pointer;
                int side = scatterSeam || File.Exists(System.IO.Path.Combine(root, "new-blank-paint-undo-seam")) ? 2 : 1;
                context = new TerrainEditContext(scene, side, side, 100f, 0f, 90f, 7, "desert_a");
                for (int nx = 0; nx < side; nx++) for (int ny = 0; ny < side; ny++)
                {
                    var heights = new float[129 * 129];
                    for (int i = 0; i < heights.Length; i++) heights[i] = scatterSeam ? 28f + (nx * 128 + i / 129) * 0.01f + (ny * 128 + i % 129) * 0.006f : 30f;
                    context.SetHeightData(nx, ny, heights);
                }
                context.FinalizeEditing();
                log("created " + side + "x" + side + " procedural terrain nodes in the new unsaved scene");
                wait.Restart(); stage = 1; return false;
            }
            if (scene.Pointer != original) throw new InvalidOperationException("The new scene changed during the probe.");
            if (stage == 20) return recordingProbe.Tick();
            if (stage == 21) return mockAgentProbe.Tick(scene);
            if (stage == 33) return boxChatProbe.Tick(scene);
            if (stage == 34) return independentViewProbe.Tick(scene);
            if (stage == 35) return boxObservationProductProbe.Tick(scene);
            if (stage == 22) { if (wait.ElapsedMilliseconds < 3000) return false; return RunHeightUndo(scene); }
            if (stage == 23) { if (wait.ElapsedMilliseconds < 3000) return false; return RunPaintUndo(scene); }
            if (stage == 24) return floraObservationProbe.Tick(scene);
            if (stage == 25)
            {
                if (wait.ElapsedMilliseconds < 3000) return false;
                floraObservationProbe = new FloraObservationTrial(log, true); stage = 24; return false;
            }
            if (stage == 26)
            {
                if (wait.ElapsedMilliseconds < 3000) return false;
                FloraPlacementBlockTrial.Run(scene, root, log); return true;
            }
            if (stage == 28)
            {
                if (wait.ElapsedMilliseconds < 3000) return false;
                VerifyPlacedFloraQuery(scene); stage = 27; return false;
            }
            if (stage == 29)
            {
                if (wait.ElapsedMilliseconds < 4000) return false;
                existingLayerFloraBefore = NativeTerrainTrial.CaptureFloraDraw(scene);
                if (!existingLayerFloraBefore.Any(item => item.Layer == 1 && item.Y < 20))
                    throw new InvalidOperationException("The existing-layer brush trial has no outside-Box flora baseline.");
                existingLayerWeightsBefore = NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, 2, _ => { });
                existingBaseWeightsBefore = NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, 1, _ => { });
                existingLayerHeightsBefore = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
                if (!File.Exists(System.IO.Path.Combine(root, "new-blank-scratch-no-brush")))
                    NativeTerrainTrial.PaintExistingFloraLayerForTrial(scene, 2, 50, 80, log);
                wait.Restart(); stage = 30; return false;
            }
            if (stage == 30)
            {
                if (wait.ElapsedMilliseconds < 6000) return false;
                if (!File.Exists(System.IO.Path.Combine(root, "new-blank-scratch-no-brush"))) VerifyExistingFloraBrush(scene);
                if (File.Exists(System.IO.Path.Combine(root, "new-blank-existing-flora-generate")))
                {
                    existingLayerBeforeGeneration = NativeTerrainTrial.CaptureFloraDraw(scene);
                    NativeTerrainTrial.GenerateExistingFloraLayerForTrial(scene, 1, log);
                    wait.Restart(); stage = 31; return false;
                }
                if (File.Exists(System.IO.Path.Combine(root, "new-blank-existing-flora-scratch")))
                {
                    existingLayerBeforeGeneration = NativeTerrainTrial.CaptureFloraDraw(scene);
                    scratchFloraCounts = NativeTerrainTrial.GenerateScratchFloraForTrial(scene, log);
                    if (File.Exists(System.IO.Path.Combine(root, "new-blank-existing-flora-scratch-cleanup")) &&
                        !File.Exists(System.IO.Path.Combine(root, "new-blank-scratch-append-save")) &&
                        !File.Exists(System.IO.Path.Combine(root, "new-blank-scratch-baseline-save")))
                    {
                        // Exercise construction, candidate generation and the
                        // native destruction sequence repeatedly in an isolated
                        // scene. These are not product operations.
                        for (int iteration = 0; iteration < 11; iteration++)
                        {
                            var again = NativeTerrainTrial.GenerateScratchFloraForTrial(scene, log);
                            if (again.Rendered != scratchFloraCounts.Rendered || again.Pending != scratchFloraCounts.Pending ||
                                again.TargetRendered != scratchFloraCounts.TargetRendered || again.TargetPending != scratchFloraCounts.TargetPending)
                                throw new InvalidOperationException("Repeated scratch generation returned inconsistent candidate counts.");
                        }
                        log("trial-only scratch cleanup repeated 12 times");
                    }
                    if (File.Exists(System.IO.Path.Combine(root, "new-blank-existing-flora-scratch-multiple")))
                    {
                        foreach (string name in new[] { "flora_green__mix", "flora_plant__mix", "tree_high__mix", "flora_green__mix_flower" })
                            NativeTerrainTrial.GenerateScratchFloraForTrial(scene, log, name);
                        log("trial-only scratch generated all five preset kinds independently");
                    }
                    wait.Restart(); stage = 32; return false;
                }
                stage = 27; return false;
            }
            if (stage == 31)
            {
                if (wait.ElapsedMilliseconds < 3000) return false;
                InspectExistingFloraGeneration(scene); stage = 27; return false;
            }
            if (stage == 32)
            {
                if (wait.ElapsedMilliseconds < 3000) return false;
                if (File.Exists(System.IO.Path.Combine(root, "new-blank-scratch-append-save")) ||
                    File.Exists(System.IO.Path.Combine(root, "new-blank-scratch-baseline-save")))
                {
                    VerifyScratchAppend(scene, false);
                    PrepareNamedScene(scene);
                    return true;
                }
                VerifyScratchFloraGeneration(scene); stage = 27; return false;
            }
            // Keep this test-only process alive after its assertions so the
            // isolated launcher can stop it without exercising game shutdown.
            if (stage == 27) return false;
            if (stage == 2)
            {
                if (wait.ElapsedMilliseconds < 8000) return false;
                TrialCamera.VerifyAboveTerrain(scene, scatterSeam ? 100 : 50, 80, log);
                capture = Capture("new-flora-before"); stage = 3; return false;
            }
            if (stage == 3)
            {
                if (!capture.IsCompleted) return false;
                log("new-scene before image: " + CapturePath(capture));
                if (layerScatterProbe)
                {
                    if (guardScatter)
                    {
                        floraBeforeScatter = NativeTerrainTrial.CaptureFloraDraw(scene);
                        log("existing procedural flora before new-layer refresh: " + floraBeforeScatter.Length + "; layers=" +
                            string.Join(",", floraBeforeScatter.GroupBy(item => item.Layer).Select(group => group.Key + ":" + group.Count())));
                        missingScatterGuardBaseline = !floraBeforeScatter.Any(item => item.Layer == 1 && (item.X < -10 || item.X > 110 || item.Y < 20 || item.Y > 140));
                        if (missingScatterGuardBaseline) log("guard baseline did not yet contain verifiable outside-Box procedural flora");
                    }
                    CreateFloraLayer(scene);
                    if (File.Exists(System.IO.Path.Combine(root, "new-blank-scatter-preset-quick")))
                    {
                        log("PASS: isolated preset inheritance was inspected");
                        stage = 27; return false;
                    }
                    if (guardScatter) LogScatterGuardDelta("after adding and painting target layer", NativeTerrainTrial.CaptureFloraDraw(scene));
                    if (File.Exists(System.IO.Path.Combine(root, "new-blank-flora-diagnose")))
                    {
                        log("PASS: flora configuration side-effect diagnosis recorded on the new test scene");
                        return true;
                    }
                }
                else if (floraProduct) PlaceFloraThroughProduct(scene);
                else PlaceFlora(scene);
                wait.Restart(); stage = 4; return false;
            }
            if (stage == 4)
            {
                if (wait.ElapsedMilliseconds < 5000) return false;
                capture = Capture("new-flora-after"); stage = 5; return false;
            }
            if (stage == 5)
            {
                if (!capture.IsCompleted) return false;
                log("new-scene after image: " + CapturePath(capture));
                if (regenerateScatter)
                {
                    const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
                    var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
                    if (File.Exists(System.IO.Path.Combine(root, "new-blank-flora-after-layer")))
                    {
                        var names = ForgeLink.Editor.NativePaintSurface.ReadLayerNames(scene);
                        if (names.Length != 3) throw new InvalidOperationException("The later guard layer requires the three-layer trial scene.");
                        object material = assembly.GetType("ForgeLink.Editor.NativeTerrainLayer", true).GetMethod("AddEmptyNamed", flags)
                            .Invoke(null, new object[] { scene, "rock_cliff", "forgelink_later_guard", names.Length });
                        assembly.GetType("ForgeLink.Editor.NativeTerrainBlend", true).GetMethod("ApplyNewLayerDefaults", flags)
                            .Invoke(null, new object[] { scene, names.Length, material });
                        assembly.GetType("ForgeLink.Editor.NativeTerrainMaterialBrush", true).GetMethod("PaintNewLayer", flags)
                            .Invoke(null, new object[] { scene, 4, 20f, 10f, 5f, .6f });
                        laterLayerWeights = NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, 4, _ => { });
                        if (!laterLayerWeights.Any(value => value > 0)) throw new InvalidOperationException("The later guard layer has no paint.");
                        log("created a later independent guard layer outside the target Box");
                    }
                    if (guardScatter) LogScatterGuardDelta("immediately before target regeneration", NativeTerrainTrial.CaptureFloraDraw(scene));
                    if (floraUiGuard && File.Exists(System.IO.Path.Combine(root, "new-blank-flora-ui-density")))
                    {
                        bool productDensity = File.Exists(System.IO.Path.Combine(root, "new-blank-flora-product-call"));
                        if (productDensity) SetScatterDensitiesThroughProduct(scene, assembly, flags);
                        else NativeTerrainTrial.SetTrialFloraDensities(scene, 2, log);
                        densityChanged = true;
                        LogScatterGuardDelta("after native density controls", NativeTerrainTrial.CaptureFloraDraw(scene));
                        VerifyInspectorAddedFlora(scene, "forgelink_scatter_guard", guardFloraBefore);
                        if (!productDensity) RefreshTrialInspectorScatter(scene);
                        LogScatterGuardDelta("after all-season density regeneration", NativeTerrainTrial.CaptureFloraDraw(scene));
                    }
                    if (floraUiGuard && File.Exists(System.IO.Path.Combine(root, "new-blank-flora-product-append")))
                    {
                        AppendScatterKindThroughProduct(scene, assembly, flags);
                        extraFloraAdded = true;
                        VerifyInspectorAddedFlora(scene, "forgelink_scatter_guard", guardFloraBefore);
                        LogScatterGuardDelta("after adding another flora kind", NativeTerrainTrial.CaptureFloraDraw(scene));
                        if (File.Exists(System.IO.Path.Combine(root, "new-blank-flora-product-zero")))
                        {
                            int beforeZero = NativeTerrainTrial.CountTrialFloraKind(scene, 2, "flora_green__mix");
                            SetSingleFloraDensityThroughProduct(scene, assembly, flags, "flora_green__mix", 0);
                            zeroDensityApplied = true;
                            int afterZero = NativeTerrainTrial.CountTrialFloraKind(scene, 2, "flora_green__mix");
                            if (beforeZero <= 0 || afterZero != 0) throw new InvalidOperationException("Zero density did not remove that species' generated records.");
                            VerifyInspectorAddedFlora(scene, "forgelink_scatter_guard", guardFloraBefore);
                            LogScatterGuardDelta("after disabling one flora kind by density", NativeTerrainTrial.CaptureFloraDraw(scene));
                            log("AI product changed the replaced flora kind to zero density: " + beforeZero + " -> " + afterZero);
                        }
                    }
                    if (floraUiGuard && File.Exists(System.IO.Path.Combine(root, "new-blank-flora-ui-repeat")))
                    {
                        int firstCount = NativeTerrainTrial.CaptureFloraDraw(scene).Count(item => item.Layer == 2);
                        if (File.Exists(System.IO.Path.Combine(root, "new-blank-flora-product-call")))
                            PaintScatterThroughProduct(scene, assembly, flags);
                        else
                        {
                            assembly.GetType("ForgeLink.Editor.NativeTerrainMaterialBrush", true).GetMethod("PaintNewLayer", flags)
                                .Invoke(null, new object[] { scene, 3, 62f, 80f, 5f, .6f });
                            RefreshTrialInspectorScatter(scene);
                        }
                        var afterRepeat = NativeTerrainTrial.CaptureFloraDraw(scene).Where(item => item.Layer == 2).ToArray();
                        if (!afterRepeat.Any(item => item.X > 60)) throw new InvalidOperationException("The second brush did not create target flora in its new area.");
                        scatterWeights[0] = NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, 3, _ => { });
                        log("repeated target brush refreshed flora: first=" + firstCount + "; after=" + afterRepeat.Length +
                            "; target records beyond x=60=" + afterRepeat.Count(item => item.X > 60));
                    }
                    else if (floraUiGuard || File.Exists(System.IO.Path.Combine(root, "new-blank-flora-api-rebind")))
                        log("target flora refresh already ran in the insertion frame");
                    else if (scatterProduct) log("the AI product tool already refreshed the new scatter layer");
                    else if (filteredScatter) NativeTerrainTrial.InvestigateFilteredTargetFloraRefresh(scene, 2, log);
                    else if (targetScatterOnly) NativeTerrainTrial.InvestigateTargetFloraLayerRefresh(scene, 2, log);
                    else NativeTerrainTrial.InvestigateSingleFloraLayerRefresh(scene, guardScatter ? 2 : 1, log);
                    wait.Restart(); stage = 6; return false;
                }
                return FinishVisual(scene);
            }
            if (stage == 6)
            {
                if (wait.ElapsedMilliseconds < 8000) return false;
                capture = Capture("new-scatter-regenerated"); stage = 7; return false;
            }
            if (stage == 7)
            {
                if (!capture.IsCompleted) return false;
                log("new-scene regenerated scatter image: " + CapturePath(capture));
                var currentDraw = NativeTerrainTrial.CaptureFloraDraw(scene);
                floraAfterScatter = currentDraw;
                log("regenerated flora drawing records: " + currentDraw.Length + "; layers=" +
                    string.Join(",", currentDraw.GroupBy(item => item.Layer).Select(group => group.Key + ":" + group.Count())));
                if (guardScatter) LogScatterGuardDelta("after target regeneration", currentDraw);
                if (guardScatter) VerifyScatterGuard(scene);
                if (floraUiGuard)
                {
                    if (saveProbe) return FinishVisual(scene);
                    FinishVisual(scene);
                    log("PASS: isolated native flora insertion and product scatter refresh preserved the outside-Box guard");
                    stage = 27; return false;
                }
                return FinishVisual(scene);
            }
            if (wait.ElapsedMilliseconds < 1500) return false;
            if (!scene.ContainsTerrain) throw new InvalidOperationException("The generated terrain is unavailable.");
            Vec2i nodes; float size; int layers, version;
            scene.GetTerrainData(out nodes, out size, out layers, out version);
            float[] samples = scene.GetTerrainHeightData(0, 0);
            int expectedNodes = scatterSeam || File.Exists(System.IO.Path.Combine(root, "new-blank-paint-undo-seam")) ? 2 : 1;
            if (nodes.X != expectedNodes || nodes.Y != expectedNodes || Math.Abs(size - 100) > 0.01f || samples == null || samples.Length != 129 * 129)
                throw new InvalidOperationException("The new terrain geometry is unexpected.");
            float middle = samples[64 * 129 + 64];
            if (float.IsNaN(middle) || float.IsInfinity(middle) || (!scatterSeam && Math.Abs(middle - 30f) > 0.1f))
                throw new InvalidOperationException("The newly generated terrain height did not round-trip.");
            log("new terrain geometry: nodes=" + nodes.X + "x" + nodes.Y + "; size=" + size + "; center=" + middle + "; layers=" + layers);
            ForgeLink.Editor.NativePaintSurface.AssertSceneAndThread(scene);
            log("editable terrain manager is available for the new scene");
            if (File.Exists(System.IO.Path.Combine(root, "new-blank-box-observation-product")))
            {
                boxObservationProductProbe = new AiBoxObservationProductTrial(root, log); stage = 35; return false;
            }
            if (File.Exists(System.IO.Path.Combine(root, "new-blank-independent-view")))
            {
                independentViewProbe = new AiIndependentViewTrial(root, log); stage = 34; return false;
            }
            if (File.Exists(System.IO.Path.Combine(root, "new-blank-layer-settings-probe")))
            {
                VerifyLiveLayerSettings(scene, layers);
                bool addUsingInspector = File.Exists(System.IO.Path.Combine(root, "new-blank-flora-ui-add"));
                string oldLayer = addUsingInspector ? ForgeLink.Editor.NativePaintSurface.ReadLayerNames(scene)[0] : null;
                JObject oldFlora = addUsingInspector ? ReadTrialLayerFlora(scene, oldLayer) : null;
                if (File.Exists(System.IO.Path.Combine(root, "new-blank-inspect-flora-ui")))
                    NativeTerrainTrial.InspectFloraLayerInspector(scene, layers, log);
                if (addUsingInspector) VerifyInspectorAddedFlora(scene, oldLayer, oldFlora);
                if (File.Exists(System.IO.Path.Combine(root, "new-blank-live-flora-parameters"))) VerifyLiveFloraParameters(scene, layers);
                stage = 27; return false;
            }
            if (File.Exists(System.IO.Path.Combine(root, "new-blank-observe-placed-flora")))
            {
                foreach (float point in new[] { 10f, 80f })
                {
                    var frame = MatrixFrame.Identity;
                    frame.origin = new Vec3(point, point, scene.GetTerrainHeight(new Vec2(point, point)));
                    context.AddPlacedFlora("flora_grass_b", ref frame);
                }
                context.FinalizeFlora(); wait.Restart(); stage = 28; return false;
            }
            if (File.Exists(System.IO.Path.Combine(root, "new-blank-existing-flora-brush")))
            {
                // Match the existing-scatter guard setup used by the other
                // isolated probes: initialize the flora renderer first.
                var sentinel = MatrixFrame.Identity;
                sentinel.origin = new Vec3(10, 10, scene.GetTerrainHeight(new Vec2(10, 10)));
                context.AddPlacedFlora("flora_grass_b", ref sentinel); context.FinalizeFlora();
                if (NativeTerrainTrial.InvestigateFloraGuardLayer(scene, log) != 1)
                    throw new InvalidOperationException("The existing flora layer was not created at the expected slot.");
                const BindingFlags brushFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
                var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
                var brush = assembly.GetType("ForgeLink.Editor.NativeTerrainMaterialBrush", true);
                brush.GetMethod("PaintNewLayer", brushFlags).Invoke(null, new object[] { scene, 2, 20f, 10f, 8f, .6f });
                NativeTerrainTrial.InvestigateSingleFloraLayerRefresh(scene, 1, log);
                context.FinalizeFlora(); wait.Restart(); stage = 29; return false;
            }
            if (File.Exists(System.IO.Path.Combine(root, "new-blank-no-watchdog-probe")))
            {
                if (!Environment.GetCommandLineArgs().Any(value => string.Equals(value, "/no_watchdog", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("The isolated editor did not receive the no-watchdog option.");
                TrialCrashPolicy.Verify();
                log("PASS: isolated editor received no-watchdog and enabled no-error-dialog mode");
                return true;
            }
            if (File.Exists(System.IO.Path.Combine(root, "new-blank-height-undo")))
            {
                if (File.Exists(System.IO.Path.Combine(root, "new-blank-height-undo-sentinel")))
                {
                    var sentinel = MatrixFrame.Identity; sentinel.origin = new Vec3(10, 10, scene.GetTerrainHeight(new Vec2(10, 10)));
                    context.AddPlacedFlora("flora_grass_b", ref sentinel); context.FinalizeFlora();
                    log("added a test-only flora sentinel to the height undo scene");
                }
                if (File.Exists(System.IO.Path.Combine(root, "new-blank-height-undo-guard")))
                {
                    if (NativeTerrainTrial.InvestigateFloraGuardLayer(scene, log) != 1) throw new InvalidOperationException("Height guard layer index differs.");
                    var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
                    var brush = assembly.GetType("ForgeLink.Editor.NativeTerrainMaterialBrush", true);
                    brush.GetMethod("PaintNewLayer", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { scene, 2, 20f, 10f, 8f, 0.6f });
                    NativeTerrainTrial.InvestigateSingleFloraLayerRefresh(scene, 1, log); context.FinalizeFlora();
                    wait.Restart(); stage = 22; return false;
                }
                return RunHeightUndo(scene);
            }
            if (File.Exists(System.IO.Path.Combine(root, "new-blank-paint-undo-probe")))
            {
                var sentinel = MatrixFrame.Identity; sentinel.origin = new Vec3(10, 10, scene.GetTerrainHeight(new Vec2(10, 10)));
                context.AddPlacedFlora("flora_grass_b", ref sentinel); context.FinalizeFlora();
                if (File.Exists(System.IO.Path.Combine(root, "new-blank-paint-undo-flora-guard")))
                {
                    if (NativeTerrainTrial.InvestigateFloraGuardLayer(scene, log) != 1) throw new InvalidOperationException("Paint guard layer index differs.");
                    var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
                    assembly.GetType("ForgeLink.Editor.NativeTerrainMaterialBrush", true).GetMethod("PaintNewLayer", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                        .Invoke(null, new object[] { scene, 2, 20f, 10f, 8f, 0.6f });
                    NativeTerrainTrial.InvestigateSingleFloraLayerRefresh(scene, 1, log); context.FinalizeFlora();
                    wait.Restart(); stage = 23; return false;
                }
                return RunPaintUndo(scene);
            }
            if (File.Exists(System.IO.Path.Combine(root, "new-blank-paint-undo-seam")))
            {
                var sentinel = MatrixFrame.Identity; sentinel.origin = new Vec3(10, 10, scene.GetTerrainHeight(new Vec2(10, 10)));
                context.AddPlacedFlora("flora_grass_b", ref sentinel); context.FinalizeFlora();
                paintUndoSeamExpected = AiPaintUndoSeamTrial.Run(scene, log);
                if (saveProbe) PrepareNamedScene(scene);
                return true;
            }
            if (File.Exists(System.IO.Path.Combine(root, "new-blank-flora-block-probe")))
            {
                var sentinel = MatrixFrame.Identity; sentinel.origin = new Vec3(10, 10, scene.GetTerrainHeight(new Vec2(10, 10)));
                context.AddPlacedFlora("flora_grass_b", ref sentinel); context.FinalizeFlora();
                if (NativeTerrainTrial.InvestigateFloraGuardLayer(scene, log) != 1) throw new InvalidOperationException("Flora guard index differs.");
                var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
                assembly.GetType("ForgeLink.Editor.NativeTerrainMaterialBrush", true).GetMethod("PaintNewLayer", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                    .Invoke(null, new object[] { scene, 2, 20f, 10f, 8f, 0.6f });
                NativeTerrainTrial.InvestigateSingleFloraLayerRefresh(scene, 1, log); context.FinalizeFlora();
                wait.Restart(); stage = 26; return false;
            }
            if (File.Exists(System.IO.Path.Combine(root, "new-blank-flora-observation-probe")))
            {
                if (File.Exists(System.IO.Path.Combine(root, "new-blank-flora-observation-guard")))
                {
                    var sentinel = MatrixFrame.Identity; sentinel.origin = new Vec3(10, 10, scene.GetTerrainHeight(new Vec2(10, 10)));
                    context.AddPlacedFlora("flora_grass_b", ref sentinel); context.FinalizeFlora();
                    log("added test-only flora sentinel before creating the observation guard layer");
                    if (NativeTerrainTrial.InvestigateFloraGuardLayer(scene, log) != 1) throw new InvalidOperationException("Flora observation guard index differs.");
                    var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
                    assembly.GetType("ForgeLink.Editor.NativeTerrainMaterialBrush", true).GetMethod("PaintNewLayer", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                        .Invoke(null, new object[] { scene, 2, 20f, 10f, 8f, 0.6f });
                    NativeTerrainTrial.InvestigateSingleFloraLayerRefresh(scene, 1, log); context.FinalizeFlora();
                    wait.Restart(); stage = 25; return false;
                }
                floraObservationProbe = new FloraObservationTrial(log); stage = 24; return false;
            }
            if (File.Exists(System.IO.Path.Combine(root, "new-blank-box-chat")))
            {
                if (!File.Exists(System.IO.Path.Combine(root, "new-blank-mock-codex"))) throw new InvalidOperationException("The box/chat test requires the isolated mock Codex.");
                boxChatProbe = new AiFreshBoxChatTrialDriver(root, log); stage = 33; return false;
            }
            if (File.Exists(System.IO.Path.Combine(root, "new-blank-mock-codex")))
            {
                mockAgentProbe = new AiFreshMockAgentTrialDriver(root, log); stage = 21; return false;
            }
            if (File.Exists(System.IO.Path.Combine(root, "new-blank-multi-chat")))
            {
                AiFreshMultiChatTrialDriver.Run(scene, root, log);
                return true;
            }
            if (File.Exists(System.IO.Path.Combine(root, "new-blank-interleaved-brush")))
            {
                AiInterleavedBrushTrial.Run(scene, root, log);
                return true;
            }
            if (recordingProbeEnabled)
            {
                TrialCamera.PositionAboveTerrain(scene, 50, 80, log);
                recordingProbe = new RecordingTrialProbe(root, log); stage = 20; return false;
            }
            if (terrainProduct || layerScatterProbe)
            {
                // An independently created sentinel outside the AI box makes
                // it possible to verify unrelated placed flora is preserved.
                var sentinel = MatrixFrame.Identity; sentinel.origin = new Vec3(10, 10, scene.GetTerrainHeight(new Vec2(10, 10)));
                context.AddPlacedFlora("flora_grass_b", ref sentinel); context.FinalizeFlora();
                log("added a test-only flora sentinel outside the AI box at 10,10,30");
                if (guardScatter)
                {
                    int index = NativeTerrainTrial.InvestigateFloraGuardLayer(scene, log);
                    if (index != 1) throw new InvalidOperationException("The test guard layer has an unexpected index.");
                    guardFloraFlags = NativeTerrainTrial.TrialFloraLayerFlags(scene, index);
                    const BindingFlags guardFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
                    var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
                    var brush = assembly.GetType("ForgeLink.Editor.NativeTerrainMaterialBrush", true);
                    brush.GetMethod("PaintNewLayer", guardFlags).Invoke(null, new object[] { scene, 2, 20f, 10f, 8f, 0.6f });
                    NativeTerrainTrial.InvestigateSingleFloraLayerRefresh(scene, 1, log);
                    if (floraGuardFinalize)
                    {
                        FinalizeFloraForTrial(scene);
                        log("test-only pre-finalized the guard before its observation baseline");
                    }
                    guardWeightsBeforeScatter = NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, 2, _ => { });
                    log("created a test-only existing flora layer outside the target Box; index=" + index);
                }
            }
            if (terrainProduct)
            {
                terrainProductDriver = new AiFreshTerrainProductTrialDriver(root, log);
                terrainProductDriver.Run(scene);
                if (File.Exists(System.IO.Path.Combine(root, "new-blank-prefab-core")) && !saveProbe) { stage = 27; return false; }
                if (saveProbe) PrepareNamedScene(scene);
                return true;
            }
            if (namedProbe)
            {
                PrepareNamedScene(scene);
                foreach (string resource in new[] { "tree_high_summer", "tree_high_summer.0.lod0", "flora_grass_b_big_optimized" })
                {
                    try
                    {
                        var mesh = MetaMesh.GetCopy(resource, false, true);
                        if (mesh == null || !mesh.IsValid) { log("flora mesh unavailable: " + resource); continue; }
                        var bounds = mesh.GetBoundingBox();
                        log("flora mesh " + resource + " bounds: min=" + bounds.min + "; max=" + bounds.max);
                    }
                    catch (Exception ex) { log("flora mesh unavailable: " + resource + "; " + ex.Message); }
                }
                foreach (string resource in new[] { "tree_high_summer.0.lod0", "tree_high_summer.1.lod0", "flora_grass_b_big_optimized" })
                {
                    try
                    {
                        var mesh = Mesh.GetFromResource(resource);
                        if (mesh == null || !mesh.IsValid) { log("flora raw mesh unavailable: " + resource); continue; }
                        log("flora raw mesh " + resource + " bounds: min=" + mesh.GetBoundingBoxMin() + "; max=" + mesh.GetBoundingBoxMax());
                    }
                    catch (Exception ex) { log("flora raw mesh unavailable: " + resource + "; " + ex.Message); }
                }
                return true;
            }
            if (!floraVisual) { if (saveProbe) PrepareNamedScene(scene); return true; }
            if (layerScatterProbe) baseBeforeScatter = NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, 1, _ => { });
            paintFingerprint = ForgeLink.Editor.NativePaintSurface.Capture(scene, new string('a', 64)).Fingerprint();
            heightsBefore = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
            TrialCamera.PositionAboveTerrain(scene, scatterSeam ? 100 : 50, 80, log);
            wait.Restart(); stage = 2; return false;
        }

        private void VerifyLiveLayerSettings(Scene scene, int originalLayers)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
            var blend = assembly.GetType("ForgeLink.Editor.NativeTerrainBlend", true);
            var layer = assembly.GetType("ForgeLink.Editor.NativeTerrainLayer", true);
            var observe = blend.GetMethod("ObserveLayerSettings", flags) ?? throw new InvalidOperationException("Live layer observer is unavailable.");
            var add = layer.GetMethod("AddEmpty", flags) ?? throw new InvalidOperationException("Layer creation is unavailable.");
            var normal = blend.GetMethod("ApplyNewLayerDefaults", flags) ?? throw new InvalidOperationException("Normal blend settings are unavailable.");
            var scatter = blend.GetMethod("ApplyNewScatterDefaults", flags) ?? throw new InvalidOperationException("Scatter blend settings are unavailable.");
            JArray Read() => (JArray)observe.Invoke(null, new object[] { scene });
            JArray before;
            try { before = Read(); }
            catch (TargetInvocationException ex) when (ex.InnerException is InvalidOperationException &&
                ex.InnerException.Message.StartsWith("地表设置采样超过时间上限", StringComparison.Ordinal))
            {
                log("cold layer observation exceeded its sampling budget; retrying after initialization: " + ex.InnerException.Message);
                before = Read();
            }
            if (before.Count != originalLayers) throw new InvalidOperationException("Initial live layer count differs from the scene.");
            IntPtr material = (IntPtr)add.Invoke(null, new object[] { scene, "rock_cliff", originalLayers });
            normal.Invoke(null, new object[] { scene, originalLayers, material });
            var ordinary = Read();
            if (ordinary.Count != originalLayers + 1 || (string)ordinary[originalLayers]["name"] != "rock_cliff")
                throw new InvalidOperationException("The new test layer is missing from the live observation.");
            for (int i = 0; i < originalLayers; i++)
                if (!JToken.DeepEquals(before[i], ordinary[i])) throw new InvalidOperationException("Creating the test layer changed an existing layer observation.");
            var seasons = (JArray)ordinary[originalLayers]["seasons"];
            if (seasons.Count != 4) throw new InvalidOperationException("The live observation did not return four seasons.");
            foreach (var season in seasons)
                if (Math.Abs((double)season["smoothBlendAmount"] - .5) > .0001 || Math.Abs((double)season["heightBlendScale"] - .6) > .0001 ||
                    (bool)season["heightBlend"] || (bool)season["diffuseAlphaTransparency"] || (bool)season["triplanar"])
                    throw new InvalidOperationException("The live observer did not report the applied test-layer blend settings.");
            var flagsBefore = NativeTerrainTrial.TrialFloraLayerFlags(scene, originalLayers);
            for (int i = 0; i < 4; i++)
                if ((bool)seasons[i]["floraLayerFlag"] != (flagsBefore[i] != 0)) throw new InvalidOperationException("The observed flora flag differs from the test layer.");
            scatter.Invoke(null, new object[] { scene, originalLayers, material });
            var enabled = Read();
            for (int i = 0; i < originalLayers; i++)
                if (!JToken.DeepEquals(before[i], enabled[i])) throw new InvalidOperationException("Enabling the test layer flag changed an existing layer observation.");
            var enabledSeasons = (JArray)enabled[originalLayers]["seasons"];
            if (enabledSeasons.Count != 4 || enabledSeasons.Any(value => (bool?)value["floraLayerFlag"] != true) ||
                !NativeTerrainTrial.TrialFloraLayerFlag(scene, originalLayers))
                throw new InvalidOperationException("The live observer missed an enabled flora flag.");
            log("PASS: live layer observation matched new-layer blend and flora flags while preserving the existing layer");
        }

        private void VerifyExistingFloraBrush(Scene scene)
        {
            var after = NativeTerrainTrial.CaptureFloraDraw(scene);
            string[] Outside(NativeTerrainTrial.FloraDrawRecord[] items) => items.Where(item => item.Layer != 1 ||
                Math.Sqrt((item.X - 50) * (item.X - 50) + (item.Y - 80) * (item.Y - 80)) > 10)
                .Select(item => Convert.ToBase64String(item.Bytes)).OrderBy(value => value, StringComparer.Ordinal).ToArray();
            if (!Outside(existingLayerFloraBefore).SequenceEqual(Outside(after)))
                throw new InvalidOperationException("Painting the existing layer changed unrelated flora records.");
            var beforeTarget = existingLayerFloraBefore.Count(item => item.Layer == 1 &&
                Math.Sqrt((item.X - 50) * (item.X - 50) + (item.Y - 80) * (item.Y - 80)) <= 10);
            var afterTarget = after.Count(item => item.Layer == 1 &&
                Math.Sqrt((item.X - 50) * (item.X - 50) + (item.Y - 80) * (item.Y - 80)) <= 10);
            var weights = NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, 2, _ => { });
            if (!existingBaseWeightsBefore.SequenceEqual(NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, 1, _ => { })))
                throw new InvalidOperationException("Painting the existing flora layer changed the unrelated base layer.");
            var heights = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
            if (heights.Length != existingLayerHeightsBefore.Length || heights.Where((row, index) => !row.SequenceEqual(existingLayerHeightsBefore[index])).Any())
                throw new InvalidOperationException("Painting the existing flora layer changed terrain heights.");
            int side = (int)Math.Round(Math.Sqrt(weights.Length)), changed = 0;
            if (side * side != weights.Length || weights.Length != existingLayerWeightsBefore.Length)
                throw new InvalidOperationException("The existing flora layer's weight layout changed.");
            for (int i = 0; i < weights.Length; i++)
            {
                if (Math.Abs(weights[i] - existingLayerWeightsBefore[i]) <= .000001f) continue;
                double x = (i / side) * 100d / (side - 1), y = (i % side) * 100d / (side - 1);
                if (Math.Sqrt((x - 50) * (x - 50) + (y - 80) * (y - 80)) > 8 + 2 * 100d / (side - 1))
                    throw new InvalidOperationException("The existing-layer brush changed a weight outside its footprint.");
                changed++;
            }
            log("existing-layer brush: changed weights=" + changed + "; target flora records=" + beforeTarget + " -> " + afterTarget +
                "; unchanged outside records=" + Outside(after).Length);
            if (changed == 0) throw new InvalidOperationException("The existing-layer brush did not change its target weights.");
            if (File.Exists(System.IO.Path.Combine(root, "new-blank-existing-flora-generate")) ||
                File.Exists(System.IO.Path.Combine(root, "new-blank-existing-flora-scratch"))) return;
            if (afterTarget <= beforeTarget)
                throw new InvalidOperationException("The existing-layer brush did not demonstrate immediate target flora generation.");
            log("PASS: native existing-layer brush generated bounded flora without changing outside records");
        }

        private void InspectExistingFloraGeneration(Scene scene)
        {
            var after = NativeTerrainTrial.CaptureFloraDraw(scene);
            bool InTarget(NativeTerrainTrial.FloraDrawRecord item) => item.Layer == 1 &&
                Math.Sqrt((item.X - 50) * (item.X - 50) + (item.Y - 80) * (item.Y - 80)) <= 10;
            string[] Outside(NativeTerrainTrial.FloraDrawRecord[] source, int vector) => source.Where(item => !InTarget(item) &&
                BitConverter.ToInt32(item.Bytes, 52) == vector).Select(item => Convert.ToBase64String(item.Bytes))
                .OrderBy(value => value, StringComparer.Ordinal).ToArray();
            int Count(NativeTerrainTrial.FloraDrawRecord[] source, int vector) => source.Count(item => InTarget(item) && BitConverter.ToInt32(item.Bytes, 52) == vector);
            var oldRendered = Outside(existingLayerBeforeGeneration, 0x80); var newRendered = Outside(after, 0x80);
            var oldPending = Outside(existingLayerBeforeGeneration, 0xa8); var newPending = Outside(after, 0xa8);
            log("existing-layer generation inspection: outside rendered " + oldRendered.Length + " -> " + newRendered.Length +
                " equal=" + oldRendered.SequenceEqual(newRendered) + "; outside pending " + oldPending.Length + " -> " + newPending.Length +
                " equal=" + oldPending.SequenceEqual(newPending) + "; target rendered " + Count(existingLayerBeforeGeneration, 0x80) + " -> " + Count(after, 0x80) +
                "; target pending " + Count(existingLayerBeforeGeneration, 0xa8) + " -> " + Count(after, 0xa8));
            log("PASS: existing-layer generator effects were recorded on the isolated test map");
        }

        private void VerifyScratchFloraGeneration(Scene scene)
        {
            string[] Records(NativeTerrainTrial.FloraDrawRecord[] values) => values.Select(item => item.Layer + "/" + Convert.ToBase64String(item.Bytes))
                .OrderBy(value => value, StringComparer.Ordinal).ToArray();
            var after = NativeTerrainTrial.CaptureFloraDraw(scene);
            if (!Records(existingLayerBeforeGeneration).SequenceEqual(Records(after)))
                throw new InvalidOperationException("Scratch generation changed the real scene's existing flora records.");
            if (scratchFloraCounts == null || scratchFloraCounts.TargetRendered + scratchFloraCounts.TargetPending == 0)
                throw new InvalidOperationException("Scratch generation produced no target-area candidates.");
            log("PASS: isolated scratch generation produced target candidates while preserving all real flora records");
        }

        private void VerifyScratchAppend(Scene scene, bool reopened)
        {
            bool Target(NativeTerrainTrial.FloraDrawRecord item) => item.Layer == 1 &&
                Math.Sqrt((item.X - 50) * (item.X - 50) + (item.Y - 80) * (item.Y - 80)) <= 10;
            string[] Outside(NativeTerrainTrial.FloraDrawRecord[] records) => records.Where(item => !Target(item))
                .Select(item => item.Layer + "/" + Convert.ToBase64String(item.Bytes, 0, 40) + "/" +
                    BitConverter.ToInt32(item.Bytes, 48) + "/" + BitConverter.ToInt32(item.Bytes, 52))
                .OrderBy(value => value, StringComparer.Ordinal).ToArray();
            var actual = NativeTerrainTrial.CaptureFloraDraw(scene);
            var old = Outside(existingLayerBeforeGeneration); var now = Outside(actual);
            File.WriteAllLines(System.IO.Path.Combine(root, reopened ? "scratch-outside-after.txt" : "scratch-outside-before.txt"), now);
            int targetCount = actual.Count(Target);
            string Groups(NativeTerrainTrial.FloraDrawRecord[] records) => string.Join(",", records.Where(item => !Target(item))
                .GroupBy(item => "L" + item.Layer + "/S" + BitConverter.ToInt32(item.Bytes, 48) + "/V" + BitConverter.ToInt32(item.Bytes, 52).ToString("X"))
                .OrderBy(group => group.Key).Select(group => group.Key + ":" + group.Count()));
            log("trial-only bounded append " + (reopened ? "after reopen" : "before save") + ": target=" + targetCount +
                "; outside=" + old.Length + " -> " + now.Length + "; equal=" + old.SequenceEqual(now));
            log("trial-only outside flora groups before=" + Groups(existingLayerBeforeGeneration) + "; after=" + Groups(actual));
            bool baseline = File.Exists(System.IO.Path.Combine(root, "new-blank-scratch-baseline-save"));
            if (baseline && reopened)
            {
                log("PASS: isolated outside flora save and reopen baseline was measured");
                return;
            }
            string controlFile = System.IO.Path.Combine(root, "scratch-control-after.txt");
            if (!baseline && reopened && File.Exists(controlFile))
            {
                string[] control = File.ReadAllLines(controlFile);
                log("trial-only reopened outside flora equals untouched control=" + control.SequenceEqual(now));
                if (!control.SequenceEqual(now) || targetCount == 0)
                    throw new InvalidOperationException("The isolated scratch append differs from the save/reopen control outside its target.");
                log("PASS: bounded scratch append retained its target and outside flora after save and reopen");
                return;
            }
            if (!old.SequenceEqual(now) || (!baseline && targetCount == 0))
                throw new InvalidOperationException("The isolated scratch append did not preserve outside flora or its target.");
            if (reopened) log("PASS: bounded scratch append retained its target and outside flora after save and reopen");
        }

        private void VerifyPlacedFloraQuery(Scene scene)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
            var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
            var bridge = assembly.GetType("ForgeLink.Editor.AiEditorBridge", true);
            var policy = bridge.GetField("Policy", flags).GetValue(null);
            string sceneId = (string)bridge.GetMethod("SceneIdentity", flags).Invoke(null, null);
            var bounds = assembly.GetType("ForgeLink.Editor.AiBounds", true);
            object Box(double low, double high) => Activator.CreateInstance(bounds, new object[] { low, low, 0d, high, high, 60d });
            policy.GetType().GetMethod("SetBox", flags).Invoke(policy, new[] { (object)sceneId, Box(0, 20) });
            object ticket = policy.GetType().GetMethod("Ticket", flags | BindingFlags.Instance).Invoke(policy, null);
            var execute = bridge.GetMethod("Execute", flags);
            JObject Query(JObject args) => (JObject)execute.Invoke(null, new object[] { "forgelink_observe_placed_flora", args, ticket });
            var first = Query(new JObject());
            if ((bool?)first["ok"] != true && ((string)first["error"] ?? "").Contains("采样时间上限")) first = Query(new JObject());
            var items = first["entries"] as JArray;
            if ((bool?)first["ok"] != true || (int?)first["sampleCount"] != 1 || items == null || items.Count != 1 ||
                (string)items[0]["kind"] != "flora_grass_b" || Math.Abs((double)items[0]["position"][0] - 10) > .01 ||
                Math.Abs((double)items[0]["position"][1] - 10) > .01)
                throw new InvalidOperationException("The placed-flora query did not isolate the in-Box plant: " + first);
            string revision = (string)first["revision"];
            policy.GetType().GetMethod("SetBox", flags).Invoke(policy, new[] { (object)sceneId, Box(70, 90) });
            var changedBox = Query(new JObject { ["revision"] = revision });
            if ((bool?)changedBox["ok"] == true) throw new InvalidOperationException("The placed-flora query accepted a revision from a different Box.");
            var second = Query(new JObject()); var secondItems = second["entries"] as JArray;
            if ((bool?)second["ok"] != true || (int?)second["sampleCount"] != 1 || secondItems == null || secondItems.Count != 1 ||
                Math.Abs((double)secondItems[0]["position"][0] - 80) > .01)
                throw new InvalidOperationException("The placed-flora query did not follow the new Box: " + second);
            log("PASS: product observed only each Box's placed flora and rejected a revision from the other Box");
        }

        private JObject ReadTrialLayerFlora(Scene scene, string layer)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
            var read = assembly.GetType("ForgeLink.Editor.NativeTerrainFloraObservation", true).GetMethod("Read", flags);
            if (read == null) throw new InvalidOperationException("The live flora observer is unavailable.");
            try { return (JObject)read.Invoke(null, new object[] { scene, layer, 0, null }); }
            catch (TargetInvocationException ex) when (ex.InnerException is InvalidOperationException &&
                ex.InnerException.Message.StartsWith("图层植被采样超过时间上限", StringComparison.Ordinal))
            { return (JObject)read.Invoke(null, new object[] { scene, layer, 0, null }); }
        }

        private void VerifyInspectorAddedFlora(Scene scene, string oldLayer, JObject oldFlora)
        {
            if (!JToken.DeepEquals(oldFlora, ReadTrialLayerFlora(scene, oldLayer)))
                throw new InvalidOperationException("Using the target layer inspector changed the preexisting layer's flora settings.");
            var actual = ReadTrialLayerFlora(scene, TrialFloraLayerName);
            var entries = (JArray)actual["entries"];
            int kinds = extraFloraAdded ? 3 : 2;
            if ((int)actual["total"] != kinds * 4 || entries.Count != kinds * 4 || ((JArray)actual["seasons"]).Count != 4 ||
                ((JArray)actual["seasons"]).Any(value => (int)value["directCount"] != kinds))
                throw new InvalidOperationException("The flora observer did not find both inserted kinds for every season.");
            foreach (int season in Enumerable.Range(0, 4))
            {
                foreach (var expected in new[] { new { Name = "flora_grass_a_non_shadow", Density = densityChanged ? 70d : 55d, Seed = 1, Min = 0.65d, Max = 1d },
                    new { Name = "flora_green__mix", Density = zeroDensityApplied ? 0d : densityChanged ? 15d : 30d, Seed = 2, Min = 0.8d, Max = 1.2d } })
                {
                    var found = entries.Where(value => (int)value["seasonIndex"] == season && (string)value["name"] == expected.Name).ToArray();
                    if (found.Length != 1 || Math.Abs((double)found[0]["density"] - expected.Density) > .0001 ||
                        (int)found[0]["seedIndex"] != expected.Seed ||
                        ((JArray)found[0]["sizeMin"]).Any(value => Math.Abs((double)value - expected.Min) > .0001) ||
                        ((JArray)found[0]["sizeMax"]).Any(value => Math.Abs((double)value - expected.Max) > .0001))
                        throw new InvalidOperationException("The inserted flora parameters differ from the native observer's live result.");
                }
                if (extraFloraAdded)
                {
                    var third = entries.Where(value => (int)value["seasonIndex"] == season && (string)value["name"] == "flora_plant__mix").ToArray();
                    if (third.Length != 1 || Math.Abs((double)third[0]["density"] - 25) > .0001 || (int)third[0]["seedIndex"] != 3 ||
                        ((JArray)third[0]["sizeMin"]).Any(value => Math.Abs((double)value - .5) > .0001) ||
                        ((JArray)third[0]["sizeMax"]).Any(value => Math.Abs((double)value - 1.2) > .0001))
                        throw new InvalidOperationException("The appended flora parameters differ from the requested configuration.");
                }
            }
            log("PASS: isolated native inspector added two flora kinds to all seasons without changing the old layer settings");
        }

        private void VerifyLiveFloraParameters(Scene scene, int targetLayer)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            const BindingFlags instanceFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
            var type = assembly.GetType("ForgeLink.Editor.NativeTerrainFloraObservation", true);
            var read = type.GetMethod("Read", flags) ?? throw new InvalidOperationException("Live layer flora reader is unavailable.");
            JObject Read(string name, int offset, string revision)
            {
                try { return (JObject)read.Invoke(null, new object[] { scene, name, offset, revision }); }
                catch (TargetInvocationException ex) { throw ex.InnerException ?? ex; }
            }
            object journal = null, recorder = null; MethodInfo capture = null, finish = null; Type journalType = null;
            bool record = File.Exists(System.IO.Path.Combine(root, "new-blank-record-layer-flora"));
            if (record)
            {
                try { Read("rock_cliff", 0, null); }
                catch (InvalidOperationException ex) when (ex.Message.StartsWith("图层植被采样超过时间上限", StringComparison.Ordinal))
                { log("cold flora observation exceeded its sampling budget; retrying after initialization"); Read("rock_cliff", 0, null); }
                journalType = assembly.GetType("ForgeLink.Editor.AiObservationJournal", true);
                var recorderType = assembly.GetType("ForgeLink.Editor.AiLayerFloraRecorder", true);
                journal = Activator.CreateInstance(journalType, instanceFlags, null,
                    new object[] { System.IO.Path.Combine(root, "flora-settings-record"), "forgelink_trial_scene" }, null);
                recorder = Activator.CreateInstance(recorderType, true);
                capture = recorderType.GetMethod("Capture", instanceFlags); finish = recorderType.GetMethod("Finish", instanceFlags);
                if (capture == null || finish == null) throw new InvalidOperationException("Layer flora recorder is unavailable.");
                var layerNames = new JArray("desert_a", "rock_cliff");
                Func<string, int, string, JObject> reader = Read;
                for (int i = 0; i < 2; i++) capture.Invoke(recorder, new object[] { journal, "trial-scene", layerNames, DateTime.UtcNow.ToString("O"), reader });
            }
            context.AddProceduralFlora(targetLayer, new TerrainEditContext.FloraDefinition {
                FloraKindName = "flora_grass_a_non_shadow", Density = 55f, SeedIndex = 1,
                SizeMin = .65f, SizeMax = 1.25f, ColonyRadius = 3.5f, ColonyThreshold = .25f, WeightOffset = .55f });
            context.AddProceduralFlora(targetLayer, new TerrainEditContext.FloraDefinition {
                FloraKindName = "flora_green__mix", Density = 30f, SeedIndex = 2,
                SizeMin = .8f, SizeMax = 1.2f, ColonyRadius = 0f, ColonyThreshold = 0f, WeightOffset = .5f });
            context.FinalizeFlora();
            JObject sample;
            try { sample = Read("rock_cliff", 0, null); }
            catch (InvalidOperationException ex) when (ex.Message.StartsWith("图层植被采样超过时间上限", StringComparison.Ordinal))
            {
                log("cold flora observation exceeded its sampling budget; retrying after initialization");
                sample = Read("rock_cliff", 0, null);
            }
            var values = (JArray)sample["entries"];
            if ((int)sample["total"] != 8 || values.Count != 8 || sample["nextOffset"].Type != JTokenType.Null)
                throw new InvalidOperationException("The test layer did not expose two flora records for each season.");
            for (int season = 0; season < 4; season++)
            {
                var records = values.Where(value => (int)value["seasonIndex"] == season).ToArray();
                if (records.Length != 2 || (string)records[0]["name"] != "flora_grass_a_non_shadow" ||
                    Math.Abs((double)records[0]["density"] - 55) > .001 || (int)records[0]["seedIndex"] != 1 ||
                    Math.Abs((double)records[0]["sizeMin"][0] - .65) > .001 || Math.Abs((double)records[0]["sizeMax"][2] - 1.25) > .001 ||
                    Math.Abs((double)records[0]["colonyRadius"] - 3.5) > .001 || Math.Abs((double)records[0]["colonyThreshold"] - .25) > .001 ||
                    Math.Abs((double)records[0]["weightOffset"] - .55) > .001 || (string)records[1]["name"] != "flora_green__mix" ||
                    Math.Abs((double)records[1]["density"] - 30) > .001 || (int)records[1]["seedIndex"] != 2)
                    throw new InvalidOperationException("A live flora observation differs from the two configured test records.");
            }
            log("PASS: live flora observation matched two configured kinds and their parameters in all four seasons");
            if (record)
            {
                var bridge = assembly.GetType("ForgeLink.Editor.AiEditorBridge", true);
                var info = bridge.GetMethod("LayerFloraInfo", flags) ?? throw new InvalidOperationException("Layer flora tool bridge is unavailable.");
                var bridged = (JObject)info.Invoke(null, new object[] { scene, new JObject { ["layer"] = "rock_cliff" } });
                if ((bool?)bridged["ok"] != true || !JToken.DeepEquals(bridged["entries"], sample["entries"]))
                    throw new InvalidOperationException("The live tool bridge did not return the observed flora records.");
                var layerNames = new JArray("desert_a", "rock_cliff"); Func<string, int, string, JObject> reader = Read;
                for (int i = 0; i < 2; i++) capture.Invoke(recorder, new object[] { journal, "trial-scene", layerNames, DateTime.UtcNow.ToString("O"), reader });
                finish.Invoke(recorder, new[] { journal });
                var stop = journalType.GetMethod("Stop", instanceFlags);
                var completion = (Task)stop.Invoke(journal, new object[] { "测试结束", null });
                if (!completion.Wait(TimeSpan.FromSeconds(5))) throw new InvalidOperationException("Layer flora test journal did not finish.");
                string directory = (string)journalType.GetProperty("DirectoryPath", instanceFlags).GetValue(journal);
                var events = File.ReadAllLines(System.IO.Path.Combine(directory, "events.jsonl")).Select(JObject.Parse).ToArray();
                var changes = events.Where(value => (string)value["kind"] == "layer_flora_settings_changed" && (string)value["detail"]["layer"] == "rock_cliff").ToArray();
                if (!events.Any(value => (string)value["kind"] == "baseline_layer_flora" && (string)value["detail"]["layer"] == "rock_cliff") ||
                    changes.Length != 2 || !changes.Any(value => (string)value["detail"]["phase"] == "before" && (int)value["detail"]["total"] == 0) ||
                    !changes.Any(value => (string)value["detail"]["phase"] == "after" && (int)value["detail"]["total"] == 8) ||
                    Directory.GetFiles(directory, "地图制作总结-*.md").Length != 0)
                    throw new InvalidOperationException("The local recording did not retain the layer flora before/after without an automatic summary.");
                log("PASS: layer flora tool and local recording captured the test layer's before and after settings");
            }
        }

        private bool FinishVisual(Scene scene)
        {
                if (!layerScatterProbe && ForgeLink.Editor.NativePaintSurface.Capture(scene, new string('a', 64)).Fingerprint() != paintFingerprint)
                    throw new InvalidOperationException("Placed flora changed the new scene's material weights.");
                var actual = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
                if (actual.Length != heightsBefore.Length || actual.Where((values, i) => !values.SequenceEqual(heightsBefore[i])).Any())
                    throw new InvalidOperationException("Placed flora changed the new scene's editable terrain heights.");
                if (saveProbe) PrepareNamedScene(scene);
                return true;
        }

        private bool RunHeightUndo(Scene scene)
        {
            if (File.Exists(System.IO.Path.Combine(root, "new-blank-height-undo-guard")))
                heightUndoGuardWeights = new[] { NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, 1, _ => { }), NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, 2, _ => { }) };
            Action<float[]> apply = null;
            if (File.Exists(System.IO.Path.Combine(root, "new-blank-height-undo-managed")))
                apply = values => { context.SetHeightData(0, 0, values); context.FinalizeEditing(); };
            heightUndoExpected = NativeTerrainTrial.InvestigateSparseHeightUndo(scene, log, apply);
            if (heightUndoGuardWeights != null)
                for (int slot = 1; slot <= heightUndoGuardWeights.Length; slot++)
                    if (!heightUndoGuardWeights[slot - 1].SequenceEqual(NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, slot, _ => { })))
                        throw new InvalidOperationException("Height undo changed existing material weights.");
            if (saveProbe) PrepareNamedScene(scene);
            return true;
        }

        private bool RunPaintUndo(Scene scene)
        {
            bool guard = File.Exists(System.IO.Path.Combine(root, "new-blank-paint-undo-flora-guard"));
            if (guard) paintUndoGuardWeights = NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, 2, _ => { });
            paintUndoExpected = AiPaintUndoTrial.Run(scene, guard, log);
            if (saveProbe) PrepareNamedScene(scene);
            return true;
        }

        private void PrepareNamedScene(Scene scene)
        {
            const string name = "forgelink_trial_scene";
            string module = System.IO.Path.Combine(root, "Modules", "ForgeLinkTerrainTrial");
            string sceneDir = System.IO.Path.Combine(module, "SceneObj", name);
            string dataDir = System.IO.Path.Combine(module, "SceneEditData", name);
            if (!Directory.Exists(sceneDir) || !Directory.Exists(dataDir) || scene.GetName() != name)
                throw new InvalidOperationException("The new test scene is not in its isolated directory.");
            string resolved = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Utilities.GetFullFilePathOfScene(name)));
            string expected = System.IO.Path.Combine(sceneDir, "scene.xscene");
            if (!string.Equals(resolved, expected, StringComparison.OrdinalIgnoreCase) || !File.Exists(expected))
                throw new InvalidOperationException("The new scene did not resolve to the isolated test directory.");
            log("new-scene naming probe: name=" + scene.GetName() + "; module=" + scene.GetModulePath() + "; resolved=" + resolved);
        }

        internal void VerifySaved(Scene scene)
        {
            if (scene == null || scene.Pointer == UIntPtr.Zero || scene.GetName() != "forgelink_trial_scene" || !scene.ContainsTerrain)
                throw new InvalidOperationException("The newly created test scene did not reopen with terrain.");
            if (File.Exists(System.IO.Path.Combine(root, "new-blank-scratch-append-save")) ||
                File.Exists(System.IO.Path.Combine(root, "new-blank-scratch-baseline-save")))
            { VerifyScratchAppend(scene, true); return; }
            if (boxChatProbe != null && File.Exists(System.IO.Path.Combine(root, "new-blank-box-reopen")))
            { boxChatProbe.VerifyReopened(scene); return; }
            if (paintUndoSeamExpected != null)
            {
                if (scene.GetFloraInstanceCount() != 1 || ForgeLink.Editor.NativePaintSurface.ReadLayerNames(scene).Length != 2)
                    throw new InvalidOperationException("The seam trial lost its flora sentinel or material layer.");
                for (int n = 0; n < paintUndoSeamExpected.Length; n++)
                {
                    var actual = NativeTerrainTrial.CaptureNodeLayer(scene, n / 2, n % 2, 2, _ => { });
                    if (actual.Length != paintUndoSeamExpected[n].Length || actual.Where((value, i) => Math.Abs(value - paintUndoSeamExpected[n][i]) > 0.01f).Any())
                        throw new InvalidOperationException("The seam undo did not survive reopening across all nodes.");
                }
                log("PASS: trial-only seam paint undo and later edit survived save and reopen");
                return;
            }
            if (paintUndoExpected != null)
            {
                if (scene.GetFloraInstanceCount() != 1) throw new InvalidOperationException("The unrelated flora sentinel was lost in the paint undo trial.");
                var names = ForgeLink.Editor.NativePaintSurface.ReadLayerNames(scene);
                int targetSlot = paintUndoGuardWeights == null ? 2 : 3;
                var actual = NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, targetSlot, _ => { });
                if (names.Length != targetSlot || names[targetSlot - 1] != "rock_cliff" || actual.Length != paintUndoExpected.Length ||
                    actual.Where((value, index) => Math.Abs(value - paintUndoExpected[index]) > 0.01f).Any())
                    throw new InvalidOperationException("The paint undo or later edit did not survive reopening.");
                if (paintUndoGuardWeights != null)
                {
                    var guard = NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, 2, _ => { });
                    if (guard.Length != paintUndoGuardWeights.Length || guard.Where((value, index) => Math.Abs(value - paintUndoGuardWeights[index]) > 0.01f).Any() ||
                        !NativeTerrainTrial.CaptureFloraDraw(scene).Any(item => item.Layer == 1))
                        throw new InvalidOperationException("The unrelated flora layer or its weights did not survive reopening.");
                }
                log("PASS: trial-only paint undo preserved later work and rejected conflicts after save and reopen");
                return;
            }
            if (heightUndoExpected != null)
            {
                var profile = ForgeLink.Editor.NativePaintSurface.Open(scene);
                float reopenedMin = BitConverter.ToSingle(BitConverter.GetBytes(ForgeLink.Editor.NativePaintSurface.Integer(profile.Terrain, 0x154)), 0);
                float reopenedMax = BitConverter.ToSingle(BitConverter.GetBytes(ForgeLink.Editor.NativePaintSurface.Integer(profile.Terrain, 0x158)), 0);
                log("trial height encoding after reopen: global=" + reopenedMin + ".." + reopenedMax);
                if (File.Exists(System.IO.Path.Combine(root, "new-blank-height-undo-sentinel")) && scene.GetFloraInstanceCount() != 1)
                    throw new InvalidOperationException("The unrelated trial flora sentinel did not survive height undo.");
                var reopened = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
                if (reopened.Length != heightUndoExpected.Length) throw new InvalidOperationException("Height undo node count changed after reopen.");
                for (int n = 0; n < reopened.Length; n++)
                {
                    if (reopened[n].Length != heightUndoExpected[n].Length) throw new InvalidOperationException("Height undo layout changed after reopen.");
                    for (int i = 0; i < reopened[n].Length; i++) if (Math.Abs(reopened[n][i] - heightUndoExpected[n][i]) > 0.05f)
                        throw new InvalidOperationException("Height undo or the unrelated height edit did not survive reopening.");
                }
                if (heightUndoGuardWeights != null)
                {
                    var names = ForgeLink.Editor.NativePaintSurface.ReadLayerNames(scene);
                    if (names.Length != 2 || names[1] != "forgelink_scatter_guard") throw new InvalidOperationException("Height undo changed the guard layer.");
                    for (int slot = 1; slot <= heightUndoGuardWeights.Length; slot++)
                    {
                        var actual = NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, slot, _ => { });
                        if (actual.Length != heightUndoGuardWeights[slot - 1].Length || actual.Where((value, i) => Math.Abs(value - heightUndoGuardWeights[slot - 1][i]) > 0.01f).Any())
                            throw new InvalidOperationException("Height undo changed guard layer weights after reopening.");
                    }
                    if (!NativeTerrainTrial.CaptureFloraDraw(scene).Any(item => item.Layer == 1))
                        throw new InvalidOperationException("Existing guard flora was lost after reopening.");
                }
                log(File.Exists(System.IO.Path.Combine(root, "new-blank-height-undo-conflict")) ?
                    "PASS: conflicting height undo left both later edits intact after save and reopen" :
                    File.Exists(System.IO.Path.Combine(root, "new-blank-height-undo-control")) ?
                    "PASS: height undo control retained both strokes after save and reopen" :
                    "PASS: trial-only sparse height restore retained the unrelated edit after save and reopen");
                return;
            }
            if (floraVisual && scene.GetFloraInstanceCount() != (layerScatterProbe ? 1 : 3))
                throw new InvalidOperationException("The new test scene's placed flora did not persist.");
            if (layerScatterProbe)
            {
                var names = ForgeLink.Editor.NativePaintSurface.ReadLayerNames(scene);
                int target = guardScatter ? 2 : 1;
                if (names.Length != target + 1 + (laterLayerWeights == null ? 0 : 1) || names[target] != (floraUiGuard ? TrialFloraLayerName : floraConfigApi ? "rock_cliff" : "flora_habitat_a"))
                    throw new InvalidOperationException("The scatter test layer did not survive reopening.");
                if (laterLayerWeights != null)
                {
                    var later = NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, 4, _ => { });
                    if (names[3] != "forgelink_later_guard" || later.Length != laterLayerWeights.Length ||
                        later.Where((value, index) => Math.Abs(value - laterLayerWeights[index]) > .01f).Any())
                        throw new InvalidOperationException("The later guard layer did not survive the target edits and reopening.");
                }
                if ((scatterFlag || scatterProduct || floraConfigApi || floraUiGuard) && !NativeTerrainTrial.TrialFloraLayerFlag(scene, target))
                    throw new InvalidOperationException("The new layer's Flora Layer flag did not survive reopening.");
                if (guardScatter && !guardFloraFlags.SequenceEqual(NativeTerrainTrial.TrialFloraLayerFlags(scene, 1)))
                    throw new InvalidOperationException("The existing scatter layer's flora flags changed after reopening.");
                int side = scatterSeam ? 2 : 1;
                for (int nx = 0; nx < side; nx++) for (int ny = 0; ny < side; ny++)
                {
                    var values = NativeTerrainTrial.CaptureNodeLayer(scene, nx, ny, target + 1, _ => { });
                    var expected = scatterWeights[nx * side + ny];
                    if (values.Length != expected.Length) throw new InvalidOperationException("Scatter weight dimensions changed after reopening.");
                    for (int i = 0; i < values.Length; i++) if (Math.Abs(values[i] - expected[i]) > 0.01f)
                        throw new InvalidOperationException("The scatter test layer's weights did not survive reopening.");
                }
                if (guardScatter)
                {
                    var guardWeights = NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, 2, _ => { });
                    if (guardWeights.Length != guardWeightsBeforeScatter.Length) throw new InvalidOperationException("The existing scatter layer changed size after reopening.");
                    for (int i = 0; i < guardWeights.Length; i++) if (Math.Abs(guardWeights[i] - guardWeightsBeforeScatter[i]) > 0.01f)
                        throw new InvalidOperationException("Existing scatter weights changed after reopening.");
                    var records = NativeTerrainTrial.CaptureFloraDraw(scene);
                    log("new-scene reopened flora records: " + records.Length + "; layers=" +
                        string.Join(",", records.GroupBy(item => item.Layer).Select(group => group.Key + ":" + group.Count())));
                    if (targetScatterOnly && (!records.Any(item => item.Layer == 1) || (!floraConfigInspect && !records.Any(item => item.Layer == 2))))
                        throw new InvalidOperationException("A scatter layer did not regenerate after reopening the new test scene.");
                    if (targetScatterOnly) LogReopenedScatterDelta(records);
                    if (floraConfigInspect) log("flora API inspection after reopen: target records=" + records.Count(item => item.Layer == 2));
                }
                log("new-scene scatter-layer weights survived reopening");
                if (File.Exists(System.IO.Path.Combine(root, "new-blank-scatter-preset-density")))
                {
                    float expectedDensity = File.Exists(System.IO.Path.Combine(root, "new-blank-scatter-preset-zero")) ? 0 : 30;
                    NativeTerrainTrial.AssertPresetDensityForTrial(scene, "flora_habitat_a", "flora_grass_a_non_shadow", expectedDensity, log);
                    if (File.Exists(System.IO.Path.Combine(root, "new-blank-scatter-preset-append")))
                    {
                        NativeTerrainTrial.AssertPresetDensityForTrial(scene, "flora_habitat_a", "flora_grass_b", 20, log);
                        var native = ForgeLink.Editor.NativePaintSurface.Open(scene);
                        int activeSeason = ForgeLink.Editor.NativePaintSurface.Integer(native.NativeScene, 0x3504);
                        var added = NativeTerrainTrial.CountTrialFloraKindBySeason(scene, target, "flora_grass_b");
                        var old = NativeTerrainTrial.CountTrialFloraKindBySeason(scene, target, "flora_grass_a_non_shadow");
                        if (activeSeason < 0 || activeSeason > 3 || added[activeSeason] == 0 ||
                            (expectedDensity == 0 && old[activeSeason] != 0))
                            throw new InvalidOperationException("The reopened active season did not retain the replacement plants.");
                    }
                    log("PASS: preset flora settings retained their four-season values after reopening");
                }
                if (floraUiGuard)
                {
                    var guardNow = ReadTrialLayerFlora(scene, names[1]);
                    if (guardFloraBefore == null || !JToken.DeepEquals(guardFloraBefore["entries"], guardNow["entries"]))
                        throw new InvalidOperationException("Existing layer flora settings changed after reopening.");
                    VerifyInspectorAddedFlora(scene, names[1], guardNow);
                    log("reopened custom flora layer retained both kinds and densities for all four seasons");
                }
            }
            if (terrainProduct)
            {
                if (scene.GetFloraInstanceCount() != 1) throw new InvalidOperationException("The unrelated flora sentinel was not preserved.");
                terrainProductDriver.VerifySaved(scene);
            }
            log("new-scene reopened: terrain=" + scene.ContainsTerrain + "; placed flora=" + scene.GetFloraInstanceCount());
        }

        private void PlaceFlora(Scene scene)
        {
            var native = ForgeLink.Editor.NativePaintSurface.Open(scene);
            IntPtr runtime = ForgeLink.Editor.NativePaintSurface.Pointer(native.NativeScene, 0x99a50);
            if (!ForgeLink.Editor.NativePaintSurface.Readable(runtime, 0x1ee0)) throw new InvalidOperationException("The new scene's runtime terrain is unavailable.");
            long stagedBefore = VectorBytes(runtime, 0x1ec8, 96);
            long proceduralBefore = VectorBytes(runtime, 0x1ea8, 0);
            if (stagedBefore != 0 || proceduralBefore != 0) throw new InvalidOperationException("Unexpected flora is already staged in the new scene.");
            var engine = typeof(Scene).Assembly;
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
            var service = engine.GetType("TaleWorlds.Engine.EngineApplicationInterface", true).GetField("ITerrainEdit", flags).GetValue(null);
            var contract = engine.GetType("TaleWorlds.Engine.ITerrainEdit", true);
            var add = contract.GetMethod("AddPlacedFlora", flags);
            var finalize = contract.GetMethod("FinalizeFlora", flags);
            if (service == null || add == null || finalize == null) throw new InvalidOperationException("Placed-flora API is unavailable.");
            int countBefore = scene.GetFloraInstanceCount();
            foreach (float x in new[] { 48f, 50f, 52f })
            {
                float z = scene.GetTerrainHeight(new Vec2(x, 80));
                if (float.IsNaN(z) || float.IsInfinity(z) || Math.Abs(z - 30) > 0.1f) throw new InvalidOperationException("Unexpected new-scene ground height.");
                var frame = MatrixFrame.Identity; frame.origin = new Vec3(x, 80, z);
                add.Invoke(service, new object[] { scene, "tree_high_a", frame });
                log("new-scene flora staging bytes=" + VectorBytes(runtime, 0x1ec8, 96) + "; origin=" + x + ",80," + z);
            }
            if (VectorBytes(runtime, 0x1ec8, 96) != 3 * 96 || VectorBytes(runtime, 0x1ea8, 0) != 0)
                throw new InvalidOperationException("The editor did not stage exactly the requested placed flora.");
            finalize.Invoke(service, new object[] { scene });
            log("new-scene placed-flora finalization: stored count " + countBefore + " -> " + scene.GetFloraInstanceCount() +
                "; remaining staging bytes=" + VectorBytes(runtime, 0x1ec8, 96));
        }

        private void CreateFloraLayer(Scene scene)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
            var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
            var layers = assembly.GetType("ForgeLink.Editor.NativeTerrainLayer", true);
            var blend = assembly.GetType("ForgeLink.Editor.NativeTerrainBlend", true);
            var brush = assembly.GetType("ForgeLink.Editor.NativeTerrainMaterialBrush", true);
            if (targetScatterOnly) MeasureTrialScatterBounds(scene, assembly, flags);
            int target = guardScatter ? 2 : 1;
            float centerX = scatterSeam ? 100f : 50f;
            float brushRadius = scatterWide ? 20f : 8f;
            if (floraUiGuard)
            {
                string guardName = ForgeLink.Editor.NativePaintSurface.ReadLayerNames(scene)[1];
                JObject guardFlora = guardFloraBefore = ReadTrialLayerFlora(scene, guardName);
                if (File.Exists(System.IO.Path.Combine(root, "new-blank-flora-product-call")))
                {
                    if (File.Exists(System.IO.Path.Combine(root, "new-blank-flora-product-existing")))
                    {
                        object material = layers.GetMethod("AddEmptyNamed", flags).Invoke(null, new object[] { scene, "rock_cliff", TrialFloraLayerName, target });
                        blend.GetMethod("ApplyNewLayerDefaults", flags).Invoke(null, new object[] { scene, target, material });
                        brush.GetMethod("PaintNewLayer", flags).Invoke(null, new object[] { scene, target + 1, centerX, 80f, brushRadius, 0.6f });
                        LogScatterGuardDelta("after creating existing empty test layer", NativeTerrainTrial.CaptureFloraDraw(scene));
                        AddFloraToExistingThroughProduct(scene, assembly, flags);
                    }
                    else CreateCustomScatterThroughProduct(scene, assembly, flags);
                    VerifyInspectorAddedFlora(scene, guardName, guardFlora);
                    LogScatterGuardDelta("after AI product custom scatter", NativeTerrainTrial.CaptureFloraDraw(scene));
                }
                else
                {
                object material = layers.GetMethod("AddEmpty", flags).Invoke(null, new object[] { scene, "rock_cliff", target });
                LogScatterGuardDelta("after AddEmpty", NativeTerrainTrial.CaptureFloraDraw(scene));
                blend.GetMethod("ApplyNewScatterDefaults", flags).Invoke(null, new object[] { scene, target, material });
                if (File.Exists(System.IO.Path.Combine(root, "new-blank-flora-product-config")))
                {
                    var specs = assembly.GetType("ForgeLink.Editor.AiLayerFloraSpec", true);
                    var config = assembly.GetType("ForgeLink.Editor.NativeTerrainFloraConfig", true);
                    var request = JArray.Parse("[{\"name\":\"flora_grass_a_non_shadow\",\"density\":55,\"seed\":1,\"sizeMin\":0.65,\"sizeMax\":1},{\"name\":\"flora_green__mix\",\"density\":30,\"seed\":2,\"sizeMin\":0.8,\"sizeMax\":1.2}]");
                    object parsed = specs.GetMethod("Parse", flags).Invoke(null, new object[] { request });
                    object prepared = config.GetMethod("Prepare", flags).Invoke(null, new object[] { scene, parsed });
                    config.GetMethod("ApplyNewLayer", flags).Invoke(null, new object[] { scene, target, prepared });
                    log("trial used the product flora configuration adapter for both plant kinds");
                }
                else NativeTerrainTrial.InspectFloraLayerInspector(scene, target, log);
                VerifyInspectorAddedFlora(scene, guardName, guardFlora);
                log("trial flora UI: checking pre-existing renderer records after insertion");
                LogScatterGuardDelta("after native flora insertion", NativeTerrainTrial.CaptureFloraDraw(scene));
                if (File.Exists(System.IO.Path.Combine(root, "new-blank-flora-ui-preinit")))
                {
                    RefreshTrialInspectorScatter(scene);
                    LogScatterGuardDelta("after initializing the empty target layer", NativeTerrainTrial.CaptureFloraDraw(scene));
                }
                log("trial flora UI: starting target material brush");
                brush.GetMethod("PaintNewLayer", flags).Invoke(null, new object[] { scene, target + 1, centerX, 80f, brushRadius, 0.6f });
                LogScatterGuardDelta("after PaintNewLayer", NativeTerrainTrial.CaptureFloraDraw(scene));
                log("trial flora UI: initializing the target renderer before leaving this editor frame");
                RefreshTrialInspectorScatter(scene);
                LogScatterGuardDelta("after same-frame target refresh", NativeTerrainTrial.CaptureFloraDraw(scene));
                }
            }
            else if (scatterProduct) CreateScatterThroughProduct(scene, assembly, flags);
            else if (floraConfigApi)
            {
                object material = layers.GetMethod("AddEmpty", flags).Invoke(null, new object[] { scene, "rock_cliff", target });
                if (guardScatter) LogScatterGuardDelta("after AddEmpty", NativeTerrainTrial.CaptureFloraDraw(scene));
                blend.GetMethod("ApplyNewScatterDefaults", flags).Invoke(null, new object[] { scene, target, material });
                if (guardScatter) LogScatterGuardDelta("after ApplyNewScatterDefaults", NativeTerrainTrial.CaptureFloraDraw(scene));
                var engine = typeof(Scene).Assembly;
                var service = engine.GetType("TaleWorlds.Engine.EngineApplicationInterface", true).GetField("ITerrainEdit", flags).GetValue(null);
                var contract = engine.GetType("TaleWorlds.Engine.ITerrainEdit", true);
                var add = contract.GetMethod("AddProceduralFloraToLayer", flags) ?? throw new InvalidOperationException("The layer flora API is unavailable.");
                object result = add.Invoke(service, new object[] { scene, target, "flora_grass_a_non_shadow", 55f, 1, 0.65f, 1f, 0f, 0f, 0.5f });
                log("test-only AddProceduralFloraToLayer returned " + result + " for rock_cliff, grass density 55");
                if (File.Exists(System.IO.Path.Combine(root, "new-blank-flora-multiple-kinds")))
                {
                    object second = add.Invoke(service, new object[] { scene, target, "flora_green__mix", 30f, 2, 0.8f, 1.2f, 0f, 0f, 0.5f });
                    log("test-only AddProceduralFloraToLayer returned " + second + " for a second kind, density 30");
                }
                if (guardScatter) LogScatterGuardDelta("after AddProceduralFloraToLayer", NativeTerrainTrial.CaptureFloraDraw(scene));
                if (File.Exists(System.IO.Path.Combine(root, "new-blank-flora-api-rebind")))
                {
                    NativeTerrainTrial.RebindLayerMaterialForTrial(scene, target, log);
                    JObject observed = ReadTrialLayerFlora(scene, "rock_cliff");
                    log("target live configuration after API and rebind: " + observed.ToString(Newtonsoft.Json.Formatting.None));
                    if ((int)observed["total"] != 8) throw new InvalidOperationException("The API and rebind did not install both kinds in all four live materials.");
                }
                if (floraConfigFinalize)
                {
                    if (File.Exists(System.IO.Path.Combine(root, "new-blank-flora-scoped-finalize")))
                        NativeTerrainTrial.FinalizeFloraWithProtectedPending(scene, target, () => FinalizeFloraForTrial(scene), log);
                    else FinalizeFloraForTrial(scene);
                    log("test-only FinalizeFlora returned after the layer flora API call");
                    if (guardScatter) LogScatterGuardDelta("after FinalizeFlora", NativeTerrainTrial.CaptureFloraDraw(scene));
                }
                brush.GetMethod("PaintNewLayer", flags).Invoke(null, new object[] { scene, target + 1, centerX, 80f, brushRadius, 0.6f });
                if (File.Exists(System.IO.Path.Combine(root, "new-blank-flora-api-rebind"))) RefreshTrialInspectorScatter(scene);
                if (guardScatter) LogScatterGuardDelta("after PaintNewLayer", NativeTerrainTrial.CaptureFloraDraw(scene));
            }
            else
            {
                object material = layers.GetMethod("AddEmpty", flags).Invoke(null, new object[] { scene, "flora_habitat_a", target });
                blend.GetMethod("ApplyNewLayerDefaults", flags).Invoke(null, new object[] { scene, target, material });
                if (scatterFlag) NativeTerrainTrial.SetTrialFloraLayerFlag(scene, target, log);
                brush.GetMethod("PaintNewLayer", flags).Invoke(null, new object[] { scene, target + 1, centerX, 80f, brushRadius, 0.6f });
            }
            var names = ForgeLink.Editor.NativePaintSurface.ReadLayerNames(scene);
            if (names.Length != target + 1 || names[target] != (floraUiGuard ? TrialFloraLayerName : floraConfigApi ? "rock_cliff" : "flora_habitat_a") ||
                !baseBeforeScatter.SequenceEqual(NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, 1, _ => { })))
                throw new InvalidOperationException("Creating the scatter test layer altered unrelated layer data.");
            if (guardScatter && !guardWeightsBeforeScatter.SequenceEqual(NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, 2, _ => { })))
                throw new InvalidOperationException("Creating the scatter test layer altered the existing scatter weights.");
            if ((scatterFlag || scatterProduct || floraConfigApi || floraUiGuard) && !NativeTerrainTrial.TrialFloraLayerFlag(scene, target))
                throw new InvalidOperationException("The new layer did not enable Flora Layer for all seasons.");
            if (guardScatter && !guardFloraFlags.SequenceEqual(NativeTerrainTrial.TrialFloraLayerFlags(scene, 1)))
                throw new InvalidOperationException("Creating the scatter test layer altered the existing flora flags.");
            if (scatterFlag || scatterProduct || floraConfigApi || floraUiGuard) log("new flora flags enabled for all seasons; existing flags unchanged");
            int nodes = scatterSeam ? 2 : 1, changed = 0;
            scatterWeights = new float[nodes * nodes][];
            for (int nx = 0; nx < nodes; nx++) for (int ny = 0; ny < nodes; ny++)
            {
                var weights = NativeTerrainTrial.CaptureNodeLayer(scene, nx, ny, target + 1, _ => { });
                scatterWeights[nx * nodes + ny] = weights;
                int side = (int)Math.Round(Math.Sqrt(weights.Length));
                if (side * side != weights.Length) throw new InvalidOperationException("Unexpected scatter test grid.");
                for (int i = 0; i < weights.Length; i++)
                {
                    if (weights[i] <= 0.000001f) continue;
                    double px = nx * 100d + (i / side) * 100d / (side - 1), py = ny * 100d + (i % side) * 100d / (side - 1);
                    double dx = px - centerX, dy = py - 80;
                    if (Math.Sqrt(dx * dx + dy * dy) > brushRadius + 2 * 100d / (side - 1))
                        throw new InvalidOperationException("Scatter-layer weights changed outside the test footprint.");
                    changed++;
                }
            }
            if (changed == 0) throw new InvalidOperationException("The scatter test layer received no weights.");
            log("new scatter layer received " + changed + " localized weights; checking the rendered result");
        }

        private static void FinalizeFloraForTrial(Scene scene)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
            var engine = typeof(Scene).Assembly;
            var service = engine.GetType("TaleWorlds.Engine.EngineApplicationInterface", true).GetField("ITerrainEdit", flags).GetValue(null);
            engine.GetType("TaleWorlds.Engine.ITerrainEdit", true).GetMethod("FinalizeFlora", flags).Invoke(service, new object[] { scene });
        }

        private void RefreshTrialInspectorScatter(Scene scene)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
            Type bounds = assembly.GetType("ForgeLink.Editor.AiBounds", true);
            bool repeat = File.Exists(System.IO.Path.Combine(root, "new-blank-flora-ui-repeat"));
            object box = Activator.CreateInstance(bounds, new object[] { repeat ? -20d : -10d, 20d, -30d, repeat ? 120d : 110d, 140d, 100d });
            bool allSeasons = File.Exists(System.IO.Path.Combine(root, "new-blank-flora-ui-all-seasons"));
            var generate = assembly.GetType("ForgeLink.Editor.NativeTerrainScatter", true).GetMethod(allSeasons ? "GenerateNewLayerAllSeasonsForTrial" : "GenerateNewLayer", flags);
            if (generate == null) throw new InvalidOperationException("The product's target-layer scatter refresh is unavailable.");
            object accepted = generate.Invoke(null, new object[] { scene, 2, box, 45d });
            log("product scatter refresh accepted " + accepted + " target candidates after native UI insertion; allSeasons=" + allSeasons);
        }

        private void MeasureTrialScatterBounds(Scene scene, Assembly assembly, BindingFlags flags)
        {
            string modules = System.IO.Path.Combine(root, "Modules");
            var catalog = assembly.GetType("ForgeLink.Editor.AiFloraCatalog", true);
            var flora = assembly.GetType("ForgeLink.Editor.NativePlacedFlora", true);
            catalog.GetMethod("Search", flags).Invoke(null, new object[] { modules, "flora" });
            double radius = 0;
            foreach (string name in new[] { "flora_grass_a_non_shadow", "flora_green__mix", "flora_plant__mix", "tree_high__mix", "flora_green__mix_flower" })
            {
                object entry = catalog.GetMethod("Find", flags).Invoke(null, new object[] { modules, name });
                if (entry == null) throw new InvalidOperationException("The test scatter kind is unavailable: " + name);
                object bounds = flora.GetMethod("Measure", flags).Invoke(null, new object[] { scene, entry, 0f, 0f, 0f, 1.75f });
                double extent = (double)bounds.GetType().GetField("MaxX", flags).GetValue(bounds);
                radius = Math.Max(radius, extent);
                log("trial scatter conservative resource radius for " + name + " at max scale: " + extent);
            }
            if (radius > 45) throw new InvalidOperationException("Trial scatter resources exceed the conservative verification radius.");
        }

        private void CreateScatterThroughProduct(Scene scene, Assembly assembly, BindingFlags flags)
        {
            var catalog = assembly.GetType("ForgeLink.Editor.AiFloraCatalog", true);
            catalog.GetMethod("Search", flags).Invoke(null, new object[] { System.IO.Path.Combine(root, "Modules"), "flora" });
            var bridge = assembly.GetType("ForgeLink.Editor.AiEditorBridge", true);
            bridge.GetMethod("Open", flags).Invoke(null, null); bridge.GetMethod("Tick", flags).Invoke(null, null);
            var model = bridge.GetField("model", flags).GetValue(null) ?? throw new InvalidOperationException("The AI dock did not open for the scatter test.");
            var modelType = model.GetType();
            modelType.GetProperty("BoxMin", flags).SetValue(model, scatterSeam ? "75,55,-20" : "25,55,-20");
            modelType.GetProperty("BoxMax", flags).SetValue(model, scatterSeam ? "125,105,90" : "75,105,90");
            modelType.GetMethod("SetBox", flags).Invoke(model, null); modelType.GetMethod("Resume", flags).Invoke(model, null);
            var journalType = assembly.GetType("ForgeLink.Editor.AiTaskJournal", true);
            var journal = Activator.CreateInstance(journalType, System.IO.Path.Combine(root, "scatter-product-journal"), scene.GetName(), "fresh scatter test", "trial");
            modelType.GetField("journal", flags).SetValue(model, journal);
            var policy = bridge.GetField("Policy", flags).GetValue(null);
            object ticket = policy.GetType().GetMethod("Ticket", flags).Invoke(policy, null);
            var args = new JObject { ["x"] = scatterSeam ? 100 : 50, ["y"] = 80, ["radius"] = scatterWide ? 20 : 8, ["strength"] = 0.6 };
            var execute = bridge.GetMethod("Execute", flags);
            var denied = (JObject)execute.Invoke(null, new object[] { "forgelink_create_scatter_terrain", args, ticket });
            if (denied.Value<bool?>("ok") == true || ((string)denied["error"] ?? "").IndexOf("完整植被模型", StringComparison.Ordinal) < 0 ||
                ForgeLink.Editor.NativePaintSurface.ReadLayerNames(scene).Length != 2)
                throw new InvalidOperationException("The product accepted a scatter Box that does not cover the required bounds.");
            log("product correctly rejected a too-small scatter Box without creating a layer: " + denied.ToString(Newtonsoft.Json.Formatting.None));
            string minBox = scatterWide ? "39,19,-20" : scatterSeam ? "50,30,-20" : "0,30,-20";
            string maxBox = scatterWide ? "161,141,90" : scatterSeam ? "150,130,90" : "100,130,90";
            modelType.GetProperty("BoxMin", flags).SetValue(model, minBox);
            modelType.GetProperty("BoxMax", flags).SetValue(model, maxBox);
            modelType.GetMethod("SetBox", flags).Invoke(model, null); modelType.GetMethod("Resume", flags).Invoke(model, null);
            ticket = policy.GetType().GetMethod("Ticket", flags).Invoke(policy, null);
            var result = (JObject)execute.Invoke(null, new object[] { "forgelink_create_scatter_terrain", args, ticket });
            if (result.Value<bool?>("ok") != true) throw new InvalidOperationException("The scatter product tool rejected the isolated test: " + result);
            log("AI product created and refreshed the scatter layer: " + result.ToString(Newtonsoft.Json.Formatting.None));
            if (File.Exists(System.IO.Path.Combine(root, "new-blank-scatter-preset-inspect")))
            {
                JObject observed = ReadTrialLayerFlora(scene, "flora_habitat_a");
                var observer = assembly.GetType("ForgeLink.Editor.NativeTerrainFloraObservation", true);
                bool inherited = (bool)observer.GetMethod("HasUnaccountedInheritedFlora", flags)
                    .Invoke(null, new object[] { scene, "flora_habitat_a" });
                log("preset live flora inspection: unaccounted inherited=" + inherited + "; " +
                    observed.ToString(Newtonsoft.Json.Formatting.None));
                NativeTerrainTrial.InspectPresetParentsForTrial(scene, "flora_habitat_a", log);
                if (File.Exists(System.IO.Path.Combine(root, "new-blank-scatter-preset-density")))
                {
                    string[] OtherFlora() => NativeTerrainTrial.CaptureFloraDraw(scene).Where(item => item.Layer != 2)
                        .Select(item => item.Layer + "/" + Convert.ToBase64String(item.Bytes)).OrderBy(value => value, StringComparer.Ordinal).ToArray();
                    string[] otherBefore = OtherFlora();
                    var change = new JObject { ["layer"] = "flora_habitat_a", ["revision"] = observed["revision"].DeepClone(),
                        ["flora"] = new JArray(new JObject { ["name"] = "flora_grass_a_non_shadow", ["density"] = 30 }) };
                    var changed = (JObject)execute.Invoke(null, new object[] { "forgelink_set_layer_flora_density", change, ticket });
                    if (changed.Value<bool?>("ok") != true) throw new InvalidOperationException("The preset density adjustment failed: " + changed);
                    if (!otherBefore.SequenceEqual(OtherFlora())) throw new InvalidOperationException("Preset density changed another layer's flora.");
                    NativeTerrainTrial.AssertPresetDensityForTrial(scene, "flora_habitat_a", "flora_grass_a_non_shadow", 30, log);
                    log("PASS: AI adjusted an inherited preset's density without changing another layer");
                    if (File.Exists(System.IO.Path.Combine(root, "new-blank-scatter-preset-append")))
                    {
                        observed = ReadTrialLayerFlora(scene, "flora_habitat_a");
                        var add = new JObject { ["layer"] = "flora_habitat_a", ["revision"] = observed["revision"].DeepClone(),
                            ["flora"] = new JArray(new JObject { ["name"] = "flora_grass_b", ["density"] = 20, ["sizeMin"] = .7, ["sizeMax"] = 1.0 }) };
                        var added = (JObject)execute.Invoke(null, new object[] { "forgelink_add_layer_flora", add, ticket });
                        if (added.Value<bool?>("ok") != true) throw new InvalidOperationException("Adding a preset species failed: " + added);
                        int[] oldCounts = NativeTerrainTrial.CountTrialFloraKindBySeason(scene, 2, "flora_grass_a_non_shadow");
                        int[] addedCounts = NativeTerrainTrial.CountTrialFloraKindBySeason(scene, 2, "flora_grass_b");
                        log("preset flora after add: original by season=" + string.Join(",", oldCounts) + "; added=" + string.Join(",", addedCounts));
                        NativeTerrainTrial.InspectPresetParentsForTrial(scene, "flora_habitat_a", log);
                        if (oldCounts.Any(value => value == 0) || addedCounts.Any(value => value == 0))
                            throw new InvalidOperationException("Adding a preset plant lost the original or new flora in a season.");
                        if (!otherBefore.SequenceEqual(OtherFlora())) throw new InvalidOperationException("Adding a preset plant changed another layer's flora.");
                        log("PASS: AI added a plant to the preset while retaining its original four-season flora");
                        if (File.Exists(System.IO.Path.Combine(root, "new-blank-scatter-preset-zero")))
                        {
                            observed = ReadTrialLayerFlora(scene, "flora_habitat_a");
                            var disable = new JObject { ["layer"] = "flora_habitat_a", ["revision"] = observed["revision"].DeepClone(),
                                ["flora"] = new JArray(new JObject { ["name"] = "flora_grass_a_non_shadow", ["density"] = 0 }) };
                            var disabled = (JObject)execute.Invoke(null, new object[] { "forgelink_set_layer_flora_density", disable, ticket });
                            if (disabled.Value<bool?>("ok") != true) throw new InvalidOperationException("Disabling the preset species failed: " + disabled);
                            oldCounts = NativeTerrainTrial.CountTrialFloraKindBySeason(scene, 2, "flora_grass_a_non_shadow");
                            addedCounts = NativeTerrainTrial.CountTrialFloraKindBySeason(scene, 2, "flora_grass_b");
                            if (oldCounts.Any(value => value != 0) || addedCounts.Any(value => value == 0) || !otherBefore.SequenceEqual(OtherFlora()))
                                throw new InvalidOperationException("Replacing a preset plant did not preserve the remaining flora or another layer.");
                            NativeTerrainTrial.AssertPresetDensityForTrial(scene, "flora_habitat_a", "flora_grass_a_non_shadow", 0, log);
                            log("PASS: AI replaced one preset plant by zeroing its density and retaining the added kind");
                        }
                    }
                }
            }
        }

        private void CreateCustomScatterThroughProduct(Scene scene, Assembly assembly, BindingFlags flags)
        {
            string modules = System.IO.Path.Combine(root, "Modules");
            assembly.GetType("ForgeLink.Editor.AiFloraCatalog", true).GetMethod("Search", flags).Invoke(null, new object[] { modules, "flora" });
            assembly.GetType("ForgeLink.Editor.AiTerrainTemplateCatalog", true).GetMethod("Search", flags).Invoke(null, new object[] { modules, "rock" });
            var bridge = assembly.GetType("ForgeLink.Editor.AiEditorBridge", true);
            bridge.GetMethod("Open", flags).Invoke(null, null); bridge.GetMethod("Tick", flags).Invoke(null, null);
            object model = bridge.GetField("model", flags).GetValue(null) ?? throw new InvalidOperationException("The AI dock did not open for the custom scatter test.");
            var modelType = model.GetType();
            modelType.GetProperty("BoxMin", flags).SetValue(model, "-20,20,-30");
            modelType.GetProperty("BoxMax", flags).SetValue(model, "120,140,100");
            modelType.GetMethod("SetBox", flags).Invoke(model, null); modelType.GetMethod("Resume", flags).Invoke(model, null);
            var journalType = assembly.GetType("ForgeLink.Editor.AiTaskJournal", true);
            object journal = Activator.CreateInstance(journalType, System.IO.Path.Combine(root, "custom-scatter-product-journal"), scene.GetName(), "fresh custom scatter test", "trial");
            modelType.GetField("journal", flags).SetValue(model, journal);
            object policy = bridge.GetField("Policy", flags).GetValue(null);
            object ticket = policy.GetType().GetMethod("Ticket", flags).Invoke(policy, null);
            var args = new JObject { ["template"] = "rock_cliff", ["layer"] = TrialFloraLayerName, ["x"] = 50, ["y"] = 80,
                ["radius"] = 8, ["strength"] = .6, ["flora"] = JArray.Parse("[{\"name\":\"flora_grass_a_non_shadow\",\"density\":55,\"seed\":1,\"sizeMin\":0.65,\"sizeMax\":1},{\"name\":\"flora_green__mix\",\"density\":30,\"seed\":2,\"sizeMin\":0.8,\"sizeMax\":1.2}]") };
            var result = (JObject)bridge.GetMethod("Execute", flags).Invoke(null, new object[] { "forgelink_create_custom_scatter_terrain", args, ticket });
            if (result.Value<bool?>("ok") != true) throw new InvalidOperationException("AI custom scatter product rejected the isolated trial: " + result);
            log("AI custom scatter product created the requested material and flora: " + result.ToString(Newtonsoft.Json.Formatting.None));
        }

        private void PaintScatterThroughProduct(Scene scene, Assembly assembly, BindingFlags flags)
        {
            var bridge = assembly.GetType("ForgeLink.Editor.AiEditorBridge", true);
            object policy = bridge.GetField("Policy", flags).GetValue(null);
            object ticket = policy.GetType().GetMethod("Ticket", flags | BindingFlags.Instance).Invoke(policy, null);
            var args = new JObject { ["layer"] = TrialFloraLayerName, ["x"] = 62, ["y"] = 80, ["radius"] = 5, ["strength"] = .6 };
            var result = (JObject)bridge.GetMethod("Execute", flags).Invoke(null, new object[] { "forgelink_paint_scatter_terrain", args, ticket });
            if (result.Value<bool?>("ok") != true) throw new InvalidOperationException("AI product rejected the repeated scatter brush: " + result);
            log("AI product painted the existing scatter layer: " + result.ToString(Newtonsoft.Json.Formatting.None));
        }

        private void AddFloraToExistingThroughProduct(Scene scene, Assembly assembly, BindingFlags flags)
        {
            string modules = System.IO.Path.Combine(root, "Modules");
            assembly.GetType("ForgeLink.Editor.AiFloraCatalog", true).GetMethod("Search", flags).Invoke(null, new object[] { modules, "flora" });
            var bridge = assembly.GetType("ForgeLink.Editor.AiEditorBridge", true);
            bridge.GetMethod("Open", flags).Invoke(null, null); bridge.GetMethod("Tick", flags).Invoke(null, null);
            object model = bridge.GetField("model", flags).GetValue(null) ?? throw new InvalidOperationException("The AI dock did not open for the existing layer test.");
            var modelType = model.GetType();
            var journalType = assembly.GetType("ForgeLink.Editor.AiTaskJournal", true);
            object journal = Activator.CreateInstance(journalType, System.IO.Path.Combine(root, "existing-flora-product-journal"), scene.GetName(), "fresh existing layer test", "trial");
            modelType.GetField("journal", flags).SetValue(model, journal);
            object policy = bridge.GetField("Policy", flags).GetValue(null);
            JObject before = ReadTrialLayerFlora(scene, TrialFloraLayerName);
            var args = new JObject { ["layer"] = TrialFloraLayerName, ["revision"] = before["revision"].DeepClone(),
                ["flora"] = JArray.Parse("[{\"name\":\"flora_grass_a_non_shadow\",\"density\":55,\"seed\":1,\"sizeMin\":0.65,\"sizeMax\":1},{\"name\":\"flora_green__mix\",\"density\":30,\"seed\":2,\"sizeMin\":0.8,\"sizeMax\":1.2}]") };
            modelType.GetProperty("BoxMin", flags).SetValue(model, "45,75,25");
            modelType.GetProperty("BoxMax", flags).SetValue(model, "55,85,35");
            modelType.GetMethod("SetBox", flags).Invoke(model, null); modelType.GetMethod("Resume", flags).Invoke(model, null);
            object ticket = policy.GetType().GetMethod("Ticket", flags | BindingFlags.Instance).Invoke(policy, null);
            var execute = bridge.GetMethod("Execute", flags);
            var denied = (JObject)execute.Invoke(null, new object[] { "forgelink_add_layer_flora", args, ticket });
            if (denied.Value<bool?>("ok") == true || !JToken.DeepEquals(before["entries"], ReadTrialLayerFlora(scene, TrialFloraLayerName)["entries"]))
                throw new InvalidOperationException("The AI did not reject an existing layer that extends outside the Box.");
            log("AI correctly rejected configuring an existing layer whose complete flora footprint exceeds the Box");
            modelType.GetProperty("BoxMin", flags).SetValue(model, "-20,20,-30");
            modelType.GetProperty("BoxMax", flags).SetValue(model, "120,140,100");
            modelType.GetMethod("SetBox", flags).Invoke(model, null); modelType.GetMethod("Resume", flags).Invoke(model, null);
            ticket = policy.GetType().GetMethod("Ticket", flags | BindingFlags.Instance).Invoke(policy, null);
            var result = (JObject)execute.Invoke(null, new object[] { "forgelink_add_layer_flora", args, ticket });
            if (result.Value<bool?>("ok") != true) throw new InvalidOperationException("AI product rejected the existing empty layer: " + result);
            log("AI product added flora to the existing layer: " + result.ToString(Newtonsoft.Json.Formatting.None));
        }

        private void SetScatterDensitiesThroughProduct(Scene scene, Assembly assembly, BindingFlags flags)
        {
            var bridge = assembly.GetType("ForgeLink.Editor.AiEditorBridge", true);
            object policy = bridge.GetField("Policy", flags).GetValue(null);
            object ticket = policy.GetType().GetMethod("Ticket", flags | BindingFlags.Instance).Invoke(policy, null);
            var info = ReadTrialLayerFlora(scene, TrialFloraLayerName);
            var args = new JObject { ["layer"] = TrialFloraLayerName, ["revision"] = info["revision"].DeepClone(),
                ["flora"] = JArray.Parse("[{\"name\":\"flora_grass_a_non_shadow\",\"density\":70},{\"name\":\"flora_green__mix\",\"density\":15}]") };
            var result = (JObject)bridge.GetMethod("Execute", flags).Invoke(null, new object[] { "forgelink_set_layer_flora_density", args, ticket });
            if (result.Value<bool?>("ok") != true) throw new InvalidOperationException("AI product rejected the flora density adjustment: " + result);
            log("AI product adjusted both existing flora densities: " + result.ToString(Newtonsoft.Json.Formatting.None));
        }

        private void AppendScatterKindThroughProduct(Scene scene, Assembly assembly, BindingFlags flags)
        {
            var bridge = assembly.GetType("ForgeLink.Editor.AiEditorBridge", true);
            object policy = bridge.GetField("Policy", flags).GetValue(null);
            object ticket = policy.GetType().GetMethod("Ticket", flags | BindingFlags.Instance).Invoke(policy, null);
            var before = ReadTrialLayerFlora(scene, TrialFloraLayerName);
            var args = new JObject { ["layer"] = TrialFloraLayerName, ["revision"] = before["revision"].DeepClone(),
                ["flora"] = JArray.Parse("[{\"name\":\"flora_plant__mix\",\"density\":25,\"seed\":3,\"sizeMin\":0.5,\"sizeMax\":1.2}]") };
            var execute = bridge.GetMethod("Execute", flags);
            var result = (JObject)execute.Invoke(null, new object[] { "forgelink_add_layer_flora", args, ticket });
            if (result.Value<bool?>("ok") != true) throw new InvalidOperationException("AI product rejected adding a kind to an occupied flora layer: " + result);
            var after = ReadTrialLayerFlora(scene, TrialFloraLayerName);
            args["revision"] = after["revision"].DeepClone();
            var duplicate = (JObject)execute.Invoke(null, new object[] { "forgelink_add_layer_flora", args, ticket });
            if (duplicate.Value<bool?>("ok") == true || !JToken.DeepEquals(after["entries"], ReadTrialLayerFlora(scene, TrialFloraLayerName)["entries"]))
                throw new InvalidOperationException("The product failed to reject a duplicate flora kind without changes.");
            log("AI product added a third kind and rejected a duplicate: " + result.ToString(Newtonsoft.Json.Formatting.None));
        }

        private void SetSingleFloraDensityThroughProduct(Scene scene, Assembly assembly, BindingFlags flags, string name, double density)
        {
            var bridge = assembly.GetType("ForgeLink.Editor.AiEditorBridge", true);
            object policy = bridge.GetField("Policy", flags).GetValue(null);
            object ticket = policy.GetType().GetMethod("Ticket", flags | BindingFlags.Instance).Invoke(policy, null);
            var before = ReadTrialLayerFlora(scene, TrialFloraLayerName);
            var args = new JObject { ["layer"] = TrialFloraLayerName, ["revision"] = before["revision"].DeepClone(),
                ["flora"] = new JArray(new JObject { ["name"] = name, ["density"] = density }) };
            var result = (JObject)bridge.GetMethod("Execute", flags).Invoke(null, new object[] { "forgelink_set_layer_flora_density", args, ticket });
            if (result.Value<bool?>("ok") != true) throw new InvalidOperationException("AI product rejected setting zero density: " + result);
        }

        private void VerifyScatterGuard(Scene scene)
        {
            if (laterLayerWeights != null && !laterLayerWeights.SequenceEqual(NativeTerrainTrial.CaptureNodeLayer(scene, 0, 0, 4, _ => { })))
                throw new InvalidOperationException("Target flora edits changed the later independent guard layer.");
            var after = NativeTerrainTrial.CaptureFloraDraw(scene);
            var old = floraBeforeScatter.Where(item => item.Layer != 2).Select(item => Convert.ToBase64String(item.Bytes)).OrderBy(value => value, StringComparer.Ordinal).ToArray();
            var remaining = after.Where(item => item.Layer != 2).Select(item => Convert.ToBase64String(item.Bytes)).OrderBy(value => value, StringComparer.Ordinal).ToArray();
            if (!old.SequenceEqual(remaining)) throw new InvalidOperationException("Refreshing the new layer changed existing flora drawing records.");
            var added = after.Where(item => item.Layer == 2).ToArray();
            if (added.Length == 0 && floraConfigInspect)
            {
                if (missingScatterGuardBaseline) throw new InvalidOperationException("The test did not establish an outside-Box flora baseline.");
                log("flora API inspection: existing records stayed byte-identical; no target instances yet, saving the new test map for analysis");
                return;
            }
            if (added.Length == 0) throw new InvalidOperationException("The refreshed flora layer generated no inspectable instances.");
            log("new scatter records: " + added.Length + "; xyz ranges=" + added.Min(item => item.X) + ".." + added.Max(item => item.X) + "," +
                added.Min(item => item.Y) + ".." + added.Max(item => item.Y) + "," + added.Min(item => item.Z) + ".." + added.Max(item => item.Z));
            bool repeat = File.Exists(System.IO.Path.Combine(root, "new-blank-flora-ui-repeat"));
            double centerX = scatterSeam ? 100 : 50, left = repeat ? -20 : scatterWide ? 30 : scatterSeam ? 40 : -10, right = repeat ? 120 : scatterWide ? 170 : scatterSeam ? 160 : 110;
            double bottom = scatterWide ? 10 : 20, top = scatterWide ? 150 : 140, testRadius = scatterWide ? 20 : 8;
            foreach (var item in added)
            {
                if (item.X - 45 < left || item.X + 45 > right || item.Y - 45 < bottom || item.Y + 45 > top || item.Z - 45 < -30 || item.Z + 45 > 100)
                    throw new InvalidOperationException("A generated flora instance and its conservative 45-unit extent exceed the test Box.");
                double dx = item.X - centerX, dy = item.Y - 80;
                double repeatDx = item.X - 62;
                if (Math.Sqrt(dx * dx + dy * dy) > testRadius + 2 * 100d / 128 &&
                    (!repeat || Math.Sqrt(repeatDx * repeatDx + dy * dy) > 5 + 2 * 100d / 128))
                    throw new InvalidOperationException("A generated flora origin exceeded the test brush and sampling margin.");
            }
            if (missingScatterGuardBaseline) throw new InvalidOperationException("The test did not establish an outside-Box procedural-flora baseline.");
            log("PASS: " + old.Length + " pre-existing flora records stayed byte-identical; " + added.Length + " new records and conservative extents stayed in the Box");
        }

        private void LogScatterGuardDelta(string description, NativeTerrainTrial.FloraDrawRecord[] current)
        {
            var before = floraBeforeScatter.Where(item => item.Layer != 2).GroupBy(item => Convert.ToBase64String(item.Bytes))
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
            var after = current.Where(item => item.Layer != 2).GroupBy(item => Convert.ToBase64String(item.Bytes))
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
            int removed = before.Sum(pair => Math.Max(0, pair.Value - (after.TryGetValue(pair.Key, out int count) ? count : 0)));
            int added = after.Sum(pair => Math.Max(0, pair.Value - (before.TryGetValue(pair.Key, out int count) ? count : 0)));
            var examples = current.Where(item => item.Layer != 2 && !before.ContainsKey(Convert.ToBase64String(item.Bytes))).Take(6)
                .Select(item => "L" + item.Layer + " season=" + BitConverter.ToInt32(item.Bytes, 48) +
                    " vector=" + BitConverter.ToInt32(item.Bytes, 52).ToString("X") + " xyz=" + item.X + "," + item.Y + "," + item.Z);
            string targets = string.Join(",", current.Where(item => item.Layer == 2)
                .GroupBy(item => "S" + BitConverter.ToInt32(item.Bytes, 48) + "/V" + BitConverter.ToInt32(item.Bytes, 52).ToString("X"))
                .Select(group => group.Key + ":" + group.Count()));
            log(description + ": old-record additions=" + added + "; removals=" + removed + "; target vectors=" + targets + "; examples=" + string.Join(" | ", examples));
        }

        private static string ScatterContentKey(NativeTerrainTrial.FloraDrawRecord item)
        {
            // Renderer records can contain transient fields. Compare rounded
            // world positions and vector/season rather than runtime pointers.
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            return item.X.ToString("F3", culture) + "," + item.Y.ToString("F3", culture) + "," + item.Z.ToString("F3", culture) +
                "/S" + BitConverter.ToInt32(item.Bytes, 48) + "/V" + BitConverter.ToInt32(item.Bytes, 52);
        }

        private void LogReopenedScatterDelta(NativeTerrainTrial.FloraDrawRecord[] current)
        {
            var before = floraAfterScatter.Where(item => item.Layer == 2).GroupBy(ScatterContentKey)
                .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
            var after = current.Where(item => item.Layer == 2).GroupBy(ScatterContentKey)
                .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
            int removed = before.Sum(pair => Math.Max(0, pair.Value.Length - (after.TryGetValue(pair.Key, out var values) ? values.Length : 0)));
            int added = after.Sum(pair => Math.Max(0, pair.Value.Length - (before.TryGetValue(pair.Key, out var values) ? values.Length : 0)));
            var examples = before.Where(pair => pair.Value.Length > (after.TryGetValue(pair.Key, out var values) ? values.Length : 0))
                .Take(6).Select(pair => { var item = pair.Value[0]; return "S" + BitConverter.ToInt32(item.Bytes, 48) + "/V" +
                    BitConverter.ToInt32(item.Bytes, 52).ToString("X") + " xyz=" + item.X + "," + item.Y + "," + item.Z; });
            log("target scatter after reopen compared with trial append: additions=" + added + "; removals=" + removed + "; examples=" + string.Join(" | ", examples));
            Func<NativeTerrainTrial.FloraDrawRecord, string> xyKey = item => item.X.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + "," +
                item.Y.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + "/S" + BitConverter.ToInt32(item.Bytes, 48) + "/V" + BitConverter.ToInt32(item.Bytes, 52);
            var beforeXY = floraAfterScatter.Where(item => item.Layer == 2).GroupBy(xyKey).ToDictionary(group => group.Key, group => group.Select(item => item.Z).OrderBy(z => z).ToArray());
            var afterXY = current.Where(item => item.Layer == 2).GroupBy(xyKey).ToDictionary(group => group.Key, group => group.Select(item => item.Z).OrderBy(z => z).ToArray());
            int changedXY = beforeXY.Sum(pair => Math.Abs(pair.Value.Length - (afterXY.TryGetValue(pair.Key, out var values) ? values.Length : 0))) +
                afterXY.Where(pair => !beforeXY.ContainsKey(pair.Key)).Sum(pair => pair.Value.Length);
            double maxHeightDelta = 0;
            foreach (var pair in beforeXY) if (afterXY.TryGetValue(pair.Key, out var values))
                for (int i = 0; i < Math.Min(pair.Value.Length, values.Length); i++) maxHeightDelta = Math.Max(maxHeightDelta, Math.Abs(pair.Value[i] - values[i]));
            log("target scatter after reopen: changed XY count=" + changedXY + "; maximum height delta=" + maxHeightDelta);
        }

        private void PlaceFloraThroughProduct(Scene scene)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
            var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
            var catalog = assembly.GetType("ForgeLink.Editor.AiFloraCatalog", true);
            string modules = System.IO.Path.Combine(root, "Modules");
            var found = (Array)catalog.GetMethod("Search", flags).Invoke(null, new object[] { modules, "tree_high_a" });
            var names = found.Cast<object>().Select(item => (string)item.GetType().GetField("Name", flags).GetValue(item)).ToArray();
            if (names.Count(name => name == "tree_high_a") != 1)
                throw new InvalidOperationException("The product flora catalog could not uniquely find the test tree: " + string.Join(", ", names));
            var bridge = assembly.GetType("ForgeLink.Editor.AiEditorBridge", true);
            bridge.GetMethod("Open", flags).Invoke(null, null); bridge.GetMethod("Tick", flags).Invoke(null, null);
            var model = bridge.GetField("model", flags).GetValue(null) ?? throw new InvalidOperationException("The product AI dock did not open.");
            var modelType = model.GetType();
            modelType.GetProperty("BoxMin", flags).SetValue(model, "0,40,-20");
            modelType.GetProperty("BoxMax", flags).SetValue(model, "100,130,90");
            modelType.GetMethod("SetBox", flags).Invoke(model, null); modelType.GetMethod("Resume", flags).Invoke(model, null);
            var journalType = assembly.GetType("ForgeLink.Editor.AiTaskJournal", true);
            var journal = Activator.CreateInstance(journalType, System.IO.Path.Combine(root, "flora-product-journal"), scene.GetName(), "fresh flora test", "trial");
            modelType.GetField("journal", flags).SetValue(model, journal);
            var policy = bridge.GetField("Policy", flags).GetValue(null);
            object ticket = policy.GetType().GetMethod("Ticket", flags).Invoke(policy, null);
            var execute = bridge.GetMethod("Execute", flags);
            JObject Args(double x, double scale = 1, double rotation = 0) => new JObject {
                ["kind"] = "tree_high_a", ["x"] = x, ["y"] = 80, ["scale"] = scale, ["rotationDegrees"] = rotation };
            var denied = (JObject)execute.Invoke(null, new object[] { "forgelink_place_flora", Args(5), ticket });
            if ((bool?)denied["ok"] == true) throw new InvalidOperationException("Product accepted a tree whose complete bounds exceed the Box.");
            log("product correctly rejected an out-of-Box tree: " + denied);
            foreach (var item in new[] { new { X = 48d, Scale = 0.8, Rotation = 0d }, new { X = 50d, Scale = 1d, Rotation = 45d },
                new { X = 52d, Scale = 1.2, Rotation = 90d } })
            {
                var result = (JObject)execute.Invoke(null, new object[] { "forgelink_place_flora", Args(item.X, item.Scale, item.Rotation), ticket });
                if ((bool?)result["ok"] != true) throw new InvalidOperationException("Product rejected a contained test tree: " + result);
                if (Math.Abs((double)result["scale"] - item.Scale) > 0.001 || Math.Abs((double)result["rotationDegrees"] - item.Rotation) > 0.001)
                    throw new InvalidOperationException("Product did not retain the requested scale or rotation.");
                log("product placed a contained test tree: " + result);
            }
        }

        private static long VectorBytes(IntPtr owner, int offset, int stride)
        {
            IntPtr vector = IntPtr.Add(owner, offset);
            if (!ForgeLink.Editor.NativePaintSurface.Readable(vector, 24)) throw new InvalidOperationException("Flora staging vector is unreadable.");
            long start = Marshal.ReadIntPtr(vector).ToInt64(), end = Marshal.ReadIntPtr(vector, 8).ToInt64(), capacity = Marshal.ReadIntPtr(vector, 16).ToInt64();
            if (start == 0 && end == 0 && capacity == 0) return 0;
            if (start <= 0 || end < start || capacity < end || capacity - start > 16 * 1024 * 1024 ||
                (stride > 0 && (end - start) % stride != 0)) throw new InvalidOperationException("Flora staging vector layout is unsupported.");
            return end - start;
        }

        private Task Capture(string name)
        {
            var product = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
            var type = product.GetType("ForgeLink.Editor.AiScreenshot", true);
            return (Task)type.GetMethod("CaptureAsync", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .Invoke(null, new object[] { System.IO.Path.Combine(root, name) });
        }

        private static string CapturePath(Task task)
        {
            if (task.IsFaulted) throw new InvalidOperationException("New-scene view capture failed.", task.Exception.GetBaseException());
            var result = task.GetType().GetProperty("Result").GetValue(task);
            return (string)result.GetType().GetField("Path").GetValue(result);
        }
    }
}
