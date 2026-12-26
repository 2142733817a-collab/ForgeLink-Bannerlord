using System.Reflection;
using ForgeLink.Editor;
using Newtonsoft.Json.Linq;
using TaleWorlds.Engine;
using TaleWorlds.InputSystem;

static void Check(bool value, string message) { if (!value) throw new Exception(message); }
string root = Path.Combine(Path.GetTempPath(), "ForgeLinkObservationEngine_" + Guid.NewGuid().ToString("N"));
try
{
    Directory.CreateDirectory(root);
    var scene = new Scene(); scene.Entities.Add(new GameEntity { Id = 1, Name = "stone_a", X = 5, Selected = true });
    var log = new AiObservationJournal(root, "mock-scene"); var model = new AiDockModel { Observation = log };
    Input.Down = false; AiEditorObservation.Tick(model, scene);
    scene.Tool = 2;
    typeof(AiEditorObservation).GetField("nextHover", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, 0L);
    AiEditorObservation.Tick(model, scene);
    Input.Down = true; scene.Entities[0].X = 7; scene.Height = 3; scene.Weight = .8f; scene.Tool = 2;
    scene.LayerNames = new[] { "grass", "rock" };
    AiEditorObservation.Tick(model, scene);
    var nextPath = typeof(AiEditorObservation).GetField("nextPath", BindingFlags.NonPublic | BindingFlags.Static);
    nextPath.SetValue(null, 0L); TaleWorlds.MountAndBlade.MBEditor.View.X = 14;
    AiEditorObservation.Tick(model, scene);
    scene.Height = 4; scene.Weight = .9f;
    Input.Down = false; AiEditorObservation.Tick(model, scene);
    Input.Pressed = InputKey.Space; AiEditorObservation.Tick(model, scene);
    Input.Pressed = InputKey.Z; Input.Ctrl = true; AiEditorObservation.Tick(model, scene);
    Input.Pressed = null; Input.Ctrl = false;
    AiEditorObservation.Finish(model, scene); await log.Stop("用户结束").WaitAsync(TimeSpan.FromSeconds(5));
    var items = File.ReadAllLines(Path.Combine(log.DirectoryPath, "events.jsonl")).Select(JObject.Parse).ToArray();
    string readable = File.ReadAllText(Path.Combine(log.DirectoryPath, "操作日志.md"));
    Check(readable.Contains("笔刷观察") && readable.Contains("地形笔刷 / 抬高") && readable.Contains("场景变化采样") &&
        readable.Contains("半径 4") && readable.Contains("高度 1 → 4") && readable.Contains("物件 stone_a 变换采样"),
        "The local human-readable log must explain sampled brush and scene events without requiring JSON keys.");
    Check(items.Any(x => (string)x["kind"] == "baseline"), "The observer must record a baseline.");
    Check(items.Any(x => (string)x["kind"] == "baseline_objects" && x.ToString().Contains("stone_a")) &&
        items.Any(x => (string)x["kind"] == "baseline_terrain"), "The baseline must include sampled object state and nearby terrain values.");
    Check(items.Count(x => (string)x["kind"] == "pointer") == 2 && items.Any(x => (string)x["kind"] == "pointer_path"),
        "A manual press, sampled movement and release must form an ordered trace.");
    var pointerEvents = items.Where(x => (string)x["kind"] == "pointer").ToArray();
    var strokeEvent = items.Single(x => (string)x["kind"] == "terrain_interaction_samples");
    string interaction = (string)strokeEvent["detail"]["interactionId"];
    Check(pointerEvents.All(x => (string)x["detail"]["interactionId"] == interaction) &&
        items.Where(x => (string)x["kind"] == "pointer_path").All(x => (string)x["detail"]["interactionId"] == interaction),
        "Press, path, release and paired terrain samples must share one interaction ID.");
    Check(items.Where(x => (string)x["kind"] == "scene_changes").All(x => (string)x["detail"]["interactionId"] == interaction &&
        ((string)x["detail"]["interactionAssociation"]).Contains("不能仅凭")),
        "Changes sampled near the interaction must be linkable without asserting that the gesture caused them.");
    var strokeSamples = (JArray)strokeEvent["detail"]["samples"];
    Check((string)strokeEvent["detail"]["completion"] == "released" && strokeSamples.Any(x => (string)x["firstPhase"] == "drag") &&
        strokeSamples.Any(x => (string)x["firstPhase"] == "pre_press" && (double)x["firstObserved"]["height"] == 1 && (double)x["endObserved"]["height"] == 4) &&
        (string)strokeEvent["detail"]["brushAtPress"]["toolNameHint"] == "地形笔刷" && (string)strokeEvent["detail"]["brushAtPress"]["modeNameHint"] == "抬高" &&
        strokeSamples.Any(x => (double)x["firstObserved"]["height"] == 3 && (double)x["endObserved"]["height"] == 4 &&
            (double)x["firstObserved"]["layers"]["grass"] < (double)x["endObserved"]["layers"]["grass"]),
        "The gesture must retain matching sampled height and layer changes and distinguish points first seen during the drag.");
    Check(items.Any(x => (string)x["kind"] == "shortcut_sample" && (string)x["detail"]["key"] == "Space") &&
        items.Any(x => (string)x["kind"] == "shortcut_sample" && (string)x["detail"]["key"] == "Z" && x["detail"]["modifiers"].Any(value => (string)value == "Ctrl")),
        "The observer must retain space selection and Ctrl+Z as sampled shortcuts without recording text.");
    var change = items.First(x => (string)x["kind"] == "scene_changes");
    Check(change.ToString().Contains("transform_changed") && change.ToString().Contains("terrain_sample_changed") && change.ToString().Contains("brush_state_changed") &&
          change.ToString().Contains("stone_a") && change.ToString().Contains("terrain_layer_list_changed"),
        "The sampled change must contain the object, terrain and layer-list observations.");
    int lines = items.Length; model.Observation = null; AiEditorObservation.Tick(model, scene);
    Check(File.ReadAllLines(Path.Combine(log.DirectoryPath, "events.jsonl")).Length == lines, "No new input may be recorded after stop.");
    var manyScene = new Scene();
    manyScene.Tool = 2;
    for (int i = 0; i < 95; i++) manyScene.Entities.Add(new GameEntity { Id = (ulong)i + 100, Name = "stone_" + i, X = i });
    var manyLog = new AiObservationJournal(root, "many-scene"); var manyModel = new AiDockModel { Observation = manyLog };
    Input.Down = false; AiEditorObservation.Tick(manyModel, manyScene);
    foreach (var item in manyScene.Entities) item.X += 1;
    Input.Down = true; AiEditorObservation.Tick(manyModel, manyScene);
    AiEditorObservation.Finish(manyModel, manyScene); await manyLog.Stop("用户结束").WaitAsync(TimeSpan.FromSeconds(5));
    var changeParts = File.ReadAllLines(Path.Combine(manyLog.DirectoryPath, "events.jsonl")).Select(JObject.Parse)
        .Where(item => (string)item["kind"] == "scene_changes").ToArray();
    Check(changeParts.Length == 3 && changeParts.Sum(item => ((JArray)item["detail"]["details"]).Count) == 95,
        "All sampled object changes must be written to the log when one observation exceeds 40 details.");
    var baselineParts = File.ReadAllLines(Path.Combine(manyLog.DirectoryPath, "events.jsonl")).Select(JObject.Parse)
        .Where(item => (string)item["kind"] == "baseline_objects").ToArray();
    Check(baselineParts.Length == 3 && baselineParts.Sum(item => ((JArray)item["detail"]["objects"]).Count) == 95,
        "All observed baseline objects must be retained across bounded pages.");
    Check(File.ReadAllLines(Path.Combine(manyLog.DirectoryPath, "events.jsonl")).Select(JObject.Parse)
        .Any(item => (string)item["kind"] == "terrain_interaction_samples" && (string)item["detail"]["completion"] == "recording_stopped_before_release"),
        "Stopping while held must label the interaction as incomplete instead of claiming a normal release.");
    var abandonedLog = new AiObservationJournal(root, "switching-scene");
    var abandonedModel = new AiDockModel { Observation = abandonedLog };
    Input.Down = false; AiEditorObservation.Tick(abandonedModel, manyScene);
    Input.Down = true; AiEditorObservation.Tick(abandonedModel, manyScene);
    AiEditorObservation.Abandon(abandonedModel, "scene_changed_before_release");
    await abandonedLog.Stop("场景已切换").WaitAsync(TimeSpan.FromSeconds(5));
    var abandoned = File.ReadAllLines(Path.Combine(abandonedLog.DirectoryPath, "events.jsonl")).Select(JObject.Parse)
        .Single(item => (string)item["kind"] == "terrain_interaction_samples");
    Check((string)abandoned["detail"]["completion"] == "scene_changed_before_release" &&
        ((JArray)abandoned["detail"]["samples"]).Count > 0 &&
        ((JArray)abandoned["detail"]["samples"]).All(item => item["endObserved"].Type == JTokenType.Null),
        "A scene change must retain the partial trace without sampling the new scene as the old interaction's result.");
    foreach (string mode in new[] { "other_position", "stale", "shortcut", "previous_press" })
    {
        var hoverLog = new AiObservationJournal(root, "hover-scene");
        var hoverModel = new AiDockModel { Observation = hoverLog }; var hoverScene = new Scene { Tool = 2 };
        TaleWorlds.MountAndBlade.MBEditor.View.X = 10; Input.Down = false; Input.Pressed = null; Input.Ctrl = false; AiEditorObservation.Tick(hoverModel, hoverScene);
        if (mode == "stale") typeof(AiEditorObservation).GetField("hoverAt", BindingFlags.NonPublic | BindingFlags.Static)
            .SetValue(null, System.Diagnostics.Stopwatch.GetTimestamp() - 3L * System.Diagnostics.Stopwatch.Frequency);
        else if (mode == "other_position") TaleWorlds.MountAndBlade.MBEditor.View.X = 20;
        else if (mode == "shortcut")
        { Input.Pressed = InputKey.Z; Input.Ctrl = true; AiEditorObservation.Tick(hoverModel, hoverScene); Input.Pressed = null; Input.Ctrl = false; }
        else if (mode == "previous_press")
        { Input.Down = true; AiEditorObservation.Tick(hoverModel, hoverScene); Input.Down = false; AiEditorObservation.Tick(hoverModel, hoverScene); }
        Input.Down = true; AiEditorObservation.Tick(hoverModel, hoverScene);
        Input.Down = false; AiEditorObservation.Tick(hoverModel, hoverScene);
        AiEditorObservation.Finish(hoverModel, hoverScene); await hoverLog.Stop("用户结束").WaitAsync(TimeSpan.FromSeconds(5));
        var hoverStroke = File.ReadAllLines(Path.Combine(hoverLog.DirectoryPath, "events.jsonl")).Select(JObject.Parse)
            .Last(item => (string)item["kind"] == "terrain_interaction_samples");
        Check(!((JArray)hoverStroke["detail"]["samples"]).Any(item => (string)item["firstPhase"] == "pre_press"),
            "A stale, differently located, shortcut-invalidated or already-used hover sample must not become this interaction's earlier observation.");
    }
    var floraLog = new AiObservationJournal(root, "flora-scene");
    var floraModel = new AiDockModel { Observation = floraLog }; var floraScene = new Scene();
    AiFloraRenderSample Tree(float x) => new() { Kind = "tree_high_a", X = x, Y = 10, Z = 2, SizeHint = 1, RotationRaw = "AAAAAAAAAAA=" };
    NativeFloraObservation.Samples = new[] { Tree(4), Tree(4) }; Input.Down = false; AiEditorObservation.Tick(floraModel, floraScene);
    NativeFloraObservation.Samples = new[] { Tree(4), Tree(8) }; Input.Down = true; AiEditorObservation.Tick(floraModel, floraScene);
    NativeFloraObservation.Unavailable = true; Input.Down = false; AiEditorObservation.Tick(floraModel, floraScene);
    NativeFloraObservation.Unavailable = false; NativeFloraObservation.Samples = new[] { Tree(20) };
    Input.Down = true; AiEditorObservation.Tick(floraModel, floraScene);
    AiEditorObservation.Finish(floraModel, floraScene); await floraLog.Stop("用户结束").WaitAsync(TimeSpan.FromSeconds(5));
    var floraEvents = File.ReadAllLines(Path.Combine(floraLog.DirectoryPath, "events.jsonl")).Select(JObject.Parse).ToArray();
    var floraBaselines = floraEvents.Where(item => (string)item["kind"] == "baseline_flora_render").ToArray();
    var floraChanges = floraEvents.Where(item => (string)item["kind"] == "flora_render_changes").ToArray();
    Check(floraBaselines.Length == 2 && (int)floraBaselines[0]["detail"]["details"][0]["count"] == 2 &&
        floraChanges.Length == 1 && ((JArray)floraChanges[0]["detail"]["details"]).Count == 2 &&
        floraChanges[0].ToString().Contains("sample_disappeared") && floraChanges[0].ToString().Contains("sample_appeared") &&
        floraChanges[0].ToString().Contains("不能确定操作者") &&
        floraEvents.Count(item => (string)item["kind"] == "flora_observation_unavailable") == 1,
        "Repeated samples must preserve duplicate counts, avoid assigning actions, and rebaseline after a sampling gap.");
    string floraReadable = File.ReadAllText(Path.Combine(floraLog.DirectoryPath, "操作日志.md"));
    Check(floraReadable.Contains("采样出现 tree_high_a") && floraReadable.Contains("采样消失 tree_high_a"),
        "The local readable record must explain flora sampling changes without asserting edits or their author.");
    var layerLog = new AiObservationJournal(root, "layer-settings-scene");
    var layerModel = new AiDockModel { Observation = layerLog }; var layerScene = new Scene();
    Input.Down = false; AiEditorObservation.Tick(layerModel, layerScene);
    layerScene.LayerBlend = .7f; Input.Down = true; AiEditorObservation.Tick(layerModel, layerScene);
    layerScene.LayerSettingsUnavailable = true; Input.Down = false; AiEditorObservation.Tick(layerModel, layerScene);
    layerScene.LayerSettingsUnavailable = false; layerScene.LayerBlend = .9f; Input.Down = true; AiEditorObservation.Tick(layerModel, layerScene);
    AiEditorObservation.Finish(layerModel, layerScene); await layerLog.Stop("用户结束").WaitAsync(TimeSpan.FromSeconds(5));
    var layerEvents = File.ReadAllLines(Path.Combine(layerLog.DirectoryPath, "events.jsonl")).Select(JObject.Parse).ToArray();
    var layerChanges = layerEvents.Where(item => (string)item["kind"] == "scene_changes")
        .SelectMany(item => (JArray)item["detail"]["details"]).Where(item => (string)item["change"] == "terrain_layer_settings_changed").ToArray();
    Check(layerEvents.Count(item => (string)item["kind"] == "baseline_layer_settings") == 2 &&
        layerEvents.Count(item => (string)item["kind"] == "terrain_layer_settings_unavailable") == 1 && layerChanges.Length == 1 &&
        Math.Abs((double)layerChanges[0]["before"]["seasons"][0]["smoothBlendAmount"] - .5) < .001 &&
        Math.Abs((double)layerChanges[0]["after"]["seasons"][0]["smoothBlendAmount"] - .7) < .001 &&
        File.ReadAllText(Path.Combine(layerLog.DirectoryPath, "操作日志.md")).Contains("混合或植被层标记采样变化"),
        "Layer changes must be recorded, and a sampling gap must trigger a new baseline instead of inventing a change.");
    var layerFloraLog = new AiObservationJournal(root, "layer-flora-scene");
    var layerFloraModel = new AiDockModel { Observation = layerFloraLog }; var layerFloraScene = new Scene();
    var layerFloraDeadline = typeof(AiEditorObservation).GetField("nextLayerFlora", BindingFlags.NonPublic | BindingFlags.Static);
    Input.Down = false; AiEditorObservation.Tick(layerFloraModel, layerFloraScene);
    layerFloraScene.FloraVersion = 'b'; layerFloraScene.FloraDensity = 25; layerFloraDeadline.SetValue(null, 0L);
    Input.Down = true; AiEditorObservation.Tick(layerFloraModel, layerFloraScene);
    layerFloraScene.FloraSettingsUnavailable = true; layerFloraDeadline.SetValue(null, 0L);
    Input.Down = false; AiEditorObservation.Tick(layerFloraModel, layerFloraScene);
    layerFloraScene.FloraSettingsUnavailable = false; layerFloraScene.FloraVersion = 'c'; layerFloraScene.FloraDensity = 40;
    layerFloraDeadline.SetValue(null, 0L); Input.Down = true; AiEditorObservation.Tick(layerFloraModel, layerFloraScene);
    AiEditorObservation.Finish(layerFloraModel, layerFloraScene); await layerFloraLog.Stop("用户结束").WaitAsync(TimeSpan.FromSeconds(5));
    var layerFloraEvents = File.ReadAllLines(Path.Combine(layerFloraLog.DirectoryPath, "events.jsonl")).Select(JObject.Parse).ToArray();
    Check(layerFloraEvents.Count(item => (string)item["kind"] == "baseline_layer_flora") == 2 &&
        layerFloraEvents.Count(item => (string)item["kind"] == "layer_flora_settings_changed") == 2 &&
        layerFloraEvents.Count(item => (string)item["kind"] == "layer_flora_observation_unavailable") == 1 &&
        layerFloraEvents.Any(item => (string)item["kind"] == "layer_flora_settings_changed" &&
            (string)item["detail"]["phase"] == "after" && (double)item["detail"]["entries"][0]["density"] == 25),
        "The editor observer must record a real sampled density change and rebaseline after a failed read.");
    var manyFlora = Enumerable.Range(0, 95).Select(i => Tree(i)).ToArray();
    var floraPages = AiFloraObservation.Baseline(manyFlora, "trial");
    Check(floraPages.Count == 3 && floraPages.Sum(item => ((JArray)item["details"]).Count) == 95 &&
        floraPages.All(item => item.ToString(Newtonsoft.Json.Formatting.None).Length < 65536),
        "Large flora observations must retain all bounded details across journal-safe pages.");
    NativeFloraObservation.Samples = Array.Empty<AiFloraRenderSample>(); Input.Down = false;
    Console.WriteLine("PASS: observer records a manual gesture, object and terrain before/after, and stops collecting when disabled");
}
finally
{
    string full = Path.GetFullPath(root), parent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
    if (Directory.Exists(full) && string.Equals(Path.GetDirectoryName(full), parent, StringComparison.OrdinalIgnoreCase) &&
        Path.GetFileName(full).StartsWith("ForgeLinkObservationEngine_", StringComparison.Ordinal)) Directory.Delete(full, true);
}

