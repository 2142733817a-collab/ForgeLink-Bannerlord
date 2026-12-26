using System.Text;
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
var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders(); builder.WebHost.UseUrls("http://127.0.0.1:0");
var app = builder.Build(); int calls = 0; var arrived = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
var followupArrived = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
var releaseFollowup = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
var questionArrived = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
var requests = new List<JObject>();
app.MapGet("/v1/models", (Microsoft.AspNetCore.Http.HttpContext ctx) => {
    Check(ctx.Request.Headers.Authorization == "Bearer mock-secret", "The API key was not sent to the requested service.");
    return Microsoft.AspNetCore.Http.Results.Json(new { data = new object[] {
        new { id="bare-model" },
        new { id="text-model", architecture=new { input_modalities=new[] { "text" } }, supports_tools=true },
        new { id="advice", supports_tools=false, supports_images=false },
        new { id="vision-model", input_modalities=new[] { "text", "image" }, supports_tools=true,
            default_reasoning_effort="low", supported_reasoning_efforts=new[] { "low", "high" }, service_tiers=new[] { "fast" } }
    } });
});
app.MapPost("/v1/chat/completions", async (Microsoft.AspNetCore.Http.HttpContext ctx) => {
    using var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8);
    var body = JObject.Parse(await reader.ReadToEndAsync()); lock (requests) requests.Add(body);
    var messages = (JArray)body["messages"];
    string lastUser = messages.OfType<JObject>().Where(value => (string)value["role"] == "user").LastOrDefault()?["content"]?.ToString() ?? "";
    if (lastUser.Contains("unexpected-action"))
    {
        await ctx.Response.WriteAsync("{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":null,\"tool_calls\":[{\"id\":\"bad\",\"type\":\"function\",\"function\":{\"name\":\"forgelink_move_object\",\"arguments\":\"{}\"}}]}}]}");
        return;
    }
    if (lastUser.Contains("wait-for-pause"))
    {
        arrived.TrySetResult(true);
        try { await Task.Delay(TimeSpan.FromSeconds(20), ctx.RequestAborted); } catch (OperationCanceledException) { }
        return;
    }
    if (lastUser.Contains("first-followup"))
    {
        followupArrived.TrySetResult(true); await releaseFollowup.Task;
        await ctx.Response.WriteAsync("{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"收到第一条\"}}]}"); return;
    }
    if (lastUser.Contains("return-null-error"))
    {
        ctx.Response.StatusCode = 400;
        await ctx.Response.WriteAsync("{\"error\":null}"); return;
    }
    if (lastUser.Contains("return-error"))
    {
        ctx.Response.StatusCode = 400;
        await ctx.Response.WriteAsync("{\"error\":{\"message\":\"mock-secret\"}}"); return;
    }
    if (lastUser.Contains("ask-user"))
    {
        if ((string)messages.Last?["role"] == "tool" && (string)messages.Last?["tool_call_id"] == "ask-1")
            await ctx.Response.WriteAsync("{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"已收到回答\"}}]}");
        else
            await ctx.Response.WriteAsync("{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":null,\"tool_calls\":[{\"id\":\"ask-1\",\"type\":\"function\",\"function\":{\"name\":\"forgelink_ask_user\",\"arguments\":\"{\\\"question\\\":\\\"哪种风格？\\\"}\"}}]}}]}");
        return;
    }
    int number = Interlocked.Increment(ref calls);
    ctx.Response.ContentType = "application/json";
    if (number == 1)
        await ctx.Response.WriteAsync("{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":null,\"tool_calls\":[{\"id\":\"tool-1\",\"type\":\"function\",\"function\":{\"name\":\"forgelink_scene_status\",\"arguments\":\"{}\"}}]}}]}");
    else await ctx.Response.WriteAsync("{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"已完成\"}}]}");
});
await app.StartAsync();
string address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>().Addresses.Single() + "/v1";
string root = Path.Combine(Path.GetTempPath(), "ForgeLinkCompatible_" + Guid.NewGuid().ToString("N"));
try
{
    Directory.CreateDirectory(root);
    using var invalid = new AiCompatibleClient("http://example.com/v1", "", "model");
    bool rejected = false; try { await invalid.ConnectAsync(null, root, new JArray()); } catch (ArgumentException) { rejected = true; }
    Check(rejected, "Plain HTTP must be restricted to loopback.");
    string context = Path.Combine(root, "api-context.json");
    using var client = new AiCompatibleClient(address, "mock-secret", "vision-model", context);
    var status = new List<string>(); var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    client.Status += value => { lock (status) status.Add(value); if (value.StartsWith("任务状态：")) done.TrySetResult(value); };
    client.ToolCall = (name, args) => Task.FromResult(new JObject { ["success"] = true, ["contentItems"] = new JArray(
        new JObject { ["type"] = "inputText", ["text"] = "scene ok" },
        new JObject { ["type"] = "inputImage", ["imageUrl"] = "data:image/png;base64,AA==" }) });
    var tools = JArray.Parse("[{\"name\":\"forgelink_scene_status\",\"description\":\"status\",\"inputSchema\":{\"type\":\"object\",\"properties\":{}}},{\"name\":\"forgelink_ask_user\",\"description\":\"ask\",\"inputSchema\":{\"type\":\"object\",\"properties\":{\"question\":{\"type\":\"string\"}}}}]");
    foreach (string name in new[] { "forgelink_capture_box", "forgelink_capture_view", "forgelink_observation_frame", "forgelink_spatial_map" })
        tools.Add(new JObject { ["name"] = name, ["inputSchema"] = new JObject { ["type"] = "object" } });
    await client.ConnectAsync(null, root, tools);
    var models = await client.ListModelsAsync();
    var bare = models.Single(value => value.Id == "bare-model");
    Check(bare.Efforts.Length == 0 && bare.ServiceTiers.Length == 0 && bare.SupportsImages == null, "Undeclared capabilities must remain unknown.");
    var model = models.Single(value => value.Id == "vision-model");
    Check(model.SupportsImages == true && model.SupportsTools == true && model.Efforts.Contains("high") && model.ServiceTiers.Any(value => value.Id == "fast"), "Declared capabilities were not preserved.");
    string image = Path.Combine(root, "reference.png");
    File.WriteAllBytes(image, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a9xQAAAAASUVORK5CYII="));
    var historyImages = new[] { new AiChatImage { Path = image, Name = "old.png", Utc = "earlier", Context = "参考旧地形" },
        new AiChatImage { Path = Path.Combine(root, "missing.png"), Name = "missing.png", Utc = "earlier" } };
    var replayContent = AiCodexClient.BuildTurnContent("继续设计", image, historyImages, "SKILL");
    Check(replayContent.Count(value => (string)value["type"] == "image") == 2 &&
        replayContent.Any(value => ((string)value["text"] ?? "").Contains("本对话历史参考图片：old.png") && ((string)value["text"]).Contains("参考旧地形")) &&
        replayContent.Any(value => ((string)value["text"] ?? "").Contains("原文件暂不可读取")) &&
        replayContent.Where(value => (string)value["type"] == "image").All(value => ((string)value["url"]).StartsWith("data:image/png;base64,")),
        "Codex turn content must preserve the historical and new images, and explicitly label a missing historical image.");
    var replayStore = new AiChatStore(Path.Combine(root, "replay-chats")); var originalChat = replayStore.Active;
    var savedImages = new List<string>();
    for (int i = 0; i < 4; i++) savedImages.Add(replayStore.AppendUser(originalChat, "历史 " + i, image));
    File.AppendAllText(Path.Combine(replayStore.DirectoryFor(originalChat), "messages.jsonl"),
        new JObject { ["role"] = "user", ["image"] = "../reference.png", ["imageName"] = "forged" }.ToString(Newtonsoft.Json.Formatting.None) + "\n");
    replayStore.Create(); replayStore.AppendUser(replayStore.Active, "另一个对话", image);
    var recoveredImages = replayStore.RecentImageAttachments(originalChat);
    Check(recoveredImages.Length == 3 && recoveredImages.Select(value => value.Path).SequenceEqual(savedImages.Skip(1)) &&
        recoveredImages.All(value => value.Name == "reference.png"),
        "Image recovery must be bounded, chronological and confined to the original chat's saved attachments.");
    string realSkill = File.ReadAllText(Path.Combine(Environment.CurrentDirectory, "src", "ForgeLink.Editor", "Skills", "bannerlord-map-making", "SKILL.md"));
    await client.SendAsync("看看地图", image, model.Id, "high", "fast", realSkill);
    Check(await Task.WhenAny(done.Task, Task.Delay(5000)) == done.Task && await done.Task == "任务状态：completed", "The compatible tool turn did not complete.");
    JObject[] captured; lock (requests) captured = requests.ToArray();
    Check(captured.Length == 2 && (string)captured[0]["reasoning_effort"] == "high" && (string)captured[0]["service_tier"] == "fast", "Supported effort or speed was not sent.");
    Check(((string)captured[0]["messages"][0]["content"]).Contains(realSkill), "The exact local map skill must reach the compatible provider as system context.");
    Check(captured[0].ToString().Contains("data:image/png;base64,") && captured[1].ToString().Contains("scene ok") && captured[1].ToString().Contains("data:image/png;base64,AA=="), "User images, tool result or tool image did not round-trip.");
    var questionAnswer = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
    client.ToolCall = (name, parameters) => {
        if (name != "forgelink_ask_user") throw new Exception("Unexpected question tool.");
        questionArrived.TrySetResult(true); return questionAnswer.Task;
    };
    done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    await client.SendAsync("ask-user", null, model.Id);
    Check(await Task.WhenAny(questionArrived.Task, Task.Delay(5000)) == questionArrived.Task && client.Running && !done.Task.IsCompleted,
        "A compatible provider must wait while the user's question is unanswered.");
    questionAnswer.SetResult(new JObject { ["success"] = true, ["contentItems"] = new JArray(new JObject { ["type"] = "inputText", ["text"] = "自然风格" }) });
    Check(await Task.WhenAny(done.Task, Task.Delay(5000)) == done.Task && await done.Task == "任务状态：completed", "The provider must continue after the user's answer.");
    lock (requests) Check(requests.Last().ToString().Contains("自然风格"), "The answer must reach the compatible provider as a tool result.");
    done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    await client.SendAsync("first-followup", null, model.Id);
    Check(await Task.WhenAny(followupArrived.Task, Task.Delay(5000)) == followupArrived.Task, "The initial request did not start.");
    await client.SendAsync("change-request", null, model.Id, skillText: "SKILL-B: 更新后的技能"); releaseFollowup.TrySetResult(true);
    Check(await Task.WhenAny(done.Task, Task.Delay(5000)) == done.Task && await done.Task == "任务状态：completed", "An in-flight follow-up did not complete.");
    lock (requests) Check(requests.Last().ToString().Contains("change-request") && ((string)requests.Last()["messages"][0]["content"]).Contains("SKILL-B: 更新后的技能") &&
        !((string)requests.Last()["messages"][0]["content"]).Contains(realSkill), "The follow-up must use the newly loaded skill without accumulating old copies.");
    rejected = false; try { await client.SendAsync("invalid", null, model.Id, "invented", null); } catch (ArgumentException) { rejected = true; }
    Check(rejected, "Undeclared options must be rejected locally.");
    done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    await client.SendAsync("wait-for-pause", null, model.Id);
    Check(await Task.WhenAny(arrived.Task, Task.Delay(5000)) == arrived.Task, "The paused request did not start.");
    await client.InterruptAsync();
    Check(await Task.WhenAny(done.Task, Task.Delay(5000)) == done.Task && await done.Task == "任务状态：interrupted", "Pause did not cancel the provider turn.");
    done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    await client.SendAsync("return-error", null, model.Id);
    Check(await Task.WhenAny(done.Task, Task.Delay(5000)) == done.Task && await done.Task == "任务状态：failed", "Provider errors must finish the turn.");
    await Task.Delay(50);
    lock (status) Check(!status.Any(value => value.Contains("mock-secret")), "Provider errors must not expose the API key.");
    done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    await client.SendAsync("return-null-error", null, model.Id);
    Check(await Task.WhenAny(done.Task, Task.Delay(5000)) == done.Task && await done.Task == "任务状态：failed", "A null API error must finish the turn.");
    await Task.Delay(50);
    lock (status) Check(status.Any(value => value.Contains("HTTP 400")), "A null error field must preserve the provider HTTP status.");
    Check(File.Exists(context) && !File.ReadAllText(context).Contains("mock-secret"), "The local context must be saved without the API key.");
    using var resumed = new AiCompatibleClient(address, "mock-secret", "vision-model", context);
    var resumedDone = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    resumed.Status += value => { if (value.StartsWith("任务状态：")) resumedDone.TrySetResult(value); };
    await resumed.ConnectAsync(null, root, tools); await resumed.ListModelsAsync();
    await resumed.SendAsync("after-restart", null, model.Id);
    Check(await Task.WhenAny(resumedDone.Task, Task.Delay(5000)) == resumedDone.Task && await resumedDone.Task == "任务状态：completed", "The saved API conversation did not resume.");
    lock (requests) Check(requests.Last().ToString().Contains("看看地图"), "Restored provider requests must include their own earlier chat context.");
    Task<JObject> Map() => Task.FromResult(new JObject { ["success"] = true, ["contentItems"] = new JArray(
        new JObject { ["type"] = "inputText", ["text"] = "unique-map-E5-42" }) });
    async Task<string> MapTurn(string target, bool only, string text, Func<Task<JObject>> read)
    {
        done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        await client.SendMapAsync(text, null, target, null, null, "地图技能", only, read);
        return await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }
    Check(await MapTurn("text-model", false, "规划坡地", Map) == "任务状态：completed", "Data-only turn failed.");
    lock (requests)
    {
        var body = requests.Last();
        Check(!body.ToString().Contains("data:image/") && body.ToString().Contains("unique-map-E5-42") &&
            body["tools"].ToString().Contains("forgelink_spatial_map") && !body["tools"].ToString().Contains("capture_") &&
            !body["tools"].ToString().Contains("observation_frame"), "Text model leaked images or lacked the spatial tool.");
    }
    Check(await MapTurn("advice", false, "给建议", Map) == "任务状态：completed", "Advice-only turn failed.");
    lock (requests) Check(requests.Last()["tools"] == null && !requests.Last().ToString().Contains("tool_calls") &&
        requests.Last().ToString().Contains("unique-map-E5-42"), "Tool-less providers need plain chat messages.");
    int actions = 0;
    client.ToolCall = (name, args) => { actions++; return Map(); };
    Check(await MapTurn("bare-model", true, "unexpected-action", Map) == "任务状态：failed" && actions == 0,
        "Read-only analysis must reject unrequested tool calls.");
    Check(await MapTurn("vision-model", false, "继续看图", null) == "任务状态：completed", "Vision switch failed.");
    lock (requests) Check(!requests.Last().ToString().Contains("unique-map-E5-42") && requests.Last().ToString().Contains("data:image/png"),
        "Turn snapshots must expire and vision history must survive text-only mode.");
    int priorRequests = requests.Count;
    Check(await MapTurn("bare-model", true, "失效范围", () => Task.FromResult(new JObject { ["success"] = false })) == "任务状态：failed"
        && requests.Count == priorRequests, "Invalid maps must not be sent.");
    var startedMap = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    var delayedMap = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
    var interrupted = MapTurn("bare-model", true, "取消读取", () => { startedMap.SetResult(true); return delayedMap.Task; });
    await startedMap.Task.WaitAsync(TimeSpan.FromSeconds(5));
    await client.InterruptAsync();
    Check(await interrupted == "任务状态：interrupted", "Pending spatial read must be cancellable.");
    delayedMap.SetResult(await Map());
    Check(requests.Count == priorRequests, "Cancelled map read reached HTTP.");
    Console.WriteLine("PASS: compatible API discovers declared capabilities, handles images and tools, rejects invented options, pauses, and redacts errors");
}
finally
{
    await app.StopAsync(); await app.DisposeAsync();
    string full = Path.GetFullPath(root), parent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
    if (Directory.Exists(full) && string.Equals(Path.GetDirectoryName(full), parent, StringComparison.OrdinalIgnoreCase) &&
        Path.GetFileName(full).StartsWith("ForgeLinkCompatible_", StringComparison.Ordinal)) Directory.Delete(full, true);
}
