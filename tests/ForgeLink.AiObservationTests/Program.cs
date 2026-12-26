using ForgeLink.Editor;
using Newtonsoft.Json.Linq;

static void Check(bool value, string message) { if (!value) throw new Exception(message); }
static AiObservedObject Obj(string id, string prefab, double x) => new() {
    Id = id, Prefab = prefab, Position = new[] { x, 2d, 3d }, Basis = new[] { 1d, 0d, 0d, 0d, 1d, 0d, 0d, 0d, 1d }
};

var before = new AiObservationState { Scene = "scene-1", CapturedUtc = "before", CompleteObjects = true };
before.Objects.Add("a", Obj("a", "rock", 1)); before.Objects.Add("gone", Obj("gone", "tree", 2));
before.Terrain.Add("4,6", new AiObservedTerrainSample { X = 4, Y = 6, Height = 10, LayersCaptured = true, Layers = new() { ["grass"] = .3 } });
var after = new AiObservationState { Scene = "scene-1", CapturedUtc = "after", CompleteObjects = true };
after.Objects.Add("a", Obj("a", "rock", 3)); after.Objects.Add("new", Obj("new", "barrel", 4));
after.Terrain.Add("4,6", new AiObservedTerrainSample { X = 4, Y = 6, Height = 11, LayersCaptured = true, Layers = new() { ["grass"] = .8 } });
JObject diff = AiObservationDiff.Compare(before, after);
Check((int)diff["changeCount"] == 4 && diff.ToString().Contains("terrain_sample_changed") && diff.ToString().Contains("transform_changed"),
    "Object creation, removal, transformation, and a matching terrain sample need observable before/after evidence.");
after.CompleteObjects = false;
diff = AiObservationDiff.Compare(before, after);
Check(!diff.ToString().Contains("disappeared") && diff.ToString().Contains("appeared"), "Incomplete after-snapshots must not invent removals.");
before.CompleteObjects = false;
diff = AiObservationDiff.Compare(before, after);
Check(!diff.ToString().Contains("appeared"), "Incomplete before-snapshots must not invent creations.");
var onlyBefore = new AiObservationState { Scene = "s", CapturedUtc = "a", CompleteObjects = true };
var onlyAfter = new AiObservationState { Scene = "s", CapturedUtc = "b", CompleteObjects = true };
onlyBefore.Terrain.Add("1,2", new AiObservedTerrainSample { X=1, Y=2, Height=4, LayersCaptured=true, Layers=new() { ["grass"]=.5 } });
onlyAfter.Terrain.Add("1,2", new AiObservedTerrainSample { X=1, Y=2, Height=4, LayersCaptured=false });
Check((int)AiObservationDiff.Compare(onlyBefore,onlyAfter)["changeCount"] == 0, "Missing layer samples must never be reported as paint changes.");
var namedBefore = Obj("named", "", 1); namedBefore.Name = "旧名称";
var namedAfter = Obj("named", "", 1); namedAfter.Name = "新名称";
onlyBefore.Objects.Add(namedBefore.Id, namedBefore); onlyAfter.Objects.Add(namedAfter.Id, namedAfter);
Check(AiObservationDiff.Compare(onlyBefore,onlyAfter).ToString().Contains("name_changed"), "A named non-prefab entity can have an observed name change.");
namedAfter.Name = namedBefore.Name; namedAfter.Selected = true;
Check(AiObservationDiff.Compare(onlyBefore,onlyAfter).ToString().Contains("selection_changed"), "Selection changes should be distinguishable from transforms.");
double height = 10;
AiObservedTerrainSample Sample(double x, double y) => new() { X = x, Y = y, Height = height, LayersCaptured = true, Layers = new() { ["grass"] = height / 20 } };
var stroke = new AiTerrainStrokeObservation(new JObject { ["toolRaw"] = 2, ["radius"] = 8 });
stroke.Capture(1.1, 2.1, "press", Sample);
height = 12; stroke.Capture(1.2, 2.2, "drag", Sample); // Same quantized point must retain its first observation.
stroke.Capture(5, 6, "drag", Sample);
height = 14;
JObject recordedStroke = stroke.Finish((x, y) => x == 5 ? null : Sample(x, y), "released").Single();
var recordedPoints = (JArray)recordedStroke["samples"];
Check((int)recordedStroke["sampleCount"] == 2 && (int)recordedStroke["endSamplesUnavailable"] == 1 &&
    (double)recordedPoints[0]["firstObserved"]["height"] == 10 && (double)recordedPoints[0]["endObserved"]["height"] == 14 &&
    (string)recordedPoints[1]["firstPhase"] == "drag" && recordedPoints[1]["endObserved"].Type == JTokenType.Null,
    "Stroke observations must retain first and final samples at the same coordinates, label drag samples, and expose unavailable final data.");