namespace TaleWorlds.Library
{
    public struct Vec2 { public float x,y; public Vec2(float x,float y) { this.x=x; this.y=y; } }
    public struct Vec2i { public int X,Y; public Vec2i(int x,int y) { X=x;Y=y; } }
    public struct Vec3 { public float x,y,z; public Vec3(float x,float y,float z) { this.x=x;this.y=y;this.z=z; } }
    public struct Mat3 { public Vec3 s,f,u; }
    public struct MatrixFrame { public Vec3 origin; public Mat3 rotation; }
}
namespace TaleWorlds.Engine
{
    using TaleWorlds.Library;
    [Flags] public enum EntityFlags { None=0, DontSaveToScene=1, IsHelper=2 }
    [Flags] public enum BodyFlags { None=0 }
    public sealed class GameEntity
    {
        public ulong Id; public string Name; public float X; public bool Selected;
        public UIntPtr Pointer => (UIntPtr)Id; public GameEntity Parent => null; public EntityFlags EntityFlags => EntityFlags.None;
        public string GetPrefabName()=>Name; public bool IsSelectedOnEditor()=>Selected;
        public MatrixFrame GetGlobalFrame()=>new() { origin=new Vec3(X,2,1), rotation=new Mat3 { s=new Vec3(1,0,0), f=new Vec3(0,1,0), u=new Vec3(0,0,1) } };
    }
    public sealed class Scene
    {
        public readonly List<GameEntity> Entities = new(); public float Height=1, Weight=.2f, LayerBlend=.5f; public int Tool;
        public bool LayerSettingsUnavailable, FloraSettingsUnavailable; public char FloraVersion = 'a'; public double FloraDensity = 10;
        public string[] LayerNames = new[] { "grass" };
        public UIntPtr Pointer => (UIntPtr)42; public bool ContainsTerrain=>true; public string GetName()=>"mock-scene";
        public void GetEntities(ref List<GameEntity> target)=>target.AddRange(Entities);
        public void GetTerrainData(out Vec2i nodes,out float size,out int layers,out int version) { nodes=new Vec2i(2,2);size=100;layers=1;version=1; }
        public float GetTerrainHeight(Vec2 position)=>Height;
    }
}
namespace TaleWorlds.InputSystem
{
    public enum InputKey { LeftMouseButton,T,R,Y,Space,Delete,Z,D8,D9,LeftAlt,RightAlt,LeftShift,RightShift,LeftControl,RightControl }
    public static class Input { public static bool Down,Ctrl; public static InputKey? Pressed; public static bool IsKeyDown(InputKey key)=>(key==InputKey.LeftMouseButton && Down)||(key==InputKey.LeftControl && Ctrl); public static bool IsKeyPressed(InputKey key)=>Pressed==key; }
}
namespace TaleWorlds.MountAndBlade
{
    using TaleWorlds.Engine; using TaleWorlds.Library;
    public sealed class SceneView
    {
        public float X=10;
        public bool ProjectedMousePositionOnGround(out Vec3 point,out Vec3 normal,bool a,BodyFlags b,bool c) { point=new Vec3(X,10,1);normal=new Vec3(0,0,1);return true; }
    }
    public static class MBEditor { public static readonly SceneView View = new(); public static SceneView GetEditorSceneView()=>View; }
}
namespace ForgeLink.Editor
{
    internal sealed class AiCapture { public string Path; public byte[] Preview; }
    internal sealed class AiDockModel
    {
        public AiObservationJournal Observation; public void ShowStatus(string value) { } public void ReportObservationStatus(string value) { }
        public void RecordObservationFrame(string phase) { }
        public void StopRecording(string reason,bool captureEnd=true) { Observation=null; }
    }
    internal static class NativePaintSurface
    {
        internal sealed class BrushObservation { public int Tool,SelectedLayer; public int? Mode; public double? Radius,Strength; }
        public static BrushObservation ObserveBrush(Scene scene)=>new() { Tool=scene.Tool, SelectedLayer=1, Mode=0, Radius=4, Strength=.5 };
        public static string[] ReadLayerNames(Scene scene)=>scene.LayerNames;
        public static Dictionary<string,double> SamplePoint(Scene scene,float x,float y)=>new() { ["grass"]=scene.Weight };
    }
    internal static class NativeFloraObservation
    {
        internal static AiFloraRenderSample[] Samples = Array.Empty<AiFloraRenderSample>();
        internal static bool Unavailable;
        internal static AiFloraRenderSample[] Capture(Scene scene) => Unavailable ? throw new InvalidOperationException("模拟采样失败") : Samples;
    }
    internal static class NativeTerrainBlend
    {
        internal static JArray ObserveLayerSettings(Scene scene)
        {
            if (scene.LayerSettingsUnavailable) throw new InvalidOperationException("模拟图层采样失败");
            return new JArray(scene.LayerNames.Select(name => new JObject { ["name"] = name,
                ["seasons"] = new JArray(new JObject { ["seasonIndex"] = 0, ["smoothBlendAmount"] = scene.LayerBlend }) }));
        }
    }
    internal static class NativeTerrainFloraObservation
    {
        internal static JObject Read(Scene scene, string layer, int offset, string revision)
        {
            if (scene.FloraSettingsUnavailable) throw new InvalidOperationException("模拟植被设置采样失败");
            return new JObject { ["ok"] = true, ["layer"] = layer, ["offset"] = offset, ["total"] = 1,
                ["revision"] = new string(scene.FloraVersion, 64), ["seasons"] = new JArray(new JObject { ["seasonIndex"] = 0, ["directCount"] = 1 }),
                ["entries"] = new JArray(new JObject { ["seasonIndex"] = 0, ["index"] = 0, ["name"] = "flora_grass", ["density"] = scene.FloraDensity }),
                ["nextOffset"] = JValue.CreateNull() };
        }
    }
}
