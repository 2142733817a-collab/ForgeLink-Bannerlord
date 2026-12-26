using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Drawing;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using Path = System.IO.Path;

namespace ForgeLink.TerrainEditorTrial
{
    // Development-only integration probe. All writes are to the copied scene
    // and task folder in the isolated runtime validated by SubModule.
    internal sealed class AiProductTrialDriver
    {
        private const BindingFlags Flags = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private readonly string root;
        private readonly Action<string> log;
        private string prefab;
        private string createdPrefab;
        private string grassPrefab;
        private int expectedGrass;
        private float grassZ;
        private float x, y, z;
        private int expectedMoved, expectedCopy, expectedCreated, expectedDeleted;
        private float expectedBasisX, expectedBasisY, expectedBasisZ;
        private string paintSchema, paintExpected;
        private string investigatedLayer;
        private float[][] heightBefore, heightRaised, heightExpected, publicHeightBefore, publicHeightRaised, publicHeightExpected;
        private Task capture;
        private Task observationCompleted;
        private string observationDirectory;
        private Task visualObservationCompleted;
        private string visualObservationDirectory;
        private Exception visualProbeFailure;
        private int? floraCountBefore;

        public AiProductTrialDriver(string root, Action<string> log) { this.root = root; this.log = log; }

        public void Run(Scene scene)
        {
            if (scene == null) throw new InvalidOperationException("The isolated scene is no longer open.");
            MeasureEditorHuman(scene);
            var assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(value => value.GetName().Name == "ForgeLink.Editor")
                ?? throw new InvalidOperationException("Isolated product assembly is not loaded.");
            var skillType = assembly.GetType("ForgeLink.Editor.AiMapSkill", true);
            var skill = Call(skillType, null, "LoadInstalled");
            string skillText = (string)skill.GetType().GetField("Text", Flags).GetValue(skill);
            string skillRoot = (string)skill.GetType().GetField("Root", Flags).GetValue(skill);
            if (!skillText.Contains("只按要求编辑该 Box 内相关的地形和物品")) throw new InvalidOperationException("Installed map skill lacks the local-area rule.");
            var references = (JObject)Call(skillType, null, "Search", skillRoot, "assets", "斯特吉亚", 0);
            if ((int?)references["total"] < 1 || !references.ToString().Contains("sturgia"))
                throw new InvalidOperationException("Installed map skill could not search its culture references.");
            var terrainCatalog = assembly.GetType("ForgeLink.Editor.AiTerrainTemplateCatalog", true);
            var rockTemplates = (Array)Call(terrainCatalog, null, "Search", Path.Combine(root, "Modules"), "rock_cliff");
            if (rockTemplates.Length != 1 || Call(terrainCatalog, null, "Find", Path.Combine(root, "Modules"), "rock_cliff") == null)
                throw new InvalidOperationException("The installed Native rock terrain template was not discovered.");
            log("PASS: installed Native rock terrain template is discoverable");
            log("map skill loaded from isolated product module and culture references searched");
            var bridge = assembly.GetType("ForgeLink.Editor.AiEditorBridge", true);
            var dock = assembly.GetType("ForgeLink.Editor.NativeAiDock", true);
            Call(bridge, null, "Open");
            if (!(bool)dock.GetProperty("IsActive", Flags).GetValue(null)) throw new InvalidOperationException("Native AI dock did not open.");
            Call(bridge, null, "Tick");
            var model = bridge.GetField("model", Flags).GetValue(null) ?? throw new InvalidOperationException("AI dock model is missing.");
            var messages = (List<string>)model.GetType().GetField("messages", Flags).GetValue(model);
            messages.Add("AI：这是隐藏副本的对话刷新测试。");
            Call(bridge, null, "Tick");
            if (!((string[])dock.GetField("lastConversationMessages", Flags).GetValue(null)).Any(value => value.Contains("对话刷新测试")))
                throw new InvalidOperationException("The native conversation view did not refresh.");
            model.GetType().GetProperty("BoxMin", Flags).SetValue(model, "-10000,-10000,-10000");
            model.GetType().GetProperty("BoxMax", Flags).SetValue(model, "10000,10000,10000");
            Call(model.GetType(), model, "SetBox");
            Call(model.GetType(), model, "Resume");
            var journalType = assembly.GetType("ForgeLink.Editor.AiTaskJournal", true);
            var journal = Activator.CreateInstance(journalType, Path.Combine(root, "ai-journal"), scene.GetName(), "isolated integration test", "trial");
            model.GetType().GetField("journal", Flags).SetValue(model, journal);
            var policy = bridge.GetField("Policy", Flags).GetValue(null);
            object ticket = Call(policy.GetType(), policy, "Ticket");
            var firstQueued = (Task<JObject>)Call(model.GetType(), model, "QueueTool", "forgelink_raise_terrain", new JObject());
            var secondQueued = (Task<JObject>)Call(model.GetType(), model, "QueueTool", "forgelink_lower_terrain", new JObject());
            Call(model.GetType(), model, "Tick");
            if (!firstQueued.IsCompleted || secondQueued.IsCompleted || (bool?)firstQueued.Result["success"] == true)
                throw new InvalidOperationException("Queued AI writes did not yield between editor ticks.");
            Call(model.GetType(), model, "Tick");
            if (!secondQueued.IsCompleted || (bool?)secondQueued.Result["success"] == true)
                throw new InvalidOperationException("The second invalid queued write was not safely rejected.");
            log("PASS: queued AI edits yield between real editor ticks");
            JObject status = Execute("forgelink_scene_status", new JObject());
            if ((bool?)status["ok"] != true || (bool?)status["paused"] != false) throw new InvalidOperationException("AI box did not resume: " + status);
            JObject list = Execute("forgelink_list_objects", new JObject());
            var item = ((JArray)list["objects"]).OfType<JObject>().FirstOrDefault();
            if (item == null) throw new InvalidOperationException("No editable prefab was found in the copied scene.");
            prefab = (string)item["prefab"];
            var firstPage = Execute("forgelink_list_objects", new JObject { ["limit"] = 1 });
            var secondPage = Execute("forgelink_list_objects", new JObject { ["limit"] = 1, ["offset"] = 1 });
            var filteredPage = Execute("forgelink_list_objects", new JObject { ["query"] = prefab, ["limit"] = 1 });
            if ((int?)firstPage["nextOffset"] != 1 || ((JArray)firstPage["objects"]).Count != 1 || ((JArray)secondPage["objects"]).Count != 1 ||
                (string)firstPage["objects"][0]["id"] == (string)secondPage["objects"][0]["id"] ||
                (string)filteredPage["objects"]?[0]?["prefab"] != prefab)
                throw new InvalidOperationException("Live object lookup did not paginate and filter the copied scene correctly.");
            log("PASS: live object lookup paginates and filters contained prefabs");
            var gridTimer = Stopwatch.StartNew();
            var grid = Execute("forgelink_sample_terrain_grid", new JObject { ["minX"] = 120, ["minY"] = 235,
                ["maxX"] = 140, ["maxY"] = 255, ["rows"] = 7, ["columns"] = 7 });
            gridTimer.Stop();
            float gridCenter = (float?)grid["values"]?[3]?[3] ?? float.NaN;
            float liveCenter = scene.GetTerrainHeight(new Vec2(130, 245));
            if ((bool?)grid["ok"] != true || (int?)grid["included"] != 49 || float.IsNaN(gridCenter) ||
                Math.Abs(gridCenter - liveCenter) > 0.0001f)
                throw new InvalidOperationException("The product terrain grid did not match the live editor: " + grid);
            log("PASS: bounded terrain grid matches the real editor; 49 points in " + gridTimer.ElapsedMilliseconds + " ms");
            var position = (JArray)item["position"];
            x = (float)position[0]; y = (float)position[1]; z = (float)position[2];
            // Exercise the record button against real editor state without
            // controlling a user's desktop or changing their map.
            Call(model.GetType(), model, "ToggleRecording");
            var observation = model.GetType().GetProperty("Observation", Flags).GetValue(model)
                ?? throw new InvalidOperationException("Recording did not start.");
            observationDirectory = (string)observation.GetType().GetProperty("DirectoryPath", Flags).GetValue(observation);
            Call(bridge, null, "Tick");
            var manualItem = FindAt(scene, prefab, x, y, z);
            var manualBefore = manualItem.GetGlobalFrame(); var manualAfter = manualBefore; manualAfter.origin.x += 0.35f;
            manualItem.SetGlobalFrame(manualAfter, true); manualItem.UpdateTriadFrameForEditor();
            Call(model.GetType(), model, "ToggleRecording");
            observationCompleted = (Task)observation.GetType().GetProperty("Completion", Flags).GetValue(observation);
            manualItem.SetGlobalFrame(manualBefore, true); manualItem.UpdateTriadFrameForEditor();
            expectedMoved = Count(scene, prefab, x + 2, y, z) + 1;
            expectedCopy = Count(scene, prefab, x + 4, y, z) + 1;
            JObject Args(float targetX) => new JObject { ["id"] = item["id"], ["expectedRevision"] = item["revision"],
                ["x"] = targetX, ["y"] = y, ["z"] = z };
            JObject outside = Execute("forgelink_move_object", Args(10001));
            if ((bool?)outside["ok"] == true) throw new InvalidOperationException("An outside move was accepted.");
            JObject stale = Args(x + 2); stale["expectedRevision"] = "stale";
            if ((bool?)Execute("forgelink_move_object", stale)["ok"] == true) throw new InvalidOperationException("A stale object revision was accepted.");
            JObject move = Execute("forgelink_move_object", Args(x + 2));
            if ((bool?)move["ok"] != true) throw new InvalidOperationException("Bounded move failed: " + move);
            item["revision"] = move["revision"];
            JObject copy = Execute("forgelink_duplicate_object", Args(x + 4));
            if ((bool?)copy["ok"] != true) throw new InvalidOperationException("Bounded copy failed: " + copy);
            var catalog = assembly.GetType("ForgeLink.Editor.AiPrefabCatalog", true);
            var entries = (Array)Call(catalog, null, "Search", Path.Combine(root, "Modules"), "rock", 50);
            foreach (var entry in entries)
            {
                string candidate = (string)entry.GetType().GetField("Name", Flags).GetValue(entry);
                if (GameEntity.PrefabExists(candidate)) { createdPrefab = candidate; break; }
            }
            if (createdPrefab == null) throw new InvalidOperationException("No loaded simple rock prefab was found in the test catalog.");
            expectedCreated = Count(scene, createdPrefab, x + 6, y, z) + 1;
            var place = Execute("forgelink_create_prefab", new JObject { ["prefab"] = createdPrefab, ["x"] = x + 6, ["y"] = y, ["z"] = z });
            if ((bool?)place["ok"] != true || Count(scene, createdPrefab, x + 6, y, z) != expectedCreated)
                throw new InvalidOperationException("Measured prefab placement failed: " + place);
            var transformed = Execute("forgelink_transform_object", new JObject { ["id"] = place["id"], ["expectedRevision"] = place["revision"], ["rotateDegrees"] = 30, ["scaleFactor"] = 1.2 });
            if ((bool?)transformed["ok"] != true) throw new InvalidOperationException("Bounded object rotation/scale failed: " + transformed);
            var transformedEntity = FindAt(scene, createdPrefab, x + 6, y, z);
            var basis = transformedEntity.GetGlobalFrame().rotation.s;
            expectedBasisX = basis.x; expectedBasisY = basis.y; expectedBasisZ = basis.z;
            expectedDeleted = Count(scene, createdPrefab, x + 8, y, z);
            var temporary = Execute("forgelink_create_prefab", new JObject { ["prefab"] = createdPrefab, ["x"] = x + 8, ["y"] = y, ["z"] = z });
            if ((bool?)temporary["ok"] != true) throw new InvalidOperationException("Could not create a deletion test prefab: " + temporary);
            var removed = Execute("forgelink_delete_object", new JObject { ["id"] = temporary["id"], ["expectedRevision"] = temporary["revision"] });
            if ((bool?)removed["ok"] != true || Count(scene, createdPrefab, x + 8, y, z) != expectedDeleted)
                throw new InvalidOperationException("Bounded prefab deletion failed: " + removed);
            if (File.Exists(Path.Combine(root, "ai-grass-prefab-probe")))
            {
                foreach (string candidate in new[] { "flora_grass_terrain_a", "flora_dry_grass_a", "flora_desert_bush_a" })
                {
                    var found = (Array)Call(catalog, null, "Search", Path.Combine(root, "Modules"), candidate, 50);
                    if (found.Length > 0 && GameEntity.PrefabExists(candidate)) { grassPrefab = candidate; break; }
                }
                if (grassPrefab == null) throw new InvalidOperationException("No simple grass or ground-cover prefab is loaded in the copied scene.");
                grassZ = scene.GetTerrainHeight(new Vec2(130, 245));
                expectedGrass = Count(scene, grassPrefab, 130, 245, grassZ) + 1;
                var grass = Execute("forgelink_create_prefab", new JObject { ["prefab"] = grassPrefab, ["x"] = 130, ["y"] = 245, ["z"] = grassZ });
                if ((bool?)grass["ok"] != true || Count(scene, grassPrefab, 130, 245, grassZ) != expectedGrass)
                    throw new InvalidOperationException("Creating the bounded grass prefab failed: " + grass);
                log("PASS: product placed a loaded ground-cover prefab " + grassPrefab + " at the copied terrain height");
            }
            var terrain = Execute("forgelink_terrain_info", new JObject());
            bool layerVisualInvestigation = File.Exists(Path.Combine(root, "ai-product-layer-visual"));
            if (File.Exists(Path.Combine(root, "ai-product-layer-add")) && !layerVisualInvestigation)
            {
                InvestigateProductLayerCreation(scene, terrain, Execute);
                terrain = Execute("forgelink_terrain_info", new JObject());
            }
            else if (File.Exists(Path.Combine(root, "ai-layer-add-investigation")))
            {
                InvestigateLayerAddition(scene, assembly, terrain, Execute);
                terrain = Execute("forgelink_terrain_info", new JObject());
            }
            var layers = ((JArray)terrain["layers"]).OfType<JObject>().Select(value => (string)value["name"]).ToArray();
            if (layers.Length < 2) throw new InvalidOperationException("The trial scene needs at least two terrain layers.");
            for (int i = 0; i < layers.Length; i++)
            {
                try
                {
                    var material = scene.GetTerrainPhysicsMaterialAtLayer(i);
                    log("native terrain physics probe: layer=" + i + "; name=" + layers[i] + "; material=" +
                        (material.IsValid ? material.Name : "unavailable"));
                }
                catch (Exception ex) { log("native terrain physics probe unavailable at layer " + i + ": " + ex.GetType().Name); }
            }
            if (File.Exists(Path.Combine(root, "ai-smooth-investigation"))) InvestigateHeightModeTwo(scene);
            bool observedNativeBrush = false;
            for (int slot = 1; slot <= layers.Length && !observedNativeBrush; slot++)
            {
                var beforeNative = NativeTerrainTrial.CaptureNodeLayer(scene, 1, 2, slot, log);
                if (slot == 1)
                {
                    var surfaceType = assembly.GetType("ForgeLink.Editor.NativePaintSurface", true);
                    var point = (Dictionary<string, double>)Call(surfaceType, null, "SamplePoint", scene, 150f, 275f);
                    int side = (int)Math.Round(Math.Sqrt(beforeNative.Length));
                    int sampleIndex = (int)Math.Round(0.5 * (side - 1)) * side + (int)Math.Round(0.75 * (side - 1));
                    if (side * side != beforeNative.Length || !point.TryGetValue(layers[slot - 1], out double measured) ||
                        Math.Abs(measured - beforeNative[sampleIndex]) > 0.00001)
                        throw new InvalidOperationException("Sparse terrain layer observation did not match the native grid.");
                    var aiPoint = Execute("forgelink_sample_terrain", new JObject { ["x"] = 150, ["y"] = 275 });
                    if ((bool?)aiPoint["ok"] != true || aiPoint["layerWeights"]?[layers[slot - 1]] == null ||
                        Math.Abs((double)aiPoint["layerWeights"][layers[slot - 1]] - beforeNative[sampleIndex]) > 0.00001)
                        throw new InvalidOperationException("The AI terrain sampling tool did not return the live layer weight: " + aiPoint);
                    log("PASS: observed terrain-layer sample matches the native grid");
                }
                NativeTerrainTrial.PaintAt(scene, 150, 275, slot, log, slot == 1 ? (Action)(() => {
                    var observed = Call(assembly.GetType("ForgeLink.Editor.NativePaintSurface", true), null, "ObserveBrush", scene);
                    var observedType = observed.GetType();
                    int tool = (int)observedType.GetField("Tool", Flags).GetValue(observed);
                    object mode = observedType.GetField("Mode", Flags).GetValue(observed);
                    object radius = observedType.GetField("Radius", Flags).GetValue(observed);
                    object strength = observedType.GetField("Strength", Flags).GetValue(observed);
                    if (tool != 1 || mode == null || (int)mode != 0 || radius == null || strength == null ||
                        Math.Abs((double)radius - 8) > 0.0001 || Math.Abs((double)strength - 0.6) > 0.0001)
                        throw new InvalidOperationException("Observed terrain brush fields did not match the configured native brush.");
                    log("PASS: observed terrain brush state matches configured native fields");
                }) : null);
                var afterNative = NativeTerrainTrial.CaptureNodeLayer(scene, 1, 2, slot, log);
                observedNativeBrush = VerifyPaintFootprint(beforeNative, afterNative, 150, 275, false);
            }
            if (!observedNativeBrush) throw new InvalidOperationException("Native asymmetric paint brush produced no measurable change.");
            using (var hash = SHA256.Create()) paintSchema = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n", layers)))).Replace("-", "").ToLowerInvariant();
            var surface = assembly.GetType("ForgeLink.Editor.NativePaintSurface", true);
            string beforePaint = Fingerprint(surface, scene, paintSchema);
            var allPaintBefore = NativeTerrainTrial.CaptureAllTestLayers(scene, _ => { });
            float mainPaintX = investigatedLayer == null && !layerVisualInvestigation ? 130 : 110;
            int paintedSlot = 0;
            JObject painted = null;
            for (int slot = 1; slot <= layers.Length; slot++)
            {
                var beforeLayer = NativeTerrainTrial.CaptureNodeLayer(scene, 1, 2, slot, log);
                var paintTimer = Stopwatch.StartNew();
                painted = Execute("forgelink_paint_terrain", new JObject { ["layer"] = layers[slot - 1], ["x"] = mainPaintX, ["y"] = 245, ["radius"] = 8, ["strength"] = 0.6 });
                paintTimer.Stop();
                if ((bool?)painted["ok"] == true)
                {
                    paintedSlot = slot;
                    log("AI single-layer terrain paint duration: " + paintTimer.ElapsedMilliseconds + " ms");
                    var afterLayer = NativeTerrainTrial.CaptureNodeLayer(scene, 1, 2, slot, log);
                    if (!VerifyPaintFootprint(beforeLayer, afterLayer, mainPaintX, 245, true))
                        throw new InvalidOperationException("The product paint did not affect the requested asymmetric location.");
                    break;
                }
            }
            if ((bool?)painted?["ok"] != true) throw new InvalidOperationException("No existing terrain layer could be painted: " + painted);
            var allPaintAfter = NativeTerrainTrial.CaptureAllTestLayers(scene, _ => { });
            if (allPaintBefore.Layers.Count != allPaintAfter.Layers.Count) throw new InvalidOperationException("Paint changed the terrain layer layout.");
            long auditedPaint = 0;
            for (int n = 0; n < allPaintBefore.Layers.Count; n++)
            {
                var beforeLayer = allPaintBefore.Layers[n]; var afterLayer = allPaintAfter.Layers[n];
                if (beforeLayer.X != afterLayer.X || beforeLayer.Y != afterLayer.Y || beforeLayer.Slot != afterLayer.Slot ||
                    beforeLayer.Width != afterLayer.Width || beforeLayer.Height != afterLayer.Height || beforeLayer.Values.Length != afterLayer.Values.Length)
                    throw new InvalidOperationException("Paint changed the terrain sample layout.");
                for (int i = 0; i < beforeLayer.Values.Length; i++)
                {
                    if (beforeLayer.Values[i] == afterLayer.Values[i]) continue;
                    double px = beforeLayer.X * 100.0 + (i / beforeLayer.Width) * 100.0 / (beforeLayer.Height - 1);
                    double py = beforeLayer.Y * 100.0 + (i % beforeLayer.Width) * 100.0 / (beforeLayer.Width - 1);
                    if (beforeLayer.Slot != paintedSlot || Math.Sqrt((px - mainPaintX) * (px - mainPaintX) + (py - 245) * (py - 245)) > 8.00001)
                        throw new InvalidOperationException("Paint modified another layer or a sample outside its brush.");
                    auditedPaint++;
                }
            }
            if (auditedPaint == 0) throw new InvalidOperationException("No bounded selected-layer paint was detected.");
            log("PASS: all terrain layers audited; only " + auditedPaint + " samples of the selected layer changed within the brush");
            var seamLeft = NativeTerrainTrial.CaptureNodeLayer(scene, 1, 2, paintedSlot, _ => { });
            var seamRight = NativeTerrainTrial.CaptureNodeLayer(scene, 2, 2, paintedSlot, _ => { });
            var seamPaint = Execute("forgelink_paint_terrain", new JObject { ["layer"] = layers[paintedSlot - 1],
                ["x"] = 200, ["y"] = 245, ["radius"] = 5, ["strength"] = 0.6 });
            if ((bool?)seamPaint["ok"] != true) throw new InvalidOperationException("Cross-node AI paint failed: " + seamPaint);
            var seamLeftAfter = NativeTerrainTrial.CaptureNodeLayer(scene, 1, 2, paintedSlot, _ => { });
            var seamRightAfter = NativeTerrainTrial.CaptureNodeLayer(scene, 2, 2, paintedSlot, _ => { });
            if (seamLeft.SequenceEqual(seamLeftAfter) || seamRight.SequenceEqual(seamRightAfter))
                throw new InvalidOperationException("Cross-node AI paint did not update both sides of the seam.");
            var seamAllAfter = NativeTerrainTrial.CaptureAllTestLayers(scene, _ => { });
            for (int n = 0; n < allPaintAfter.Layers.Count; n++)
            {
                var beforeLayer = allPaintAfter.Layers[n]; var afterLayer = seamAllAfter.Layers[n];
                if (beforeLayer.X != afterLayer.X || beforeLayer.Y != afterLayer.Y || beforeLayer.Slot != afterLayer.Slot ||
                    beforeLayer.Width != afterLayer.Width || beforeLayer.Height != afterLayer.Height || beforeLayer.Values.Length != afterLayer.Values.Length)
                    throw new InvalidOperationException("Cross-node paint changed the terrain sample layout.");
                for (int i = 0; i < beforeLayer.Values.Length; i++)
                {
                    if (beforeLayer.Values[i] == afterLayer.Values[i]) continue;
                    double px = beforeLayer.X * 100.0 + (i / beforeLayer.Width) * 100.0 / (beforeLayer.Height - 1);
                    double py = beforeLayer.Y * 100.0 + (i % beforeLayer.Width) * 100.0 / (beforeLayer.Width - 1);
                    if (beforeLayer.Slot != paintedSlot || Math.Sqrt((px - 200) * (px - 200) + (py - 245) * (py - 245)) > 5.00001)
                        throw new InvalidOperationException("Cross-node paint modified another layer or a sample outside its brush.");
                }
            }
            log("PASS: selected-layer AI paint crossed the terrain seam without changing other layers or samples outside the brush");
            int floraSlot = Array.FindIndex(layers, value => value == "flora");
            bool compareFlora = File.Exists(Path.Combine(root, "ai-flora-visual-investigation"));
            if (floraSlot >= 0 && investigatedLayer == null && !layerVisualInvestigation)
            {
                int floraBefore = scene.GetFloraInstanceCount(); floraCountBefore = floraBefore;
                int floraAfter = floraBefore;
                if (!compareFlora)
                {
                    var floraPaint = Execute("forgelink_paint_terrain", new JObject { ["layer"] = "flora", ["x"] = 130,
                        ["y"] = 245, ["radius"] = 8, ["strength"] = 0.8 });
                    if ((bool?)floraPaint["ok"] != true) throw new InvalidOperationException("Flora-layer paint diagnostic failed: " + floraPaint);
                    floraAfter = scene.GetFloraInstanceCount();
                    log("flora-layer paint diagnostic: scene flora instances before=" + floraBefore + "; immediately after=" + floraAfter +
                        "; changed weights=" + floraPaint["changedSamples"] + "; live scatter refresh requires separate verification");
                }
                if (File.Exists(Path.Combine(root, "ai-flora-finalize-investigation")))
                {
                    // Trial-only: do not expose this whole-scene native import
                    // API to AI unless its effect and Box scope are proven.
                    string beforeFinalize = Fingerprint(surface, scene, paintSchema);
                    var beforeFinalizeHeights = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
                    var engine = typeof(Scene).Assembly;
                    var api = engine.GetType("TaleWorlds.Engine.EngineApplicationInterface", true);
                    var service = api.GetField("ITerrainEdit", Flags)?.GetValue(null) ?? throw new InvalidOperationException("Native terrain service is unavailable.");
                    var contract = engine.GetType("TaleWorlds.Engine.ITerrainEdit", true);
                    var finalize = contract.GetMethod("FinalizeFlora", Flags) ?? throw new InvalidOperationException("Native flora finalization is unavailable.");
                    log("starting trial-only whole-scene flora finalization; this API is not enabled in the product");
                    finalize.Invoke(service, new object[] { scene });
                    var afterFinalizeHeights = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
                    if (Fingerprint(surface, scene, paintSchema) != beforeFinalize || beforeFinalizeHeights.Length != afterFinalizeHeights.Length ||
                        beforeFinalizeHeights.Where((values, index) => !values.SequenceEqual(afterFinalizeHeights[index])).Any())
                        throw new InvalidOperationException("The trial-only flora finalizer changed terrain data.");
                    log("trial-only flora finalization: instances before=" + floraAfter + "; after=" + scene.GetFloraInstanceCount() +
                        "; terrain buffers unchanged; individual flora and outside-Box effects not verified");
                }
                if (File.Exists(Path.Combine(root, "ai-flora-refresh-investigation")) &&
                    !File.Exists(Path.Combine(root, "ai-flora-visual-investigation")))
                {
                    string beforeRefresh = Fingerprint(surface, scene, paintSchema);
                    var beforeRefreshHeights = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
                    NativeTerrainTrial.InvestigateFloraRefresh(scene, floraSlot, log);
                    var afterRefreshHeights = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
                    if (Fingerprint(surface, scene, paintSchema) != beforeRefresh || beforeRefreshHeights.Length != afterRefreshHeights.Length ||
                        beforeRefreshHeights.Where((values, index) => !values.SequenceEqual(afterRefreshHeights[index])).Any())
                        throw new InvalidOperationException("The trial-only flora refresh changed terrain buffers.");
                    log("trial-only flora refresh kept height and paint buffers unchanged; outside-Box flora remains unverified");
                }
            }
            paintExpected = Fingerprint(surface, scene, paintSchema);
            if (paintExpected == beforePaint) throw new InvalidOperationException("Terrain paint reported success without changing the live weights.");
            heightBefore = NativeTerrainTrial.CaptureEditableHeights(scene, log);
            publicHeightBefore = CapturePublicHeights(scene);
            var raised = Execute("forgelink_raise_terrain", new JObject { ["x"] = 130, ["y"] = 245, ["radius"] = 8, ["amount"] = 0.4 });
            if ((bool?)raised["ok"] != true) throw new InvalidOperationException("Bounded product height raise failed: " + raised);
            heightRaised = NativeTerrainTrial.CaptureEditableHeights(scene, log);
            publicHeightRaised = CapturePublicHeights(scene);
            if (VerifyHeightFootprint(heightBefore, heightRaised, 130, 245, false) == 0 || VerifyHeightFootprint(publicHeightBefore, publicHeightRaised, 130, 245, false) == 0)
                throw new InvalidOperationException("The product height brush did not update both editable and public height samples.");
            var lowered = Execute("forgelink_lower_terrain", new JObject { ["x"] = 150, ["y"] = 275, ["radius"] = 8, ["amount"] = 0.4 });
            if ((bool?)lowered["ok"] != true) throw new InvalidOperationException("Bounded product height lowering failed: " + lowered);
            heightExpected = NativeTerrainTrial.CaptureEditableHeights(scene, log);
            publicHeightExpected = CapturePublicHeights(scene);
            if (VerifyHeightFootprint(heightRaised, heightExpected, 150, 275, true) == 0 || VerifyHeightFootprint(publicHeightRaised, publicHeightExpected, 150, 275, true) == 0)
                throw new InvalidOperationException("The product lowering brush did not update both editable and public height samples.");
            if (Fingerprint(surface, scene, paintSchema) != paintExpected)
                throw new InvalidOperationException("The product height brush changed terrain material weights.");
            if (Count(scene, prefab, x + 2, y, z) != expectedMoved || Count(scene, prefab, x + 4, y, z) != expectedCopy)
                throw new InvalidOperationException("Live moved/copy positions differ from the requested positions.");
            Call(model.GetType(), model, "Pause");
            item["revision"] = move["revision"];
            if ((bool?)Execute("forgelink_move_object", Args(x + 3))["ok"] == true) throw new InvalidOperationException("Paused edit was accepted.");
            float cameraTargetX = 130;
            TrialCamera.PositionAboveTerrain(scene, cameraTargetX, 245, log);
            var captureType = assembly.GetType("ForgeLink.Editor.AiScreenshot", true);
            var renderWait = Stopwatch.StartNew();
            int visualStage = 0; object visualObservation = null;
            bool floraCompared = false;
            Task floraBeforeView = null, floraPaintView = null, floraAfterView = null; Stopwatch floraWait = null;
            bool layerCompared = false; Task layerBeforeView = null, layerAfterView = null, layerSyncView = null; Stopwatch layerWait = null;
            TrialEditorTick.Probe = () => {
                if (renderWait.ElapsedMilliseconds < 10000) return;
                try
                {
                    if (layerVisualInvestigation && !layerCompared)
                    {
                        if (visualStage == 0)
                        {
                            model.GetType().GetProperty("BoxMin", Flags).SetValue(model, "110,225,-100");
                            model.GetType().GetProperty("BoxMax", Flags).SetValue(model, "150,265,100");
                            Call(model.GetType(), model, "SetBox");
                            TrialCamera.VerifyAboveTerrain(scene, cameraTargetX, 245, log);
                            layerBeforeView = (Task)Call(captureType, null, "CaptureAsync", Path.Combine(root, "layer-before"));
                            visualStage = 20; return;
                        }
                        if (visualStage == 20)
                        {
                            if (!layerBeforeView.IsCompleted) return;
                            if (layerBeforeView.IsFaulted) throw new InvalidOperationException("Layer before-view failed.", layerBeforeView.Exception.GetBaseException());
                            Call(model.GetType(), model, "Resume");
                            var currentTicket = Call(policy.GetType(), policy, "Ticket");
                            InvestigateProductLayerCreation(scene, terrain, (name, args) =>
                                (JObject)Call(bridge, null, "Execute", name, args, currentTicket));
                            Call(model.GetType(), model, "Pause");
                            var newNames = ((JArray)((JObject)Call(bridge, null, "Execute", "forgelink_terrain_info", new JObject(), currentTicket))["layers"])
                                .OfType<JObject>().Select(value => (string)value["name"]).ToArray();
                            using (var hash = SHA256.Create()) paintSchema = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n", newNames)))).Replace("-", "").ToLowerInvariant();
                            paintExpected = Fingerprint(surface, scene, paintSchema);
                            layerWait = Stopwatch.StartNew(); visualStage = 21; return;
                        }
                        if (visualStage == 21)
                        {
                            if (layerWait.ElapsedMilliseconds < 10000) return;
                            layerAfterView = (Task)Call(captureType, null, "CaptureAsync", Path.Combine(root, "layer-after"));
                            visualStage = 22; return;
                        }
                        if (visualStage == 22)
                        {
                            if (!layerAfterView.IsCompleted) return;
                            if (layerAfterView.IsFaulted) throw new InvalidOperationException("Layer after-view failed.", layerAfterView.Exception.GetBaseException());
                            string LayerPath(Task task) => (string)task.GetType().GetProperty("Result").GetValue(task).GetType().GetField("Path").GetValue(task.GetType().GetProperty("Result").GetValue(task));
                            log("product layer visual before: " + LayerPath(layerBeforeView));
                            log("product layer visual after: " + LayerPath(layerAfterView));
                            bool touch = File.Exists(Path.Combine(root, "ai-product-layer-touch"));
                            if (File.Exists(Path.Combine(root, "ai-product-layer-sync")) || touch)
                            {
                                string weights = Fingerprint(surface, scene, paintSchema);
                                var oldHeights = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
                                if (touch)
                                {
                                    var full = NativeTerrainTrial.CaptureAllTestLayers(scene, _ => { });
                                    foreach (var layer in full.Layers.Where(value => value.Slot == full.LayerCount))
                                        for (int i = 0; i < layer.Values.Length; i++)
                                        {
                                            double px = layer.X * (double)full.NodeSize + (i / layer.Width) * (double)full.NodeSize / (layer.Height - 1);
                                            double py = layer.Y * (double)full.NodeSize + (i % layer.Width) * (double)full.NodeSize / (layer.Width - 1);
                                            if (Math.Abs(px - 115) <= 3 && Math.Abs(py - 245) <= 3 && layer.Values[i] != 0)
                                                throw new InvalidOperationException("The local native cache-touch footprint is not empty.");
                                        }
                                    NativeTerrainTrial.TouchBlankLayerAt(scene, 115, 245, full.LayerCount, log);
                                }
                                else NativeTerrainTrial.InvestigateLayerRenderSync(scene, log);
                                var newHeights = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
                                if (Fingerprint(surface, scene, paintSchema) != weights || oldHeights.Length != newHeights.Length ||
                                    oldHeights.Where((values, index) => !values.SequenceEqual(newHeights[index])).Any())
                                    throw new InvalidOperationException("Layer render refresh unexpectedly changed terrain buffers.");
                                layerWait.Restart(); visualStage = 23; return;
                            }
                            layerCompared = true; visualStage = 0; renderWait.Restart(); return;
                        }
                        if (visualStage == 23)
                        {
                            if (layerWait.ElapsedMilliseconds < 10000) return;
                            layerSyncView = (Task)Call(captureType, null, "CaptureAsync", Path.Combine(root, "layer-sync"));
                            visualStage = 24; return;
                        }
                        if (visualStage == 24)
                        {
                            if (!layerSyncView.IsCompleted) return;
                            if (layerSyncView.IsFaulted) throw new InvalidOperationException("Layer sync-view failed.", layerSyncView.Exception.GetBaseException());
                            object result = layerSyncView.GetType().GetProperty("Result").GetValue(layerSyncView);
                            log("product layer visual after sync: " + result.GetType().GetField("Path").GetValue(result));
                            layerCompared = true; visualStage = 0; renderWait.Restart(); return;
                        }
                    }
                    if (compareFlora && !floraCompared)
                    {
                        if (floraSlot < 0) throw new InvalidOperationException("The copied scene has no flora layer to investigate.");
                        if (visualStage == 0)
                        {
                            TrialCamera.VerifyAboveTerrain(scene, cameraTargetX, 245, log);
                            floraBeforeView = (Task)Call(captureType, null, "CaptureAsync", Path.Combine(root, "flora-before"));
                            visualStage = 10; return;
                        }
                        if (visualStage == 10)
                        {
                            if (!floraBeforeView.IsCompleted) return;
                            if (floraBeforeView.IsFaulted) throw new InvalidOperationException("Flora before-view failed.", floraBeforeView.Exception.GetBaseException());
                            Call(model.GetType(), model, "Resume");
                            JObject floraPaint;
                            if (File.Exists(Path.Combine(root, "ai-flora-native-brush")))
                            {
                                var nativeBefore = NativeTerrainTrial.CaptureAllTestLayers(scene, _ => { });
                                var heightBefore = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
                                NativeTerrainTrial.PaintAt(scene, 130, 245, floraSlot + 1, log);
                                var nativeAfter = NativeTerrainTrial.CaptureAllTestLayers(scene, _ => { });
                                var heightAfter = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
                                if (heightBefore.Length != heightAfter.Length || heightBefore.Where((values, index) => !values.SequenceEqual(heightAfter[index])).Any())
                                    throw new InvalidOperationException("The native flora brush changed terrain heights.");
                                long count = 0; int affectedLayers = 0;
                                for (int n = 0; n < nativeBefore.Layers.Count; n++)
                                {
                                    var before = nativeBefore.Layers[n]; var after = nativeAfter.Layers[n]; bool touched = false;
                                    if (before.X != after.X || before.Y != after.Y || before.Slot != after.Slot || before.Values.Length != after.Values.Length)
                                        throw new InvalidOperationException("The native flora brush changed the layer layout.");
                                    for (int i = 0; i < before.Values.Length; i++)
                                    {
                                        if (before.Values[i] == after.Values[i]) continue;
                                        double px = before.X * (double)nativeBefore.NodeSize + (i / before.Width) * (double)nativeBefore.NodeSize / (before.Height - 1);
                                        double py = before.Y * (double)nativeBefore.NodeSize + (i % before.Width) * (double)nativeBefore.NodeSize / (before.Width - 1);
                                        if (Math.Abs(px - 130) > 12 || Math.Abs(py - 245) > 12)
                                            throw new InvalidOperationException("The native flora brush affected a sample outside its trial region.");
                                        touched = true; count++;
                                    }
                                    if (touched) affectedLayers++;
                                }
                                if (count == 0) throw new InvalidOperationException("The native flora brush made no observable change.");
                                floraPaint = new JObject { ["ok"] = true, ["changedSamples"] = count };
                                log("trial-only native flora brush changed " + count + " samples in " + affectedLayers + " node-layers, within the trial region");
                            }
                            else
                            {
                                var currentTicket = Call(policy.GetType(), policy, "Ticket");
                                floraPaint = (JObject)Call(bridge, null, "Execute", "forgelink_paint_terrain",
                                    new JObject { ["layer"] = "flora", ["x"] = 130, ["y"] = 245, ["radius"] = 8, ["strength"] = 0.8 }, currentTicket);
                            }
                            Call(model.GetType(), model, "Pause");
                            if ((bool?)floraPaint["ok"] != true) throw new InvalidOperationException("Flora-layer paint diagnostic failed: " + floraPaint);
                            paintExpected = Fingerprint(surface, scene, paintSchema);
                            log("trial-only flora visual: painted " + floraPaint["changedSamples"] + " weight samples");
                            floraWait = Stopwatch.StartNew(); visualStage = 11; return;
                        }
                        if (visualStage == 11)
                        {
                            if (floraWait.ElapsedMilliseconds < 10000) return;
                            floraPaintView = (Task)Call(captureType, null, "CaptureAsync", Path.Combine(root, "flora-painted"));
                            visualStage = 12; return;
                        }
                        if (visualStage == 12)
                        {
                            if (!floraPaintView.IsCompleted) return;
                            if (floraPaintView.IsFaulted) throw new InvalidOperationException("Flora painted-view failed.", floraPaintView.Exception.GetBaseException());
                            string beforeRefresh = Fingerprint(surface, scene, paintSchema);
                            var beforeRefreshHeights = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
                            NativeTerrainTrial.InvestigateFloraRefresh(scene, floraSlot, log);
                            var afterRefreshHeights = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
                            if (Fingerprint(surface, scene, paintSchema) != beforeRefresh || beforeRefreshHeights.Length != afterRefreshHeights.Length ||
                                beforeRefreshHeights.Where((values, index) => !values.SequenceEqual(afterRefreshHeights[index])).Any())
                                throw new InvalidOperationException("The trial-only flora refresh changed terrain buffers.");
                            floraWait = Stopwatch.StartNew(); visualStage = 13; return;
                        }
                        if (visualStage == 13)
                        {
                            if (floraWait.ElapsedMilliseconds < 10000) return;
                            floraAfterView = (Task)Call(captureType, null, "CaptureAsync", Path.Combine(root, "flora-after"));
                            visualStage = 14; return;
                        }
                        if (visualStage == 14)
                        {
                            if (!floraAfterView.IsCompleted) return;
                            if (floraAfterView.IsFaulted) throw new InvalidOperationException("Flora after-view failed.", floraAfterView.Exception.GetBaseException());
                            string PathOf(Task task) => (string)task.GetType().GetProperty("Result").GetValue(task).GetType().GetField("Path").GetValue(task.GetType().GetProperty("Result").GetValue(task));
                            log("flora visual before: " + PathOf(floraBeforeView));
                            log("flora visual painted: " + PathOf(floraPaintView));
                            log("flora visual after: " + PathOf(floraAfterView));
                            log("trial-only flora refresh kept height and paint buffers unchanged; outside-Box flora remains unverified");
                            floraCompared = true; visualStage = 0; renderWait.Restart(); return;
                        }
                    }
                    if (visualStage == 0)
                    {
                        TrialCamera.VerifyAboveTerrain(scene, cameraTargetX, 245, log);
                        if (floraCountBefore.HasValue) log("flora-layer paint diagnostic after 10 seconds: before=" + floraCountBefore.Value +
                            "; current=" + scene.GetFloraInstanceCount());
                        Call(model.GetType(), model, "ToggleRecording");
                        visualObservation = model.GetType().GetProperty("Observation", Flags).GetValue(model)
                            ?? throw new InvalidOperationException("Visible-frame recording did not start.");
                        visualObservationDirectory = (string)visualObservation.GetType().GetProperty("DirectoryPath", Flags).GetValue(visualObservation);
                        visualStage = 1; return;
                    }
                    if (visualStage == 1 && renderWait.ElapsedMilliseconds >= 12000)
                    {
                        Call(model.GetType(), model, "ToggleRecording");
                        visualObservationCompleted = (Task)visualObservation.GetType().GetProperty("Completion", Flags).GetValue(visualObservation);
                        visualStage = 2; return;
                    }
                    if (visualStage == 2 && renderWait.ElapsedMilliseconds >= 14000)
                    {
                        TrialEditorTick.Probe = null;
                        Call(bridge, null, "Close");
                        capture = (Task)Call(captureType, null, "CaptureAsync", Path.Combine(root, "ai-captures"));
                    }
                }
                catch (Exception ex) { TrialEditorTick.Probe = null; visualProbeFailure = ex; capture = Task.FromException(ex); }
            };
            log("AI native dock opened; bounded object operations and terrain layer paint applied in the copied scene");

            JObject Execute(string name, JObject args) => (JObject)Call(bridge, null, "Execute", name, args, ticket);
        }

