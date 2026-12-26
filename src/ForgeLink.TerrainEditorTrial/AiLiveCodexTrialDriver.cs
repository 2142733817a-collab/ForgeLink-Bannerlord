using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Path = System.IO.Path;

namespace ForgeLink.TerrainEditorTrial
{
    // Live account and real editor integration, confined to a copied scene.
    internal sealed class AiLiveCodexTrialDriver
    {
        private const BindingFlags Flags = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private readonly string root;
        private readonly Action<string> log;
        private readonly bool terrainScenario, newLayerScenario, askScenario;
        private readonly Stopwatch timer = Stopwatch.StartNew(), cadence = Stopwatch.StartNew();
        private Type bridge;
        private object model;
        private object observation;
        private string targetId, targetPrefab;
        private float targetX, targetY, targetZ;
        private float[][] scenarioHeights;
        private NativeTerrainTrial.FullCapture scenarioLayers;
        private string[] scenarioBlend;
        private Dictionary<ulong, float[]> scenarioEntities;
        private Dictionary<string, string> scenarioDiskFiles;
        private System.Threading.Tasks.Task scenarioCapture;
        private System.Threading.Tasks.Task<JObject> terrainInfoProbe;
        private Stopwatch scenarioViewWait;
        private float scenarioTargetX, scenarioTargetY;
        private int stage;
        private bool questionAnswered;

