using System.Reflection;
using System.Collections.Concurrent;
using ForgeLink.Editor;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;

static void Check(bool value, string message) { if (!value) throw new Exception(message); }
static async Task Pump(AiDockModel model, Func<bool> condition)
{
    var deadline = DateTime.UtcNow.AddSeconds(5);
    while (!condition() && DateTime.UtcNow < deadline) { model.Tick(); await Task.Delay(5); }
    model.Tick(); Check(condition(), "Timed out waiting for the dock model.");
}
static async Task PumpHub(AiConversationHub hub, Func<bool> condition)
{
    var deadline = DateTime.UtcNow.AddSeconds(5);
    while (!condition() && DateTime.UtcNow < deadline) { hub.Tick((_, action) => action()); await Task.Delay(5); }
    hub.Tick((_, action) => action()); Check(condition(), "Timed out waiting for concurrent chats.");
}

var advertisedTools = (JArray)typeof(AiDockModel).GetMethod("ToolSpecs", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);
var advertisedSmooth = advertisedTools.OfType<JObject>().Single(value => (string)value["name"] == "forgelink_smooth_terrain");
var advertisedFlatten = advertisedTools.OfType<JObject>().Single(value => (string)value["name"] == "forgelink_flatten_terrain");
Check((string)advertisedSmooth["inputSchema"]["properties"]["passes"]["type"] == "integer" &&
    ((JArray)advertisedFlatten["inputSchema"]["required"]).Any(value => (string)value == "target"),
    "Codex and compatible providers must receive usable schemas for both terrain tools.");
Check(!advertisedTools.OfType<JObject>().Any(value => (string)value["name"] == "forgelink_place_flora") &&
    advertisedTools.OfType<JObject>().Any(value => (string)value["name"] == "forgelink_search_flora") &&
    advertisedTools.OfType<JObject>().Any(value => (string)value["name"] == "forgelink_erase_terrain"),
    "Providers must receive flora search but not unsafe standalone placement.");
var advertisedScatter = advertisedTools.OfType<JObject>().Single(value => (string)value["name"] == "forgelink_create_scatter_terrain");
Check(((JArray)advertisedScatter["inputSchema"]["required"]).Select(value => (string)value).SequenceEqual(new[] { "x", "y", "radius", "strength" }),
    "Every provider must receive the scatter creation schema.");
var customScatter = advertisedTools.OfType<JObject>().Single(value => (string)value["name"] == "forgelink_create_custom_scatter_terrain");
var floraSchema = customScatter["inputSchema"]["properties"]["flora"]["items"];
Check(((JArray)customScatter["inputSchema"]["required"]).Any(value => (string)value == "flora") &&
    ((JArray)floraSchema["required"]).Select(value => (string)value).SequenceEqual(new[] { "name", "density" }),
    "Providers must receive a custom layer schema with explicit plant kind and density.");