        private void InvestigateProductLayerCreation(Scene scene, JObject initial, Func<string, JObject, JObject> execute)
        {
            var names = ((JArray)initial["layers"]).OfType<JObject>().Select(value => (string)value["name"]).ToArray();
            if (names.Length >= 15 || names.Contains("rock_cliff")) throw new InvalidOperationException("The product layer fixture is unsuitable.");
            var before = NativeTerrainTrial.CaptureAllTestLayers(scene, _ => { });
            var heights = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
            bool trialBlend = File.Exists(Path.Combine(root, "ai-blend-defaults-probe"));
            bool productBlend = File.Exists(Path.Combine(root, "ai-product-blend-probe"));
            var priorBlend = trialBlend || productBlend ? NativeTerrainTrial.CaptureBlendSettings(scene, names.Length) : null;
            JObject Args(float x, string template = "rock_cliff") => new JObject { ["template"] = template, ["x"] = x,
                ["y"] = 245, ["radius"] = 8, ["strength"] = 0.8 };
            if ((bool?)execute("forgelink_create_and_paint_terrain", Args(10001))["ok"] == true ||
                (bool?)execute("forgelink_create_and_paint_terrain", Args(130, "unavailable_template"))["ok"] == true)
                throw new InvalidOperationException("The product accepted an outside or unrecognised layer request.");
            var result = execute("forgelink_create_and_paint_terrain", Args(130));
            if ((bool?)result["ok"] != true) throw new InvalidOperationException("Product layer creation failed: " + result);
            if (priorBlend != null)
            {
                if (trialBlend) NativeTerrainTrial.ApplyTrialBlendDefaults(scene, names.Length, log);
                else NativeTerrainTrial.VerifyTrialBlendDefaults(scene, names.Length);
                if (!priorBlend.SequenceEqual(NativeTerrainTrial.CaptureBlendSettings(scene, names.Length)))
                    throw new InvalidOperationException("The new-layer blend defaults changed existing layer settings.");
                log("PASS: new-layer blend defaults match the screenshot and preserve every existing layer's settings");
            }
            var after = NativeTerrainTrial.CaptureAllTestLayers(scene, _ => { });
            var heightsAfter = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
            if (heights.Length != heightsAfter.Length || heights.Where((values, n) => !values.SequenceEqual(heightsAfter[n])).Any())
                throw new InvalidOperationException("Product layer creation changed terrain heights.");
            var live = execute("forgelink_terrain_info", new JObject());
            var liveNames = ((JArray)live["layers"]).OfType<JObject>().Select(value => (string)value["name"]).ToArray();
            if (liveNames.Length != names.Length + 1 || !names.SequenceEqual(liveNames.Take(names.Length)) || liveNames.Last() != "rock_cliff")
                throw new InvalidOperationException("Product layer creation changed the existing layer order.");
            foreach (var oldLayer in before.Layers)
            {
                var current = after.Layers.Single(value => value.X == oldLayer.X && value.Y == oldLayer.Y && value.Slot == oldLayer.Slot);
                if (oldLayer.Width != current.Width || oldLayer.Height != current.Height || !oldLayer.Values.SequenceEqual(current.Values))
                    throw new InvalidOperationException("Product layer creation changed existing layer weights.");
            }
            long changed = 0;
            foreach (var layer in after.Layers.Where(value => value.Slot == names.Length + 1))
                for (int i = 0; i < layer.Values.Length; i++)
                {
                    if (layer.Values[i] == 0) continue;
                    double px = layer.X * (double)after.NodeSize + (i / layer.Width) * (double)after.NodeSize / (layer.Height - 1);
                    double py = layer.Y * (double)after.NodeSize + (i % layer.Width) * (double)after.NodeSize / (layer.Width - 1);
                    if (Math.Sqrt((px - 130) * (px - 130) + (py - 245) * (py - 245)) > 8.00001)
                        throw new InvalidOperationException("Product new-layer paint escaped the brush.");
                    changed++;
                }
            if (changed == 0 || (long?)result["changedSamples"] != changed) throw new InvalidOperationException("Product new-layer paint sample count differs.");
            investigatedLayer = "rock_cliff";
            if (File.Exists(Path.Combine(root, "ai-blend-inspect"))) NativeTerrainTrial.InspectNewLayerBlend(scene, log);
            log("PASS: product created and painted a rock layer; " + changed + " samples inside brush, all existing weights/heights preserved");
        }