        public AiLiveCodexTrialDriver(string root, Action<string> log)
        { this.root = root; this.log = log; askScenario = File.Exists(Path.Combine(root, "ai-newlayer-ask-probe"));
            newLayerScenario = askScenario || File.Exists(Path.Combine(root, "ai-newlayer-codex-probe"));
            terrainScenario = newLayerScenario || File.Exists(Path.Combine(root, "ai-terrain-scenario-probe")); }
        public bool Tick(Scene scene)
        {
            if (scene == null) throw new InvalidOperationException("The isolated scene changed.");
            if (timer.Elapsed > TimeSpan.FromSeconds(terrainScenario ? 270 : 230)) throw new TimeoutException("Live Codex editor trial did not finish.");
            if (cadence.ElapsedMilliseconds < 100) return false;
            cadence.Restart();
            if (stage == 0)
            {
                var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
                bridge = assembly.GetType("ForgeLink.Editor.AiEditorBridge", true);
                Call(bridge, null, "Open"); Call(bridge, null, "Tick");
                model = bridge.GetField("model", Flags).GetValue(null);
                Set("EphemeralThread", true);
                Set("BoxMin", terrainScenario ? "100,205,-100" : "-10000,-10000,-10000");
                Set("BoxMax", terrainScenario ? "180,285,100" : "10000,10000,10000");
                Call(model.GetType(), model, "SetBox"); Call(model.GetType(), model, "Resume");
                var policy = bridge.GetField("Policy", Flags).GetValue(null);
                var ticket = Call(policy.GetType(), policy, "Ticket");
                if (terrainScenario)
                {
                    scenarioHeights = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
                    scenarioLayers = NativeTerrainTrial.CaptureAllTestLayers(scene, _ => { });
                    if (newLayerScenario) scenarioBlend = NativeTerrainTrial.CaptureBlendSettings(scene, scenarioLayers.LayerCount);
                    scenarioEntities = CaptureRoots(scene);
                    scenarioDiskFiles = CaptureSceneFiles();
                    terrainInfoProbe = (System.Threading.Tasks.Task<JObject>)Call(model.GetType(), model, "QueueTool", "forgelink_terrain_info", new JObject());
                    log("captured copied-scene heights, terrain layers and object transforms before the full AI scenario");
                }
                else
                {
                    var list = (JObject)Call(bridge, null, "Execute", "forgelink_list_objects", new JObject(), ticket);
                    var item = ((JArray)list["objects"]).OfType<JObject>().FirstOrDefault() ?? throw new InvalidOperationException("No editable trial prefab exists.");
                    targetId = (string)item["id"]; targetPrefab = (string)item["prefab"];
                    var position = (JArray)item["position"];
                    targetX = (float)position[0] + 2; targetY = (float)position[1]; targetZ = (float)position[2];
                }
                Call(model.GetType(), model, "Connect"); stage = 1;
                log("connecting the AI panel to the local Codex account for a copied-scene test"); return false;
            }
            Call(bridge, null, "Tick");
            string status = (string)Get("Status");
            if (status.Contains("失败")) throw new InvalidOperationException("AI panel reported: " + status);
            if (stage == 1)
            {
                if (!(bool)Get("IsConnected")) return false;
                var autosavePolicy = bridge.Assembly.GetType("ForgeLink.Editor.AiAutosavePolicy", true);
                if ((bool)Call(autosavePolicy, null, "ShouldRun", false, false, false, false, true))
                    throw new InvalidOperationException("An AI-only connection unexpectedly enabled automatic map saves.");
                var models = (Array)model.GetType().GetField("availableModels", Flags).GetValue(model);
                if (models.Length == 0) return false;
                int selected = -1;
                for (int i = 0; i < models.Length; i++)
                    if ((bool?)models.GetValue(i).GetType().GetProperty("SupportsImages", Flags).GetValue(models.GetValue(i)) == true) { selected = i; break; }
                if (selected < 0) throw new InvalidOperationException("No image-capable Codex model is available.");
                Set("SelectedModel", selected);
                if (terrainScenario)
                {
                    if (!terrainInfoProbe.IsCompleted) return false;
                    JObject probe = terrainInfoProbe.Result;
                    if ((bool?)probe["success"] != true) throw new InvalidOperationException("Live terrain information failed: " + probe);
                    var info = JObject.Parse((string)probe["contentItems"][0]["text"]);
                    var savedBase = ((JArray)info["savedDefinitions"]?["layers"])?.OfType<JObject>().FirstOrDefault(value => (string)value["name"] == "Base");
                    if ((bool?)info["savedDefinitions"]?["available"] != true ||
                        (string)savedBase?["seasons"]?["summer"]?["textures"]?["diffusemap"] != "ground_drygrass_a_d" ||
                        (string)info["layers"]?[0]?["physicsMaterial"] != "soil")
                        throw new InvalidOperationException("The saved terrain metadata did not match the copied scene: " + info["savedDefinitions"]);
                    log("live terrain information identified Base's live physics material and labelled its saved texture as a hint");
                    Set("Message", askScenario
                        ? "请在 Box 内坐标 (130,245) 附近制作一小片原版 rock_cliff 岩石地表，半径 8、强度 0.8。如果需要新增地表图层，先在聊天中问我并等待我的回答，不要修改其他东西，也不要保存地图。"
                        : newLayerScenario
                        ? "请在 Box 内坐标 (130,245) 附近制作一小片原版岩石地表，使用 rock_cliff 模板，半径 8、强度 0.8。如果缺少该层，先搜索模板并创建、绘制；不要修改其他东西，也不要保存地图。"
                        : "请在 Box 内做一座低矮的小山丘，山丘上放一块原版石头，周围留出草地并放一棵原版树，旁边用现有地表层画一小段小路。先用地形网格了解区域起伏，再根据当前可用素材和地表层制作；缺少关键材料时如实说明。规模保持小一些，不要保存地图。");
                    Call(model.GetType(), model, "Send");
                    if (((string)Get("Status")).Contains("失败")) throw new InvalidOperationException("Unable to start the map scenario.");
                    stage = 5; log(newLayerScenario ? "sent a bounded new rock-layer request to the real Codex" : "sent a bounded hill, rock, tree and path request to the real Codex"); return false;
                }
                string image = Path.Combine(root, "ai-reference.png");
                using (var bitmap = new Bitmap(32, 32)) using (var graphics = Graphics.FromImage(bitmap))
                { graphics.Clear(System.Drawing.Color.Blue); bitmap.Save(image, ImageFormat.Png); }
                if (File.Exists(Path.Combine(root, "ai-live-observation-probe")))
                {
                    Call(model.GetType(), model, "ToggleRecording");
                    observation = model.GetType().GetProperty("Observation", Flags).GetValue(model)
                        ?? throw new InvalidOperationException("The test recording did not start.");
                }
                string target = targetX.ToString("R", CultureInfo.InvariantCulture) + "," + targetY.ToString("R", CultureInfo.InvariantCulture) + "," + targetZ.ToString("R", CultureInfo.InvariantCulture);
                Set("ImagePath", image);
                Set("Message", "这是隔离测试地图。请先调用 forgelink_list_objects，再把 id 为 " + targetId + " 的 " + targetPrefab +
                    " 物件移动到坐标 (" + target + ")，必须使用列表里的 revision。不要执行其他地图编辑。最后用中文说明结果并指出附件的颜色。");
                Call(model.GetType(), model, "Send");
                if (((string)Get("Status")).Contains("失败")) throw new InvalidOperationException("Unable to start the live turn.");
                stage = 2; log("sent one image and a bounded move request through the real dock model"); return false;
            }
            if (stage == 2)
            {
                string tasks = Path.Combine(root, "ai-data", "chats");
                if (!Directory.Exists(tasks)) return false;
                var summaries = Directory.GetFiles(tasks, "summary.md", SearchOption.AllDirectories);
                if (summaries.Length == 0) return false;
                string summary = File.ReadAllText(summaries[0]);
                if (!summary.Contains("move_object") || !summary.Contains("已应用：1")) throw new InvalidOperationException("The agent did not record one applied move: " + summary);
                var items = new System.Collections.Generic.List<GameEntity>(); scene.GetEntities(ref items);
                var moved = items.FirstOrDefault(value => value != null && value.Pointer != UIntPtr.Zero &&
                    value.Pointer.ToUInt64().ToString("x", CultureInfo.InvariantCulture) == targetId);
                if (moved == null) throw new InvalidOperationException("The moved entity could not be found.");
                var actual = moved.GetGlobalFrame().origin;
                if (Math.Abs(actual.x - targetX) > 0.05 || Math.Abs(actual.y - targetY) > 0.05 || Math.Abs(actual.z - targetZ) > 0.05)
                    throw new InvalidOperationException("The agent move did not reach the requested coordinates.");
                string conversation = (string)Get("Conversation");
                if (!conversation.Contains("图片：") || !conversation.Contains("AI：")) throw new InvalidOperationException("Chat did not retain the image and assistant reply.");
                log("live Codex image message, tool call, bounded object move and task summary were observed");
                log("post-turn agent state: " + AgentState());
                if (observation != null)
                {
                    Call(model.GetType(), model, "ToggleRecording");
                    stage = 3; return false;
                }
                Call(bridge, null, "Close"); return true;
            }
            if (stage == 3)
            {
                var completion = (System.Threading.Tasks.Task)observation.GetType().GetProperty("Completion", Flags).GetValue(observation);
                if (!completion.IsCompleted) return false;
                if (completion.IsFaulted) throw new InvalidOperationException("The test recording did not save.", completion.Exception.GetBaseException());
                string directory = (string)observation.GetType().GetProperty("DirectoryPath", Flags).GetValue(observation);
                string events = File.ReadAllText(Path.Combine(directory, "events.jsonl"));
                if (!events.Contains("ai_operation") || !events.Contains("recording_finished"))
                    throw new InvalidOperationException("The live recording did not include the agent edit and stop marker.");
                if (Directory.GetFiles(directory, "地图制作总结-*.md").Length != 0)
                    throw new InvalidOperationException("Stopping the recording unexpectedly generated a summary.");
                Call(model.GetType(), model, "SummarizeRecording");
                string summaryStatus = (string)Get("Status");
                log("summary request status: " + summaryStatus + "; unsent input length=" + (((string)Get("Message")) ?? "").Length +
                    "; unsent image=" + !string.IsNullOrWhiteSpace((string)Get("ImagePath")) + "; agent=" + AgentState());
                if (!summaryStatus.Contains("正在提交") && !summaryStatus.Contains("正在写完"))
                    throw new InvalidOperationException("The explicit summary request did not start: " + summaryStatus);
                stage = 4; log("explicitly requested an observation summary after recording stopped"); return false;
            }
            if (stage == 4)
            {
                string directory = (string)observation.GetType().GetProperty("DirectoryPath", Flags).GetValue(observation);
                var lessons = Directory.GetFiles(directory, "地图制作总结-*.md");
                if (lessons.Length == 0) return false;
                string chats = Path.Combine(root, "ai-data", "chats");
                if (Directory.GetFiles(chats, "summary.md", SearchOption.AllDirectories).Length < 2) return false;
                string lesson = File.ReadAllText(lessons[0]);
                if (string.IsNullOrWhiteSpace(lesson) || !lesson.Contains("未经独立验证"))
                    throw new InvalidOperationException("The observation lesson is missing its evidence label.");
                string conversation = (string)Get("Conversation");
                if (conversation.Split(new[] { "AI：" }, StringSplitOptions.None).Length < 3)
                    throw new InvalidOperationException("The manually requested summary did not finish in the chat.");
                log("PASS: live Codex read the recording, finished its chat reply and saved a manually requested observation lesson");
                Call(bridge, null, "Close"); return true;
            }
            if (stage == 5)
            {
                string chats = Path.Combine(root, "ai-data", "chats");
                if (askScenario && !questionAnswered)
                {
                    var pending = model.GetType().GetField("question", Flags).GetValue(model);
                    if (pending == null)
                    {
                        if (Directory.Exists(chats) && Directory.GetFiles(chats, "summary.md", SearchOption.AllDirectories).Length != 0)
                            throw new InvalidOperationException("Real Codex ended without asking for permission to add a new layer.");
                        return false;
                    }
                    var currentLayers = NativeTerrainTrial.CaptureAllTestLayers(scene, _ => { });
                    var currentHeights = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
                    if (scenarioLayers.CountDifferences(currentLayers, out _) != 0 || currentHeights.Length != scenarioHeights.Length ||
                        currentHeights.Where((values, n) => !values.SequenceEqual(scenarioHeights[n])).Any())
                        throw new InvalidOperationException("Real Codex changed terrain before the user's answer.");
                    string conversation = (string)Get("Conversation"), questionStatus = (string)Get("Status");
                    if (!conversation.Contains("AI：") || !questionStatus.Contains("等待你的回答"))
                        throw new InvalidOperationException("The question was not displayed in the chat with editing paused.");
                    Set("Message", "同意，请新建 rock_cliff 地表图层，并按照我的默认混合设置绘制。");
                    Call(model.GetType(), model, "Send");
                    questionAnswered = true;
                    log("PASS: real Codex asked in chat before creating a layer; the test user explicitly allowed it");
                    return false;
                }
                if (!Directory.Exists(chats) || Directory.GetFiles(chats, "summary.md", SearchOption.AllDirectories).Length == 0) return false;
                var eventFile = Directory.GetFiles(chats, "events.jsonl", SearchOption.AllDirectories)
                    .Single(path => path.IndexOf(Path.DirectorySeparatorChar + "tasks" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) >= 0);
                var events = File.ReadAllLines(eventFile).Select(JObject.Parse).ToArray();
                var applied = events.Where(item => (string)item["status"] == "applied").ToArray();
                if (newLayerScenario)
                {
                    if (!applied.Any(item => (string)item["operation"] == "create_and_paint_terrain"))
                        throw new InvalidOperationException("Real Codex did not create and paint the requested terrain layer.");
                    if (askScenario && (!events.Any(item => (string)item["status"] == "user_question") ||
                        !events.Any(item => (string)item["status"] == "user_answer") || events.Count(item => (string)item["status"] == "skill_loaded") < 2))
                        throw new InvalidOperationException("The question, answer or skill reread was not recorded.");
                    VerifyNewLayerScenario(scene);
                }
                else if (!events.Any(item => (string)item["status"] == "terrain_grid_sampled") ||
                    !applied.Any(item => (string)item["operation"] == "raise_terrain") ||
                    !applied.Any(item => (string)item["operation"] == "paint_terrain") ||
                    !applied.Any(item => (string)item["operation"] == "create_prefab"))
                    throw new InvalidOperationException("The map scenario did not apply the requested grid, hill, terrain layer and prefab operations.");
                else VerifyScenario(scene, applied);
                var diskAfter = CaptureSceneFiles();
                if (scenarioDiskFiles.Count != diskAfter.Count || scenarioDiskFiles.Any(item => !diskAfter.TryGetValue(item.Key, out var hash) || hash != item.Value))
                    throw new InvalidOperationException("The AI-only scenario changed files on disk without a user save.");
                log("PASS: the AI-only scenario did not save or modify copied scene files on disk");
                var firstRaise = events.First(item => (string)item["operation"] == (newLayerScenario ? "create_and_paint_terrain" : "raise_terrain") && (string)item["status"] == "requested");
                var center = JObject.Parse((string)firstRaise["detail"]);
                float x = (float)center["x"], y = (float)center["y"];
                scenarioTargetX = x; scenarioTargetY = y;
                TrialCamera.PositionAboveTerrain(scene, x, y, log);
                scenarioViewWait = Stopwatch.StartNew(); stage = 6;
                return false;
            }
            if (stage == 6)
            {
                if (scenarioViewWait.ElapsedMilliseconds < 8000) return false;
                TrialCamera.VerifyAboveTerrain(scene, scenarioTargetX, scenarioTargetY, log);
                var captureType = bridge.Assembly.GetType("ForgeLink.Editor.AiScreenshot", true);
                scenarioCapture = (System.Threading.Tasks.Task)Call(captureType, null, "CaptureAsync", Path.Combine(root, "scenario-capture"));
                stage = 7; return false;
            }
            if (stage == 7)
            {
                if (!scenarioCapture.IsCompleted) return false;
                if (scenarioCapture.IsFaulted) throw new InvalidOperationException("The scenario screenshot failed.", scenarioCapture.Exception.GetBaseException());
                var capture = scenarioCapture.GetType().GetProperty("Result").GetValue(scenarioCapture);
                string path = (string)capture.GetType().GetField("Path").GetValue(capture);
                if (!File.Exists(path)) throw new InvalidOperationException("The scenario screenshot was not retained.");
                log("scenario screenshot: " + path);
                log(newLayerScenario ? "PASS: real Codex created a bounded rock terrain layer" :
                    "PASS: real Codex created a bounded hill, terrain material and prefab after reading a terrain grid");
                Call(bridge, null, "Close"); return true;
            }
            throw new InvalidOperationException("Unexpected live trial stage.");
        }
        private object Get(string name) => model.GetType().GetProperty(name, Flags).GetValue(model);
        private void Set(string name, object value) => model.GetType().GetProperty(name, Flags).SetValue(model, value);
        private Dictionary<string, string> CaptureSceneFiles()
        {
            string module = Path.Combine(root, "Modules", "ForgeLinkTerrainTrial");
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string directory in new[] { Path.Combine(module, "SceneObj", "forgelink_trial_scene"),
                Path.Combine(module, "SceneEditData", "forgelink_trial_scene") })
            {
                if (!Directory.Exists(directory)) throw new InvalidOperationException("The isolated scene directory is missing.");
                foreach (string file in Directory.GetFiles(directory, "*", SearchOption.AllDirectories))
                {
                    using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (var sha = SHA256.Create()) result[file] = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
                }
            }
            return result;
        }
        private static Dictionary<ulong, float[]> CaptureRoots(Scene scene)
        {
            var all = new List<GameEntity>(); scene.GetEntities(ref all);
            var result = new Dictionary<ulong, float[]>();
            foreach (var entity in all)
            {
                if (entity == null || entity.Pointer == UIntPtr.Zero || (entity.Parent != null && entity.Parent.Pointer != UIntPtr.Zero) ||
                    (entity.EntityFlags & (EntityFlags.DontSaveToScene | EntityFlags.IsHelper)) != 0) continue;
                var frame = entity.GetGlobalFrame();
                result[entity.Pointer.ToUInt64()] = new[] { frame.origin.x, frame.origin.y, frame.origin.z,
                    frame.rotation.s.x, frame.rotation.s.y, frame.rotation.s.z, frame.rotation.f.x, frame.rotation.f.y,
                    frame.rotation.f.z, frame.rotation.u.x, frame.rotation.u.y, frame.rotation.u.z };
            }
            return result;
        }