string root = Path.Combine(Path.GetTempPath(), "ForgeLinkAiDock_" + Guid.NewGuid().ToString("N"));
try
{
    string skillRoot = Path.Combine(root, "map-skill");
    string skillRefs = Path.Combine(skillRoot, "references"); Directory.CreateDirectory(skillRefs);
    string skillFile = Path.Combine(skillRoot, "SKILL.md");
    File.WriteAllText(skillFile, "---\nname: bannerlord-map-making\ndescription: test\n---\nSKILL-V1");
    File.WriteAllText(Path.Combine(skillRefs, "assets.tsv"), "category\tname\nculture-sturgia\tsturgia_house_a\n");
    foreach (string file in new[] { "terrain.tsv", "flora.tsv", "scenes.tsv", "native-guide.md" }) File.WriteAllText(Path.Combine(skillRefs, file), "header\nexample\n");
    AiMapSkill.Snapshot LoadSkill() => AiMapSkill.Load(skillRoot);
    {
        string credentialRoot = Path.Combine(root, "credential-persistence");
        var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders(); builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var server = builder.Build();
        var requests = new ConcurrentQueue<string>();
        var completions = new ConcurrentQueue<JObject>();
        var held = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int holdNextRequest = 0, failNextCompletion = 0;
        server.MapGet("/v1/models", async (HttpContext context) => {
            requests.Enqueue(context.Request.Headers.Authorization.ToString());
            if (Interlocked.Exchange(ref holdNextRequest, 0) == 1) { held.TrySetResult(true); await release.Task; }
            return Results.Json(new { data = new[] { new { id = "test-model" } } });
        });
        server.MapPost("/v1/chat/completions", async (HttpContext context) => {
            using var reader = new StreamReader(context.Request.Body);
            completions.Enqueue(JObject.Parse(await reader.ReadToEndAsync()));
            if (Interlocked.Exchange(ref failNextCompletion, 0) == 1)
                return Results.Json(new { error = new { message = "temporary test failure" } }, statusCode: 503);
            return Results.Json(new { choices = new[] { new { message = new { role = "assistant", content = "API 切换后的回答" } } } });
        });
        await server.StartAsync();
        string endpoint = server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>().Addresses.Single() + "/v1";
        string firstSecret = "test-secret-first-43198", secondSecret = "test-secret-replacement-76230", thirdSecret = "test-secret-updated-89423";
        var chatStore = new AiChatStore(Path.Combine(credentialRoot, "chats"));
        string firstId = chatStore.Active.Id;
        AiDockModel MakeCredentialDock(string chatId) => new AiDockModel(() => "credentials|1", () => "credentials",
            (name, args, ticket) => new JObject { ["ok"] = true }, new AiEditPolicy(), credentialRoot,
            () => { }, () => { }, () => Task.FromResult(new AiCapture()), LoadSkill, boundChatId: chatId);
        using (var first = MakeCredentialDock(firstId))
        {
            _ = first.Conversation;
            first.SelectedProvider = 1; first.ApiBaseUrl = endpoint; first.ApiKey = firstSecret;
            first.Connect();
            await Pump(first, () => first.Status.Contains("已连接") && first.Models.Contains("test-model · 视觉未知"));
            Check(AiSharedApiStore.LoadDefault(credentialRoot).Key == firstSecret, "Connecting must save the shared service credential.");
            Check(!Directory.GetFiles(credentialRoot, "*", SearchOption.AllDirectories).Any(file => File.ReadAllText(file).Contains(firstSecret)),
                "The API key must never be written in plaintext to local files.");
        }
        using (var reopenedCredential = MakeCredentialDock(firstId))
        {
            _ = reopenedCredential.Conversation;
            Check(reopenedCredential.SelectedProvider == 1 && reopenedCredential.ApiBaseUrl == endpoint && reopenedCredential.ApiKey == firstSecret,
                "Reopening the chat must restore its endpoint and decrypted API key.");
            reopenedCredential.Connect(); await Pump(reopenedCredential, () => reopenedCredential.Status.Contains("已连接"));
            reopenedCredential.Disconnect();
            reopenedCredential.ApiBaseUrl = endpoint + "/other";
            Check(reopenedCredential.ApiKey == "" && AiSharedApiStore.Load(credentialRoot, endpoint).Key == firstSecret,
                "Changing to another service must not send or erase the first service's key.");
        }
        chatStore.Create(); string secondId = chatStore.Active.Id;
        using (var other = MakeCredentialDock(secondId))
        {
            _ = other.Conversation;
            other.SelectedProvider = 1;
            Check(other.ApiBaseUrl == endpoint && other.ApiKey == firstSecret,
                "Selecting third-party API in any unbound chat must fill the shared address and key.");
        }
        chatStore.BindProvider(1, endpoint, "test-model");
        using (var existing = MakeCredentialDock(secondId))
        {
            _ = existing.Conversation;
            Check(existing.ApiKey == firstSecret, "An existing chat with the same service must use the shared key.");
        }
        string switchingRoot = Path.Combine(root, "switching-providers");
        AiSharedApiStore.Save(switchingRoot, endpoint, firstSecret, "test-model", true);
        var switchStore = new AiChatStore(Path.Combine(switchingRoot, "chats"));
        switchStore.BindProvider(0, "", ""); switchStore.SaveCodexThread("prior-codex-thread", 23, false);
        switchStore.AppendUser(switchStore.Active, "原来的地图需求", null);
        switchStore.AppendAssistant(switchStore.Active, "原来的方案");
        using (var switching = new AiDockModel(() => "switch|1", () => "switch", (name, args, ticket) => new JObject { ["ok"] = true },
            new AiEditPolicy(), switchingRoot, () => { }, () => { }, () => Task.FromResult(new AiCapture()), LoadSkill,
            boundChatId: switchStore.Active.Id))
        {
            _ = switching.Conversation; switching.SelectedProvider = 1;
            Check(switching.ApiBaseUrl == endpoint && switching.ApiKey == firstSecret,
                "A chat previously using Codex must be able to select the shared API.");
            switching.Connect(); await Pump(switching, () => switching.Status.Contains("已连接"));
            Interlocked.Exchange(ref failNextCompletion, 1);
            switching.Message = "继续之前的地图"; switching.Send();
            await Pump(switching, () => completions.Count > 0 && switching.Status.Contains("API 错误"));
            var afterFailure = new AiChatStore(Path.Combine(switchingRoot, "chats"), switchStore.Active.Id);
            Check(afterFailure.Active.ApiNeedsHistoryReplay, "A failed first request must retain the history-replay flag for retry.");
            switching.Message = "重试之前的地图"; switching.Send();
            await Pump(switching, () => completions.Count > 1 && switching.Conversation.Contains("API 切换后的回答") && !switching.Working);
            var completion = completions.Last();
            Check(completion.ToString().Contains("原来的地图需求") && completion.ToString().Contains("原来的方案"),
                "The first request after switching providers must include this chat's recent history.");
            switching.Disconnect(); switching.SelectedProvider = 0; switching.Connect();
            await Pump(switching, () => switching.Status.Contains("已连接") || switching.Status.Contains("下条消息"));
            var switchedCodex = AiCodexClient.Current;
            Check(switchedCodex.ResumeId == null, "Switching back to Codex must not reuse stale provider context.");
            switching.Message = "继续修改"; switching.Send();
            await Pump(switching, () => switchedCodex.Running);
            Check(switchedCodex.LastText.Contains("API 切换后的回答"), "Switching back must replay the recent API conversation to Codex.");
            switchedCodex.Complete(); switching.Tick();
        }
        var registry = new AiChatStore(Path.Combine(credentialRoot, "chats"));
        using (var apiHub = new AiConversationHub(registry, MakeCredentialDock, _ => { }))
        {
            apiHub.SelectedChat = 0; var firstModel = apiHub.ActiveModel;
            apiHub.Connect(); await PumpHub(apiHub, () => firstModel.Status.Contains("已连接"));
            apiHub.NewChat(); var newModel = apiHub.ActiveModel;
            Check(newModel != firstModel && firstModel.IsConnected && newModel.SelectedProvider == 1 &&
                newModel.ApiBaseUrl == endpoint && newModel.ApiKey == firstSecret,
                "A new chat must immediately inherit the active API without interrupting the original chat.");
            await PumpHub(apiHub, () => newModel.Status.Contains("已连接"));
            newModel.Disconnect(); newModel.ApiKey = secondSecret; newModel.Connect();
            await PumpHub(apiHub, () => newModel.Status.Contains("已连接"));
            apiHub.SelectedChat = 0; firstModel.Disconnect(); firstModel.Connect();
            await PumpHub(apiHub, () => firstModel.Status.Contains("已连接"));
            Check(firstModel.ApiKey == secondSecret && newModel.IsConnected && firstModel.IsConnected,
                "Reconnecting an older chat must use the updated shared key without interrupting another chat.");
        }
        using (var stale = MakeCredentialDock(firstId))
        using (var updater = MakeCredentialDock(secondId))
        {
            _ = stale.Conversation; _ = updater.Conversation;
            Interlocked.Exchange(ref holdNextRequest, 1); stale.Connect();
            await held.Task.WaitAsync(TimeSpan.FromSeconds(5));
            updater.ApiKey = thirdSecret; updater.Connect(); await Pump(updater, () => updater.Status.Contains("已连接"));
            release.TrySetResult(true); await Pump(stale, () => stale.Status.Contains("已连接"));
            Check(AiSharedApiStore.Load(credentialRoot, endpoint).Key == thirdSecret,
                "A delayed connection using an old shared key must not overwrite a newer key.");
        }
        string otherEndpoint = endpoint + "/other", otherSecret = "test-secret-other-service-4921";
        AiSharedApiStore.Save(credentialRoot, otherEndpoint, otherSecret, "other-model", false);
        using (var different = MakeCredentialDock(firstId))
        {
            _ = different.Conversation; different.ApiBaseUrl = otherEndpoint;
            Check(different.ApiKey == otherSecret, "A different service must load only its own key.");
            different.ApiBaseUrl = endpoint + "/unknown";
            Check(different.ApiKey == "", "An unknown service must not receive another service's key.");
        }
        using (var cleared = MakeCredentialDock(firstId))
        {
            _ = cleared.Conversation;
            Check(cleared.ApiKey == thirdSecret, "An updated shared key must be restored in an existing chat.");
            cleared.ApiKey = "";
            Check(AiSharedApiStore.Load(credentialRoot, endpoint).Key == "", "Clearing a key must clear the shared credential.");
        }
        using (var afterClear = MakeCredentialDock(firstId))
        {
            _ = afterClear.Conversation;
            Check(afterClear.ApiKey == "", "A removed shared key must not return after reopening a chat.");
        }
        string providerFile = Directory.GetFiles(Path.Combine(credentialRoot, "api-services"), "*.json")
            .Single(file => Path.GetFileName(file) != "default.json" && (string)JObject.Parse(File.ReadAllText(file))["Endpoint"] == endpoint);
        File.WriteAllText(providerFile, "invalid encrypted data");
        using (var corrupt = MakeCredentialDock(firstId))
        {
            _ = corrupt.Conversation;
            Check(corrupt.ApiKey == "" && corrupt.Status.Contains("无法读取"), "An unreadable credential must not prevent opening the chat.");
        }
        string legacyRoot = Path.Combine(root, "legacy-api-credential");
        var legacyStore = new AiChatStore(Path.Combine(legacyRoot, "chats"));
        legacyStore.BindProvider(1, endpoint, "test-model");
        AiApiKeyStore.Save(legacyStore.CurrentDirectory, legacyStore.Active.Id, endpoint, firstSecret);
        using (var legacyCredential = new AiDockModel(() => "legacy|1", () => "legacy", (name, args, ticket) => new JObject { ["ok"] = true },
            new AiEditPolicy(), legacyRoot, () => { }, () => { }, () => Task.FromResult(new AiCapture()), LoadSkill,
            boundChatId: legacyStore.Active.Id))
        {
            _ = legacyCredential.Conversation;
            Check(legacyCredential.ApiKey == firstSecret && AiSharedApiStore.LoadDefault(legacyRoot).Key == firstSecret,
                "A previously per-chat credential must migrate to shared settings without another entry.");
        }
        Check(requests.Contains("Bearer " + firstSecret) && requests.Contains("Bearer " + secondSecret) && requests.Contains("Bearer " + thirdSecret),
            "Shared and updated keys must reach the configured service.");
        var mapPolicy = new AiEditPolicy();
        int mapsRead = 0;
        using (var mapDock = new AiDockModel(() => "map|1", () => "map", (name, args, ticket) => throw new Exception("Unexpected edit"),
            mapPolicy, Path.Combine(root, "map-advice"), () => { }, () => { }, () => Task.FromResult(new AiCapture()), LoadSkill,
            readObjects: (name, args) => {
                Check(name == "forgelink_spatial_map", "Wrong map tool.");
                mapsRead++;
                return Task.FromResult(new JObject { ["ok"] = true, ["heightRows"] = "test-height-grid" });
            }))
        {
            _ = mapDock.Conversation;
            mapDock.SelectedProvider = 1; mapDock.ApiBaseUrl = endpoint;
            mapDock.Connect(); await Pump(mapDock, () => mapDock.Status.Contains("已连接"));
            int prior = completions.Count;
            mapDock.Message = "/地图 帮我看坡度"; mapDock.Send();
            Check(mapDock.Status.Contains("Box") && mapsRead == 0 && completions.Count == prior, "Missing Box must block map advice.");
            mapPolicy.SetBox("map|1", new AiBounds(0,0,0,20,20,10));
            mapDock.Send();
            await Pump(mapDock, () => completions.Count > prior && !mapDock.Working);
            Check(mapsRead == 1 && mapPolicy.Paused && completions.Last()["tools"] == null &&
                completions.Last().ToString().Contains("test-height-grid"), "Advice must include a live map without enabling writes.");
            mapDock.Message = "调整布局"; mapDock.Send();
            await Pump(mapDock, () => completions.Count > prior + 1 && !mapDock.Working);
            Check(mapsRead == 2 && !mapPolicy.Paused && completions.Last()["tools"].ToString().Contains("forgelink_spatial_map") &&
                !completions.Last()["tools"].ToString().Contains("forgelink_capture_box"),
                "A normal task must restore tools and refresh the overview for an unclassified API model.");
            mapDock.Message = "/视觉 看看山坡"; mapDock.Send();
            await Pump(mapDock, () => completions.Count > prior + 2 && !mapDock.Working);
            Check(mapsRead == 3 && completions.Last()["tools"].ToString().Contains("forgelink_capture_box"),
                "An explicitly enabled unclassified vision model needs both image tools and the spatial overview.");
        }
        await server.StopAsync();
        Console.WriteLine("PASS: shared encrypted API settings work across independent chats, migrate, update safely, and stay isolated by service");
    }
    {
        string multiRoot = Path.Combine(root, "concurrent");
        var regions = new AiRegionCoordinator();
        var policies = new Dictionary<string, AiEditPolicy>();
        var mutations = new List<string>(); bool userDragging = false;
        AiDockModel active = null;
        var store = new AiChatStore(Path.Combine(multiRoot, "chats"));
        using var hub = new AiConversationHub(store, id => {
            var policy = new AiEditPolicy(regions, id); policies[id] = policy;
            return new AiDockModel(() => "multi|1", () => "multi", (name, args, ticket) => {
                if (name == "forgelink_scene_status") return new JObject { ["ok"] = true };
                double x = (double)args["x"], y = (double)args["y"];
                var affected = new AiBounds(x - 1, y - 1, 0, x + 1, y + 1, 2);
                if (!policy.TryBeginBrush(ticket, "multi|1", x, y, 1, 0, affected, out var lease))
                    return new JObject { ["ok"] = false, ["error"] = "outside or paused" };
                using (lease) mutations.Add(id);
                return new JObject { ["ok"] = true };
            }, policy, multiRoot, () => { }, () => { }, () => Task.FromResult(new AiCapture()), LoadSkill,
                null, () => userDragging, boundChatId: id);
        }, selected => active = selected);
        var first = hub.ActiveModel; string firstId = store.Active.Id;
        Check(first.SetGeneratedBox(new AiBounds(0, 0, 0, 20, 20, 20), true), "First chat must acquire its own Box.");
        hub.Connect(); await PumpHub(hub, () => first.IsConnected && first.Models.Length == 2);
        var firstClient = AiCodexClient.Current;
        Check(!firstClient.AdvertisedTools.OfType<JObject>().Any(value => (string)value["name"] == "forgelink_request_whole_terrain"),
            "Concurrent chats must not advertise full-map editing in the current phase.");
        first.ChatRemark = "北侧"; first.SaveChatRemark(); first.Message = "做北侧"; first.Send();
        await PumpHub(hub, () => firstClient.Running && !first.Message.Any());
        hub.NewChat(); var secondChat = hub.ActiveModel; string secondId = store.Active.Id;
        Check(secondChat != first && active == secondChat && firstClient.Running, "Creating a new chat must not interrupt the first one.");
        await PumpHub(hub, () => secondChat.IsConnected && secondChat.Models.Length == 2);
        var secondClient = AiCodexClient.Current;
        Check(firstClient != secondClient && firstClient.ThreadId != secondClient.ThreadId, "Each chat must own a separate Codex thread.");
        Check(!secondChat.SetGeneratedBox(new AiBounds(10, 10, 30, 30, 30, 40), true),
            "Boxes overlapping on the ground must conflict even at different heights.");
        Check(secondChat.SetGeneratedBox(new AiBounds(30, 0, 0, 50, 20, 20), true), "Second chat must acquire a separate Box.");
        secondChat.ChatRemark = "南侧"; secondChat.SaveChatRemark(); secondChat.Message = "做南侧"; secondChat.Send();
        await PumpHub(hub, () => secondClient.Running && !secondChat.Message.Any());
        Check(firstClient.Running && secondClient.Running, "Both Codex turns must run at the same time.");
        hub.SelectedChat = 0; first.Message = "北侧草稿"; hub.SelectedChat = 1; secondChat.Message = "南侧草稿";
        hub.SelectedChat = 0;
        Check(hub.Message == "北侧草稿" && hub.ChatRemark == "北侧" && firstClient.Running && secondClient.Running,
            "Switching tabs must preserve each draft and running turn.");
        hub.SelectedChat = 1;
        Check(hub.Message == "南侧草稿" && hub.ChatRemark == "南侧" && hub.ChatTitles.SequenceEqual(new[] { "北侧", "南侧" }),
            "Chat titles and unsent input must not leak between sessions.");
        string pasted = Path.Combine(multiRoot, "clipboard.png");
        File.WriteAllBytes(pasted, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a9xQAAAAASUVORK5CYII="));
        using (var pasteStarted = new ManualResetEventSlim())
        using (var finishPaste = new ManualResetEventSlim())
        {
            AiClipboardImage.Candidate = true;
            AiClipboardImage.Reader = (directory, sequence) => { pasteStarted.Set(); finishPaste.Wait(); return pasted; };
            hub.SelectedChat = 0; hub.PasteImage();
            Check(pasteStarted.Wait(TimeSpan.FromSeconds(5)) && first.ActionButtonText == "发送", "A pending image paste must offer send, not pause.");
            int previousInterrupts = firstClient.Interrupts; first.ActivateAction();
            Check(firstClient.Interrupts == previousInterrupts && first.Status.Contains("图片正在读取"),
                "Clicking while the image is loading must preserve the draft and not pause the running task.");
            hub.SelectedChat = 1; finishPaste.Set();
            await PumpHub(hub, () => first.ImagePath == pasted);
            Check(secondChat.ImagePath == "" && hub.ImagePath == "", "A paste must stay with the chat where it was initiated.");
            hub.SelectedChat = 0; Check(hub.ImagePath == pasted && hub.Message == "北侧草稿", "Returning to the first chat must retain both its draft and pasted image.");
            first.ImagePath = ""; hub.SelectedChat = 1;
            AiClipboardImage.Candidate = false; AiClipboardImage.Reader = null;
        }
        using (var recorder = new AiDockModel(() => "multi|1", () => "multi", (name, args, ticket) => new JObject { ["ok"] = true },
            new AiEditPolicy(), multiRoot, () => { }, () => { }, () => Task.FromResult(new AiCapture()), LoadSkill))
        {
            string folderA = Path.Combine(multiRoot, "record-a"), folderB = Path.Combine(multiRoot, "record-b");
            Directory.CreateDirectory(folderA); Directory.CreateDirectory(folderB); recorder.SetObservationDirectory(folderA);
            first.SharedRecorder = secondChat.SharedRecorder = () => recorder;
            first.ObservationOperation = (op, status, detail) => recorder.Observation?.Add("ai_operation", new JObject { ["chatId"] = firstId, ["operation"] = op });
            secondChat.ObservationOperation = (op, status, detail) => recorder.Observation?.Add("ai_operation", new JObject { ["chatId"] = secondId, ["operation"] = op });
            recorder.ToggleRecording(); var recording = recorder.Observation;
            string firstOperation = first.BeginOperation("raise_terrain", "first"); first.EndOperation(firstOperation, "raise_terrain", "applied", "first");
            string secondOperation = secondChat.BeginOperation("raise_terrain", "second"); secondChat.EndOperation(secondOperation, "raise_terrain", "applied", "second");
            recorder.ToggleRecording(); await recording.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            var events = File.ReadAllLines(Path.Combine(recording.DirectoryPath, "events.jsonl")).Select(JObject.Parse)
                .Where(value => (string)value["kind"] == "ai_operation").Select(value => (string)value["detail"]["chatId"]).ToArray();
            Check(events.SequenceEqual(new[] { firstId, secondId }), "Independent recording must identify which chat performed each operation.");
            recorder.SetObservationDirectory(folderB);
            Check(first.ObservationDirectory == folderB && secondChat.ObservationDirectory == folderB,
                "All chats must use the current independent recording folder after it changes.");
            first.SharedRecorder = secondChat.SharedRecorder = null;
            first.ObservationOperation = secondChat.ObservationOperation = null;
        }
        var queue = typeof(AiDockModel).GetMethod("QueueTool", BindingFlags.Instance | BindingFlags.NonPublic);
        Task<JObject> Edit(AiDockModel target, double x) => (Task<JObject>)queue.Invoke(target,
            new object[] { "forgelink_raise_terrain", new JObject { ["x"] = x, ["y"] = 10 } });
        var firstEdit = Edit(first, 10); var secondEdit = Edit(secondChat, 40);
        userDragging = true; hub.Tick((_, action) => action());
        Check(mutations.Count == 0 && !firstEdit.IsCompleted && !secondEdit.IsCompleted, "User dragging must delay both assistants.");
        userDragging = false; hub.Tick((_, action) => action());
        Check(mutations.SequenceEqual(new[] { firstId }) && firstEdit.IsCompleted && !secondEdit.IsCompleted,
            "Only one assistant may apply a mutation per editor frame.");
        hub.Tick((_, action) => action());
        Check(mutations.SequenceEqual(new[] { firstId, secondId }) && secondEdit.IsCompleted && (bool)secondEdit.Result["success"],
            "The next assistant must receive the next frame fairly.");
        var crossed = Edit(secondChat, 10); hub.Tick((_, action) => action());
        Check(!(bool)crossed.Result["success"] && mutations.Count == 2, "One chat must never write into the other chat's Box.");
        first.Pause(); await PumpHub(hub, () => firstClient.Interrupts > 0);
        Check(policies[firstId].Paused && !policies[secondId].Paused && secondClient.Running,
            "Pausing one chat must leave the other chat running.");
        var stale = Edit(secondChat, 40); hub.PauseAll(); hub.Tick((_, action) => action());
        Check(policies.Values.All(value => value.Paused) && stale.IsCompleted && !(bool)stale.Result["success"] && mutations.Count == 2,
            "Pause all must invalidate pending edits for every chat.");
        firstClient.Complete(); secondClient.Complete(); await PumpHub(hub, () => !first.Working && !secondChat.Working);
        secondChat.Message = "再做一次"; secondChat.Send(); await PumpHub(hub, () => secondClient.Running);
        int interruptsBeforeConflict = secondClient.Interrupts;
        secondChat.BoxMin = "5,5,0"; secondChat.BoxMax = "15,15,10"; secondChat.SetBox();
        await PumpHub(hub, () => secondClient.Interrupts > interruptsBeforeConflict);
        Check(policies[secondId].Paused && secondChat.Status.Contains("重叠"),
            "A conflicting range entered by any path must interrupt the affected running chat.");
        secondClient.Complete(); await PumpHub(hub, () => !secondChat.Working);
        var metadata = Directory.GetFiles(Path.Combine(multiRoot, "chats"), "chat.json", SearchOption.AllDirectories)
            .Select(path => JObject.Parse(File.ReadAllText(path))).ToArray();
        Check(metadata.Length == 2 && metadata.Select(value => (string)value["CodexThreadId"]).Distinct().Count() == 2,
            "Independent Codex context identifiers must remain persisted separately.");
    }
    var asyncReadPolicy = new AiEditPolicy();
    asyncReadPolicy.SetBox("read|1", new AiBounds(0, 0, 0, 20, 20, 20));
    Check(asyncReadPolicy.Resume("read|1"), "The asynchronous read test needs an active Box.");
    var pendingRead = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
    var pendingCapture = new TaskCompletionSource<AiCapture[]>(TaskCreationOptions.RunContinuationsAsynchronously);
    using (var reading = new AiDockModel(() => "read|1", () => "read", (name, args, ticket) => new JObject { ["ok"] = true },
        asyncReadPolicy, Path.Combine(root, "async-read"), () => { }, () => { }, () => Task.FromResult(new AiCapture()), LoadSkill,
        captureBox: args => pendingCapture.Task, readObjects: (name, args) => pendingRead.Task))
    {
        var queueRead = typeof(AiDockModel).GetMethod("QueueTool", BindingFlags.Instance | BindingFlags.NonPublic);
        var delayed = (Task<JObject>)queueRead.Invoke(reading, new object[] { "forgelink_inspect_box", new JObject() });
        var status = (Task<JObject>)queueRead.Invoke(reading, new object[] { "forgelink_scene_status", new JObject() });
        reading.Tick();
        Check(status.IsCompleted && (bool)status.Result["success"] && !delayed.IsCompleted,
            "A long scene read must not prevent another UI request from completing.");
        asyncReadPolicy.SetBox("read|1", new AiBounds(40, 0, 0, 60, 20, 20));
        pendingRead.SetResult(new JObject { ["ok"] = true, ["objects"] = new JArray(new JObject { ["position"] = new JArray(5, 5, 5) }) });
        await Pump(reading, () => delayed.IsCompleted);
        Check(!(bool)delayed.Result["success"] && !delayed.Result.ToString().Contains("position"),
            "A completed read from an old Box must be discarded if the Box changed before delivery.");
        Check(asyncReadPolicy.Resume("read|1"), "The replacement Box must be active for the capture test.");
        var delayedCapture = (Task<JObject>)queueRead.Invoke(reading, new object[] { "forgelink_capture_box", new JObject() });
        reading.Tick();
        asyncReadPolicy.SetBox("read|1", new AiBounds(70, 0, 0, 90, 20, 20));
        pendingCapture.SetResult(new[] { new AiCapture { Path = "old-box.png", Preview = new byte[] { 1 } } });
        await Pump(reading, () => delayedCapture.IsCompleted);
        Check(!(bool)delayedCapture.Result["success"] && !delayedCapture.Result.ToString().Contains("data:image/"),
            "Images captured for an old Box must not be delivered after the Box changes.");
    }
    var schedulingPolicy = new AiEditPolicy();
    schedulingPolicy.SetBox("schedule|1", new AiBounds(0, 0, 0, 20, 20, 20));
    Check(schedulingPolicy.Resume("schedule|1"), "The scheduling test must start with an approved box.");
    bool dragging = true; int appliedEdits = 0;
    using (var scheduled = new AiDockModel(() => "schedule|1", () => "schedule", (name, args, ticket) => {
        if (name == "forgelink_scene_status") return new JObject { ["ok"] = true };
        if (schedulingPolicy.Paused || ticket.Generation != schedulingPolicy.Ticket().Generation)
            return new JObject { ["ok"] = false, ["error"] = "paused or stale" };
        appliedEdits++; return new JObject { ["ok"] = true };
    }, schedulingPolicy, Path.Combine(root, "scheduling"), () => { }, () => { }, () => Task.FromResult(new AiCapture()), LoadSkill,
        null, () => dragging))
    {
        var queue = typeof(AiDockModel).GetMethod("QueueTool", BindingFlags.Instance | BindingFlags.NonPublic);
        Task<JObject> Invoke(string name) => (Task<JObject>)queue.Invoke(scheduled, new object[] { name, new JObject() });
        var firstEdit = Invoke("forgelink_raise_terrain");
        var secondEdit = Invoke("forgelink_smooth_terrain");
        var thirdEdit = Invoke("forgelink_flatten_terrain");
        var read = Invoke("forgelink_scene_status");
        scheduled.Tick();
        Check(read.IsCompleted && !firstEdit.IsCompleted && appliedEdits == 0 && scheduled.Status.Contains("操作结束"),
            "Read-only tools and chat must stay responsive while a user's mouse edit delays mutations.");
        dragging = false; scheduled.Tick();
        Check(firstEdit.IsCompleted && (bool)firstEdit.Result["success"] && !secondEdit.IsCompleted && appliedEdits == 1,
            "At most one queued scene edit may execute before the editor receives another tick.");
        scheduled.Pause(); scheduled.Tick();
        Check(secondEdit.IsCompleted && !(bool)secondEdit.Result["success"] && !thirdEdit.IsCompleted && appliedEdits == 1,
            "A pause must invalidate remaining queued edits before they can mutate the scene.");
        var unfinishedRead = Invoke("forgelink_scene_status");
        scheduled.Dispose();
        Check(thirdEdit.IsCompleted && !(bool)thirdEdit.Result["success"] && unfinishedRead.IsCompleted && !(bool)unfinishedRead.Result["success"],
            "Closing the dock must settle queued edits and reads without applying them.");
    }
    using (var saturated = new AiDockModel(() => "schedule|1", () => "schedule", (name, args, ticket) => new JObject { ["ok"] = true },
        schedulingPolicy, Path.Combine(root, "queue-limit"), () => { }, () => { }, () => Task.FromResult(new AiCapture()), LoadSkill))
    {
        var queue = typeof(AiDockModel).GetMethod("QueueTool", BindingFlags.Instance | BindingFlags.NonPublic);
        var queued = Enumerable.Range(0, 65).Select(_ => (Task<JObject>)queue.Invoke(saturated,
            new object[] { "forgelink_raise_terrain", new JObject() })).ToArray();
        Check(!queued[63].IsCompleted && queued[64].IsCompleted && !(bool)queued[64].Result["success"],
            "A bounded pending-edit queue must reject an excessive burst instead of growing indefinitely.");
        saturated.Dispose();
        Check(queued.All(task => task.IsCompleted), "Closing a saturated queue must settle every waiting tool call.");
    }
    using (var closing = new AiDockModel(() => "schedule|1", () => "schedule", (name, args, ticket) => {
        throw new Exception("A closed dock must not execute queued work.");
    }, schedulingPolicy, Path.Combine(root, "queue-close-race"), () => { }, () => { }, () => Task.FromResult(new AiCapture()), LoadSkill))
    {
        var queue = typeof(AiDockModel).GetMethod("QueueTool", BindingFlags.Instance | BindingFlags.NonPublic);
        var calls = new System.Collections.Concurrent.ConcurrentBag<Task<JObject>>();
        var producer = Task.Run(() => Parallel.For(0, 200, i => calls.Add((Task<JObject>)queue.Invoke(closing,
            new object[] { i % 2 == 0 ? "forgelink_raise_terrain" : "forgelink_scene_status", new JObject() }))));
        await Task.Delay(1); closing.Dispose(); await producer;
        await Task.WhenAll(calls).WaitAsync(TimeSpan.FromSeconds(5));
        Check(calls.Count == 200 && calls.All(task => !(bool)task.Result["success"]),
            "Tool calls racing with dock closure must finish with failure and never mutate the scene.");
    }
    string sceneFile = Path.Combine(root, "saved-scene.xscene");
    File.WriteAllText(sceneFile, "<scene><terrain><layers><layer name='Base'><summer is_enabled='true' physics_material='grass' smooth_blend_amount='0.500' scale='3.000, 3.000'>" +
        "<textures><texture type='diffusemap' name='ground_grass_c_d'/></textures>" +
        "<layer_flags><flag name='use_transparency_of_diffuse_alpha' value='false'/></layer_flags>" +
        "<meshes><mesh name='flora_grass_a_non_shadow' density='50' seed_index='2' colony_radius='3.500' " +
        "size_min='0.650, 0.650, 0.650' size_max='1.150, 1.150, 1.150'/></meshes></summer></layer>" +
        "<layer name='rock'><summer physics_material='stone'><textures><texture type='diffusemap' name='rock_cliff_b_d'/>" +
        "</textures><meshes/></summer></layer></layers></terrain></scene>");
    var savedLayers = AiSavedTerrainMetadata.Read(sceneFile, new[] { "Base", "rock" });
    Check((bool)savedLayers["available"] && (string)savedLayers["layers"][0]["seasons"]["summer"]["textures"]["diffusemap"] == "ground_grass_c_d" &&
        (string)savedLayers["layers"][0]["seasons"]["summer"]["flora"][0]["name"] == "flora_grass_a_non_shadow" &&
        (string)savedLayers["layers"][0]["seasons"]["summer"]["flora"][0]["savedAttributes"]["seed_index"] == "2" &&
        (string)savedLayers["layers"][0]["seasons"]["summer"]["flora"][0]["savedAttributes"]["colony_radius"] == "3.500" &&
        (string)savedLayers["layers"][0]["seasons"]["summer"]["flora"][0]["savedAttributes"]["size_max"] == "1.150, 1.150, 1.150" &&
        (string)savedLayers["layers"][0]["seasons"]["summer"]["savedAttributes"]["smooth_blend_amount"] == "0.500" &&
        (string)savedLayers["layers"][0]["seasons"]["summer"]["flags"]["use_transparency_of_diffuse_alpha"] == "false" &&
        savedLayers["layers"][0]["seasons"]["summer"]["savedAttributes"]["height_blend_scale"] == null &&
        ((string)savedLayers["note"]).Contains("未保存"), "Saved material hints must identify textures and flora while warning that live edits may differ.");
    Check(!(bool)AiSavedTerrainMetadata.Read(sceneFile, new[] { "Base", "different" })["available"],
        "Saved material hints must be withheld when their layer order does not match the live scene.");
    string largeScene = Path.Combine(root, "large-saved-scene.xscene");
    File.WriteAllText(largeScene, "<scene><terrain><layers><layer name='Base'><summer " +
        string.Join(" ", Enumerable.Range(0, 49).Select(i => "attr" + i + "='v'")) + ">" +
        "<textures>" + string.Join("", Enumerable.Range(0, 33).Select(i => "<texture type='t" + i + "' name='n'/>")) + "</textures>" +
        "<layer_flags>" + string.Join("", Enumerable.Range(0, 33).Select(i => "<flag name='f" + i + "' value='true'/>")) + "</layer_flags>" +
        "<meshes>" + string.Join("", Enumerable.Range(0, 33).Select(i => "<mesh name='grass_" + i + "'/>")) + "</meshes>" +
        "</summer></layer></layers></terrain></scene>");
    var limited = AiSavedTerrainMetadata.Read(largeScene, new[] { "Base" })["layers"][0]["seasons"]["summer"];
    Check((bool)limited["attributesTruncated"] && (bool)limited["texturesTruncated"] && (bool)limited["flagsTruncated"] &&
        (bool)limited["floraTruncated"] && ((JArray)limited["flora"]).Count == 32,
        "Large saved definitions must report truncation instead of silently claiming complete coverage.");
    string referenceScene = Environment.GetEnvironmentVariable("FORGELINK_REFERENCE_SCENE");
    if (!string.IsNullOrEmpty(referenceScene))
    {
        var referenceDocument = new System.Xml.XmlDocument { XmlResolver = null };
        using (var reader = System.Xml.XmlReader.Create(referenceScene, new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null }))
            referenceDocument.Load(reader);
        string[] referenceNames = referenceDocument.SelectNodes("/scene/terrain/layers/layer").OfType<System.Xml.XmlElement>().Select(value => value.GetAttribute("name")).ToArray();
        var referenceLayers = AiSavedTerrainMetadata.Read(referenceScene, referenceNames);
        var grass = ((JArray)referenceLayers["layers"]).Single(value => (string)value["name"] == "flora_grass")["seasons"]["summer"]["flora"]
            .First(value => (string)value["name"] == "flora_grass_b_non_shadow");
        Check((bool)referenceLayers["available"] && (string)grass["density"] == "31.000" &&
            (string)grass["savedAttributes"]["seed_index"] == "0" &&
            (string)grass["savedAttributes"]["size_min"] == "0.650, 0.650, 0.650",
            "The original village's saved flora density, seed and size must be exposed exactly as written.");
    }
    string floraTrialScene = Environment.GetEnvironmentVariable("FORGELINK_FLORA_TRIAL_SCENE");
    if (!string.IsNullOrEmpty(floraTrialScene))
    {
        var trial = AiSavedTerrainMetadata.Read(floraTrialScene, new[] { "desert_a", "forgelink_scatter_guard", "rock_cliff" });
        Check((bool)trial["available"], "The isolated saved trial scene must be readable without starting the editor.");
        var trialLayer = trial["layers"].Single(value => (string)value["name"] == "rock_cliff");
        foreach (string season in new[] { "summer", "fall", "winter", "spring" })
        {
            var kinds = ((JArray)trialLayer["seasons"][season]["flora"]).ToArray();
            Check(kinds.Length == 2 && (string)kinds[0]["name"] == "flora_grass_a_non_shadow" && (string)kinds[0]["density"] == "55.000" &&
                (string)kinds[0]["savedAttributes"]["seed_index"] == "1" && (string)kinds[1]["name"] == "flora_green__mix" &&
                (string)kinds[1]["density"] == "30.000" && (string)kinds[1]["savedAttributes"]["size_max"] == "1.200, 1.200, 1.200",
                "Both species and their saved parameters must remain distinguishable in all four seasons of the isolated trial.");
        }
    }
    string unsafeScene = Path.Combine(root, "unsafe-scene.xscene");
    File.WriteAllText(unsafeScene, "<!DOCTYPE scene [<!ENTITY x SYSTEM 'file:///not-allowed'>]><scene>&x;</scene>");
    bool rejectedUnsafeXml = false;
    try { AiSavedTerrainMetadata.Read(unsafeScene, new[] { "Base" }); } catch (System.Xml.XmlException) { rejectedUnsafeXml = true; }
    Check(rejectedUnsafeXml, "Saved scene metadata must not expand external XML entities.");
    string metadataScene = "metadata|1";
    using (var metadataModel = new AiDockModel(() => metadataScene, () => "metadata", (name, args, ticket) =>
        new JObject { ["ok"] = true, ["layers"] = new JArray(new JObject { ["name"] = "Base" }, new JObject { ["name"] = "rock" }) },
        new AiEditPolicy(), Path.Combine(root, "metadata"), () => { }, () => { }, () => Task.FromResult(new AiCapture()),
        LoadSkill, null, null, () => sceneFile))
    {
        var queue = typeof(AiDockModel).GetMethod("QueueTool", BindingFlags.Instance | BindingFlags.NonPublic);
        var info = (Task<JObject>)queue.Invoke(metadataModel, new object[] { "forgelink_terrain_info", new JObject() });
        await Pump(metadataModel, () => info.IsCompleted);
        var terrainPayload = JObject.Parse((string)info.Result["contentItems"][0]["text"]);
        Check((bool)terrainPayload["savedDefinitions"]["available"] && (string)terrainPayload["layers"][0]["name"] == "Base",
            "Terrain information must combine live layer names with clearly labelled saved definitions.");
    }
    using (var changingScene = new AiDockModel(() => metadataScene, () => "metadata", (name, args, ticket) =>
        new JObject { ["ok"] = true, ["layers"] = new JArray(new JObject { ["name"] = "Base" }, new JObject { ["name"] = "rock" }) },
        new AiEditPolicy(), Path.Combine(root, "metadata-change"), () => { }, () => { }, () => Task.FromResult(new AiCapture()),
        LoadSkill, null, null, () => { metadataScene = "another|2"; return sceneFile; }))
    {
        var queue = typeof(AiDockModel).GetMethod("QueueTool", BindingFlags.Instance | BindingFlags.NonPublic);
        var info = (Task<JObject>)queue.Invoke(changingScene, new object[] { "forgelink_terrain_info", new JObject() });
        await Pump(changingScene, () => info.IsCompleted);
        Check(!(bool)info.Result["success"], "Changing scenes during metadata lookup must invalidate the result.");
    }
    var policy = new AiEditPolicy();
    var autoPolicy = new AiEditPolicy();
    using (var autoStart = new AiDockModel(() => "auto-start|1", () => "auto-start", (name, args, ticket) => new JObject { ["ok"] = true },
        autoPolicy, Path.Combine(root, "auto-start"), () => { }, () => { }, () => Task.FromResult(new AiCapture()), LoadSkill))
    {
        Check(autoStart.Scene.Contains("Box：未生效") && autoStart.SetGeneratedBox(new AiBounds(0, 0, 0, 20, 20, 20), true) &&
            autoStart.Scene.Contains("Box：已生效"), "The selected chat must show whether its generated Box has taken effect.");
        autoStart.Connect(); await Pump(autoStart, () => autoStart.IsConnected);
        var autoStartClient = AiCodexClient.Current;
        Check(autoStart.ActionButtonText == "发送" && autoPolicy.Paused, "An idle new box starts paused with a send button.");
        autoStart.Message = "在范围内制作"; autoStart.ActivateAction();
        await Pump(autoStart, () => autoStartClient.Running && autoStart.ActionButtonText == "暂停");
        Check(!autoPolicy.Paused, "Sending a new task must automatically start edits in the valid box.");
        string firstEvents = Directory.GetFiles(Path.Combine(root, "auto-start", "chats"), "events.jsonl", SearchOption.AllDirectories).Single();
        string firstJournal = File.ReadAllText(firstEvents);
        Check(firstJournal.Contains("\"status\":\"box\"") && firstJournal.Contains("\"status\":\"resumed\""),
            "A Box generated before the first message must be recorded and automatically enabled when the task starts.");
        autoStart.Message = "改成石头";
        Check(autoStart.ActionButtonText == "发送", "A typed follow-up must remain sendable during a running task.");
        autoStart.ActivateAction(); await Pump(autoStart, () => autoStartClient.LastText == "改成石头");
        await Pump(autoStart, () => autoStart.ActionButtonText == "暂停");
        autoStart.ActivateAction();
        await Pump(autoStart, () => autoStartClient.Interrupts > 0);
        Check(autoPolicy.Paused && autoStartClient.Interrupts > 0, "The running task's action button must stop later editing.");
        autoStart.Message = "继续制作"; autoStart.ActivateAction();
        Check(autoStart.Message == "继续制作" && autoStartClient.LastText == "改成石头" && autoStart.Status.Contains("正在停止"),
            "A new request entered while interruption is pending must be preserved rather than sent to the stopped task.");
        autoStartClient.Complete(); autoStart.Tick();
        autoStart.ActivateAction();
        await Pump(autoStart, () => autoStartClient.Running && autoStartClient.LastText == "继续制作");
        Check(!autoPolicy.Paused, "A new user message after stopping must restart editing without a separate resume click.");
        autoStartClient.Complete(); autoStart.Tick();
        autoStart.Message = "调整范围前的任务"; autoStart.ActivateAction();
        await Pump(autoStart, () => autoStartClient.Running && autoStart.ActionButtonText == "暂停");
        Check(autoStart.SetGeneratedBox(new AiBounds(0, 0, 0, 15, 15, 15), false), "The resized box must be applied.");
        autoStart.Message = "按新范围制作"; autoStart.ActivateAction();
        Check(autoStart.Message == "按新范围制作" && autoStartClient.LastText == "调整范围前的任务" && autoStart.Status.Contains("正在停止"),
            "A new task must not be steered into a turn interrupted by changing the box.");
        autoStartClient.Complete(); autoStart.Tick(); autoStart.ActivateAction();
        await Pump(autoStart, () => autoStartClient.Running && autoStartClient.LastText == "按新范围制作");
        Check(!autoPolicy.Paused, "Sending after the previous turn stops must enable the new box.");
        autoStartClient.Complete(); autoStart.Tick();
        autoStart.Message = "测试调整范围时的问题"; autoStart.ActivateAction();
        await Pump(autoStart, () => autoStartClient.Running && autoStart.ActionButtonText == "暂停");
        var autoQueue = typeof(AiDockModel).GetMethod("QueueTool", BindingFlags.Instance | BindingFlags.NonPublic);
        var waiting = (Task<JObject>)autoQueue.Invoke(autoStart, new object[] { "forgelink_ask_user", new JObject { ["question"] = "选择哪种石头？" } });
        await Pump(autoStart, () => autoStart.Conversation.Contains("选择哪种石头？"));
        Check(autoPolicy.Paused && !waiting.IsCompleted, "A question must pause editing while the turn remains active.");
        Check(autoStart.SetGeneratedBox(new AiBounds(0, 0, 0, 12, 12, 12), false), "The question's box must be adjustable.");
        Check(waiting.IsCompleted && !(bool)waiting.Result["success"], "Changing the box must cancel a pending question from the old task.");
        autoStart.Message = "按新范围继续"; autoStart.ActivateAction();
        Check(autoStart.Message == "按新范围继续" && autoStart.Status.Contains("正在停止"), "The new task must wait for interruption to finish.");
        autoStartClient.Complete(); autoStart.Tick(); autoStart.ActivateAction();
        await Pump(autoStart, () => autoStartClient.Running && autoStartClient.LastText == "按新范围继续");
        Check(!autoPolicy.Paused, "The next message must restart editing in the changed box without a resume button.");
        autoStartClient.Complete(); autoStart.Tick();
    }
    {
        var regions = new AiRegionCoordinator();
        var occupied = new AiEditPolicy(regions, "other"); occupied.SetBox("missing-box|1", new AiBounds(0, 0, 0, 20, 20, 20));
        var missingPolicy = new AiEditPolicy(regions, "this-chat"); bool rangeReady = false;
        using var missing = new AiDockModel(() => "missing-box|1", () => "missing-box", (name, args, ticket) => new JObject { ["ok"] = true },
            missingPolicy, Path.Combine(root, "missing-box"), () => { }, () => { }, () => Task.FromResult(new AiCapture()), LoadSkill,
            null, null, null, () => rangeReady);
        missing.Connect(); await Pump(missing, () => missing.IsConnected);
        var missingClient = AiCodexClient.Current;
        missing.Message = "在这片区域放置物品"; missing.Send(); await Pump(missing, () => missingClient.Running);
        var queue = typeof(AiDockModel).GetMethod("QueueTool", BindingFlags.Instance | BindingFlags.NonPublic);
        var ask = (Task<JObject>)queue.Invoke(missing, new object[] { "forgelink_ask_user", new JObject { ["question"] = "请设置 Box" } });
        await Pump(missing, () => missing.Status.Contains("等待你的回答"));
        Check(missing.BeginBoxPlacement() && !ask.IsCompleted && missingClient.Interrupts == 0,
            "Beginning the first Box while a question is open must preserve the task and question.");
        missing.Message = "已经放好"; missing.Send();
        Check(!ask.IsCompleted && missing.Message == "已经放好" && missing.Status.Contains("完成 Box"),
            "An answer must remain in the input while initial Box placement is incomplete.");
        Check(!missing.SetGeneratedBox(new AiBounds(10, 0, 0, 30, 20, 20), true) && !ask.IsCompleted && missingPolicy.Paused,
            "An overlapping Box must be rejected without ending the question or enabling editing.");
        Check(missing.BeginBoxPlacement() && missing.SetGeneratedBox(new AiBounds(30, 0, 0, 50, 20, 20), true),
            "A non-overlapping Box must still be accepted after a failed placement.");
        Check(!missing.SetGeneratedBox(new AiBounds(10, 0, 0, 30, 20, 20), false),
            "Resizing the pending Box into another chat's range must be rejected.");
        missing.InvalidateGeneratedBox();
        Check(!missingPolicy.HasBox && missing.Scene.Contains("Box：未生效") && !ask.IsCompleted,
            "An invalid moved Box must be shown as inactive while the original question remains available.");
        Check(missing.SetGeneratedBox(new AiBounds(30, 0, 0, 55, 20, 20), false) && !ask.IsCompleted && missingPolicy.Paused,
            "The user must be able to resize the initial Box while the same question waits.");
        rangeReady = true; missing.Send(); await Pump(missing, () => ask.IsCompleted);
        var answer = JObject.Parse((string)ask.Result["contentItems"][0]["text"]);
        Check((bool)ask.Result["success"] && (bool)answer["editing_resumed"] && !missingPolicy.Paused && missingClient.Interrupts == 0,
            "Answering after a valid initial Box must enable only that chat's new range without a separate resume button.");
        missingClient.Complete(); missing.Tick();
        missingPolicy.Clear(); rangeReady = true; missing.Message = "继续制作"; missing.Send();
        await Pump(missing, () => missingClient.Running);
        var askAgain = (Task<JObject>)queue.Invoke(missing, new object[] { "forgelink_ask_user", new JObject { ["question"] = "再次设置 Box" } });
        await Pump(missing, () => missing.Status.Contains("等待你的回答"));
        Check(missing.BeginBoxPlacement() && missing.SetGeneratedBox(new AiBounds(30, 0, 0, 50, 20, 20), true),
            "A second task may request its own initial Box.");
        missing.Pause();
        Check(askAgain.IsCompleted && !(bool)askAgain.Result["success"] && missingPolicy.Paused,
            "An explicit stop must cancel the question and must never resume editing automatically.");
        missingClient.Complete(); missing.Tick();
    }
    var wholePolicy = new AiEditPolicy();
    AiBounds wholeBounds = new AiBounds(0, 0, -1000000, 100, 100, 1000000);
    int wholeEdits = 0, clearedBoxes = 0;
    using (var whole = new AiDockModel(() => "whole|1", () => "whole", (name, args, ticket) => {
        if (wholePolicy.Paused || !wholePolicy.IsWholeTerrain || ticket.Generation != wholePolicy.Ticket().Generation)
            return new JObject { ["ok"] = false, ["error"] = "not authorized" };
        wholeEdits++; return new JObject { ["ok"] = true };
    }, wholePolicy, Path.Combine(root, "whole-terrain"), () => { }, () => { }, () => Task.FromResult(new AiCapture()), LoadSkill,
        null, null, null, null, null, () => wholeBounds, () => clearedBoxes++))
    {
        whole.Connect(); await Pump(whole, () => whole.IsConnected);
        var wholeClient = AiCodexClient.Current;
        var queue = typeof(AiDockModel).GetMethod("QueueTool", BindingFlags.Instance | BindingFlags.NonPublic);
        Task<JObject> InvokeWhole(string name) => (Task<JObject>)queue.Invoke(whole, new object[] { name, new JObject() });
        whole.Message = "制作整块地形"; whole.Send();
        await Pump(whole, () => wholeClient.Running && whole.ActionButtonText == "暂停");
        var request = InvokeWhole("forgelink_request_whole_terrain");
        await Pump(whole, () => whole.Status.Contains("等待你的回答"));
        Check(!request.IsCompleted && wholePolicy.Paused && !wholePolicy.HasBox && wholeEdits == 0,
            "A whole-terrain request must wait in chat without authorizing edits.");
        whole.Message = "取消"; whole.Send(); await Pump(whole, () => request.IsCompleted);
        Check(!wholePolicy.HasBox && wholePolicy.Paused && request.Result.ToString().Contains("whole_terrain_approved"),
            "Declining the separate question must leave the whole terrain unauthorized.");
        var repeated = InvokeWhole("forgelink_request_whole_terrain"); await Pump(whole, () => repeated.IsCompleted);
        Check(!(bool)repeated.Result["success"] && !wholePolicy.HasBox, "A declined task must not repeatedly prompt or gain scope.");
        wholeClient.Complete(); whole.Tick();

        whole.Message = "再次制作地形"; whole.Send(); await Pump(whole, () => wholeClient.Running && whole.ActionButtonText == "暂停");
        var blockedEdit = InvokeWhole("forgelink_raise_terrain");
        await Pump(whole, () => whole.Status.Contains("等待你的回答"));
        Check(!blockedEdit.IsCompleted && wholeEdits == 0 && !wholePolicy.HasBox, "An edit that skipped the authorization tool must still ask before executing.");
        whole.Message = "确认"; whole.Send(); await Pump(whole, () => blockedEdit.IsCompleted);
        Check(!(bool)blockedEdit.Result["success"] && blockedEdit.Result.ToString().Contains("尚未执行") && wholeEdits == 0 &&
            wholePolicy.IsWholeTerrain && !wholePolicy.Paused, "Confirmation must authorize only the scope; the interrupted edit must not pretend it ran.");
        var approvedEdit = InvokeWhole("forgelink_raise_terrain"); await Pump(whole, () => approvedEdit.IsCompleted);
        Check((bool)approvedEdit.Result["success"] && wholeEdits == 1, "A newly requested edit may run after explicit authorization.");
        wholeClient.Complete(); whole.Tick();

        whole.Message = "另一个任务"; whole.Send(); await Pump(whole, () => wholeClient.Running && whole.ActionButtonText == "暂停");
        Check(!wholePolicy.HasBox && wholePolicy.Paused, "Whole-terrain authorization must not carry into another task.");
        var changed = InvokeWhole("forgelink_request_whole_terrain"); await Pump(whole, () => whole.Status.Contains("等待你的回答"));
        wholeBounds = new AiBounds(0, 0, -1000000, 200, 100, 1000000);
        whole.Message = "确认"; whole.Send(); await Pump(whole, () => changed.IsCompleted);
        Check(!wholePolicy.HasBox && wholePolicy.Paused, "A changed terrain extent must invalidate an outstanding confirmation.");
        wholeClient.Complete(); whole.Tick();
        wholePolicy.SetBox("whole|1", new AiBounds(0, 0, 0, 20, 20, 20));
        whole.ClearBox();
        Check(clearedBoxes == 1 && !wholePolicy.HasBox, "The clear Box action must discard the selection and leave editing paused.");
    }
    var pendingPolicy = new AiEditPolicy(); pendingPolicy.SetBox("pending|1", new AiBounds(0, 0, 0, 20, 20, 20));
    using (var pendingStart = new AiDockModel(() => "pending|1", () => "pending", (name, args, ticket) => new JObject { ["ok"] = true },
        pendingPolicy, Path.Combine(root, "pending-start"), () => { }, () => { }, () => Task.FromResult(new AiCapture()), LoadSkill))
    {
        pendingStart.Connect(); await Pump(pendingStart, () => pendingStart.IsConnected);
        var pendingClient = AiCodexClient.Current;
        var store = typeof(AiDockModel).GetProperty("Store", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(pendingStart);
        var gate = typeof(AiChatStore).GetField("gate", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(store);
        using var acquired = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var blocker = Task.Run(() => { lock (gate) { acquired.Set(); release.Wait(); } });
        Check(acquired.Wait(TimeSpan.FromSeconds(5)), "The submission test must hold the chat store.");
        pendingStart.Message = "提交过程中暂停"; pendingStart.ActivateAction();
        Check(pendingStart.ActionButtonText == "暂停", "A task being submitted must offer stop immediately.");
        pendingStart.Message = "新的补充";
        Check(pendingStart.ActionButtonText == "发送", "A typed follow-up must switch the action button to send even during submission.");
        pendingStart.ActivateAction();
        Check(pendingStart.Message == "新的补充" && pendingStart.Status.Contains("正在提交") && !pendingPolicy.Paused,
            "Sending while the first message is submitting must preserve the draft and must not stop the task.");
        pendingStart.Message = ""; pendingStart.ImagePath = "reference.png";
        Check(pendingStart.ActionButtonText == "发送", "An attached image must also expose send during submission.");
        pendingStart.ImagePath = "";
        Check(pendingStart.ActionButtonText == "暂停", "Clearing the draft during submission must restore the pause action.");
        pendingStart.ActivateAction(); release.Set(); await blocker;
        await Pump(pendingStart, () => pendingStart.ActionButtonText == "发送");
        Check(pendingClient.LastText == null && pendingPolicy.Paused && pendingStart.Message == "提交过程中暂停",
            "Stopping before submission must prevent the task from starting and preserve its input.");
    }
    var pickingPolicy = new AiEditPolicy(); pickingPolicy.SetBox("picking|1", new AiBounds(0, 0, 0, 20, 20, 20));
    using (var pickingModel = new AiDockModel(() => "picking|1", () => "picking", (name, args, ticket) => new JObject { ["ok"] = true },
        pickingPolicy, Path.Combine(root, "picking"), () => { }, () => { }, () => Task.FromResult(new AiCapture()), LoadSkill,
        null, null, null, () => false))
    {
        pickingModel.Connect(); await Pump(pickingModel, () => pickingModel.IsConnected);
        var pickingClient = AiCodexClient.Current;
        pickingModel.Message = "正在放置范围时聊天"; pickingModel.Send();
        await Pump(pickingModel, () => pickingClient.Running);
        Check(pickingPolicy.Paused, "A pending or invalid box must not be reauthorized by sending a message.");
        pickingClient.Complete(); pickingModel.Tick();
    }
        int boxCaptures = 0;
        using var model = new AiDockModel(() => "scene|1", () => "scene", (name, args, ticket) => new JObject { ["ok"] = true },
        policy, root, () => { }, () => { }, () => Task.FromResult(new AiCapture { Path = "screen.png", Preview = new byte[] { 1, 2, 3 } }), LoadSkill,
        captureBox: args => { boxCaptures++; return Task.FromResult(Enumerable.Range(0,4).Select(i => new AiCapture { Path = "box-"+i+".png", Preview = new byte[] { 1, 2, 3 }, Description = "view " + i }).ToArray()); });
    string selectedRecordingFolder = Path.Combine(root, "user-selected-recordings"); Directory.CreateDirectory(selectedRecordingFolder);
    model.SetObservationDirectory(selectedRecordingFolder);
    model.SetObservationDirectory(selectedRecordingFolder); // Existing settings are replaced atomically.
    using (var reopenedSettings = new AiDockModel(() => "settings|1", () => "settings", (name, args, ticket) => new JObject { ["ok"] = true },
        new AiEditPolicy(), root, () => { }, () => { }, () => Task.FromResult(new AiCapture()), LoadSkill))
        Check(reopenedSettings.ObservationDirectory == selectedRecordingFolder, "The selected recording folder must persist after reopening.");
    Check(!model.IsRecording && model.RecordButtonText == "开始记录", "Recording must be off until the user starts it.");
    model.ToggleRecording();
    Check(model.IsRecording && model.RecordButtonText.StartsWith("结束记录 00:") && !model.IsConnected, "The same button must start local recording without connecting AI.");
    var recorded = model.Observation;
    Check(Path.GetDirectoryName(Path.GetDirectoryName(recorded.DirectoryPath)) == selectedRecordingFolder,
        "Editor recordings must use the user-selected folder independently of a chat.");
    bool rejectedFolderChange = false;
    try { model.SetObservationDirectory(root); } catch (InvalidOperationException) { rejectedFolderChange = true; }
    Check(rejectedFolderChange && model.ObservationDirectory == selectedRecordingFolder, "Changing the folder must not move an active recording.");
    await Task.Delay(1100);
    Check(model.RecordButtonText != "结束记录 00:00", "The top recording timer must advance while recording.");
    recorded.Add("scene_changes", new JObject { ["example"] = "石块由 1 移到 3" });
    for (int i = 0; i < 225; i++) recorded.Add("pointer", new JObject { ["ordinal"] = i });
    recorded.Add("pointer_path", new JObject { ["samples"] = new JArray(Enumerable.Range(0, 80).Select(i => new JObject { ["x"] = i })) });
    model.ToggleRecording();
    Check(!model.IsRecording && model.RecordButtonText == "开始记录", "The same button must stop collecting immediately.");
    await recorded.Completion.WaitAsync(TimeSpan.FromSeconds(5));
    var recordedEnd = File.ReadLines(Path.Combine(recorded.DirectoryPath, "events.jsonl")).Select(JObject.Parse)
        .Single(value => (string)value["kind"] == "recording_finished");
    Check((long)recordedEnd["detail"]["durationMilliseconds"] >= 1000, "The recorded duration must be retained in the local log.");
    using (var independent = new AiDockModel(() => "independent|1", () => "independent", (name, args, ticket) => new JObject { ["ok"] = true },
        new AiEditPolicy(), Path.Combine(root, "independent"), () => { }, () => { }, () => Task.FromResult(new AiCapture()), LoadSkill))
    {
        independent.ToggleRecording(); var independentRecord = independent.Observation;
        independent.NewChat();
        Check(independent.ChatTitles.Length == 2 && independent.IsRecording && independent.Observation == independentRecord,
            "Changing chats must not interrupt the independent editor recording.");
        independent.ToggleRecording(); await independentRecord.Completion.WaitAsync(TimeSpan.FromSeconds(5));
    }
    var frames = new List<(TaskCompletionSource<AiCapture> pending, string path)>();
    Task<AiCapture> DelayedFrame(string directory)
    {
        string path = Path.Combine(directory, "view-" + Guid.NewGuid().ToString("N") + ".jpg");
        File.WriteAllBytes(path, new byte[] { 0xff, 0xd8, 0xff, 1 });
        var pending = new TaskCompletionSource<AiCapture>(); frames.Add((pending, path)); return pending.Task;
    }
    using (var rapid = new AiDockModel(() => "rapid|1", () => "rapid", (name, args, ticket) => new JObject { ["ok"] = true },
        new AiEditPolicy(), Path.Combine(root, "rapid"), () => { }, () => { }, () => Task.FromResult(new AiCapture()), LoadSkill, DelayedFrame))
    {
        rapid.ToggleRecording(); var firstRecording = rapid.Observation; rapid.ToggleRecording();
        Check(!firstRecording.Completion.IsCompleted, "The first recording should still be saving its delayed frames.");
        rapid.ToggleRecording(); var secondRecording = rapid.Observation;
        Check(rapid.IsRecording && secondRecording != firstRecording, "A new recording must start immediately while the prior log is finishing.");
        rapid.ToggleRecording();
        foreach (var frame in frames) frame.pending.SetResult(new AiCapture { Path = frame.path, Preview = File.ReadAllBytes(frame.path) });
        await Task.WhenAll(firstRecording.Completion, secondRecording.Completion).WaitAsync(TimeSpan.FromSeconds(5));
    }
    model.Connect(); await Pump(model, () => model.IsConnected && model.Models.Length == 2);
    Check(AiCodexClient.Current.LastText == null, "Stopping a recording must not automatically send a summary request.");
    Check(AiCodexClient.Current.AdvertisedTools.OfType<JObject>().Any(value => (string)value["name"] == "forgelink_sample_terrain_grid") &&
        AiCodexClient.Current.AdvertisedTools.OfType<JObject>().Any(value => (string)value["name"] == "forgelink_create_and_paint_terrain") &&
        !AiCodexClient.Current.AdvertisedTools.OfType<JObject>().Any(value => (string)value["name"] == "forgelink_save_scene"),
        "The agent must receive the area terrain tool without receiving a map-saving tool.");
    Check(model.Efforts.Length == 0 && model.Speeds.Length == 0, "Unavailable effort and speed controls must be hidden for the selected model.");
    model.SelectedModel = 1;
    Check(model.Efforts.Length == 2 && model.Speeds.Any(value => value.Contains("快速")), "Effort and fast modes must follow the selected model's catalog.");
    Directory.CreateDirectory(root); string image = Path.Combine(root, "reference.png");
    File.WriteAllBytes(image, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a9xQAAAAASUVORK5CYII="));
    model.AttachImage(image); await Pump(model, () => model.ImagePath == image);
    model.SelectedEffort = 1; model.SelectedSpeed = 1; model.Message = "制作测试"; model.Send();
    await Pump(model, () => AiCodexClient.Current.LastModel == "model-b");
    var client = AiCodexClient.Current;
    Check(!string.IsNullOrEmpty(client.LastImage) && File.Exists(client.LastImage) && client.LastImage != image,
        "A dropped image must be copied into this chat and sent through the normal image attachment path.");
    Check(client.LastEffort == "high" && client.LastTier == "priority", "The selected reasoning effort and speed must reach Codex.");
    Check(client.LastSkill.Contains("SKILL-V1") && !model.Conversation.Contains("SKILL-V1"), "Each turn must receive the skill without inserting it into the visible chat.");
    client.EmitText("第一段"); model.Tick();
    var queueTool = typeof(AiDockModel).GetMethod("QueueTool", BindingFlags.Instance | BindingFlags.NonPublic);
    var earlyLesson = (Task<JObject>)queueTool.Invoke(model, new object[] { "forgelink_save_observation_lesson", new JObject { ["sessionId"] = recorded.Id, ["lesson"] = "未经读取的结论" } });
    await Pump(model, () => earlyLesson.IsCompleted);
    Check(!(bool)earlyLesson.Result["success"], "An AI summary must not be saved before reading the complete observation log.");
    var observedLog = (Task<JObject>)queueTool.Invoke(model, new object[] { "forgelink_observation_log", new JObject { ["sessionId"] = recorded.Id } });
    await Pump(model, () => observedLog.IsCompleted);
    Check((bool)observedLog.Result["success"] && observedLog.Result.ToString().Contains("石块由 1 移到 3"), "The connected AI must be able to read the user's recorded changes.");
    var payload = JObject.Parse((string)observedLog.Result["contentItems"][0]["text"]);
    var skipped = (Task<JObject>)queueTool.Invoke(model, new object[] { "forgelink_observation_log", new JObject { ["sessionId"] = recorded.Id, ["offset"] = 200 } });
    await Pump(model, () => skipped.IsCompleted);
    var partialLesson = (Task<JObject>)queueTool.Invoke(model, new object[] { "forgelink_save_observation_lesson", new JObject { ["sessionId"] = recorded.Id, ["lesson"] = "跳页后的结论" } });
    await Pump(model, () => partialLesson.IsCompleted);
    Check(!(bool)partialLesson.Result["success"], "Skipping a log page must not allow a complete summary to be saved.");
    while (payload["nextOffset"].Type != JTokenType.Null)
    {
        observedLog = (Task<JObject>)queueTool.Invoke(model, new object[] { "forgelink_observation_log", new JObject { ["sessionId"] = recorded.Id, ["offset"] = (int)payload["nextOffset"] } });
        await Pump(model, () => observedLog.IsCompleted);
        payload = JObject.Parse((string)observedLog.Result["contentItems"][0]["text"]);
    }
    var detailedLog = (Task<JObject>)queueTool.Invoke(model, new object[] { "forgelink_observation_log", new JObject { ["sessionId"] = recorded.Id, ["offset"] = 227, ["detail"] = "full" } });
    await Pump(model, () => detailedLog.IsCompleted);
    var detailedPayload = JObject.Parse((string)detailedLog.Result["contentItems"][0]["text"]);
    Check((string)detailedPayload["detailMode"] == "full" && ((JArray)detailedPayload["events"][0]["detail"]["samples"]).Count == 80,
        "The tool must expose the full raw trace when the user or model needs to examine one.");
    var rereadStart = (Task<JObject>)queueTool.Invoke(model, new object[] { "forgelink_observation_log", new JObject { ["sessionId"] = recorded.Id, ["detail"] = "full" } });
    await Pump(model, () => rereadStart.IsCompleted);
    var saveLesson = (Task<JObject>)queueTool.Invoke(model, new object[] { "forgelink_save_observation_lesson", new JObject { ["sessionId"] = recorded.Id, ["lesson"] = "观察样本：石块移动；具体手法未确认。" } });
    await Pump(model, () => saveLesson.IsCompleted);
    Check((bool)saveLesson.Result["success"], "The AI must be able to save a labeled observation summary.");
    model.ToggleRecording(); var growing = model.Observation;
    growing.Add("pointer", new JObject { ["ordinal"] = 1 });
    var liveLog = (Task<JObject>)queueTool.Invoke(model, new object[] { "forgelink_observation_log", new JObject { ["sessionId"] = growing.Id } });
    await Pump(model, () => liveLog.IsCompleted);
    model.ToggleRecording(); await growing.Completion.WaitAsync(TimeSpan.FromSeconds(5));
    var staleLesson = (Task<JObject>)queueTool.Invoke(model, new object[] { "forgelink_save_observation_lesson", new JObject { ["sessionId"] = growing.Id, ["lesson"] = "记录中途的结论" } });
    await Pump(model, () => staleLesson.IsCompleted);
    Check(!(bool)staleLesson.Result["success"], "Pages read from a growing recording cannot authorize a final summary after it stops.");
    var reference = (Task<JObject>)queueTool.Invoke(model, new object[] { "forgelink_map_reference", new JObject { ["topic"] = "assets", ["query"] = "斯特吉亚" } });
    await Pump(model, () => reference.IsCompleted);
    Check((bool)reference.Result["success"] && reference.Result.ToString().Contains("sturgia_house_a"), "The model must be able to search the local culture reference.");
    var capture = (Task<JObject>)queueTool.Invoke(model, new object[] { "forgelink_capture_view", new JObject() });
    await Pump(model, () => capture.IsCompleted);
    Check((bool)capture.Result["success"], "A screenshot must be passed to the model.");
    policy.SetBox("scene|1", new AiBounds(0, 0, 0, 20, 20, 20));
    model.SelectedModel = 0; // Switching the UI model applies on the next turn.
    var boxCapture = (Task<JObject>)queueTool.Invoke(model, new object[] { "forgelink_capture_box", new JObject() });
    await Pump(model, () => boxCapture.IsCompleted);
    Check((bool)boxCapture.Result["success"] && ((JArray)boxCapture.Result["contentItems"]).Count(item => (string)item["type"] == "inputImage") == 4,
        "One independent Box observation must return all four views together to Codex.");
    var repeatBox = (Task<JObject>)queueTool.Invoke(model, new object[] { "forgelink_capture_box", new JObject() });
    await Pump(model, () => repeatBox.IsCompleted);
    Check((bool)repeatBox.Result["success"] && repeatBox.Result.ToString().Contains("缓存") && boxCaptures == 1,
        "A repeated image forwarding request must reuse a clearly labeled cached capture.");
    var refreshedBox = (Task<JObject>)queueTool.Invoke(model, new object[] { "forgelink_capture_box", new JObject { ["refresh"] = true } });
    await Pump(model, () => refreshedBox.IsCompleted);
    Check((bool)refreshedBox.Result["success"] && boxCaptures == 2 && !refreshedBox.Result.ToString().Contains("这是约"),
        "An explicit refresh must capture fresh views after the scene may have changed.");
    model.SelectedModel = 1;
    client.EmitText("第二段"); model.Tick();
    Check(model.Conversation.Contains("AI：第一段第二段") && model.Conversation.Contains("AI 已查看当前编辑器视口"),
        "Assistant deltas must remain attached to the assistant message after a screenshot notice.");
    var submitting = typeof(AiDockModel).GetField("submitting", BindingFlags.Instance | BindingFlags.NonPublic);
    await Pump(model, () => !(bool)submitting.GetValue(model));
    File.WriteAllText(skillFile, "---\nname: bannerlord-map-making\ndescription: test\n---\nSKILL-V2");
    model.Message = "请继续调整"; model.Send();
    await Pump(model, () => !(bool)submitting.GetValue(model));
    Check(client.LastSkill.Contains("SKILL-V2") && client.LastSkill.Contains("观察样本：石块移动"), "A follow-up must reload both the skill and an explicitly saved observation lesson.");
    client.EmitText("后续回复"); model.Tick();
    client.Complete();
    model.Message = "下一轮"; model.Send();
    Check(model.Status.Contains("上一轮记录"), "An unprocessed completion must not close a new task journal.");
    model.Tick();
    var summary = Directory.GetFiles(Path.Combine(root, "chats"), "summary.md", SearchOption.AllDirectories).Single();
    string contents = File.ReadAllText(summary);
    Check(contents.Contains("第一段第二段后续回复") && contents.Contains("未经独立验证"), "The task summary must include labeled assistant conclusions.");
    string eventsPath = Directory.GetFiles(Path.Combine(root, "chats"), "events.jsonl", SearchOption.AllDirectories)
        .Single(path => path.Contains(Path.DirectorySeparatorChar + "tasks" + Path.DirectorySeparatorChar));
    var skillEvents = File.ReadAllLines(eventsPath).Select(JObject.Parse).Where(value => (string)value["status"] == "skill_loaded").ToArray();
    Check(skillEvents.Length == 2 && (string)skillEvents[0]["detail"] != (string)skillEvents[1]["detail"] &&
        skillEvents.All(value => ((string)value["detail"]).Contains("sha256=")), "The task log must record each newly read skill hash without duplicating its contents.");
    string transcriptPath = Directory.GetFiles(Path.Combine(root, "chats"), "messages.jsonl", SearchOption.AllDirectories).Single();
    var transcript = File.ReadAllLines(transcriptPath).Select(JObject.Parse).ToArray();
    Check(transcript.Length == 4 && (string)transcript[0]["role"] == "user" && (string)transcript[1]["text"] == "第一段第二段" &&
        (string)transcript[2]["text"] == "请继续调整" && (string)transcript[3]["text"] == "后续回复",
        "Follow-up messages and assistant segments must persist in chronological order.");
    var storedImage = Directory.GetFiles(Path.Combine(root, "chats"), "*.png", SearchOption.AllDirectories).Single();
    Check(File.ReadAllBytes(storedImage).SequenceEqual(File.ReadAllBytes(image)), "Chat attachments must be saved locally with the conversation.");
    string firstThread = client.ThreadId;
    model.ChatRemark = "村庄方案"; model.SaveChatRemark();
    Check(model.ChatTitles[0] == "村庄方案", "The conversation remark must update its tab.");
    model.NewChat();
    await Pump(model, () => model.ChatTitles.Length == 2 && model.IsConnected && !ReferenceEquals(AiCodexClient.Current, client));
    var second = AiCodexClient.Current;
    Check(second.ThreadId != firstThread && !model.Conversation.Contains("制作测试"), "New conversations must have isolated context.");
    model.Message = "第二个方案"; model.Send(); await Pump(model, () => second.Running);
    second.EmitText("第二个回复"); second.Complete(); model.Tick();
    model.SelectedChat = 0;
    await Pump(model, () => model.IsConnected && AiCodexClient.Current.ResumeId == firstThread);
    Check(model.Conversation.Contains("制作测试") && model.Conversation.Contains("第一段第二段") && !model.Conversation.Contains("第二个方案"),
        "Switching back must restore the correct saved conversation.");
    var lessons = (Task<JObject>)queueTool.Invoke(model, new object[] { "forgelink_recent_lessons", new JObject() });
    await Pump(model, () => lessons.IsCompleted);
    string history = lessons.Result.ToString();
    Check(history.Contains("制作测试") && !history.Contains("第二个方案"),
        "A conversation must not automatically read another conversation's task summaries.");
    policy.SetBox("scene|1", new AiBounds(0, 0, 0, 20, 20, 20));
    var resumedClient = AiCodexClient.Current;
    model.SelectedModel = 1; // The pending answer below includes an image.
    model.Message = "规划山路"; model.Send();
    await Pump(model, () => resumedClient.Running && !(bool)submitting.GetValue(model));
    Check(model.IsTaskRunning, "A running turn must display the working indicator.");
    var question = (Task<JObject>)queueTool.Invoke(model, new object[] { "forgelink_ask_user", new JObject {
        ["question"] = "小路从哪侧经过？", ["options"] = new JArray("左侧", "右侧") } });
    await Pump(model, () => model.Conversation.Contains("小路从哪侧经过？"));
    Check(!model.IsTaskRunning, "The working indicator must hide while the AI is waiting for the user's answer.");
    Check(model.ActionButtonText == "暂停", "A waiting question must still allow the user to stop the active task.");
    Check(!question.IsCompleted && policy.Paused && model.Conversation.Contains("1. 左侧"),
        "A question must appear in the chat and pause edits until an answer arrives.");
    model.Resume(); Check(policy.Paused, "Resume must not bypass an unanswered question.");
    File.Delete(skillFile); model.Message = "从左边绕过去"; model.ImagePath = image;
    Check(model.ActionButtonText == "发送", "Typing an answer must make the shared action button send it.");
    model.ActivateAction();
    Check(!question.IsCompleted && policy.Paused && model.Message == "从左边绕过去" && model.Status.Contains("技能读取失败"),
        "A missing skill must keep an AI question waiting and preserve the answer.");
    File.WriteAllText(skillFile, "---\nname: bannerlord-map-making\ndescription: test\n---\nSKILL-ANSWER");
    model.Send();
    await Pump(model, () => question.IsCompleted);
    Check(model.IsTaskRunning, "The working indicator must return when an answer allows the turn to continue.");
    Check((bool)question.Result["success"] && question.Result.ToString().Contains("从左边绕过去") &&
        question.Result.ToString().Contains("data:image/png;base64,") && question.Result.ToString().Contains("SKILL-ANSWER") && !policy.Paused,
        "An answer and image must reach the waiting tool and restore a still-valid editing range.");
    resumedClient.EmitText("好的，走左侧。"); resumedClient.Complete(); model.Tick();
    model.Message = "再次提问"; model.Send(); await Pump(model, () => resumedClient.Running && !(bool)submitting.GetValue(model));
    var changedQuestion = (Task<JObject>)queueTool.Invoke(model, new object[] { "forgelink_ask_user", new JObject { ["question"] = "选择材质？" } });
    await Pump(model, () => model.Conversation.Contains("选择材质？"));
    policy.SetBox("scene|1", new AiBounds(0, 0, 0, 10, 10, 10));
    model.Message = "石头"; model.Send(); await Pump(model, () => changedQuestion.IsCompleted);
    Check(policy.Paused && (bool)JObject.Parse((string)changedQuestion.Result["contentItems"][0]["text"])["editing_resumed"] == false,
        "Answering must not resume editing if the selected box changed while the question was open.");
    resumedClient.Complete(); model.Tick();
    policy.Resume("scene|1"); model.Message = "另一轮"; model.Send();
    await Pump(model, () => resumedClient.Running && !(bool)submitting.GetValue(model));
    var canceledQuestion = (Task<JObject>)queueTool.Invoke(model, new object[] { "forgelink_ask_user", new JObject { ["question"] = "需要哪种风格？" } });
    await Pump(model, () => model.Conversation.Contains("需要哪种风格？"));
    Check(model.ActionButtonText == "暂停", "An unanswered question without a draft must expose pause.");
    model.ActivateAction();
    Check(canceledQuestion.IsCompleted && !(bool)canceledQuestion.Result["success"] && policy.Paused,
        "Pausing must cancel an unanswered question without resuming edits.");
    resumedClient.Complete(); model.Tick();
    model.Disconnect(); string disconnected = model.Status;
    client.EmitStatus("过期状态"); model.Tick();
    Check(model.Status == disconnected, "Disconnected clients must not overwrite the current status.");
    model.Dispose();
    using var reopened = new AiDockModel(() => "scene|1", () => "scene", (name, args, ticket) => new JObject { ["ok"] = true },
        new AiEditPolicy(), root, () => { }, () => { }, () => Task.FromResult(new AiCapture { Path = "screen.png", Preview = new byte[] { 1, 2, 3 } }), LoadSkill);
    Check(reopened.ChatTitles.Length == 2 && reopened.SelectedChat == 0 && reopened.ChatTitles[0] == "村庄方案" &&
        reopened.Conversation.Contains("请继续调整") && reopened.Conversation.Contains("后续回复") && !reopened.Conversation.Contains("第二个方案"),
        "Reopening the dock must restore independent conversation metadata and ordered transcript from disk.");
    string chatMetadata = Directory.GetFiles(Path.Combine(root, "chats"), "chat.json", SearchOption.AllDirectories)
        .Single(path => (string)JObject.Parse(File.ReadAllText(path))["Title"] == "村庄方案");
    var legacy = JObject.Parse(File.ReadAllText(chatMetadata));
    legacy["CodexThreadId"] = "legacy-thread"; legacy["CodexToolsVersion"] = 18; File.WriteAllText(chatMetadata, legacy.ToString());
    reopened.Dispose();
    using var upgraded = new AiDockModel(() => "scene|1", () => "scene", (name, args, ticket) => new JObject { ["ok"] = true },
        new AiEditPolicy(), root, () => { }, () => { }, () => Task.FromResult(new AiCapture { Path = "screen.png", Preview = new byte[] { 1, 2, 3 } }), LoadSkill);
    upgraded.Connect(); await Pump(upgraded, () => upgraded.IsConnected && AiCodexClient.Current.ResumeId == null);
    var upgradedClient = AiCodexClient.Current;
    Check(upgradedClient.AdvertisedTools.Any(value => (string)value["name"] == "forgelink_layer_flora_info") &&
        upgradedClient.AdvertisedTools.Any(value => (string)value["name"] == "forgelink_observe_placed_flora"),
        "An existing Codex conversation must receive the live layer and placed-flora tools after its tool version changes.");
    upgraded.SelectedModel = 1; upgraded.Message = "继续方案"; upgraded.ImagePath = image; upgraded.Send();
    await Pump(upgraded, () => upgradedClient.Running && !(bool)submitting.GetValue(upgraded));
    Check(upgradedClient.LastText.Contains("请继续调整") && upgradedClient.LastText.Contains("当前用户请求：\n继续方案"),
        "A legacy Codex thread must receive its local text history when new tools require a new thread.");
    Check(upgradedClient.LastHistoryImages != null && upgradedClient.LastHistoryImages.Any(value => value.Name == "reference.png") &&
        !string.IsNullOrEmpty(upgradedClient.LastImage) && upgradedClient.LastHistoryImages.All(value => value.Path != upgradedClient.LastImage),
        "A tool upgrade must recover recent images from this chat as history while preserving the newly attached image.");
    var upgradedMetadata = JObject.Parse(File.ReadAllText(chatMetadata));
    Check((string)upgradedMetadata["PreviousCodexThreadId"] == "legacy-thread" && (int)upgradedMetadata["CodexToolsVersion"] == 24 &&
        (bool)upgradedMetadata["CodexNeedsHistoryReplay"] == false,
        "The previous thread identifier must be retained and replay recorded only after submission.");
    upgradedClient.Complete(); upgraded.Tick();
    string noVisionRoot = Path.Combine(root, "replay-no-vision");
    var noVisionStore = new AiChatStore(Path.Combine(noVisionRoot, "chats"));
    noVisionStore.AppendUser(noVisionStore.Active, "以前的参考图", image);
    noVisionStore.SaveCodexThread("old-no-vision", 18, true);
    var noVisionPolicy = new AiEditPolicy(); noVisionPolicy.SetBox("scene|1", new AiBounds(0, 0, 0, 20, 20, 20));
    using (var noVision = new AiDockModel(() => "scene|1", () => "scene", (name, args, ticket) => new JObject { ["ok"] = true },
        noVisionPolicy, noVisionRoot, () => { }, () => { }, () => Task.FromResult(new AiCapture()), LoadSkill,
        captureBox: args => Task.FromResult(new[] { new AiCapture { Path = "test.jpg", Preview = new byte[] { 1 } } })))
    {
        noVision.Connect(); await Pump(noVision, () => noVision.IsConnected);
        noVision.Message = "继续"; noVision.Send();
        await Pump(noVision, () => AiCodexClient.Current.Running);
        Check(AiCodexClient.Current.LastHistoryImages != null && AiCodexClient.Current.LastHistoryImages.Length == 0,
            "A model that explicitly lacks image support must not receive historical images during recovery.");
        noVision.SelectedModel = 1;
        var deniedImages = (Task<JObject>)queueTool.Invoke(noVision, new object[] { "forgelink_capture_box", new JObject() });
        await Pump(noVision, () => deniedImages.IsCompleted);
        Check(!(bool)deniedImages.Result["success"], "A model changed mid-turn must not gain image support until the next task.");
        AiCodexClient.Current.Complete(); noVision.Tick();
    }
    File.Delete(skillFile); upgraded.Message = "技能缺失时不运行"; upgraded.Send();
    Check(!upgradedClient.Running && upgraded.Status.Contains("技能读取失败") && upgraded.Message == "技能缺失时不运行",
        "A missing skill must block the next task and preserve the user's input.");
    File.WriteAllText(skillFile, "---\nname: bannerlord-map-making\ndescription: test\n---\nSKILL-AUTO");
    using var auto = new AiDockModel(() => "auto|1", () => "auto", (name, args, ticket) => new JObject { ["ok"] = true },
        new AiEditPolicy(), Path.Combine(root, "auto"), () => { }, () => { }, () => Task.FromResult(new AiCapture()), LoadSkill);
    auto.Connect(); await Pump(auto, () => auto.IsConnected && auto.Models.Length == 2);
    var autoClient = AiCodexClient.Current;
    auto.ToggleRecording(); var autoRecord = auto.Observation; autoRecord.Add("pointer", new JObject { ["phase"] = "pressed" }); auto.ToggleRecording();
    await autoRecord.Completion.WaitAsync(TimeSpan.FromSeconds(5));
    auto.Tick(); Check(autoClient.LastText == null, "An idle connected AI must not summarize automatically when recording stops.");
    auto.SummarizeRecording();
    await Pump(auto, () => autoClient.LastText != null && autoClient.LastText.Contains(autoRecord.Id));
    Check(autoClient.LastText.Contains("分页覆盖所有日志事件"), "The explicit summarize button must request a log-based summary.");
    autoClient.Complete(); auto.Tick();
    Console.WriteLine("PASS: dock chat keeps screenshot and response ordering, selected models, task summaries and disconnect status");
}
finally
{
    string full = Path.GetFullPath(root), parent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
    if (Directory.Exists(full) && string.Equals(Path.GetDirectoryName(full), parent, StringComparison.OrdinalIgnoreCase) &&
        Path.GetFileName(full).StartsWith("ForgeLinkAiDock_", StringComparison.Ordinal)) Directory.Delete(full, true);
}

namespace ForgeLink.Protocol { internal static class VersionInfo { public const string ModVersion = "test"; } }
namespace ForgeLink.Editor
{
    internal interface INativeAiModel
    {
        string Status { get; } string Scene { get; } string Conversation { get; } string[] ConversationMessages { get; } string[] ChatTitles { get; } int SelectedChat { get; set; } string ChatRemark { get; set; } string Message { get; set; } string ImagePath { get; set; }
        string BoxMin { get; set; } string BoxMax { get; set; } string[] Models { get; } int SelectedModel { get; set; }
        string[] Providers { get; } int SelectedProvider { get; set; } string ApiBaseUrl { get; set; } string ApiKey { get; set; } string ApiModel { get; set; }
        bool IsConnected { get; } bool IsRecording { get; } bool IsTaskRunning { get; } string RecordButtonText { get; } string ActionButtonText { get; }
        string[] Efforts { get; } int SelectedEffort { get; set; } string[] Speeds { get; } int SelectedSpeed { get; set; }
        void Connect(); void NewChat(); void SaveChatRemark(); void Disconnect(); void SelectImage(); void PasteImage(); void AttachImage(string path); void PickBox(); void SelectBox(); void ClearBox(); void SetBox(); void Pause(); void Resume(); void ToggleRecording(); void SummarizeRecording(); void Send(); void ActivateAction();
    }
    internal static class AiClipboardImage
    {
        public static bool Candidate;
        public static Func<string, uint, string> Reader;
        public static bool HasCandidate => Candidate;
        public static uint Sequence => 1;
        public static string ReadImage(string directory, uint sequence) => Reader(directory, sequence);
    }
    internal sealed class AiCapture { public string Path; public byte[] Preview; public string Description; }
    internal sealed class AiCodexTier { public string Id, Name; }
    internal sealed class AiCodexModel { public string Id, DisplayName, DefaultEffort; public bool IsDefault; public bool? SupportsImages, SupportsTools; public string[] Efforts = Array.Empty<string>(); public AiCodexTier[] ServiceTiers = Array.Empty<AiCodexTier>(); }
    internal sealed class AiCodexClient : IAiAgentClient
    {
        public AiCodexClient(string thread = null) { ResumeId=thread; ThreadId=thread ?? Guid.NewGuid().ToString("N"); }
        public string ResumeId { get; }
        public string ThreadId { get; }
        public static AiCodexClient Current; public bool Connected { get; private set; } public bool Running { get; private set; } public string LastModel, LastEffort, LastTier, LastText, LastSkill, LastImage; public AiChatImage[] LastHistoryImages; public JArray AdvertisedTools;
        public event Action<string> TextDelta, Status; public Func<string,JObject,Task<JObject>> ToolCall { get; set; }
        public Task ConnectAsync(string exe,string root,JArray tools,bool ephemeral = false) { AdvertisedTools=(JArray)tools.DeepClone(); Current=this; Connected=true; return Task.CompletedTask; }
        public Task<string> AccountStatusAsync() => Task.FromResult("chatgpt");
        public Task<AiCodexModel[]> ListModelsAsync() => Task.FromResult(new[] { new AiCodexModel { Id="model-a", DisplayName="A", IsDefault=true, SupportsImages=false, Efforts=new[] { "low" }, DefaultEffort="low" }, new AiCodexModel { Id="model-b", DisplayName="B", SupportsImages=true, Efforts=new[] { "medium", "high" }, DefaultEffort="medium", ServiceTiers=new[] { new AiCodexTier { Id="priority", Name="Fast" } } } });
        public Task SendAsync(string text,string image,string model,string effort=null,string tier=null,string skillText=null) { LastText=text; LastImage=image; LastModel=model; LastEffort=effort; LastTier=tier; LastSkill=skillText; Running=true; return Task.CompletedTask; }
        internal Task SendWithHistoryImagesAsync(string text,string image,AiChatImage[] history,string model,string effort=null,string tier=null,string skillText=null)
        { LastHistoryImages=history; return SendAsync(text,image,model,effort,tier,skillText); }
        public int Interrupts;
        public Task InterruptAsync() { Interrupts++; return Task.CompletedTask; }
        public void EmitText(string text) => TextDelta?.Invoke(text);
        public void EmitStatus(string text) => Status?.Invoke(text);
        public void Complete() { Running=false; EmitStatus("任务状态：completed"); }
        public void Dispose() { Connected=false; }
    }
}
namespace System.Windows.Forms
{
    public enum DialogResult { OK, Cancel }
    public interface IWin32Window { IntPtr Handle { get; } }
    public sealed class FolderBrowserDialog : IDisposable
    {
        public string Description, SelectedPath; public bool ShowNewFolderButton;
        public DialogResult ShowDialog() => DialogResult.Cancel;
        public DialogResult ShowDialog(IWin32Window owner) => DialogResult.Cancel;
        public void Dispose() { }
    }
    public sealed class OpenFileDialog : IDisposable
    {
        public string Title, Filter, FileName; public bool CheckFileExists, Multiselect;
        public DialogResult ShowDialog() => DialogResult.Cancel;
        public void Dispose() { }
    }
}