        private void InvestigateLayerAddition(Scene scene, Assembly assembly, JObject initial, Func<string, JObject, JObject> execute)
        {
            // Trial only: adding a layer changes scene-wide schema, so do not
            // make it available to the AI before testing zero outside weights,
            // editor compatibility and persistence in an independent copy.
            var originalNames = ((JArray)initial["layers"]).OfType<JObject>().Select(value => (string)value["name"]).ToArray();
            if (originalNames.Length >= 15 || originalNames.Contains("rock_cliff"))
                throw new InvalidOperationException("The isolated layer-add fixture is unsuitable.");
            var before = NativeTerrainTrial.CaptureAllTestLayers(scene, _ => { });
            var heights = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
            var engine = typeof(Scene).Assembly;
            var api = engine.GetType("TaleWorlds.Engine.EngineApplicationInterface", true);
            var service = api.GetField("ITerrainEdit", Flags)?.GetValue(null) ?? throw new InvalidOperationException("Native terrain service is unavailable.");
            var contract = engine.GetType("TaleWorlds.Engine.ITerrainEdit", true);
            var add = contract.GetMethod("AddLayerFromMaterial", Flags) ?? throw new InvalidOperationException("Native terrain layer creation is unavailable.");
            log("starting trial-only creation of a rock material layer in the copied scene");
            int index = File.Exists(Path.Combine(root, "ai-editor-layer-add-investigation"))
                ? NativeTerrainTrial.InvestigateEditorLayerAddition(scene, "rock_cliff", File.Exists(Path.Combine(root, "ai-editor-layer-refresh")), log)
                : (int)add.Invoke(service, new object[] { scene.Pointer, "rock_cliff" });
            Vec2i nodes; float size; int layers, version; scene.GetTerrainData(out nodes, out size, out layers, out version);
            var surface = assembly.GetType("ForgeLink.Editor.NativePaintSurface", true);
            var names = (string[])Call(surface, null, "ReadLayerNames", scene);
            if (index < 0 || layers != originalNames.Length + 1 || names.Length != layers ||
                !originalNames.SequenceEqual(names.Take(originalNames.Length)))
                throw new InvalidOperationException("Native layer creation did not preserve the editor's layer layout.");
            var after = NativeTerrainTrial.CaptureAllTestLayers(scene, _ => { });
            var heightAfter = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
            if (heights.Length != heightAfter.Length || heights.Where((values, n) => !values.SequenceEqual(heightAfter[n])).Any())
                throw new InvalidOperationException("Layer creation changed existing terrain heights.");
            foreach (var oldLayer in before.Layers)
            {
                var current = after.Layers.Single(value => value.X == oldLayer.X && value.Y == oldLayer.Y && value.Slot == oldLayer.Slot);
                if (oldLayer.Width != current.Width || oldLayer.Height != current.Height || !oldLayer.Values.SequenceEqual(current.Values))
                    throw new InvalidOperationException("Layer creation changed existing terrain weights.");
            }
            foreach (var added in after.Layers.Where(value => value.Slot == layers))
                if (added.Values.Any(value => value != 0)) throw new InvalidOperationException("The added layer was not empty across the map.");
            log("trial-only rock layer created: native index=" + index + "; name=" + names[layers - 1] +
                "; all existing weights/heights preserved and new layer is zero everywhere; visual effects remain unverified");
            investigatedLayer = names[layers - 1];
            var painting = execute("forgelink_paint_terrain", new JObject { ["layer"] = investigatedLayer, ["x"] = 130,
                ["y"] = 245, ["radius"] = 8, ["strength"] = 0.8 });
            if ((bool?)painting["ok"] != true) throw new InvalidOperationException("The new material layer could not be painted: " + painting);
            var painted = NativeTerrainTrial.CaptureAllTestLayers(scene, _ => { });
            long changed = 0;
            for (int n = 0; n < after.Layers.Count; n++)
            {
                var oldLayer = after.Layers[n]; var current = painted.Layers[n];
                if (oldLayer.X != current.X || oldLayer.Y != current.Y || oldLayer.Slot != current.Slot ||
                    oldLayer.Width != current.Width || oldLayer.Height != current.Height || oldLayer.Values.Length != current.Values.Length)
                    throw new InvalidOperationException("Painting the new layer changed terrain layout.");
                for (int i = 0; i < oldLayer.Values.Length; i++)
                {
                    if (oldLayer.Values[i] == current.Values[i]) continue;
                    double px = oldLayer.X * (double)size + (i / oldLayer.Width) * (double)size / (oldLayer.Height - 1);
                    double py = oldLayer.Y * (double)size + (i % oldLayer.Width) * (double)size / (oldLayer.Width - 1);
                    if (oldLayer.Slot != layers || Math.Sqrt((px - 130) * (px - 130) + (py - 245) * (py - 245)) > 8.00001)
                        throw new InvalidOperationException("Painting the new layer affected another layer or the outside of the brush.");
                    changed++;
                }
            }
            if (changed == 0) throw new InvalidOperationException("No new-layer paint was detected.");
            log("trial-only new rock layer painted " + changed + " samples, all within the brush");
            if (File.Exists(Path.Combine(root, "ai-layer-finalize-investigation")))
            {
                var finish = contract.GetMethod("Finalize", Flags) ?? throw new InvalidOperationException("Native terrain finalization is unavailable.");
                var beforeFinalizeHeights = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
                log("starting trial-only terrain finalization after adding the rock layer");
                finish.Invoke(service, new object[] { scene.Pointer });
                var finalized = NativeTerrainTrial.CaptureAllTestLayers(scene, _ => { });
                var finalizedHeights = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
                if (painted.CountDifferences(finalized, out _) != 0 || beforeFinalizeHeights.Length != finalizedHeights.Length ||
                    beforeFinalizeHeights.Where((values, n) => !values.SequenceEqual(finalizedHeights[n])).Any())
                    throw new InvalidOperationException("The trial-only terrain finalizer changed terrain buffers.");
                log("trial-only terrain finalization retained all height and layer weights; render effects remain under investigation");
            }
        }