        private void VerifyScenario(Scene scene, JObject[] applied)
        {
            Vec2i nodes; float nodeSize; int layers, version; scene.GetTerrainData(out nodes, out nodeSize, out layers, out version);
            var heights = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
            if (heights.Length != scenarioHeights.Length || heights.Length != nodes.X * nodes.Y)
                throw new InvalidOperationException("Terrain layout changed during the scenario.");
            int heightChanges = 0;
            for (int n = 0; n < heights.Length; n++)
            {
                var before = scenarioHeights[n]; var after = heights[n];
                int side = (int)Math.Round(Math.Sqrt(before.Length));
                if (before.Length != after.Length || side < 2 || side * side != before.Length)
                    throw new InvalidOperationException("Terrain sample layout is unsupported by the isolated verifier.");
                for (int i = 0; i < before.Length; i++)
                {
                    if (Math.Abs(after[i] - before[i]) < 0.000001f) continue;
                    double x = (n / nodes.Y) * nodeSize + (i / side) * (double)nodeSize / (side - 1);
                    double y = (n % nodes.Y) * nodeSize + (i % side) * (double)nodeSize / (side - 1);
                    if (!InsideScenario(x, y, before[i]) || !InsideScenario(x, y, after[i]))
                        throw new InvalidOperationException("The AI scenario changed terrain outside its Box.");
                    heightChanges++;
                }
            }
            var paint = NativeTerrainTrial.CaptureAllTestLayers(scene, _ => { });
            if (paint.Layers.Count != scenarioLayers.Layers.Count) throw new InvalidOperationException("Terrain layers changed layout.");
            long paintChanges = 0;
            for (int n = 0; n < paint.Layers.Count; n++)
            {
                var before = scenarioLayers.Layers[n]; var after = paint.Layers[n];
                if (before.X != after.X || before.Y != after.Y || before.Slot != after.Slot ||
                    before.Width != after.Width || before.Height != after.Height || before.Values.Length != after.Values.Length)
                    throw new InvalidOperationException("Terrain layer sample layout changed during the scenario.");
                for (int i = 0; i < before.Values.Length; i++)
                {
                    if (before.Values[i] == after.Values[i]) continue;
                    double x = before.X * (double)nodeSize + (i / before.Width) * (double)nodeSize / (before.Height - 1);
                    double y = before.Y * (double)nodeSize + (i % before.Width) * (double)nodeSize / (before.Width - 1);
                    float z = scene.GetTerrainHeight(new Vec2((float)x, (float)y));
                    if (!InsideScenario(x, y, z)) throw new InvalidOperationException("The AI scenario painted terrain outside its Box.");
                    paintChanges++;
                }
            }
            var current = CaptureRoots(scene); int objectChanges = 0;
            foreach (var previous in scenarioEntities)
            {
                if (!current.TryGetValue(previous.Key, out var now))
                { if (!InsideScenario(previous.Value[0], previous.Value[1], previous.Value[2])) throw new InvalidOperationException("An object outside the Box was removed."); objectChanges++; continue; }
                if (previous.Value.SequenceEqual(now)) continue;
                if (!InsideScenario(previous.Value[0], previous.Value[1], previous.Value[2]) || !InsideScenario(now[0], now[1], now[2]))
                    throw new InvalidOperationException("An object outside the Box was changed.");
                objectChanges++;
            }
            foreach (var currentItem in current.Where(item => !scenarioEntities.ContainsKey(item.Key)))
            {
                if (!InsideScenario(currentItem.Value[0], currentItem.Value[1], currentItem.Value[2]))
                    throw new InvalidOperationException("An object was created outside the Box.");
                objectChanges++;
            }
            var created = applied.Where(item => (string)item["operation"] == "create_prefab").Select(item => ((string)item["detail"] ?? "").ToLowerInvariant()).ToArray();
            var painted = applied.Where(item => (string)item["operation"] == "paint_terrain").Select(item => ((string)item["detail"] ?? "").ToLowerInvariant()).ToArray();
            if (heightChanges == 0 || paintChanges == 0 || objectChanges == 0 ||
                !created.Any(value => value.Contains("rock") || value.Contains("boulder") || value.Contains("stone")) || !created.Any(value => value.Contains("tree")) ||
                !painted.Any(value => value.Contains("road") || value.Contains("mud") || value.Contains("soil")))
                throw new InvalidOperationException("The scenario did not produce a measurable hill, path material, rock and tree. " +
                    "Height samples=" + heightChanges + ", layer samples=" + paintChanges + ", changed roots=" + objectChanges +
                    ", created=" + string.Join("; ", created) + ", painted=" + string.Join("; ", painted));
            log("scenario evidence: height samples=" + heightChanges + "; layer samples=" + paintChanges + "; changed roots=" + objectChanges);
        }