var bounded = new AiTerrainStrokeObservation(null);
for (int i = 0; i < 30; i++) bounded.Capture(i, 0, "drag", Sample);
var boundedResult = bounded.Finish(Sample, "released").Single();
Check((int)boundedResult["sampleCount"] == 24 && (int)boundedResult["omittedAfterLimit"] == 6,
    "Long strokes must disclose samples omitted by the per-interaction bound.");
AiObservedTerrainSample WideSample(double x, double y) => new() { X=x, Y=y, Height=1, LayersCaptured=true,
    Layers=Enumerable.Range(0, 15).ToDictionary(i => i + new string('x', 250), i => (double)i / 15) };
var wideStroke = new AiTerrainStrokeObservation(null);
for (int i = 0; i < 24; i++) wideStroke.Capture(i, 0, "drag", WideSample);
var widePages = wideStroke.Finish(WideSample, "released");
Check(widePages.Count > 1 && widePages.Sum(page => ((JArray)page["samples"]).Count) == 24 &&
    widePages.All(page => page.ToString(Newtonsoft.Json.Formatting.None).Length < 64000) &&
    widePages.Select(page => (int)page["partIndex"]).SequenceEqual(Enumerable.Range(1, widePages.Count)),
    "Dense layer observations must be paged without dropping samples or exceeding the journal line limit.");
AiObservedTerrainSample EscapedSample(double x, double y) => new() { X=x, Y=y, Height=1, LayersCaptured=true,
    Layers=Enumerable.Range(0, 15).ToDictionary(i => i + new string('\u0001', 250), i => (double)i / 15) };
var escapedStroke = new AiTerrainStrokeObservation(null); escapedStroke.Capture(0, 0, "press", EscapedSample);
Check(escapedStroke.Finish(EscapedSample, "released").Single().ToString(Newtonsoft.Json.Formatting.None).Length < 64000,
    "Even a layer name requiring JSON escaping must fit the journal line limit.");
var manyBefore = new AiObservationState { Scene = "many", CapturedUtc = "a", CompleteObjects = true };
var manyAfter = new AiObservationState { Scene = "many", CapturedUtc = "b", CompleteObjects = true };
for (int i = 0; i < 95; i++) { string id = i.ToString(); manyBefore.Objects.Add(id, Obj(id, "rock", i)); manyAfter.Objects.Add(id, Obj(id, "rock", i + 1)); }
var changePages = AiObservationDiff.ComparePages(manyBefore, manyAfter);
Check(changePages.Count == 3 && changePages.Sum(page => ((JArray)page["details"]).Count) == 95 &&
    changePages.Select(page => (int)page["partIndex"]).SequenceEqual(new[] { 1, 2, 3 }) && changePages.All(page => (int)page["partCount"] == 3),
    "Large observed changes must be written in ordered pages instead of discarding all details after the first 40.");
var settingsBefore = new AiObservationState { Scene = "layers", CapturedUtc = "a", CompleteObjects = true, TerrainLayerSettings = new JArray() };
var settingsAfter = new AiObservationState { Scene = "layers", CapturedUtc = "b", CompleteObjects = true, TerrainLayerSettings = new JArray() };
for (int i = 0; i < 15; i++)
{
    string name = i + new string('\u0001', 250);
    JArray Seasons(double blend) => new(Enumerable.Range(0, 4).Select(season => new JObject {
        ["seasonIndex"] = season, ["smoothBlendAmount"] = blend, ["heightBlendScale"] = .6,
        ["heightBlend"] = false, ["diffuseAlphaTransparency"] = false, ["triplanar"] = false, ["floraLayerFlag"] = true }));
    settingsBefore.TerrainLayerSettings.Add(new JObject { ["name"] = name, ["seasons"] = Seasons(.5) });
    settingsAfter.TerrainLayerSettings.Add(new JObject { ["name"] = name, ["seasons"] = Seasons(.7) });
}
var settingsPages = AiObservationDiff.ComparePages(settingsBefore, settingsAfter);
Check(settingsPages.Count > 1 && settingsPages.Sum(page => ((JArray)page["details"]).Count) == 15 &&
    settingsPages.All(page => page.ToString(Newtonsoft.Json.Formatting.None).Length < 64000),
    "Large layer-setting changes must be split by serialized size so the recording does not stop or lose details.");