        private void MeasureEditorHuman(Scene active)
        {
            if (!GameEntity.PrefabExists("adam_0")) { log("editor-only human reference adam_0 is not loaded in this trial"); return; }
            double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
            double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;
            foreach (string name in new[] { "body_male_a", "feet_male_a", "head_male_a", "hands_male_a" })
            {
                var mesh = MetaMesh.GetCopy(name, false, true);
                if (mesh == null) throw new InvalidOperationException("Human reference mesh is not loaded: " + name);
                var box = mesh.GetBoundingBox();
                minX = Math.Min(minX, box.min.x); minY = Math.Min(minY, box.min.y); minZ = Math.Min(minZ, box.min.z);
                maxX = Math.Max(maxX, box.max.x); maxY = Math.Max(maxY, box.max.y); maxZ = Math.Max(maxZ, box.max.z);
            }
            double width = maxX - minX, depth = maxY - minY, height = maxZ - minZ;
            if (width <= 0 || depth <= 0 || height <= 0 || height > 10) throw new InvalidOperationException("Human reference mesh bounds are not usable.");
            log("editor-only human adam_0 mesh union: width=" + width.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) +
                "; depth=" + depth.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) +
                "; height=" + height.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + " scene units");
        }

        private void InvestigateHeightModeTwo(Scene scene)
        {
            const float centerX = 130, centerY = 245, radius = 8;
            NativeTerrainTrial.RaiseAt(scene, centerX, centerY, log);
            var before = NativeTerrainTrial.CaptureEditableHeights(scene, log);
            double roughBefore = LocalRoughness(before, centerX, centerY, radius);
            NativeTerrainTrial.InvestigateHeightModeTwo(scene, centerX, centerY, log);
            var after = NativeTerrainTrial.CaptureEditableHeights(scene, log);
            double roughAfter = LocalRoughness(after, centerX, centerY, radius);
            int changed = 0, outside = 0; double minDelta = double.PositiveInfinity, maxDelta = double.NegativeInfinity;
            for (int n = 0; n < before.Length; n++)
            {
                int side = (int)Math.Round(Math.Sqrt(before[n].Length));
                if (side * side != before[n].Length || after[n].Length != before[n].Length) throw new InvalidOperationException("Unexpected mode-two height grid.");
                double spacing = 100.0 / (side - 1);
                for (int i = 0; i < before[n].Length; i++)
                {
                    double delta = after[n][i] - before[n][i];
                    if (Math.Abs(delta) < 0.000001) continue;
                    double px = (n / 6) * 100 + (i / side) * spacing, py = (n % 6) * 100 + (i % side) * spacing;
                    if (Math.Abs(px - centerX) > radius + 2 * spacing || Math.Abs(py - centerY) > radius + 2 * spacing) outside++;
                    changed++; minDelta = Math.Min(minDelta, delta); maxDelta = Math.Max(maxDelta, delta);
                }
            }
            log("HEIGHT_MODE_TWO: changed=" + changed + "; outside=" + outside + "; delta=" + minDelta.ToString("R") + ".." + maxDelta.ToString("R") +
                "; localRoughness=" + roughBefore.ToString("R") + " -> " + roughAfter.ToString("R"));
            if (changed > 0 && outside == 0 && roughAfter < roughBefore)
                log("PASS: height brush mode two reduced local roughness in this isolated scene; further scope and persistence checks required");
        }

        private static double LocalRoughness(float[][] data, double centerX, double centerY, double radius)
        {
            int nodeX = (int)(centerX / 100), nodeY = (int)(centerY / 100), index = nodeX * 6 + nodeY;
            var values = data[index]; int side = (int)Math.Round(Math.Sqrt(values.Length));
            if (side * side != values.Length) throw new InvalidOperationException("Unexpected roughness grid.");
            double spacing = 100.0 / (side - 1), result = 0;
            for (int row = 0; row < side - 1; row++) for (int col = 0; col < side - 1; col++)
            {
                double px = nodeX * 100 + row * spacing, py = nodeY * 100 + col * spacing;
                if (Math.Sqrt((px - centerX) * (px - centerX) + (py - centerY) * (py - centerY)) > radius - spacing) continue;
                int i = row * side + col;
                result += Math.Abs(values[i] - values[i + 1]) + Math.Abs(values[i] - values[i + side]);
            }
            return result;
        }

        public bool VerifyCapture()
        {
            if (visualProbeFailure != null) throw new InvalidOperationException("Visual observation probe failed.", visualProbeFailure);
            if (capture == null || !capture.IsCompleted) return false;
            if (observationCompleted == null || !observationCompleted.IsCompleted) return false;
            if (visualObservationCompleted == null || !visualObservationCompleted.IsCompleted) return false;
            if (observationCompleted.IsFaulted) throw new InvalidOperationException("Observation recording failed.", observationCompleted.Exception.GetBaseException());
            if (visualObservationCompleted.IsFaulted) throw new InvalidOperationException("Visual observation recording failed.", visualObservationCompleted.Exception.GetBaseException());
            string observedLog = Path.Combine(observationDirectory, "events.jsonl");
            string observedText = File.ReadAllText(observedLog);
            if (!observedText.Contains("recording_started") || !observedText.Contains("transform_changed") ||
                !observedText.Contains("recording_finished") || !File.Exists(Path.Combine(observationDirectory, "操作日志.md")))
                throw new InvalidOperationException("The real editor recording did not capture the before/after object change.");
            log("PASS: recording button captured an actual copied-scene object change and saved a local log");
            var visualEvents = File.ReadAllLines(Path.Combine(visualObservationDirectory, "events.jsonl")).Select(JObject.Parse).ToArray();
            bool rendered = false;
            foreach (var recordedFrame in visualEvents.Where(value => (string)value["kind"] == "viewport_frame"))
            {
                string recordedName = (string)recordedFrame["detail"]?["file"];
                string recordedPath = Path.Combine(visualObservationDirectory, "frames", recordedName ?? "");
                if (!File.Exists(recordedPath)) continue;
                using (var recordedImage = new Bitmap(recordedPath))
                {
                    int visiblePixels = 0;
                    for (int iy = 0; iy < 60; iy++) for (int ix = 0; ix < 100; ix++)
                    {
                        var pixel = recordedImage.GetPixel(ix * (recordedImage.Width - 1) / 99, iy * (recordedImage.Height - 1) / 59);
                        if (Math.Max(pixel.R, Math.Max(pixel.G, pixel.B)) > 16) visiblePixels++;
                    }
                    rendered |= visiblePixels >= 12;
                }
            }
            if (!rendered) throw new InvalidOperationException("The recording did not retain a rendered viewport keyframe.");
            log("PASS: a rendered editor viewport keyframe was retained in the recording");
            if (capture.IsFaulted) { log("AI screenshot could not be verified: " + capture.Exception.GetBaseException().Message); return true; }
            var result = capture.GetType().GetProperty("Result").GetValue(capture);
            string file = (string)result.GetType().GetField("Path").GetValue(result);
            byte[] preview = (byte[])result.GetType().GetField("Preview").GetValue(result);
            if (!File.Exists(file) || preview.Length < 4 || preview[0] != 0xff || preview[1] != 0xd8)
                throw new InvalidOperationException("AI screenshot output is invalid.");
            using (var image = new Bitmap(file))
            {
                int visible = 0;
                for (int iy = 0; iy < 60; iy++) for (int ix = 0; ix < 100; ix++)
                {
                    var color = image.GetPixel(ix * (image.Width - 1) / 99, iy * (image.Height - 1) / 59);
                    if (Math.Max(color.R, Math.Max(color.G, color.B)) > 16) visible++;
                }
                log(visible >= 12 ? "PASS: real editor screenshot is decodable and has visible content" :
                    "AI screenshot is almost black on the hidden desktop; visible viewport remains unverified");
            }
            return true;
        }

        public void VerifySaved(Scene scene)
        {
            if (floraCountBefore.HasValue) log("flora-layer paint diagnostic after copied-scene reopen: before=" + floraCountBefore.Value +
                "; current=" + scene.GetFloraInstanceCount());
            if (Count(scene, prefab, x + 2, y, z) != expectedMoved || Count(scene, prefab, x + 4, y, z) != expectedCopy)
                throw new InvalidOperationException("Moved or copied prefab did not persist after reopening.");
            if (Count(scene, createdPrefab, x + 6, y, z) != expectedCreated)
                throw new InvalidOperationException("The independently created prefab did not persist after reopening.");
            var basis = FindAt(scene, createdPrefab, x + 6, y, z).GetGlobalFrame().rotation.s;
            if (Math.Abs(basis.x - expectedBasisX) > 0.01 || Math.Abs(basis.y - expectedBasisY) > 0.01 || Math.Abs(basis.z - expectedBasisZ) > 0.01 ||
                Count(scene, createdPrefab, x + 8, y, z) != expectedDeleted)
                throw new InvalidOperationException("Prefab transform or deletion did not persist after reopening.");
            var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
            if (investigatedLayer != null)
            {
                var names = (string[])Call(assembly.GetType("ForgeLink.Editor.NativePaintSurface", true), null, "ReadLayerNames", scene);
                if (!names.Contains(investigatedLayer)) throw new InvalidOperationException("The trial-added layer did not survive reopening.");
                if (File.Exists(Path.Combine(root, "ai-blend-defaults-probe")) || File.Exists(Path.Combine(root, "ai-product-blend-probe")))
                {
                    NativeTerrainTrial.VerifyTrialBlendDefaults(scene, Array.IndexOf(names, investigatedLayer));
                    log("PASS: trial blend defaults survived copied-scene save and reopen");
                }
                log("trial-only added material layer survived copied-scene save and reopen: " + investigatedLayer);
            }
            if (grassPrefab != null && Count(scene, grassPrefab, 130, 245, grassZ) != expectedGrass)
                throw new InvalidOperationException("The trial ground-cover prefab did not survive reopening.");
            if (grassPrefab != null) log("PASS: bounded ground-cover prefab survived copied-scene save and reopen");
            if (Fingerprint(assembly.GetType("ForgeLink.Editor.NativePaintSurface", true), scene, paintSchema) != paintExpected)
                throw new InvalidOperationException("Painted terrain weights did not persist after reopening.");
            var heightActual = NativeTerrainTrial.CaptureEditableHeights(scene, log);
            var publicActual = CapturePublicHeights(scene);
            for (int n = 0; n < heightExpected.Length; n++)
            {
                if (heightExpected[n].Length != heightActual[n].Length || publicHeightExpected[n].Length != publicActual[n].Length)
                    throw new InvalidOperationException("Reopened height sample layout differs.");
                for (int i = 0; i < heightExpected[n].Length; i++)
                    if (Math.Abs(heightExpected[n][i] - heightActual[n][i]) > 0.05f)
                        throw new InvalidOperationException("AI-edited terrain height did not persist after reopening.");
                for (int i = 0; i < publicHeightExpected[n].Length; i++)
                    if (Math.Abs(publicHeightExpected[n][i] - publicActual[n][i]) > 0.05f)
                        throw new InvalidOperationException("AI-edited public terrain height did not persist after reopening.");
            }
            if (VerifyHeightFootprint(heightRaised, heightActual, 150, 275, true) == 0 || VerifyHeightFootprint(publicHeightRaised, publicActual, 150, 275, true) == 0)
                throw new InvalidOperationException("No product terrain height change survived reopening.");
            log("PASS: product height raise/lower and material paint survived copied-scene save and reopen");
        }

        private static float[][] CapturePublicHeights(Scene scene)
        {
            var result = new float[36][];
            for (int x = 0; x < 6; x++) for (int y = 0; y < 6; y++) result[x * 6 + y] = (float[])scene.GetTerrainHeightData(x, y).Clone();
            return result;
        }

        private static int VerifyHeightFootprint(float[][] before, float[][] after, double centerX, double centerY, bool lower)
        {
            if (before.Length != 36 || after.Length != 36) throw new InvalidOperationException("Unexpected trial terrain dimensions.");
            int changes = 0;
            for (int n = 0; n < before.Length; n++)
            {
                if (before[n].Length != after[n].Length) throw new InvalidOperationException("Height sample dimensions changed.");
                int side = (int)Math.Round(Math.Sqrt(before[n].Length));
                if (side < 2 || side * side != before[n].Length) throw new InvalidOperationException("Height sample grid is invalid.");
                double spacing = 100.0 / (side - 1);
                for (int i = 0; i < before[n].Length; i++)
                {
                    double delta = after[n][i] - before[n][i];
                    if (Math.Abs(delta) < 0.0001) continue;
                    double x = (n / 6) * 100 + (i / side) * spacing, y = (n % 6) * 100 + (i % side) * spacing;
                    if (Math.Abs(x - centerX) > 8 + 2 * spacing || Math.Abs(y - centerY) > 8 + 2 * spacing ||
                        (lower ? delta > 0.001 || delta < -0.82 : delta < -0.001 || delta > 0.82))
                        throw new InvalidOperationException("Product height brush changed samples outside its bounded footprint.");
                    changes++;
                }
            }
            return changes;
        }

        private static string Fingerprint(Type surface, Scene scene, string schema)
        {
            object snapshot = Call(surface, null, "Capture", scene, schema);
            return (string)Call(snapshot.GetType(), snapshot, "Fingerprint");
        }

        private static bool VerifyPaintFootprint(float[] before, float[] after, float centerX, float centerY, bool requireChanges)
        {
            if (before.Length != after.Length) throw new InvalidOperationException("Paint layer dimensions changed.");
            int side = (int)Math.Round(Math.Sqrt(before.Length));
            if (side < 2 || side * side != before.Length) throw new InvalidOperationException("Unexpected paint layer dimensions.");
            double spacing = 100.0 / (side - 1); int count = 0;
            for (int i = 0; i < before.Length; i++)
            {
                if (Math.Abs(after[i] - before[i]) < 0.000001) continue;
                double x = 100 + (i / side) * spacing, y = 200 + (i % side) * spacing;
                if (Math.Abs(x - centerX) > 8 + 2 * spacing || Math.Abs(y - centerY) > 8 + 2 * spacing)
                    throw new InvalidOperationException("Paint affected a sample outside the intended world-space brush footprint.");
                count++;
            }
            if (requireChanges && count == 0) throw new InvalidOperationException("No product paint samples changed.");
            return count > 0;
        }

        private static int Count(Scene scene, string name, float x, float y, float z)
        {
            var entities = new List<GameEntity>(); scene.GetEntities(ref entities);
            return entities.Count(entity => {
                if (entity == null || entity.Pointer == UIntPtr.Zero || entity.GetPrefabName() != name ||
                    (entity.Parent != null && entity.Parent.Pointer != UIntPtr.Zero)) return false;
                var p = entity.GetGlobalFrame().origin;
                return Math.Abs(p.x - x) < 0.05f && Math.Abs(p.y - y) < 0.05f && Math.Abs(p.z - z) < 0.05f;
            });
        }

        private static GameEntity FindAt(Scene scene, string name, float x, float y, float z)
        {
            var entities = new List<GameEntity>(); scene.GetEntities(ref entities);
            return entities.First(entity => entity != null && entity.Pointer != UIntPtr.Zero && entity.GetPrefabName() == name &&
                Math.Abs(entity.GetGlobalFrame().origin.x - x) < 0.05f && Math.Abs(entity.GetGlobalFrame().origin.y - y) < 0.05f &&
                Math.Abs(entity.GetGlobalFrame().origin.z - z) < 0.05f);
        }

        private static object Call(Type type, object target, string name, params object[] args)
        {
            try { return type.GetMethod(name, Flags).Invoke(target, args); }
            catch (TargetInvocationException ex) { throw new InvalidOperationException(name + " failed", ex.InnerException); }
        }
    }
}