        private void VerifyNewLayerScenario(Scene scene)
        {
            var heights = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
            if (heights.Length != scenarioHeights.Length || heights.Where((values, n) => !values.SequenceEqual(scenarioHeights[n])).Any())
                throw new InvalidOperationException("The real Codex layer scenario changed terrain heights.");
            var after = NativeTerrainTrial.CaptureAllTestLayers(scene, _ => { });
            if (after.LayerCount != scenarioLayers.LayerCount + 1) throw new InvalidOperationException("The requested layer was not appended exactly once.");
            var surface = bridge.Assembly.GetType("ForgeLink.Editor.NativePaintSurface", true);
            var names = (string[])Call(surface, null, "ReadLayerNames", scene);
            if (names.Length != after.LayerCount || names.Last() != "rock_cliff") throw new InvalidOperationException("Real Codex created the wrong terrain template.");
            if (scenarioBlend == null || !scenarioBlend.SequenceEqual(NativeTerrainTrial.CaptureBlendSettings(scene, scenarioLayers.LayerCount)))
                throw new InvalidOperationException("Real Codex changed an existing layer's blend settings.");
            NativeTerrainTrial.VerifyTrialBlendDefaults(scene, after.LayerCount - 1);
            foreach (var previous in scenarioLayers.Layers)
            {
                var current = after.Layers.Single(value => value.X == previous.X && value.Y == previous.Y && value.Slot == previous.Slot);
                if (previous.Width != current.Width || previous.Height != current.Height || !previous.Values.SequenceEqual(current.Values))
                    throw new InvalidOperationException("The real Codex layer scenario changed an existing layer.");
            }
            long samples = 0;
            foreach (var layer in after.Layers.Where(value => value.Slot == after.LayerCount))
                for (int i = 0; i < layer.Values.Length; i++)
                {
                    if (layer.Values[i] == 0) continue;
                    double x = layer.X * (double)after.NodeSize + (i / layer.Width) * (double)after.NodeSize / (layer.Height - 1);
                    double y = layer.Y * (double)after.NodeSize + (i % layer.Width) * (double)after.NodeSize / (layer.Width - 1);
                    if (Math.Sqrt((x - 130) * (x - 130) + (y - 245) * (y - 245)) > 8.00001 ||
                        !InsideScenario(x, y, scene.GetTerrainHeight(new Vec2((float)x, (float)y))))
                        throw new InvalidOperationException("Real Codex painted the new layer outside the Box.");
                    samples++;
                }
            if (samples == 0) throw new InvalidOperationException("The new layer has no painted samples.");
            var entities = CaptureRoots(scene);
            if (entities.Count != scenarioEntities.Count || scenarioEntities.Any(item => !entities.TryGetValue(item.Key, out var now) || !item.Value.SequenceEqual(now)))
                throw new InvalidOperationException("The real Codex layer scenario changed unrelated objects.");
            log("PASS: real Codex created and painted a new layer inside the Box; " + samples + " samples, no unrelated height/layer/object changes");
        }

        private static bool InsideScenario(double x, double y, double z) =>
            x >= 100 && x <= 180 && y >= 205 && y <= 285 && z >= -100 && z <= 100;

        private string AgentState()
        {
            object agent = model.GetType().GetField("client", Flags).GetValue(model);
            if (agent == null) return "no-client";
            var type = agent.GetType();
            var process = type.GetField("process", Flags)?.GetValue(agent) as Process;
            bool? exited = process == null ? (bool?)null : process.HasExited;
            int? code = exited == true ? process.ExitCode : (int?)null;
            return "connected=" + (bool)Get("IsConnected") + ", processExited=" + exited + ", exitCode=" + code +
                ", threadPresent=" + (type.GetField("threadId", Flags)?.GetValue(agent) != null) +
                ", disposed=" + type.GetField("disposed", Flags)?.GetValue(agent) +
                ", outputFailure=" + (type.GetField("outputFailure", Flags)?.GetValue(agent) ?? "none");
        }
        private static object Call(Type type, object target, string name, params object[] args)
        {
            try { return type.GetMethod(name, Flags).Invoke(target, args); }
            catch (TargetInvocationException ex) { throw new InvalidOperationException(name + " failed", ex.InnerException); }
        }
    }
}