settingsAfter.TerrainLayerSettings[0]["name"] = "different";
Check(!AiObservationDiff.Compare(settingsBefore, settingsAfter).ToString().Contains("terrain_layer_settings_changed"),
    "Different layer identities must cause a fresh baseline, not a mismatched settings change.");

string root = Path.Combine(Path.GetTempPath(), "ForgeLinkObservation_" + Guid.NewGuid().ToString("N"));
try
{
    string first = Path.Combine(root, "chat-a"), second = Path.Combine(root, "chat-b"); Directory.CreateDirectory(first); Directory.CreateDirectory(second);
    var log = new AiObservationJournal(first, "example_scene");
    for (int i = 0; i < 225; i++) log.Add("pointer", new JObject { ["ordinal"] = i });
    log.Add("pointer_path", new JObject { ["samples"] = new JArray(Enumerable.Range(0, 80).Select(i => new JObject { ["x"] = i })) });
    string imageName = "view-" + Guid.NewGuid().ToString("N") + ".jpg";
    string imagePath = Path.Combine(log.FramesPath, imageName); File.WriteAllBytes(imagePath, new byte[] { 0xff, 0xd8, 0xff, 1, 2, 3 });
    var frame = new TaskCompletionSource<AiCapture>();
    log.AddFrame(frame.Task, "开始"); Task stopped = log.Stop("用户结束");
    Check(!stopped.IsCompleted, "Stop must allow an in-flight image to finish without blocking the UI.");
    frame.SetResult(new AiCapture { Path = imagePath, Preview = File.ReadAllBytes(imagePath) });
    await stopped.WaitAsync(TimeSpan.FromSeconds(5));
    var all = new List<JToken>(); int offset = 0; int pages = 0; JObject finalPage = null;
    do
    {
        var page = AiObservationJournal.ReadPage(first, log.Id, offset); finalPage = page; pages++;
        all.AddRange((JArray)page["events"]);
        if (page["nextOffset"].Type == JTokenType.Null) break;
        offset = (int)page["nextOffset"];
    } while (pages < 20);
    Check(all.Count == 229 && pages >= 3 && (string)all[0]["kind"] == "recording_started" &&
          (string)all[^1]["kind"] == "recording_finished" && all.Any(item => (string)item["kind"] == "viewport_frame"),
        "The complete ordered log and delayed frame must be pageable after stop.");
    Check((bool)finalPage["recordingFinished"], "A normally stopped log must be distinguished from a truncated recording.");
    var compactPath = all.Single(item => (string)item["kind"] == "pointer_path");
    Check(((JArray)compactPath["detail"]["samples"]).Count == 8 && (int)compactPath["detail"]["originalSampleCount"] == 80,
        "The summary view must bound long pointer traces while preserving their original sample count.");
    var rawPage = AiObservationJournal.ReadPage(first, log.Id, 226, false);
    Check(((JArray)rawPage["events"][0]["detail"]["samples"]).Count == 80, "The full unmodified pointer trace must remain retrievable.");
    Check(File.ReadAllLines(Path.Combine(log.DirectoryPath, "操作日志.md")).Length >= 229, "A human-readable long log must accompany the structured events.");
    Check(AiImages.DataUrl(AiObservationJournal.FramePath(first, log.Id, imageName)).StartsWith("data:image/jpeg;base64,"), "A stored frame must be available as an image.");
    bool rejected = false; try { AiObservationJournal.FramePath(first, log.Id, "../secret.jpg"); } catch (ArgumentException) { rejected = true; }
    Check(rejected, "A frame request must reject arbitrary paths.");
    AiObservationJournal.SaveLesson(first, log.Id, "观察：石块位置变化；可能的做法需要询问用户。");
    Check(AiObservationJournal.RecentLessons(first).Contains("石块位置变化") && AiObservationJournal.RecentLessons(second) == "",
        "Learned summaries must persist within their own chat and not leak to another chat.");
    for (int i = 0; i < 4; i++)
    {
        var later = new AiObservationJournal(first, "later_scene");
        await later.Stop("用户结束").WaitAsync(TimeSpan.FromSeconds(5));
    }
    Check(AiObservationJournal.RecentLessons(first).Contains("石块位置变化"),
        "Later recordings without summaries must not hide the most recent actual learned lesson.");
    string incomplete = Guid.NewGuid().ToString("N");
    string incompleteFolder = Path.Combine(second, "observations", incomplete); Directory.CreateDirectory(incompleteFolder);
    File.WriteAllText(Path.Combine(incompleteFolder, "events.jsonl"), "{\"kind\":\"recording_started\"}\n");
    Check(!(bool)AiObservationJournal.ReadPage(second, incomplete, 0)["recordingFinished"], "A crashed recording must be marked incomplete.");
    AiObservationJournal.SaveLesson(second, incomplete, "只有开始记录。", false);
    Check(AiObservationJournal.RecentLessons(second).Contains("日志可能不完整"), "Lessons from incomplete recordings must retain the missing-end warning.");
    var floraLog = new AiObservationJournal(root, "layer-flora-scene"); var floraRecorder = new AiLayerFloraRecorder();
    bool unavailable = false; double density = 10; char version = 'a';
    JObject LayerPage(string layer, int position, string expected)
    {
        if (unavailable) throw new InvalidOperationException("模拟植被读取失败");
        string current = new string(version, 64);
        if (expected != null && expected != current) throw new InvalidOperationException("模拟版本变化");
        var values = new JArray(Enumerable.Range(0, 35).Select(i => new JObject { ["seasonIndex"] = 0, ["index"] = i,
            ["name"] = "flora_" + i, ["density"] = i == 0 ? density : 20 }));
        int count = Math.Min(32, values.Count - position);
        return new JObject { ["ok"] = true, ["layer"] = layer, ["offset"] = position, ["total"] = values.Count,
            ["revision"] = current, ["seasons"] = new JArray(new JObject { ["seasonIndex"] = 0, ["directCount"] = values.Count }),
            ["entries"] = new JArray(values.Skip(position).Take(count)),
            ["nextOffset"] = position + count < values.Count ? (JToken)new JValue(position + count) : JValue.CreateNull() };
    }
    void ObserveLayer() => floraRecorder.Capture(floraLog, "scene|1", new JArray("grass"), "sample-time", LayerPage);
    ObserveLayer(); ObserveLayer();
    density = 15; version = 'b'; ObserveLayer(); ObserveLayer();
    unavailable = true; ObserveLayer(); unavailable = false; density = 22; version = 'c'; ObserveLayer(); ObserveLayer();
    ObserveLayer(); floraRecorder.Finish(floraLog); await floraLog.Stop("用户结束").WaitAsync(TimeSpan.FromSeconds(5));
    var floraEvents = File.ReadAllLines(Path.Combine(floraLog.DirectoryPath, "events.jsonl")).Select(JObject.Parse).ToArray();
    var layerBaseline = floraEvents.Where(item => (string)item["kind"] == "baseline_layer_flora").ToArray();
    var layerChanges = floraEvents.Where(item => (string)item["kind"] == "layer_flora_settings_changed").ToArray();
    Check(layerBaseline.Length == 4 && layerChanges.Length == 4 &&
        layerChanges.Select(item => (string)item["detail"]["changeId"]).Distinct().Count() == 1 &&
        layerChanges.Count(item => (string)item["detail"]["phase"] == "before") == 2 &&
        layerChanges.Count(item => (string)item["detail"]["phase"] == "after") == 2 &&
        layerChanges.Any(item => (string)item["detail"]["phase"] == "after" && item.ToString().Contains("15.0")) &&
        floraEvents.Count(item => (string)item["kind"] == "layer_flora_observation_unavailable") == 1 &&
        floraEvents.Count(item => (string)item["kind"] == "layer_flora_snapshot_incomplete") == 1 &&
        File.ReadAllText(Path.Combine(floraLog.DirectoryPath, "操作日志.md")).Contains("图层植被设置前后采样"),
        "Layer flora recording must retain paged before/after evidence, rebaseline after a gap, and identify an incomplete final snapshot.");
    var paginationLog = new AiObservationJournal(root, "pagination-scene"); var paginationRecorder = new AiLayerFloraRecorder();
    version = 'a'; density = 10;
    paginationRecorder.Capture(paginationLog, "scene|2", new JArray("grass"), "first-page", LayerPage);
    version = 'b'; density = 20;
    paginationRecorder.Capture(paginationLog, "scene|2", new JArray("grass"), "changed-page", LayerPage);
    paginationRecorder.Capture(paginationLog, "scene|2", new JArray("grass"), "new-first-page", LayerPage);
    paginationRecorder.Capture(paginationLog, "scene|2", new JArray("grass"), "new-last-page", LayerPage);
    paginationRecorder.Finish(paginationLog); await paginationLog.Stop("用户结束").WaitAsync(TimeSpan.FromSeconds(5));
    var paginationEvents = File.ReadAllLines(Path.Combine(paginationLog.DirectoryPath, "events.jsonl")).Select(JObject.Parse).ToArray();
    Check(paginationEvents.Count(item => (string)item["kind"] == "layer_flora_observation_unavailable") == 1 &&
        paginationEvents.Count(item => (string)item["kind"] == "baseline_layer_flora") == 2 &&
        !paginationEvents.Any(item => (string)item["kind"] == "layer_flora_settings_changed"),
        "A configuration change between pages must discard the partial snapshot and establish a new baseline.");
    var rotationLog = new AiObservationJournal(root, "rotation-scene"); var rotationRecorder = new AiLayerFloraRecorder(); var visitedLayers = new List<string>();
    JObject RotatingPage(string layer, int position, string expected) { visitedLayers.Add(layer); return LayerPage(layer, position, expected); }
    for (int i = 0; i < 4; i++) rotationRecorder.Capture(rotationLog, "scene|3", new JArray("grass", "rock"), "rotation", RotatingPage);
    rotationRecorder.Finish(rotationLog); await rotationLog.Stop("用户结束").WaitAsync(TimeSpan.FromSeconds(5));
    Check(visitedLayers.SequenceEqual(new[] { "grass", "grass", "rock", "rock" }),
        "The recorder must finish each layer's pages before rotating to the next layer.");
    var invalidLog = new AiObservationJournal(root, "invalid-pagination-scene"); var invalidRecorder = new AiLayerFloraRecorder();
    JObject StalledPage(string layer, int position, string expected) => new() { ["ok"] = true, ["layer"] = layer, ["offset"] = 0, ["total"] = 1,
        ["revision"] = new string('a', 64), ["seasons"] = new JArray(), ["entries"] = new JArray(), ["nextOffset"] = 0 };
    invalidRecorder.Capture(invalidLog, "scene|4", new JArray("grass"), "invalid", StalledPage);
    invalidRecorder.Finish(invalidLog); await invalidLog.Stop("用户结束").WaitAsync(TimeSpan.FromSeconds(5));
    Check(File.ReadAllLines(Path.Combine(invalidLog.DirectoryPath, "events.jsonl")).Select(JObject.Parse)
        .Any(item => (string)item["kind"] == "layer_flora_observation_unavailable"),
        "A page with no forward progress must be rejected and recorded as unavailable.");
    Console.WriteLine("PASS: observation diffs retain evidence, incomplete scans avoid invented changes, and per-chat logs, frames and lessons persist safely");
}
finally
{
    string full = Path.GetFullPath(root), parent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
    if (Directory.Exists(full) && string.Equals(Path.GetDirectoryName(full), parent, StringComparison.OrdinalIgnoreCase) &&
        Path.GetFileName(full).StartsWith("ForgeLinkObservation_", StringComparison.Ordinal)) Directory.Delete(full, true);
}

namespace ForgeLink.Editor
{
    internal sealed class AiCapture { public string Path; public byte[] Preview; }
    internal static class AiChatStore { internal static void AtomicWrite(string path, string value) => File.WriteAllText(path, value); }
}
