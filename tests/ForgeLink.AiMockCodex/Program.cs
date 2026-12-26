using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

Console.InputEncoding = new UTF8Encoding(false);
Console.OutputEncoding = new UTF8Encoding(false);
void Write(JObject value) { Console.WriteLine(value.ToString(Formatting.None)); Console.Out.Flush(); }
string selected = null, effort = null, tier = null; bool image = false, skill = false, boxData = false; string requestText = null; int turn = 0, imageCount = 0;
JObject boxMove = null; bool boxImagesOk = false; int boxImages = 0;
string line;
while ((line = Console.ReadLine()) != null)
{
    var request = JObject.Parse(line);
    string method = (string)request["method"];
    var id = request["id"];
    var p = request["params"] as JObject ?? new JObject();
    if (method == "initialize") Write(new JObject { ["id"] = id, ["result"] = new JObject(), ["error"] = JValue.CreateNull() });
    else if (method == "thread/start")
    {
        if (!(p["environments"] is JArray environments) || environments.Count != 0)
            Write(new JObject { ["id"] = id, ["error"] = new JObject { ["message"] = "environment access was not disabled" } });
        else Write(new JObject { ["id"] = id, ["result"] = new JObject { ["thread"] = new JObject { ["id"] = "mock-thread" } } });
    }
    else if (method == "thread/resume")
    {
        if ((string)p["threadId"] != "mock-thread" || (bool?)p["excludeTurns"] != true)
            Write(new JObject { ["id"] = id, ["error"] = new JObject { ["message"] = "unexpected resumed thread" } });
        else Write(new JObject { ["id"] = id, ["result"] = new JObject { ["thread"] = new JObject { ["id"] = "mock-thread" } } });
    }
    else if (method == "account/read")
        Write(new JObject { ["id"] = id, ["result"] = new JObject { ["account"] = new JObject { ["type"] = "chatgpt" } } });
    else if (method == "model/list")
        Write(new JObject { ["id"] = id, ["result"] = new JObject { ["data"] = new JArray(
            new JObject { ["model"] = "mock-a", ["displayName"] = "模型 A", ["isDefault"] = true, ["inputModalities"] = new JArray("text"), ["defaultReasoningEffort"] = "low", ["supportedReasoningEfforts"] = new JArray(new JObject { ["reasoningEffort"] = "low" }) },
            new JObject { ["model"] = "mock-b", ["displayName"] = "模型 B", ["inputModalities"] = new JArray("text", "image"), ["defaultReasoningEffort"] = "medium",
                ["supportedReasoningEfforts"] = new JArray(new JObject { ["reasoningEffort"] = "medium" }, new JObject { ["reasoningEffort"] = "high" }),
                ["serviceTiers"] = new JArray(new JObject { ["id"] = "priority", ["name"] = "Fast" }, new JObject { ["id"] = "ultrafast", ["name"] = "Ultrafast" }) }) } });
    else if (method == "turn/start")
    {
        if (!(p["environments"] is JArray turnEnvironments) || turnEnvironments.Count != 0)
        { Write(new JObject { ["id"] = id, ["error"] = new JObject { ["message"] = "turn environment access was not disabled" } }); continue; }
        turn++; selected = (string)p["model"]; effort = (string)p["effort"]; tier = (string)p["serviceTierForTurn"]; var input = (JArray)p["input"];
        image = input.Any(value => (string)value["type"] == "image" && ((string)value["url"] ?? "").StartsWith("data:image/"));
        imageCount = input.Count(value => (string)value["type"] == "image" && ((string)value["url"] ?? "").StartsWith("data:image/"));
        skill = input.Any(value => (string)value["type"] == "text" && ((string)value["text"] ?? "").Contains("SKILL-REFERENCE"));
        requestText = (string)input.LastOrDefault(value => (string)value["type"] == "text")?["text"] ?? "";
        string turnId = "mock-turn-" + turn;
        if (requestText == "race")
        {
            Write(new JObject { ["method"] = "turn/completed", ["params"] = new JObject { ["turn"] = new JObject { ["id"] = turnId, ["status"] = "completed", ["error"] = JValue.CreateNull() } } });
            Write(new JObject { ["id"] = id, ["result"] = new JObject { ["turn"] = new JObject { ["id"] = turnId } } });
        }
        else
        {
            Write(new JObject { ["id"] = id, ["result"] = new JObject { ["turn"] = new JObject { ["id"] = turnId } } });
            bool terrain = requestText == "raise-first" || requestText == "raise-second";
            if (terrain || requestText.StartsWith("observe-")) Thread.Sleep(1000); // Let both isolated mock turns start before requesting tools.
            Write(new JObject { ["id"] = 900, ["method"] = "item/tool/call", ["params"] = new JObject {
                ["tool"] = requestText == "spatial-check" ? "forgelink_spatial_map" : terrain ? "forgelink_raise_terrain" : requestText == "ask" ? "forgelink_ask_user" : requestText.StartsWith("observe-") ? "forgelink_inspect_box" : "forgelink_scene_status",
                ["arguments"] = terrain ? new JObject { ["x"] = requestText == "raise-first" ? 20 : 80, ["y"] = 75, ["radius"] = 4, ["amount"] = 0.2 } :
                    requestText == "ask" ? new JObject { ["question"] = "需要哪种风格？" } : new JObject(),
                ["threadId"] = "mock-thread", ["turnId"] = turnId, ["callId"] = "call-1" } });
        }
    }
    else if (method == "turn/interrupt") Write(new JObject { ["id"] = id, ["result"] = new JObject() });
    else if (method == "turn/steer") Write(new JObject { ["id"] = id, ["result"] = new JObject { ["turnId"] = p["expectedTurnId"] } });
    else if (method == null && ((long?)id == 900 || (long?)id == 901 || (long?)id == 902))
    {
        bool ok = (bool?)request["result"]?["success"] == true;
        if (requestText == "spatial-check" && (long?)id == 900)
        {
            boxData = ok && (string)request["result"]?["contentItems"]?[0]?["text"] == "E5: 12m";
            Write(new JObject { ["id"] = 901, ["method"] = "item/tool/call", ["params"] = new JObject {
                ["tool"] = "forgelink_capture_box", ["arguments"] = new JObject(),
                ["threadId"] = "mock-thread", ["turnId"] = "mock-turn-" + turn, ["callId"] = "view" } });
            continue;
        }
        if (requestText.StartsWith("observe-") && (long?)id == 900)
        {
            string raw = (string)request["result"]?["contentItems"]?[0]?["text"];
            var data = raw == null ? new JObject() : JObject.Parse(raw);
            var objects = (JArray)data["objects"] ?? new JArray();
            bool left = requestText == "observe-left";
            boxData = ok && objects.Any(value => (string)value["prefab"] == "bd_barrel_f" && value["axes"] is JArray && value["scale"] is JArray) &&
                objects.All(value => value["position"] is JArray && (left ? (double)value["position"][0] <= 40 : (double)value["position"][0] >= 60));
            var barrel = objects.FirstOrDefault(value => (string)value["prefab"] == "bd_barrel_f");
            if (barrel != null && barrel["revision"].Type != JTokenType.Null)
                boxMove = new JObject { ["id"] = (string)barrel["id"], ["expectedRevision"] = (string)barrel["revision"],
                    ["x"] = (double)barrel["position"][0] + .5, ["y"] = (double)barrel["position"][1], ["z"] = (double)barrel["position"][2] };
            Write(new JObject { ["id"] = 901, ["method"] = "item/tool/call", ["params"] = new JObject {
                ["tool"] = "forgelink_capture_box", ["arguments"] = new JObject(),
                ["threadId"] = "mock-thread", ["turnId"] = "mock-turn-" + turn, ["callId"] = "call-2" } });
            continue;
        }
        if (requestText.StartsWith("observe-") && (long?)id == 901 && boxMove != null)
        {
            var items = request["result"]?["contentItems"] as JArray ?? new JArray();
            boxImages = items.Count(value => (string)value["type"] == "inputImage" && ((string)value["imageUrl"] ?? "").StartsWith("data:image/jpeg;base64,"));
            boxImagesOk = ok;
            Write(new JObject { ["id"] = 902, ["method"] = "item/tool/call", ["params"] = new JObject {
                ["tool"] = "forgelink_move_object", ["arguments"] = boxMove,
                ["threadId"] = "mock-thread", ["turnId"] = "mock-turn-" + turn, ["callId"] = "call-3" } });
            continue;
        }
        string message = "收到：" + requestText + "|模型=" + selected + "|强度=" + effort + "|速度=" + tier + "|图片=" + image + "|图片数量=" + imageCount + "|工具=" + ok + "|技能=" + skill;
        if (requestText == "spatial-check")
        {
            var items = request["result"]?["contentItems"] as JArray ?? new JArray();
            message = ok && boxData && items.Count(item => (string)item["type"] == "inputImage" &&
                ((string)item["imageUrl"] ?? "").StartsWith("data:image/")) == 4 ? "spatial+views" : "missing context";
        }
        if (requestText == "box-before-chat")
        {
            string response = (string)request["result"]?["contentItems"]?[0]?["text"];
            JObject status = response == null ? new JObject() : JObject.Parse(response);
            message = "BOX_TEST scope=" + ((string)status["scope"] ?? "missing") +
                " paused=" + ((bool?)status["paused"] == true ? "true" : "false") +
                " bounds=" + (status["box"] is JObject ? "present" : "missing") +
                " axes=" + (status["box"]?["axes"] is JArray ? "present" : "missing");
        }
        if (requestText.StartsWith("observe-"))
        {
            var items = request["result"]?["contentItems"] as JArray ?? new JArray();
            int count = (long?)id == 902 ? boxImages : items.Count(value => (string)value["type"] == "inputImage" && ((string)value["imageUrl"] ?? "").StartsWith("data:image/jpeg;base64,"));
            bool viewOk = (long?)id == 902 ? boxImagesOk : ok;
            message = "BOX_VIEW data=" + (boxData ? "true" : "false") + " images=" + count + " success=" + (viewOk ? "true" : "false") +
                " edit=" + ((long?)id == 902 && ok ? "true" : "false") +
                (ok ? "" : " detail=" + ((string)request["result"]?["errorMessage"] ?? (string)items.FirstOrDefault(value => (string)value["type"] == "inputText")?["text"] ?? "missing"));
        }
        Write(new JObject { ["method"] = "item/agentMessage/delta", ["params"] = new JObject {
            ["delta"] = message } });
        Write(new JObject { ["method"] = "turn/completed", ["params"] = new JObject {
            ["turn"] = new JObject { ["id"] = "mock-turn-" + turn, ["status"] = "completed", ["error"] = JValue.CreateNull() } } });
    }
}
