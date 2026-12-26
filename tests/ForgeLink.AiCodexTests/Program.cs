using ForgeLink.Editor;
using Newtonsoft.Json.Linq;

string executable = AiCodexClient.FindCodex();
if (executable == null) throw new Exception("The local Codex executable is unavailable.");
string root = Path.Combine(Path.GetTempPath(), "ForgeLinkAiCodex_" + Guid.NewGuid().ToString("N"));
try
{
    var statuses = new List<string>();
    using var client = new AiCodexClient();
    client.Status += status => { lock (statuses) statuses.Add(status); };
    var tools = JArray.Parse("[{\"type\":\"function\",\"name\":\"forgelink_scene_status\",\"description\":\"Read editor status.\",\"inputSchema\":{\"type\":\"object\",\"properties\":{},\"additionalProperties\":false}},{\"type\":\"function\",\"name\":\"forgelink_ask_user\",\"description\":\"Ask the user.\",\"inputSchema\":{\"type\":\"object\",\"properties\":{\"question\":{\"type\":\"string\"}},\"required\":[\"question\"],\"additionalProperties\":false}}]");
    tools.Add(new JObject { ["type"] = "function", ["name"] = "forgelink_map_reference", ["description"] = "Search native culture asset references.",
        ["inputSchema"] = new JObject { ["type"] = "object", ["properties"] = new JObject { ["topic"] = new JObject { ["type"] = "string" }, ["query"] = new JObject { ["type"] = "string" } },
            ["required"] = new JArray("topic", "query"), ["additionalProperties"] = false } });
    await client.ConnectAsync(executable, root, tools, ephemeral: true);
    if (!client.Connected || client.Running) throw new Exception("A connected client must be idle before a turn starts.");
    using var parallelClient = new AiCodexClient();
    await parallelClient.ConnectAsync(executable, Path.Combine(root, "parallel"), tools, ephemeral: true);
    if (!parallelClient.Connected || parallelClient.Running || parallelClient.ThreadId == client.ThreadId)
        throw new Exception("Two live app-server connections must own different idle threads.");
    var accountStatus = await client.AccountStatusAsync();
    if (string.IsNullOrWhiteSpace(accountStatus)) throw new Exception("Account status must be reported without credentials.");
    var models = await client.ListModelsAsync();
    if (models.Any(model => string.IsNullOrWhiteSpace(model.Id))) throw new Exception("Model IDs must be usable by the chat selector.");
    bool rejected = false;
    try { await client.SendAsync("", ""); } catch (ArgumentException) { rejected = true; }
    if (!rejected) throw new Exception("Empty chat input should be rejected locally.");
    rejected = false;
    try { await client.SendAsync("test", Path.Combine(root, "missing.png")); } catch (ArgumentException) { rejected = true; }
    if (!rejected) throw new Exception("A missing image must be rejected before sending.");
    await client.InterruptAsync();
    Console.WriteLine("PASS: two real Codex app-server connections own separate threads; models load and invalid input is rejected");
    if (args.Length == 1 && args[0] == "--concurrent-live")
    {
        if (accountStatus == "login_required" || await parallelClient.AccountStatusAsync() == "login_required")
            throw new Exception("Codex login is required for the concurrent live test.");
        var firstCalled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondCalled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstDone = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondDone = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Status += status => { if (status.StartsWith("任务状态：")) firstDone.TrySetResult(status); };
        parallelClient.Status += status => { if (status.StartsWith("任务状态：")) secondDone.TrySetResult(status); };
        async Task<JObject> Reply(string name, TaskCompletionSource<bool> me, TaskCompletionSource<bool> other)
        {
            if (name != "forgelink_scene_status") throw new InvalidOperationException("The live test requested an unexpected tool.");
            me.TrySetResult(true); await other.Task.WaitAsync(TimeSpan.FromSeconds(50));
            return new JObject { ["success"] = true, ["contentItems"] = new JArray(new JObject {
                ["type"] = "inputText", ["text"] = "{\"ok\":true,\"scene\":\"simulated_read_only\"}" }) };
        }
        client.ToolCall = (name, _) => Reply(name, firstCalled, secondCalled);
        parallelClient.ToolCall = (name, _) => Reply(name, secondCalled, firstCalled);
        var selected = models.FirstOrDefault(model => model.IsDefault) ?? models.FirstOrDefault()
            ?? throw new Exception("No Codex model was listed for the live test.");
        string effort = selected.Efforts.Contains("low") ? "low" : selected.DefaultEffort;
        string skill = File.ReadAllText(Path.Combine(Environment.CurrentDirectory, "src", "ForgeLink.Editor", "Skills", "bannerlord-map-making", "SKILL.md"));
        await Task.WhenAll(client.SendAsync("这是只读模拟测试，请先调用 forgelink_scene_status 查看模拟场景，然后简短答复。", null, selected.Id, effort, "default", skill),
            parallelClient.SendAsync("这是另一个只读模拟测试，请先调用 forgelink_scene_status 查看模拟场景，然后简短答复。", null, selected.Id, effort, "default", skill));
        await Task.WhenAll(firstCalled.Task, secondCalled.Task).WaitAsync(TimeSpan.FromSeconds(60));
        var completed = await Task.WhenAll(firstDone.Task, secondDone.Task).WaitAsync(TimeSpan.FromSeconds(60));
        if (completed.Any(value => value != "任务状态：completed")) throw new Exception("A live Codex turn did not complete: " + string.Join(",", completed));
        Console.WriteLine("PASS: two live Codex turns concurrently called their own read-only simulated scene tools");
    }
    else if (args.Length == 1 && args[0] == "--metadata")
    {
        foreach (var entry in models) Console.WriteLine(entry.Id + ": efforts=" + string.Join(",", entry.Efforts) + "; tiers=" + string.Join(",", entry.ServiceTiers.Select(value => value.Id)));
    }
    else if (args.Length == 1 && (args[0] == "--live" || args[0] == "--live-fast"))
    {
        if (accountStatus == "login_required") throw new Exception("Codex login is required for the live test.");
        var liveFinished = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var liveOutput = new System.Text.StringBuilder();
        int toolCalls = 0, referenceCalls = 0;
        client.TextDelta += delta => { lock (liveOutput) liveOutput.Append(delta); };
        client.Status += status => { if (status.StartsWith("任务状态：")) liveFinished.TrySetResult(status); };
        client.ToolCall = (name, parameters) => {
            Interlocked.Increment(ref toolCalls);
            if (name == "forgelink_map_reference")
            {
                Interlocked.Increment(ref referenceCalls);
                string skillRoot = Path.Combine(Environment.CurrentDirectory, "src", "ForgeLink.Editor", "Skills", "bannerlord-map-making");
                var reference = AiMapSkill.Search(skillRoot, (string)parameters["topic"], (string)parameters["query"], 0);
                return Task.FromResult(new JObject { ["success"] = true, ["contentItems"] = new JArray(
                    new JObject { ["type"] = "inputText", ["text"] = reference.ToString(Newtonsoft.Json.Formatting.None) }) });
            }
            return Task.FromResult(new JObject { ["success"] = true, ["contentItems"] = new JArray(
                new JObject { ["type"] = "inputText", ["text"] = "{\"ok\":true,\"scene\":\"test_scene\"}" }) });
        };
        string imagePath = Path.Combine(root, "live-reference.png");
        File.WriteAllBytes(imagePath, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a9xQAAAAASUVORK5CYII="));
        var selectedModel = models.FirstOrDefault(model => model.IsDefault && model.SupportsImages == true) ?? models.FirstOrDefault(model => model.SupportsImages == true);
        if (selectedModel == null) throw new Exception("No image-capable Codex model is available for the live test.");
        string tier = args[0] == "--live-fast" ? selectedModel.ServiceTiers.FirstOrDefault(value => value.Id == "priority" || value.Id == "fast")?.Id : "default";
        if (tier == null) throw new Exception("The selected model does not advertise a fast tier.");
        string effort = selectedModel.Efforts.Contains("low") ? "low" : selectedModel.DefaultEffort;
        string mapSkill = File.ReadAllText(Path.Combine(Environment.CurrentDirectory, "src", "ForgeLink.Editor", "Skills", "bannerlord-map-making", "SKILL.md"));
        await client.SendAsync("请先调用 forgelink_scene_status，再调用 forgelink_map_reference 用 assets 搜索斯特吉亚；读取技能中的人物标尺高度，简短回答具体数字并确认收到图片。", imagePath, selectedModel.Id, effort, tier, mapSkill);
        if (await Task.WhenAny(liveFinished.Task, Task.Delay(60000)) != liveFinished.Task) throw new Exception("The live Codex turn did not finish in time.");
        if (await liveFinished.Task != "任务状态：completed") throw new Exception("The live Codex turn did not complete.");
        if (toolCalls == 0) { lock (liveOutput) throw new Exception("The live Codex turn did not call the scene status tool: " + liveOutput); }
        if (referenceCalls == 0) { lock (liveOutput) throw new Exception("The live Codex turn did not search the native references: " + liveOutput); }
        lock (liveOutput) if (!liveOutput.ToString().Contains("1.812")) throw new Exception("Live Codex did not report the human reference height from the supplied skill: " + liveOutput);
        Console.WriteLine("PASS: live Codex read the map skill, accepted an image, selected effort/tier and called the restricted scene tool");
    }
    else if (args.Length == 1)
    {
        foreach (string name in new[] { "forgelink_spatial_map", "forgelink_capture_box" })
            tools.Add(new JObject { ["type"] = "function", ["name"] = name, ["description"] = name,
                ["inputSchema"] = new JObject { ["type"] = "object", ["properties"] = new JObject() } });
        using var mock = new AiCodexClient();
        var output = new System.Text.StringBuilder();
        var finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        mock.TextDelta += delta => { lock (output) output.Append(delta); };
        mock.Status += status => { if (status == "任务状态：completed") finished.TrySetResult(true); };
        mock.ToolCall = (name, parameters) => Task.FromResult(new JObject { ["success"] = true,
            ["contentItems"] = new JArray(new JObject { ["type"] = "inputText", ["text"] = "ok" }) });
        await mock.ConnectAsync(args[0], root, tools, ephemeral: true);
        var choices = await mock.ListModelsAsync();
        if (choices.Length != 2 || choices[0].SupportsImages != false || choices[1].SupportsImages != true) throw new Exception("Image capability was not mapped to the correct models.");
        if (choices[1].DefaultEffort != "medium" || !choices[1].Efforts.Contains("high") || !choices[1].ServiceTiers.Any(value => value.Id == "priority"))
            throw new Exception("Model effort and speed options were not read from the catalog.");
        string picture = Path.Combine(root, "reference.png");
        File.WriteAllBytes(picture, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a9xQAAAAASUVORK5CYII="));
        await mock.SendAsync("看看这张图", picture, "mock-b", "high", "priority", "SKILL-REFERENCE: 原版人物比例");
        if (await Task.WhenAny(finished.Task, Task.Delay(5000)) != finished.Task) throw new Exception("Mock turn did not finish.");
        await Task.Delay(50);
        if (!mock.Connected) throw new Exception("A completed turn with error:null must leave the Codex connection usable.");
        string answer; lock (output) answer = output.ToString();
        if (!answer.Contains("看看这张图") || !answer.Contains("模型=mock-b") || !answer.Contains("强度=high") || !answer.Contains("速度=priority") || !answer.Contains("图片=True") || !answer.Contains("工具=True") || !answer.Contains("技能=True"))
            throw new Exception("Image, model, effort, speed, Chinese text or dynamic tool did not round-trip: " + answer);
        finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (output) output.Clear();
        await mock.SendWithHistoryImagesAsync("继续之前的方案", picture,
            new[] { new AiChatImage { Path = picture, Name = "早前参考.png", Utc = "earlier" } }, "mock-b");
        if (await Task.WhenAny(finished.Task, Task.Delay(5000)) != finished.Task) throw new Exception("The recovered-image mock turn did not finish.");
        await Task.Delay(50); lock (output) answer = output.ToString();
        if (!answer.Contains("早前参考.png") || !answer.Contains("图片数量=2"))
            throw new Exception("The Codex protocol did not receive both the labeled history image and the new image: " + answer);
        finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (output) output.Clear();
        mock.ToolCall = (name, parameters) => Task.FromResult(new JObject { ["success"] = true,
            ["contentItems"] = name == "forgelink_spatial_map" ? new JArray(new JObject { ["type"] = "inputText", ["text"] = "E5: 12m" }) :
                new JArray(Enumerable.Range(0,4).Select(i => new JObject { ["type"] = "inputImage", ["imageUrl"] = AiImages.DataUrl(picture) })) });
        await mock.SendAsync("spatial-check", null, "mock-b");
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        lock (output) if (!output.ToString().Contains("spatial+views")) throw new Exception("Codex did not receive both the grid and four image results.");
        var asked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var response = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        mock.ToolCall = (name, parameters) => {
            if (name != "forgelink_ask_user") throw new Exception("Unexpected tool during question test.");
            asked.TrySetResult(true); return response.Task;
        };
        await mock.SendAsync("ask", null, "mock-b");
        if (await Task.WhenAny(asked.Task, Task.Delay(5000)) != asked.Task || !mock.Running || finished.Task.IsCompleted)
            throw new Exception("Codex must wait for the user's answer.");
        response.SetResult(new JObject { ["success"] = true, ["contentItems"] = new JArray(new JObject { ["type"] = "inputText", ["text"] = "自然风格" }) });
        if (await Task.WhenAny(finished.Task, Task.Delay(5000)) != finished.Task) throw new Exception("Codex did not continue after the answer.");
        await mock.SendAsync("race", null, "mock-a");
        if (mock.Running) throw new Exception("A turn completed before its start reply must not remain running.");
        using var resumed = new AiCodexClient(mock.ThreadId);
        await resumed.ConnectAsync(args[0], root, tools);
        if (resumed.ThreadId != "mock-thread") throw new Exception("The saved Codex chat did not resume.");
        await resumed.SendAsync("race", null, "mock-a");
        if (resumed.Running) throw new Exception("The resumed turn did not complete cleanly.");
        Console.WriteLine("PASS: Chinese chat, image attachment, selected model, dynamic tool response, and fast turn completion");
    }
}
finally
{
    string full = Path.GetFullPath(root);
    string intendedParent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
    if (Directory.Exists(full) && string.Equals(Path.GetDirectoryName(full), intendedParent, StringComparison.OrdinalIgnoreCase) &&
        Path.GetFileName(full).StartsWith("ForgeLinkAiCodex_", StringComparison.Ordinal))
    {
        for (int i = 0; i < 10; i++)
        {
            try { Directory.Delete(full, true); break; }
            catch (IOException) when (i < 9) { await Task.Delay(200); }
        }
    }
}
