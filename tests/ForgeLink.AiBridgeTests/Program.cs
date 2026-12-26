using System.Reflection;
using ForgeLink.Editor;
using Newtonsoft.Json.Linq;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

static void Check(bool value, string message) { if (!value) throw new Exception(message); }
var floraSpec = AiLayerFloraSpec.Parse(new JArray(
    new JObject { ["name"] = "flora_grass_a_non_shadow", ["density"] = 55, ["seed"] = 1, ["sizeMin"] = .65, ["sizeMax"] = 1 },
    new JObject { ["name"] = "flora_green__mix", ["density"] = 30, ["seed"] = 2 }));
Check(floraSpec.Length == 2 && floraSpec[0].Name == "flora_grass_a_non_shadow" && floraSpec[0].Density == 55 &&
    floraSpec[1].Seed == 2 && floraSpec[1].MinSize == 1 && floraSpec[1].MaxSize == 1,
    "The AI must be able to request two independently configured layer flora kinds.");
foreach (var bad in new[] {
    new JArray(new JObject { ["name"] = "../outside", ["density"] = 3 }),
    new JArray(new JObject { ["name"] = "grass", ["density"] = -1 }),
    new JArray(new JObject { ["name"] = "grass", ["density"] = 20 }, new JObject { ["name"] = "GRASS", ["density"] = 40 }),
    new JArray(new JObject { ["name"] = "grass", ["density"] = 20, ["sizeMin"] = 3, ["sizeMax"] = 1 }) })
{
    bool rejected = false;
    try { AiLayerFloraSpec.Parse(bad); } catch (ArgumentException) { rejected = true; }
    Check(rejected, "Invalid or ambiguous flora configurations must be rejected before native edits.");
}
var scene = new Scene();
var inside = new GameEntity(scene, "fence_a", new Vec3(5, 5, 1), new Vec3(1, 1, 1));
_ = new GameEntity(scene, "fence_b", new Vec3(19, 5, 1), new Vec3(2, 1, 1));
var rootWithOutsideChild = new GameEntity(scene, "tree", new Vec3(5, 5, 1), new Vec3(1, 1, 1));
_ = new GameEntity(scene, "tree_branch", new Vec3(21, 5, 1), new Vec3(1, 1, 1)) { Parent = rootWithOutsideChild };
MBEditor._editorScene = scene;
AiEditorBridge.Open(); AiEditorBridge.Tick();
AiEditorBridge.ToggleRecording(); AiDockModel.RecordingForTest = true; AiDockModel.TraceTickOrder = true; AiDockModel.TickOrder.Clear();
AiEditorBridge.Tick();
Check(AiDockModel.TickOrder.IndexOf("observation") >= 0 && AiDockModel.TickOrder.IndexOf("ai") > AiDockModel.TickOrder.IndexOf("observation"),
    "User-operation sampling must run before queued AI writes on the same editor tick.");
AiDockModel.RecordingForTest = false; AiDockModel.TraceTickOrder = false;
var type = typeof(AiEditorBridge);
var policy = (AiEditPolicy)type.GetField("Policy", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
var sceneId = (string)type.GetMethod("SceneIdentity", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null);
policy.SetBox(sceneId, new AiBounds(0, 0, 0, 20, 20, 10));
var visibilityHandle = new AiBoxHandle();
type.GetField("boxHandle", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, visibilityHandle);
type.GetField("previousBox", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, new AiBounds(0, 0, 0, 20, 20, 10));
type.GetField("nextBoxPoll", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, long.MaxValue);
foreach (bool helpersEnabled in new[] { true, false, true })
{
    int previousDraws = RemoteGizmo.Drawn;
    MBEditor.Helpers = helpersEnabled;
    AiEditorBridge.Tick();
    Check(visibilityHandle.LastHelperVisibility == helpersEnabled && RemoteGizmo.Drawn == previousDraws + 1,
        "The Box must follow the editor helper setting while its outline remains visible in both states.");
}
type.GetField("boxHandle", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, null);
type.GetField("previousBox", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, null);
type.GetField("nextBoxPoll", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, 0L);
Check(policy.Resume(sceneId), "The selected scene should resume.");
var execute = type.GetMethod("Execute", BindingFlags.NonPublic | BindingFlags.Static);
JObject Call(string name, JObject args, AiEditTicket ticket) => (JObject)execute.Invoke(null, new object[] { name, args, ticket });
var list = Call("forgelink_list_objects", new JObject(), policy.Ticket());
var items = (JArray)list["objects"];
Check(items.Count == 1 && (string)items[0]["prefab"] == "fence_a", "Only fully contained root objects may be exposed.");
var secondObserved = new GameEntity(scene, "crate_inside", new Vec3(10, 10, 1), new Vec3(1, 1, 1));
var inspection = Call("forgelink_inspect_box", new JObject(), policy.Ticket());
var observedObjects = ((JArray)inspection["objects"]).OfType<JObject>().ToArray();
Check(observedObjects.Length == 2 && observedObjects.Any(item => (string)item["prefab"] == "fence_a" && (bool)item["fullyInside"] && item["axes"] is JArray && item["scale"] is JArray) &&
    observedObjects.Any(item => (string)item["prefab"] == "crate_inside") &&
    !observedObjects.Any(item => (string)item["prefab"] == "fence_b" || (string)item["prefab"] == "tree"),
    "Read-only Box data must not expose objects whose full geometry crosses the authorized boundary.");
var observedPage = Call("forgelink_inspect_box", new JObject { ["limit"] = 1 }, policy.Ticket());
var observedNext = Call("forgelink_inspect_box", new JObject { ["limit"] = 1, ["offset"] = observedPage["nextOffset"] }, policy.Ticket());
Check((bool)observedPage["truncated"] && (int)observedPage["nextOffset"] == 1 &&
    (string)observedPage["objects"][0]["id"] != (string)observedNext["objects"][0]["id"],
    "Box scene data must page without repeating the previous object.");
secondObserved.Remove(0);
var extras = Enumerable.Range(0, 300).Select(i => new GameEntity(scene, "outside_" + i, new Vec3(100 + i, 100, 1), new Vec3(1, 1, 1))).ToArray();
var removedDuringRead = new GameEntity(scene, "removed_during_read", new Vec3(12, 12, 1), new Vec3(1, 1, 1));
var beginRead = type.GetMethod("BeginSceneRead", BindingFlags.NonPublic | BindingFlags.Static);
JObject SpatialPage(int offset = 0)
{
    var read = (Task<JObject>)beginRead.Invoke(null, new object[] { "forgelink_spatial_map", new JObject { ["offset"] = offset } });
    for (int i = 0; i < 1000 && !read.IsCompleted; i++) AiEditorBridge.Tick();
    Check(read.IsCompletedSuccessfully && (bool)read.Result["ok"], "Spatial map did not finish.");
    return read.Result;
}
var slicedRead = (Task<JObject>)beginRead.Invoke(null, new object[] { "forgelink_inspect_box", new JObject() });
AiEditorBridge.Tick(); AiEditorBridge.Tick();
Check(!slicedRead.IsCompleted, "A large scene read must yield to the editor instead of scanning the whole scene in one tick.");
var concurrentFrame = extras[0].GetGlobalFrame(); concurrentFrame.origin.x = 999; extras[0].SetGlobalFrame(concurrentFrame, true);
removedDuringRead.Remove(0);
for (int i = 0; i < 1000 && !slicedRead.IsCompleted; i++) AiEditorBridge.Tick();
Check(slicedRead.IsCompletedSuccessfully && (bool)slicedRead.Result["ok"] && ((JArray)slicedRead.Result["objects"]).Count == 1 &&
    (string)slicedRead.Result["objects"][0]["prefab"] == "fence_a" && extras[0].GetGlobalFrame().origin.x == 999,
    "A sliced Box read must allow concurrent changes, skip removed objects and expose only in-Box objects.");
foreach (var extra in extras) extra.Remove(0);
scene.HeightAt = p => p.x / 2;
var plan = SpatialPage();
Check((string)plan["objects"][0][0] == "C3" && (string)plan["objects"][0][1] == "fence_a" &&
    (double)plan["objects"][0][5] == 2 && ((JArray)plan["objects"]).Count == 1 &&
    (string)plan["lowestCell"] == "A1" && (string)plan["highestCell"] == "I1" &&
    Math.Abs((double)plan["slopeDegrees"] - 26.6) < .01 && (double)plan["heightRows"][4][4] == 5,
    "World XY, root size, slope or cross-boundary filtering is wrong.");
scene.HeightAt = p => p.y < 3 ? float.NaN : 5;
var partialPlan = SpatialPage();
Check(partialPlan["heightRows"][0][0].Type == JTokenType.Null && partialPlan["steepestUphill"].Type == JTokenType.Null,
    "Invalid heights must not be treated as zero or produce false slopes.");
scene.HeightAt = null;
var many = Enumerable.Range(0, 34).Select(i => new GameEntity(scene, "tile_" + i, new Vec3(8, 8, 1), new Vec3(.1f,.1f,.1f))).ToArray();
var spatialFirst = SpatialPage();
var spatialSecond = SpatialPage((int)spatialFirst["nextOffset"]);
Check((int)spatialFirst["nextOffset"] == 32 && spatialSecond["nextOffset"].Type == JTokenType.Null &&
    (int)spatialFirst["objectCount"] == 35 && (int)spatialFirst["objectCountRows"][3][3] == 34 &&
    JToken.DeepEquals(spatialFirst["objectCountRows"], spatialSecond["objectCountRows"]) &&
    ((JArray)spatialFirst["objects"]).Concat((JArray)spatialSecond["objects"]).Select(o => (string)o[1]).Distinct().Count() == 35,
    "Spatial pages must stay bounded without losing or repeating roots.");
foreach (var item in many) item.Remove(0);
var invalidated = (Task<JObject>)beginRead.Invoke(null, new object[] { "forgelink_spatial_map", new JObject() });
AiEditorBridge.Tick();
double diagonal = 10 * Math.Sqrt(2);
var rotatedBox = AiBounds.FromFrame(10, 10, 5, diagonal, diagonal, 0, -diagonal, diagonal, 0, 0, 0, 10);
var rotatedInside = new GameEntity(scene, "rotated_inside", new Vec3(10, 10, 1), new Vec3(.2f, .2f, .2f));
var rotatedOutside = new GameEntity(scene, "outside_diamond", new Vec3(1, 1, 1), new Vec3(.2f, .2f, .2f));
policy.SetBox(sceneId, rotatedBox); Check(policy.Resume(sceneId), "The rotated test Box must resume.");
AiEditorBridge.Tick();
Check(invalidated.IsFaulted, "An in-flight map must fail on Box changes.");
var diamond = SpatialPage();
Check(diamond["heightRows"][0][0].Type == JTokenType.Null && (double)diamond["heightRows"][4][4] == 5 &&
    diamond.ToString().Contains("rotated_inside") && !diamond.ToString().Contains("outside_diamond"),
    "Spatial maps must hide both terrain and roots outside the rotated Box.");
var rotatedRead = (Task<JObject>)beginRead.Invoke(null, new object[] { "forgelink_inspect_box", new JObject() });
for (int i = 0; i < 100 && !rotatedRead.IsCompleted; i++) AiEditorBridge.Tick();
Check(rotatedRead.IsCompletedSuccessfully && rotatedRead.Result.ToString().Contains("rotated_inside") &&
    !rotatedRead.Result.ToString().Contains("outside_diamond"),
    "A rotated Box must never expose an object that is inside only its larger axis-aligned envelope.");
rotatedInside.Remove(0); rotatedOutside.Remove(0);
policy.SetBox(sceneId, new AiBounds(0, 0, 0, 20, 20, 10)); Check(policy.Resume(sceneId), "Restore the bridge test Box.");
string id = (string)items[0]["id"], revision = (string)items[0]["revision"];
JObject Move(string rev, double x) => new() { ["id"] = id, ["expectedRevision"] = rev, ["x"] = x, ["y"] = 5, ["z"] = 1 };
TaleWorlds.InputSystem.Input.MouseDown = true;
var duringUserEdit = Call("forgelink_move_object", Move(revision, 10), policy.Ticket());
Check(!(bool)duringUserEdit["ok"] && inside.GetGlobalFrame().origin.x == 5, "AI must not move an object while the user is dragging.");
TaleWorlds.InputSystem.Input.MouseDown = false;
int invalidations = AiEditorObservation.HoverInvalidations;
var result = Call("forgelink_move_object", Move(revision, 10), policy.Ticket());
Check((bool)result["ok"] && inside.GetGlobalFrame().origin.x == 10 && AiDockModel.Events.Last() == "applied", "A valid move must apply and be recorded.");
Check(AiEditorObservation.HoverInvalidations == invalidations + 1, "An applied AI edit must invalidate any earlier hover sample before a user's next press.");
result = Call("forgelink_move_object", Move(revision, 12), policy.Ticket());
Check(!(bool)result["ok"] && inside.GetGlobalFrame().origin.x == 10 && AiDockModel.Events.Last() == "rejected", "A stale revision must not overwrite a later change.");
Check(AiEditorObservation.HoverInvalidations == invalidations + 1, "A rejected edit must not pretend a map mutation occurred.");
revision = (string)((JArray)Call("forgelink_list_objects", new JObject(), policy.Ticket())["objects"])[0]["revision"];
int beforeCopy = scene.Entities.Count;
result = Call("forgelink_duplicate_object", Move(revision, 14), policy.Ticket());
Check((bool)result["ok"] && scene.Entities.Count == beforeCopy + 1 && AiDockModel.Events.Last() == "applied", "A contained copy must be placed and recorded.");
result = Call("forgelink_duplicate_object", Move(revision, 20), policy.Ticket());
Check(!(bool)result["ok"] && scene.Entities.Count == beforeCopy + 1, "A copy whose geometry crosses the box must not be created.");
result = Call("forgelink_move_object", Move(revision, 20), policy.Ticket());
Check(!(bool)result["ok"] && inside.GetGlobalFrame().origin.x == 10, "An origin inside the box cannot move geometry outside it.");
int beforeCreate = scene.Entities.Count;
JObject Create(string prefab, double x) => new() { ["prefab"] = prefab, ["x"] = x, ["y"] = 10, ["z"] = 5 };
result = Call("forgelink_create_prefab", Create("rock_safe", 10), policy.Ticket());
Check((bool)result["ok"] && scene.Entities.Count == beforeCreate + 1 && AiDockModel.Events.Last() == "applied",
    "A measured, contained static prefab must be placed and logged.");
string rockId = (string)result["id"], rockRevision = (string)result["revision"];
GameEntity.ScratchAddsScripts = true;
result = Call("forgelink_create_prefab", Create("rock_safe", 10), policy.Ticket());
Check(!(bool)result["ok"] && scene.Entities.Count == beforeCreate + 1 && AiDockModel.Events.Last() == "failed",
    "A prefab whose loaded scratch instance has a script must not be instantiated in the editor scene.");
GameEntity.ScratchAddsScripts = false;
GameEntity.ScratchAddsChild = true;
result = Call("forgelink_create_prefab", Create("rock_safe", 10), policy.Ticket());
Check(!(bool)result["ok"] && scene.Entities.Count == beforeCreate + 1 && AiDockModel.Events.Last() == "failed",
    "A prefab whose loaded scratch instance has a child must not be instantiated in the editor scene.");
GameEntity.ScratchAddsChild = false;
GameEntity.CreatedAddsScripts = true;
result = Call("forgelink_create_prefab", Create("rock_safe", 10), policy.Ticket());
Check(!(bool)result["ok"] && scene.Entities.Count == beforeCreate + 1 && policy.Paused && AiDockModel.Events.Last() == "unknown",
    "If the created instance differs from the scratch preview, remove it, pause editing, and report an uncertain result.");
GameEntity.CreatedAddsScripts = false;
Check(policy.Resume(sceneId), "The test must resume after checking an unexpected created instance.");
result = Call("forgelink_create_prefab", Create("rock_safe", 19.5), policy.Ticket());
Check(!(bool)result["ok"] && scene.Entities.Count == beforeCreate + 1 && AiDockModel.Events.Last() == "rejected",
    "A prefab whose measured geometry crosses the box must never be placed in the editor scene.");
result = Call("forgelink_create_prefab", Create("not_catalogued", 10), policy.Ticket());
Check(!(bool)result["ok"] && scene.Entities.Count == beforeCreate + 1, "Uncatalogued prefabs must be rejected.");
JObject Transform(double degrees,double scale) => new() { ["id"] = id, ["expectedRevision"] = revision, ["rotateDegrees"] = degrees, ["scaleFactor"] = scale };
result = Call("forgelink_transform_object", Transform(0, 5), policy.Ticket());
Check(!(bool)result["ok"] && inside.GetGlobalFrame().rotation.s.x == 1, "A scale that leaves the box must be rejected before mutation.");
result = Call("forgelink_transform_object", Transform(90, 1), policy.Ticket());
Check((bool)result["ok"] && Math.Abs(inside.GetGlobalFrame().rotation.s.y - 1) < 0.001 && AiDockModel.Events.Last() == "applied", "A contained object rotation must apply and be logged.");
revision = (string)result["revision"];
result = Call("forgelink_delete_object", new JObject { ["id"] = rockId, ["expectedRevision"] = "stale" }, policy.Ticket());
Check(!(bool)result["ok"] && scene.Entities.Count == beforeCreate + 1, "A stale delete must not remove an object.");
result = Call("forgelink_delete_object", new JObject { ["id"] = rockId, ["expectedRevision"] = rockRevision }, policy.Ticket());
Check((bool)result["ok"] && scene.Entities.Count == beforeCreate && AiDockModel.Events.Last() == "applied", "An explicitly requested in-box delete must be recorded.");
var terrainInfo = Call("forgelink_terrain_info", new JObject(), policy.Ticket());
Check((bool)terrainInfo["ok"] && (string)terrainInfo["layers"][0]["name"] == "rock" &&
    (string)terrainInfo["layers"][0]["physicsMaterial"] == "stone" && (bool)terrainInfo["liveLayerSettings"]["available"] &&
    (bool)terrainInfo["liveLayerSettings"]["layers"][0]["seasons"][0]["floraLayerFlag"] &&
    ((string)terrainInfo["liveLayerSettings"]["note"]).Contains("不代表该图层没有绑定植物"),
    "Terrain information must expose live layer names, physics materials and the explicitly limited live settings sample.");
NativeTerrainBlend.FailObservation = true;
var terrainInfoWithoutSettings = Call("forgelink_terrain_info", new JObject(), policy.Ticket());
Check((bool)terrainInfoWithoutSettings["ok"] && !(bool)terrainInfoWithoutSettings["liveLayerSettings"]["available"] &&
    (string)terrainInfoWithoutSettings["layers"][0]["name"] == "rock",
    "Unavailable live settings must not discard the independently readable terrain information.");
NativeTerrainBlend.FailObservation = false;
var liveFlora = Call("forgelink_layer_flora_info", new JObject { ["layer"] = "rock" }, policy.Ticket());
Check((bool)liveFlora["ok"] && (string)liveFlora["layer"] == "rock" && (string)liveFlora["entries"][0]["name"] == "flora_grass_a",
    "The layer-flora tool must return the live reader's per-layer result.");
Check(!(bool)Call("forgelink_layer_flora_info", new JObject { ["layer"] = "rock", ["offset"] = -1 }, policy.Ticket())["ok"] &&
    !(bool)Call("forgelink_layer_flora_info", new JObject { ["layer"] = "rock", ["offset"] = 32 }, policy.Ticket())["ok"],
    "Invalid or unpinned layer-flora pagination must fail without an edit.");
NativeFloraObservation.Samples = new[] {
    new AiFloraRenderSample { Kind = "tree_a", X = 5, Y = 5, Z = 5, SizeHint = 1, RotationRaw = "AA==" },
    new AiFloraRenderSample { Kind = "tree_a", X = 5, Y = 5, Z = 5, SizeHint = 1, RotationRaw = "AA==" },
    new AiFloraRenderSample { Kind = "outside", X = 21, Y = 5, Z = 5, SizeHint = 1, RotationRaw = "AA==" }
};
var observedFlora = Call("forgelink_observe_placed_flora", new JObject(), policy.Ticket());
Check((bool)observedFlora["ok"] && (int)observedFlora["seasonIndex"] == 0 && (int)observedFlora["sampleCount"] == 2 &&
    (int)observedFlora["total"] == 1 && (string)observedFlora["entries"][0]["kind"] == "tree_a" &&
    (int)observedFlora["entries"][0]["count"] == 2 && ((string)observedFlora["note"]).Contains("非完整清单"),
    "The AI must receive only in-box, explicitly incomplete placed-flora observations with duplicates counted.");
NativeFloraObservation.Samples = Enumerable.Range(0, 35).Select(index => new AiFloraRenderSample {
    Kind = "grass", X = 1 + index * 0.2f, Y = 5, Z = 5, SizeHint = 1, RotationRaw = "AA==" }).ToArray();
var firstFloraPage = Call("forgelink_observe_placed_flora", new JObject(), policy.Ticket());
string floraRevision = (string)firstFloraPage["revision"];
var secondFloraPage = Call("forgelink_observe_placed_flora", new JObject { ["offset"] = 32, ["revision"] = floraRevision }, policy.Ticket());
Check((bool)firstFloraPage["ok"] && (int)firstFloraPage["nextOffset"] == 32 && (bool)secondFloraPage["ok"] &&
    ((JArray)secondFloraPage["entries"]).Count == 3 && secondFloraPage["nextOffset"].Type == JTokenType.Null,
    "Placed-flora pages must cover the same revision without omission.");
NativeFloraObservation.Samples = NativeFloraObservation.Samples.Reverse().ToArray();
Check((string)Call("forgelink_observe_placed_flora", new JObject(), policy.Ticket())["revision"] == floraRevision,
    "Renderer enumeration order alone must not invalidate a placed-flora revision.");
Check(!(bool)Call("forgelink_observe_placed_flora", new JObject { ["offset"] = 32 }, policy.Ticket())["ok"] &&
    !(bool)Call("forgelink_observe_placed_flora", new JObject { ["offset"] = -1 }, policy.Ticket())["ok"],
    "Invalid or unpinned placed-flora pages must be rejected.");
NativeFloraObservation.Samples[0].X = 2.5f;
Check(!(bool)Call("forgelink_observe_placed_flora", new JObject { ["offset"] = 32, ["revision"] = floraRevision }, policy.Ticket())["ok"],
    "An observed flora change must invalidate subsequent pages.");
NativeFloraObservation.Samples = null;
Check(!(bool)Call("forgelink_observe_placed_flora", new JObject(), policy.Ticket())["ok"],
    "An unready renderer must be reported as unavailable instead of an empty inventory.");
policy.Clear();
Check(!(bool)Call("forgelink_observe_placed_flora", new JObject(), policy.Ticket())["ok"],
    "A chat without an authorized Box must not receive a placed-flora observation.");
policy.SetBox(sceneId, new AiBounds(0, 0, 0, 20, 20, 10));
Check(policy.Resume(sceneId), "The bridge test Box must resume after its read-scope check.");
var terrainPoint = Call("forgelink_sample_terrain", new JObject { ["x"] = 10, ["y"] = 10 }, policy.Ticket());
Check((bool)terrainPoint["ok"] && (float)terrainPoint["z"] == 5 && (double)terrainPoint["layerWeights"]["rock"] == 0.25,
    "Terrain sampling must return the in-box height and live layer weights.");
NativePaintSurface.FailSample = true;
var heightOnly = Call("forgelink_sample_terrain", new JObject { ["x"] = 10, ["y"] = 10 }, policy.Ticket());
Check((bool)heightOnly["ok"] && heightOnly["layerWeights"].Type == JTokenType.Null && (float)heightOnly["z"] == 5,
    "A missing layer sample must not discard a valid height.");
NativePaintSurface.FailSample = false;
JObject Grid(double minX, double minY, double maxX, double maxY, int rows = 3, int columns = 3) => new() {
    ["minX"] = minX, ["minY"] = minY, ["maxX"] = maxX, ["maxY"] = maxY, ["rows"] = rows, ["columns"] = columns };
scene.HeightAt = p => p.x + p.y;
var grid = Call("forgelink_sample_terrain_grid", Grid(0, 0, 20, 20), policy.Ticket());
Check((bool)grid["ok"] && (int)grid["included"] == 3 && (float)grid["values"][0][1] == 10 &&
    (float)grid["values"][1][0] == 10 && grid["values"][1][1].Type == JTokenType.Null &&
    (float)grid["minHeight"] == 0 && (float)grid["maxHeight"] == 10,
    "A grid must retain its X/Y orientation and omit heights outside the three-dimensional box.");
Check(!(bool)Call("forgelink_sample_terrain_grid", Grid(-1, 0, 10, 10), policy.Ticket())["ok"] &&
    !(bool)Call("forgelink_sample_terrain_grid", Grid(0, 0, 20, 20, 16), policy.Ticket())["ok"] &&
    !(bool)Call("forgelink_sample_terrain_grid", Grid(10, 0, 0, 10), policy.Ticket())["ok"],
    "Out-of-box, oversized, and reversed terrain grids must be rejected.");
scene.HeightAt = null;
JObject Paint(double x) => new() { ["layer"] = "rock", ["x"] = x, ["y"] = 10, ["radius"] = 2, ["strength"] = 0.5 };
TaleWorlds.InputSystem.Input.MouseDown = true;
result = Call("forgelink_paint_terrain", Paint(10), policy.Ticket());
Check(!(bool)result["ok"] && NativePaintSurface.Applied == 0, "AI must wait while the user is using the mouse.");
TaleWorlds.InputSystem.Input.MouseDown = false;
result = Call("forgelink_paint_terrain", Paint(19), policy.Ticket());
Check(!(bool)result["ok"] && NativePaintSurface.Applied == 0, "An out-of-box terrain footprint must not be applied.");
NativeTerrainFloraObservation.ScatterPresent = true;
result = Call("forgelink_paint_terrain", Paint(10), policy.Ticket());
Check(!(bool)result["ok"] && NativePaintSurface.Applied == 0, "Ordinary paint must not silently skip a scatter layer's vegetation update.");
NativeTerrainFloraObservation.ScatterPresent = false;
result = Call("forgelink_paint_terrain", Paint(10), policy.Ticket());
Check((bool)result["ok"] && NativePaintSurface.Applied == 1 && NativeTerrainBlend.Applied == 0 && AiDockModel.Events.Last() == "applied",
    "Painting an existing layer must not change its blend settings.");
result = Call("forgelink_erase_terrain", Paint(19), policy.Ticket());
Check(!(bool)result["ok"] && NativePaintSurface.Applied == 1, "An out-of-box erase must not be applied.");
result = Call("forgelink_erase_terrain", Paint(10), policy.Ticket());
Check((bool)result["ok"] && NativePaintSurface.Applied == 2 && AiDockModel.Events.Last() == "applied",
    "A contained erase must apply through the same protected terrain transaction.");
JObject NewLayer(double x, string template = "rock_cliff") => new() { ["template"] = template, ["x"] = x, ["y"] = 10, ["radius"] = 2, ["strength"] = 0.5 };
result = Call("forgelink_create_and_paint_terrain", NewLayer(19), policy.Ticket());
Check(!(bool)result["ok"] && NativeTerrainLayer.Added == 0, "A new layer with an out-of-box brush must not be created.");
result = Call("forgelink_create_and_paint_terrain", NewLayer(10, "unknown"), policy.Ticket());
Check(!(bool)result["ok"] && NativeTerrainLayer.Added == 0, "An uncatalogued template must not be created.");
HostedRoom.IsRunning = true;
result = Call("forgelink_create_and_paint_terrain", NewLayer(10), policy.Ticket());
Check(!(bool)result["ok"] && NativeTerrainLayer.Added == 0, "A new layer must not be created during collaboration.");
Check(!(bool)Call("forgelink_add_layer_flora", new JObject(), policy.Ticket())["ok"] &&
    !(bool)Call("forgelink_set_layer_flora_density", new JObject(), policy.Ticket())["ok"] &&
    !(bool)Call("forgelink_paint_scatter_terrain", new JObject(), policy.Ticket())["ok"],
    "Unsynchronized layer-flora operations must also be rejected on a collaboration host.");
HostedRoom.IsRunning = false;
result = Call("forgelink_create_and_paint_terrain", NewLayer(10), policy.Ticket());
Check((bool)result["ok"] && NativeTerrainLayer.Added == 1 && NativeTerrainBlend.Applied == 1 && NativePaintSurface.Applied == 3 &&
    (double)result["blend"]["smooth"] == 0.5 && (double)result["blend"]["heightScale"] == 0.6 &&
    !(bool)result["blend"]["heightBlend"] && !(bool)result["blend"]["diffuseAlpha"] && !(bool)result["blend"]["triplanar"] &&
    AiDockModel.Events.Last() == "applied",
    "A contained new material layer must be created, painted and logged.");
NativeTerrainLayer.Added = 0;
var scatterArgs = new JObject { ["x"] = 10, ["y"] = 10, ["radius"] = 2, ["strength"] = 0.5 };
result = Call("forgelink_create_scatter_terrain", scatterArgs, policy.Ticket());
Check((bool)result["ok"] && (bool)result["scatter"] && NativeTerrainLayer.Added == 1 &&
    NativeTerrainBlend.Applied == 1 && NativeTerrainBlend.ScatterApplied == 1 && NativeTerrainScatter.Generated == 1,
    "A new scatter layer must use its own flora defaults without changing the ordinary material path.");
NativeTerrainLayer.Added = 0;
var customScatter = new JObject { ["template"] = "rock_cliff", ["layer"] = "local_grass", ["x"] = 10, ["y"] = 10,
    ["radius"] = 2, ["strength"] = .5, ["flora"] = new JArray(new JObject { ["name"] = "tree_safe", ["density"] = 12 }) };
var unsafeName = (JObject)customScatter.DeepClone(); unsafeName["layer"] = "../outside";
Check(!(bool)Call("forgelink_create_custom_scatter_terrain", unsafeName, policy.Ticket())["ok"] && NativeTerrainLayer.Added == 0,
    "Unsafe custom layer names must be rejected before changing the terrain.");
result = Call("forgelink_create_custom_scatter_terrain", customScatter, policy.Ticket());
Check((bool)result["ok"] && (string)result["layer"] == "local_grass" && NativeTerrainFloraConfig.Applied == 1 &&
    (double)result["flora"][0]["density"] == 12 && NativeTerrainLayer.Added == 1,
    "A custom scatter layer must retain its requested name and plant density through the editor transaction.");
NativeTerrainLayer.Added = 0;
JObject Raise(double x) => new() { ["x"] = x, ["y"] = 10, ["radius"] = 2, ["amount"] = 0.2 };
TaleWorlds.InputSystem.Input.MouseDown = true;
result = Call("forgelink_raise_terrain", Raise(10), policy.Ticket());
Check(!(bool)result["ok"] && NativeTerrainHeight.Applied == 0, "AI height edits must wait while the user is using the mouse.");
TaleWorlds.InputSystem.Input.MouseDown = false;
result = Call("forgelink_raise_terrain", Raise(19), policy.Ticket());
Check(!(bool)result["ok"] && NativeTerrainHeight.Applied == 0, "An out-of-box height footprint must not be applied.");
result = Call("forgelink_raise_terrain", Raise(10), policy.Ticket());
Check((bool)result["ok"] && NativeTerrainHeight.Applied == 1 && AiDockModel.Events.Last() == "applied", "A valid height edit must apply once and be logged.");
result = Call("forgelink_lower_terrain", Raise(10), policy.Ticket());
Check((bool)result["ok"] && NativeTerrainHeight.Applied == 2 && AiDockModel.Events.Last() == "applied", "A valid lowering edit must apply and be logged.");
JObject Smooth(double x, JToken passes = null) => new() { ["x"] = x, ["y"] = 10, ["radius"] = 2, ["strength"] = 0.2, ["passes"] = passes ?? 2 };
TaleWorlds.InputSystem.Input.MouseDown = true;
Check(!(bool)Call("forgelink_smooth_terrain", Smooth(10), policy.Ticket())["ok"] && NativeTerrainHeight.Smoothed == 0,
    "AI smoothing must wait while the user is operating the mouse.");
TaleWorlds.InputSystem.Input.MouseDown = false;
Check(!(bool)Call("forgelink_smooth_terrain", Smooth(19), policy.Ticket())["ok"] &&
    !(bool)Call("forgelink_smooth_terrain", Smooth(10, 1.5), policy.Ticket())["ok"] && NativeTerrainHeight.Smoothed == 0,
    "An out-of-box footprint or non-integer smoothing pass count must be rejected before editing.");
result = Call("forgelink_smooth_terrain", Smooth(10), policy.Ticket());
Check((bool)result["ok"] && NativeTerrainHeight.Smoothed == 1 && AiDockModel.Events.Last() == "applied",
    "A valid smoothing brush must be applied once and logged.");
JObject Flatten(double x, double target) => new() { ["x"] = x, ["y"] = 10, ["radius"] = 2, ["strength"] = 0.2, ["passes"] = 2, ["target"] = target };
TaleWorlds.InputSystem.Input.MouseDown = true;
Check(!(bool)Call("forgelink_flatten_terrain", Flatten(10, 5), policy.Ticket())["ok"] && NativeTerrainHeight.Flattened == 0,
    "Flattening must wait while the user is operating the mouse.");
TaleWorlds.InputSystem.Input.MouseDown = false;
Check(!(bool)Call("forgelink_flatten_terrain", Flatten(19, 5), policy.Ticket())["ok"] &&
    !(bool)Call("forgelink_flatten_terrain", Flatten(10, 11), policy.Ticket())["ok"] && NativeTerrainHeight.Flattened == 0,
    "An out-of-box flattening footprint or target must be rejected before editing.");
result = Call("forgelink_flatten_terrain", Flatten(10, 5), policy.Ticket());
Check((bool)result["ok"] && NativeTerrainHeight.Flattened == 1 && AiDockModel.Events.Last() == "applied",
    "A valid flattening brush must be applied once and logged.");
JObject Flora(double x, string kind = "tree_safe") => new() { ["kind"] = kind, ["x"] = x, ["y"] = 10 };
result = Call("forgelink_place_flora", Flora(10), policy.Ticket());
Check(!(bool)result["ok"] && ((string)result["error"]).Contains("Box 外") && NativePlacedFlora.Added == 0 && AiDockModel.Events.Last() == "rejected",
    "A valid in-box flora request must fail closed and explain the potential effect on outside scatter.");
// Enable the stub only to retain coverage of the dormant implementation's
// bounds, coordination and argument checks. Product placement stays disabled.
NativePlacedFlora.AutomaticPlacementEnabled = true;
TaleWorlds.InputSystem.Input.MouseDown = true;
Check(!(bool)Call("forgelink_place_flora", Flora(10), policy.Ticket())["ok"] && NativePlacedFlora.Added == 0,
    "Flora placement must wait while the user operates the editor.");
TaleWorlds.InputSystem.Input.MouseDown = false;
Check(!(bool)Call("forgelink_place_flora", Flora(19.5), policy.Ticket())["ok"] &&
    !(bool)Call("forgelink_place_flora", Flora(10, "unknown"), policy.Ticket())["ok"] && NativePlacedFlora.Added == 0,
    "An out-of-box flora volume or unsearched kind must be rejected before mutation.");
var overScale = Flora(10); overScale["scale"] = 2.5;
Check(!(bool)Call("forgelink_place_flora", overScale, policy.Ticket())["ok"] && NativePlacedFlora.Added == 0,
    "An unsupported flora scale must be rejected before mutation.");
HostedRoom.IsRunning = true;
Check(!(bool)Call("forgelink_place_flora", Flora(10), policy.Ticket())["ok"] && NativePlacedFlora.Added == 0,
    "Unsynchronized flora must not be placed during collaboration.");
HostedRoom.IsRunning = false;
var variedFlora = Flora(10); variedFlora["scale"] = 0.8; variedFlora["rotationDegrees"] = 45;
result = Call("forgelink_place_flora", variedFlora, policy.Ticket());
Check((bool)result["ok"] && NativePlacedFlora.Added == 1 && Math.Abs(NativePlacedFlora.Scale - 0.8) < 0.001 && NativePlacedFlora.Degrees == 45 && AiDockModel.Events.Last() == "applied",
    "A fully enclosed searched flora kind must be placed and logged once.");
NativePlacedFlora.AutomaticPlacementEnabled = false;
var terrainCapabilities = (JArray)Call("forgelink_scene_status", new JObject(), policy.Ticket())["capabilities"];
Check(!terrainCapabilities.Any(value => (string)value == "place_flora"), "Disabled flora placement must not be advertised as available.");
Check(terrainCapabilities.Any(value => (string)value == "smooth_terrain") && terrainCapabilities.Any(value => (string)value == "flatten_terrain"),
    "Scene status must advertise the connected smoothing and flattening tools.");
var oldTicket = policy.Ticket(); policy.Pause();
result = Call("forgelink_move_object", Move(revision, 11), oldTicket);
Check(!(bool)result["ok"] && inside.GetGlobalFrame().origin.x == 10, "Pause must reject previously queued edits.");
policy.Resume(sceneId); Session.IsActive = true; HostedRoom.IsRunning = false;
result = Call("forgelink_move_object", Move(revision, 11), policy.Ticket());
Check(!(bool)result["ok"] && inside.GetGlobalFrame().origin.x == 10, "A multiplayer guest must not use AI to bypass the save restriction.");
Session.IsActive = false;
for (int i = 0; i < 120; i++) _ = new GameEntity(scene, "target_" + i, new Vec3(5, 5, 3), new Vec3(0.25f, 0.25f, 0.25f));
_ = new GameEntity(scene, "target_outside", new Vec3(21, 5, 3), new Vec3(1, 1, 1));
var page1 = Call("forgelink_list_objects", new JObject { ["query"] = "TARGET_", ["limit"] = 30 }, policy.Ticket());
var page2 = Call("forgelink_list_objects", new JObject { ["query"] = "target_", ["limit"] = 30, ["offset"] = (int)page1["nextOffset"] }, policy.Ticket());
var lastPage = Call("forgelink_list_objects", new JObject { ["query"] = "target_", ["limit"] = 30, ["offset"] = 90 }, policy.Ticket());
Check((bool)page1["ok"] && (bool)page1["truncated"] && (int)page1["nextOffset"] == 30 &&
    ((JArray)page1["objects"]).Count == 30 && ((JArray)page2["objects"]).Count == 30 &&
    !((JArray)page1["objects"]).Select(item => (string)item["id"]).Intersect(((JArray)page2["objects"]).Select(item => (string)item["id"])).Any() &&
    ((JArray)lastPage["objects"]).Count == 30 && lastPage["nextOffset"].Type == JTokenType.Null,
    "Object lookup must paginate matching contained objects without leaking out-of-box entries.");
Check(!(bool)Call("forgelink_list_objects", new JObject { ["offset"] = -1 }, policy.Ticket())["ok"] &&
    !(bool)Call("forgelink_list_objects", new JObject { ["limit"] = 101 }, policy.Ticket())["ok"],
    "Invalid object pagination must be rejected.");
policy.SetWholeTerrain(sceneId, new AiBounds(0, 0, -1000000, 40, 40, 1000000));
Check(policy.Resume(sceneId), "The matching whole-terrain test scope must resume.");
var wholeStatus = Call("forgelink_scene_status", new JObject(), policy.Ticket());
Check((string)wholeStatus["scope"] == "whole_terrain", "A confirmed whole-terrain scope must be visible to the agent.");
scene.NodeSize = 30;
var changedWhole = Call("forgelink_scene_status", new JObject(), policy.Ticket());
Check(!(bool)changedWhole["ok"] && !policy.HasBox && policy.Paused,
    "Changing terrain size after confirmation must revoke the full-terrain scope before any new operation.");
policy.SetBox(sceneId, new AiBounds(0, 0, 0, 20, 20, 10)); Check(policy.Resume(sceneId), "First chat must retain its region.");
var chatHub = (AiConversationHub)type.GetField("hub", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
chatHub.NewChat();
var secondPolicy = (AiEditPolicy)type.GetField("Policy", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
secondPolicy.SetBox(sceneId, new AiBounds(30, 0, 0, 50, 20, 10)); Check(secondPolicy.Resume(sceneId), "Second chat must have its own region.");
var movingHandle = new AiBoxHandle { Bounds = new AiBounds(10, 0, 0, 30, 20, 10) };
type.GetField("boxHandle", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, movingHandle);
type.GetField("previousBox", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, new AiBounds(30, 0, 0, 50, 20, 10));
type.GetMethod("SyncBox", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { scene });
Check(secondPolicy.Paused && !(bool)type.GetMethod("PrepareTaskRange", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null),
    "An overlapping moved Box must stop its chat and cannot reactivate its previous range.");
var overlapStatus = Call("forgelink_scene_status", new JObject(), secondPolicy.Ticket());
Check((string)overlapStatus["scope"] == "no_box" && (bool)overlapStatus["paused"],
    "An invalid moved Box must not report its old valid coordinates as the current editable range.");
movingHandle.Bounds = new AiBounds(35, 0, 0, 55, 20, 10);
type.GetMethod("SyncBox", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { scene });
Check((bool)type.GetMethod("PrepareTaskRange", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null), "A corrected Box must become valid.");
chatHub.SelectChat(0);
Check(ReferenceEquals(type.GetField("Policy", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null), policy) && !policy.Paused &&
    type.GetField("boxHandle", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null) == null,
    "Switching chats must restore the first chat's independent policy and handle.");
chatHub.SelectChat(1);
Check(ReferenceEquals(type.GetField("Policy", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null), secondPolicy) &&
    ReferenceEquals(type.GetField("boxHandle", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null), movingHandle),
    "Switching back must restore the second chat's Box.");
chatHub.NewChat();
var thirdPolicy = (AiEditPolicy)type.GetField("Policy", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
var thirdModel = (AiDockModel)type.GetField("model", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
double boxCosine = Math.Sqrt(0.5);
var originalRotated = AiBounds.FromFrame(80, 10, 5, 20 * boxCosine, 20 * boxCosine, 0, -10 * boxCosine, 10 * boxCosine, 0, 0, 0, 10);
var mirroredRotated = AiBounds.FromFrame(80, 10, 5, 20 * boxCosine, -20 * boxCosine, 0, 10 * boxCosine, 10 * boxCosine, 0, 0, 0, 10);
AiBoxHandle.NextBounds = originalRotated;
SceneView.HitGround = true;
thirdModel.PickBox(); AiEditorBridge.Tick();
TaleWorlds.InputSystem.Input.PressLeft = true; AiEditorBridge.Tick();
var generatedStatus = Call("forgelink_scene_status", new JObject(), thirdPolicy.Ticket());
Check(thirdPolicy.HasBox && (string)generatedStatus["scope"] == "box" && (bool)generatedStatus["paused"],
    "A Box placed in a newly created chat must belong to that chat before its first task is sent.");
Check(thirdPolicy.Resume(sceneId), "Sending that chat's new task must be able to enable its generated Box.");
var beforeRotation = thirdPolicy.Ticket();
var thirdHandle = (AiBoxHandle)type.GetField("boxHandle", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
thirdHandle.Bounds = mirroredRotated;
type.GetMethod("SyncBox", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { scene });
var rotatedStatus = Call("forgelink_scene_status", new JObject(), thirdPolicy.Ticket());
Check(thirdPolicy.Paused && thirdPolicy.Ticket().Generation != beforeRotation.Generation &&
    rotatedStatus["box"]?["axes"] is JArray rotatedAxes && (double)rotatedAxes[0][1] < 0,
    "Changing orientation must update the actual Box even when its world-axis envelope stays unchanged.");
Check(thirdPolicy.Resume(sceneId), "A new task must enable the changed rotated Box.");
chatHub.SelectChat(0); chatHub.SelectChat(2);
Check(!thirdPolicy.Paused && (string)Call("forgelink_scene_status", new JObject(), thirdPolicy.Ticket())["scope"] == "box",
    "Switching between chats must retain the generated range and running state.");
thirdPolicy.Clear();
var recoveredStatus = Call("forgelink_scene_status", new JObject(), thirdPolicy.Ticket());
Check((string)recoveredStatus["scope"] == "box" && thirdPolicy.Paused && thirdPolicy.HasBox,
    "An existing same-scene Box must restore a lost policy binding without silently resuming edits.");
MBEditor._editorScene = new Scene(); AiEditorBridge.Tick();
string reopenedId = (string)type.GetMethod("SceneIdentity", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null);
bool secondRestored = secondPolicy.TryGetBox(reopenedId, out var restoredSecond), thirdRestored = thirdPolicy.TryGetBox(reopenedId, out var restoredThird);
Check(policy.HasBox && secondRestored && thirdRestored && policy.Paused && secondPolicy.Paused && thirdPolicy.Paused &&
    restoredSecond.MinX == 35 && restoredThird.SameShape(mirroredRotated, 0.001),
    "Reopening the same map must restore each saved chat's own Box, but leave every task paused: " +
    $"first={policy.HasBox}, second={secondRestored}/{restoredSecond.MinX}, third={thirdRestored}/{restoredThird.SameShape(mirroredRotated, 0.001)}, " +
    $"paused={policy.Paused}/{secondPolicy.Paused}/{thirdPolicy.Paused}.");
thirdModel.ClearBox();
MBEditor._editorScene = new Scene { Name = "other_scene" }; AiEditorBridge.Tick();
Check(!secondPolicy.HasBox && !thirdPolicy.HasBox, "A saved Box from another map must not be loaded into this scene.");
MBEditor._editorScene = new Scene(); AiEditorBridge.Tick();
reopenedId = (string)type.GetMethod("SceneIdentity", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null);
Check(secondPolicy.TryGetBox(reopenedId, out _) && !thirdPolicy.HasBox && secondPolicy.Paused,
    "Returning to a map must restore the remaining chat's Box but must not recreate a cleared one.");
chatHub.SelectChat(1);
AiBoxHandle ActiveHandle() => (AiBoxHandle)type.GetField("boxHandle", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
void PollBox() { type.GetField("nextBoxPoll", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, 0L); AiEditorBridge.Tick(); }
// A failed frame read must only revoke access. Reopening should still find the saved range.
ActiveHandle().FailRead = true; PollBox();
Check(!secondPolicy.HasBox && secondPolicy.Paused, "A temporarily invalid handle continued to grant access.");
MBEditor._editorScene = new Scene(); AiEditorBridge.Tick();
Check(secondPolicy.HasBox && ActiveHandle() != null, "A failed read erased the chat's Box.");
// The user's Delete can arrive while a transform has not been flushed to disk.
ActiveHandle().Bounds = new AiBounds(41, 0, 0, 61, 20, 10); PollBox();
var deletionId = (string)type.GetMethod("SceneIdentity", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null);
Check(secondPolicy.Resume(deletionId), "Expected a running second chat before Delete.");
var deleted = ActiveHandle(); deleted.Detached = true; PollBox();
Check(secondPolicy.Paused && !secondPolicy.HasBox && ActiveHandle() == null, "Native Delete must forget the handle and revoke editing.");
MBEditor._editorScene = new Scene(); AiEditorBridge.Tick();
Check(!secondPolicy.HasBox && ActiveHandle() == null && policy.HasBox, "Native Delete was undone by a pending save or deleted another chat's Box.");
// New boxes can still be saved after a deletion. A normal scene teardown is not Delete.
AiBoxHandle.NextBounds = new AiBounds(45, 0, 0, 65, 20, 10);
var secondModel = (AiDockModel)type.GetField("model", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
secondModel.PickBox(); AiEditorBridge.Tick(); TaleWorlds.InputSystem.Input.PressLeft = true; AiEditorBridge.Tick();
ActiveHandle().Detached = true; MBEditor._editorScene = null; AiEditorBridge.Tick();
MBEditor._editorScene = new Scene(); AiEditorBridge.Tick();
Check(ActiveHandle()?.Bounds.MinX == 45 && secondPolicy.HasBox && secondPolicy.Paused, "Changing scenes erased a replacement Box.");
AiEditorBridge.Close();
AiEditorBridge.Tick();
var autoRestoredPolicy = (AiEditPolicy)type.GetField("Policy", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
Check(type.GetField("hub", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null) != null && autoRestoredPolicy.HasBox &&
    autoRestoredPolicy.Paused && !NativeAiDock.IsActive,
    "Opening a map with saved Boxes must restore them without opening the AI dock or starting an AI task.");
AiEditorBridge.Close();
Console.WriteLine("PASS: editor bridge applies and logs contained moves/copies, rejects stale versions, out-of-box geometry, pause, and guest edits");

namespace TaleWorlds.Library
{
    public struct Vec3 { public float x,y,z; public Vec3(float x,float y,float z){this.x=x;this.y=y;this.z=z;} }
    public struct Vec2 { public float x,y; public Vec2(float x,float y){this.x=x;this.y=y;} }
    public struct Vec2i { public int X,Y; public Vec2i(int x,int y){X=x;Y=y;} }
    public struct Mat3 { public Vec3 s,f,u; public static Mat3 Identity => new() {s=new Vec3(1,0,0),f=new Vec3(0,1,0),u=new Vec3(0,0,1)}; }
    public struct MatrixFrame { public Mat3 rotation; public Vec3 origin; public static MatrixFrame Identity => new() { rotation=Mat3.Identity }; }
}
namespace TaleWorlds.InputSystem
{
    public enum InputKey { Escape, LeftMouseButton }
    public static class Input { public static bool MouseDown, PressLeft; public static bool IsKeyPressed(InputKey key) { if(key!=InputKey.LeftMouseButton || !PressLeft)return false; PressLeft=false; return true; } public static bool IsKeyDown(InputKey key) => MouseDown; }
}
namespace TaleWorlds.Engine
{
    [Flags] public enum EntityFlags { DontSaveToScene=1, NonModifiableFromEditor=2, IsHelper=4 }
    public enum BodyFlags { None }
    public struct PhysicsMaterial { public bool IsValid => true; public string Name => "stone"; }
    public struct BoundingBox { public Vec3 min,max; }
    public sealed class Scene
    {
        private static ulong next=1; public UIntPtr Pointer=(UIntPtr)next++; public readonly List<GameEntity> Entities=new();
        public string Name="test_scene"; public string GetName()=>Name; public string GetModulePath()=>"module";
        public PhysicsMaterial GetTerrainPhysicsMaterialAtLayer(int index)=>new();
        public void GetEntities(ref List<GameEntity> values)=>values.AddRange(Entities);
        public bool ContainsTerrain => true;
        public float NodeSize=40;
        public void GetTerrainData(out Vec2i nodes,out float size,out int layers,out int version) { nodes=new Vec2i(1,1); size=NodeSize; layers=1; version=1; }
        public Func<Vec2,float> HeightAt;
        public float GetTerrainHeight(Vec2 position)=>HeightAt == null ? 5 : HeightAt(position);
        public static Scene CreateNewScene(bool initialize,bool fluids,string sceneName=null)=>new();
        public void ClearAll() { Entities.Clear(); Pointer=UIntPtr.Zero; }
    }
    public sealed class SceneView { public static bool HitGround; public bool ProjectedMousePositionOnGround(out Vec3 point,out Vec3 normal,bool visible,BodyFlags flags,bool occluded) { point=normal=default; return HitGround; } }
    public sealed class GameEntity
    {
        private static ulong next=10; private readonly string prefab; private readonly Vec3 half; private readonly Scene scene; private MatrixFrame frame;
        public static bool ScratchAddsScripts, ScratchAddsChild, CreatedAddsScripts; public bool HasScript;
        public UIntPtr Pointer {get;private set;}=(UIntPtr)next++; public GameEntity Parent {get;set;} public EntityFlags EntityFlags {get;set;}
        public bool HasScene()=>scene.Entities.Contains(this);
        public UIntPtr GetScenePointer()=>HasScene()?scene.Pointer:UIntPtr.Zero;
        public int ChildCount=>scene.Entities.Count(value=>value.Parent==this);
        public GameEntity GetChild(int index)=>scene.Entities.Where(value=>value.Parent==this).ElementAt(index);
        public string Name {get;set;}
        public GameEntity(Scene scene,string prefab,Vec3 origin,Vec3 half) {this.scene=scene;this.prefab=prefab;this.half=half;frame=new MatrixFrame {origin=origin,rotation=Mat3.Identity};scene.Entities.Add(this);}
        public void GetChildrenRecursive(ref List<GameEntity> children) { foreach (var child in scene.Entities.Where(value=>value.Parent==this)) { children.Add(child); child.GetChildrenRecursive(ref children); } }
        public void SetBoundingboxDirty() { }
        public string GetPrefabName()=>prefab; public MatrixFrame GetGlobalFrame()=>frame;
        public static bool PrefabExists(string prefab)=>prefab=="rock_safe" || prefab=="fence_a";
        public static GameEntity Instantiate(Scene scene,string prefab,MatrixFrame frame,bool callbacks) { var source=scene.Entities.FirstOrDefault(value=>value.prefab==prefab); var result=new GameEntity(scene,prefab,frame.origin,source?.half ?? new Vec3(1,1,1)); result.frame=frame; result.HasScript=callbacks ? CreatedAddsScripts : ScratchAddsScripts; if(!callbacks && ScratchAddsChild) _=new GameEntity(scene,"child",frame.origin,new Vec3(0.5f,0.5f,0.5f)) { Parent=result }; return result; }
        public void Remove(int reason) { scene.Entities.Remove(this); Pointer=UIntPtr.Zero; }
        public BoundingBox GetGlobalBoundingBox()=>new() {min=new Vec3(frame.origin.x-half.x,frame.origin.y-half.y,frame.origin.z-half.z),max=new Vec3(frame.origin.x+half.x,frame.origin.y+half.y,frame.origin.z+half.z)};
        public void SetGlobalFrame(MatrixFrame value,bool teleport)=>frame=value;
        public void UpdateTriadFrameForEditor(){} public void UpdateTriadFrameForEditorForAllChildren(){}
    }
}
namespace TaleWorlds.MountAndBlade
{
    public static class MBEditor { public static Scene _editorScene; public static bool IsEditModeOn=true; public static bool Helpers=true; public static bool HelpersEnabled()=>Helpers; public static bool IsEditorMissionOn()=>false; public static SceneView GetEditorSceneView()=>new(); }
}
namespace ForgeLink.Protocol { internal static class ManagedScriptCatalogWire { public static bool ValidPrefabName(string name)=>!string.IsNullOrEmpty(name); } }
namespace ForgeLink.Editor
{
    internal static class Config { public static string DirectoryName => Path.Combine(Path.GetTempPath(), "ForgeToolsBridgeTests"); }
    internal sealed class AiDockModel
    {
        private readonly Func<string> sceneIdentity; private readonly AiEditPolicy policy; private readonly Action pickBox, clearBox;
        public static readonly List<string> Events=new(), TickOrder=new(); public static bool RecordingForTest, TraceTickOrder;
        public bool IsConnected=>true; public bool IsRecording=>RecordingForTest;
        public string Status { get; private set; } = "";
        public string RecordButtonText=>"开始记录"; public Action BeforeObservationStop; public Action<string> ObservationStatus;
        public Action<string,string,string> ObservationOperation; public Func<AiDockModel> SharedRecorder;
        public AiObservationJournal Observation=>null;
        public AiDockModel(Func<string> id,Func<string> name,Func<string,JObject,AiEditTicket,JObject> execute,AiEditPolicy policy,string root,Action pick,Action select,Func<Task<AiCapture>> capture,object skill=null,Func<string,Task<AiCapture>> captureObservation=null,Func<bool> userEditing=null,Func<string> savedSceneFile=null,Func<bool> prepareTaskRange=null,string defaultRecording=null,Func<AiBounds?> wholeTerrain=null,Action clearBox=null,string chatId=null,Func<JObject,Task<AiCapture[]>> captureBox=null,Func<string,JObject,Task<JObject>> readObjects=null){sceneIdentity=id; this.policy=policy; pickBox=pick; this.clearBox=clearBox;}
        public void PickBox(){pickBox();}
        public void ClearBox(){policy.Pause();clearBox();policy.Clear();}
        public void ToggleRecording(){} public void ChooseObservationDirectory(IntPtr owner){}
        public void StopRecording(string reason,bool captureEnd=true){}
        public void Tick(){} public void DrainUi(){} public bool TryTickEdit(){if(TraceTickOrder)TickOrder.Add("ai");return false;} public void Dispose(){} public void ShowStatus(string value){Status=value;} public void SetPickedBox(double ax,double ay,double az,double bx,double by,double bz){}
        public void Pause(){policy.Pause();}
        public bool BeginBoxPlacement(){Pause();return true;} public bool WaitingForInitialBox=>false;
        public void InvalidateGeneratedBox(){policy.Clear();} public void BoxPlacementFailed(string reason){policy.Pause();Status=reason;}
        public bool SetGeneratedBox(AiBounds bounds,bool created) { try { policy.SetBox(sceneIdentity(),bounds); return true; } catch(Exception e) { policy.Pause(); Status=e.Message; return false; } }
        public string BeginOperation(string op,string detail) { Events.Add("requested"); return Guid.NewGuid().ToString("D"); }
        public void EndOperation(string id,string op,string state,string detail) { Events.Add(state); ObservationOperation?.Invoke(op,state,detail); }
    }
    internal sealed class AiObservationJournal { public void Add(string kind,JObject data){} }
    internal sealed class AiChatStore { public AiChatStore(string root){} }
    internal sealed class AiConversationHub : IDisposable
    {
        private readonly List<AiDockModel> models = new(); private readonly Func<string,AiDockModel> factory; private readonly Action<AiDockModel> select;
        public AiConversationHub(AiChatStore store,Func<string,AiDockModel> factory,Action<AiDockModel> select) { this.factory=factory; this.select=select; NewChat(); }
        public void NewChat() { var model=factory("test-chat-"+models.Count); models.Add(model); select(model); }
        public void SelectChat(int index)=>select(models[index]);
        public bool AnyConnected=>models.Any(model=>model.IsConnected);
        public void Tick(Action<AiDockModel,Action> context) { foreach(var model in models) { context(model,model.DrainUi); context(model,()=>model.TryTickEdit()); } }
        public void PauseAll(){foreach(var model in models) model.Pause();} public void Dispose(){foreach(var model in models) model.Dispose();}
    }
    internal static class NativeAiDock { public static bool IsActive; public static void Open(IntPtr w,AiConversationHub m){} public static void Tick(IntPtr w,AiConversationHub m){} public static void Close(IntPtr w){} }
    internal static class NativeMenu { public static IntPtr EditorWindow()=>IntPtr.Zero; public static IntPtr EditorWindowHandle()=>IntPtr.Zero; public static void ShowStatus(string message){} }
    internal static class Log { public static void Write(string message){} public static void FileOnly(string message){} }
    internal sealed class AiCapture { }
    internal sealed class AiBoxStore
    {
        private static readonly Dictionary<string,AiBounds> saved=new(); private readonly string root;
        public static bool AnyForScene(string chats,string scene)=>saved.Keys.Any(key=>key.StartsWith(chats+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&key.EndsWith("|"+scene,StringComparison.Ordinal));
        public AiBoxStore(string root){this.root=root;} public AiBounds? Load(string scene)=>saved.TryGetValue(root+"|"+scene,out var value)?value:(AiBounds?)null;
        public void Save(string scene,AiBounds bounds){saved[root+"|"+scene]=bounds;} public void Delete(string scene){saved.Remove(root+"|"+scene);}
    }
    internal sealed class AiBoxHandle
    {
        public static AiBounds NextBounds=new(0,0,0,1,1,1);
        public AiBounds Bounds=new(0,0,0,1,1,1);
        public static AiBoxHandle Create(Scene scene,Vec3 point)=>new() {Bounds=NextBounds};
        public static AiBoxHandle Restore(Scene scene,AiBounds bounds)=>new() {Bounds=bounds};
        public bool Detached, FailRead;
        public bool RemovedFrom(Scene scene)=>Detached;
        public AiBounds ReadBounds(Scene scene)=>Detached||FailRead ? throw new InvalidOperationException() : Bounds;
        public void Select(Scene scene){} public void Remove(Scene scene){}
        public void SyncHelperVisibility(Scene scene,bool enabled){ LastHelperVisibility=enabled; }
        public bool? LastHelperVisibility;
    }
    internal static class RemoteGizmo { public static int Drawn; public static void DrawBox(AiBounds bounds){ Drawn++; } }
    internal static class AiScreenshot { public static Task<AiCapture> CaptureAsync(string root)=>Task.FromResult(new AiCapture()); public static Task<AiCapture> CapturePreviewAsync(string root)=>Task.FromResult(new AiCapture()); }
    internal static class AiBoxObservation { public static bool MainCameraTemporarilyUnavailable=>false; public static void Tick(Scene scene,string id){} public static void CancelAll(){} public static Task<AiCapture[]> Begin(Scene scene,string id,AiEditPolicy p,AiBounds b,AiBoxCameraPlan[] plans,string root)=>Task.FromResult(Array.Empty<AiCapture>()); }
    internal static class AiEditorObservation { public static int HoverInvalidations; public static void Tick(AiDockModel model,Scene scene){if(AiDockModel.TraceTickOrder)AiDockModel.TickOrder.Add("observation");} public static void Finish(AiDockModel model,Scene scene){} public static void Abandon(AiDockModel model,string completion){} public static void InvalidateHover(){HoverInvalidations++;} public static void Reset(){} }
    internal static class AiPrefabCatalog { public static object Find(string root,string name)=>name=="rock_safe" ? new object() : null; }
    internal static class AiTerrainTemplateCatalog { public static object Find(string root,string name)=>name=="rock_cliff" ? new object() : null; }
    internal static class AiScatterPreset { public const string Name="flora_habitat_a"; public static readonly string[] Kinds={"tree_safe"}; public const float MaximumScale=1.75f; public static void Verify(string root) {} }
    internal static class AiScatterBounds { public static AiBounds ForBrush(object heights,double radius,AiBounds box,double x,double y,double brushRadius,double spacing)=>box; }
    internal static class NativeTerrainScatter { public static int Generated; public static void AssertReady(Scene scene) {} public static void CheckOtherLayersReady(Scene scene,int layer) {} public static void CheckOtherLayersReadyForExisting(Scene scene,int layer) {} public static void InitializeConfiguredNewLayer(Scene scene,int layer,AiBounds box,double radius) {} public static void InitializeConfiguredExistingLayer(Scene scene,int layer,AiBounds box,double radius) {} public static void AssertTargetPositions(Scene scene,int layer,AiBounds box,double radius) {} public static int GenerateNewLayer(Scene scene,int layer,AiBounds box,double radius) { Generated++; return 1; } public static int GenerateNewLayerAllSeasons(Scene scene,int layer,AiBounds box,double radius) { Generated++; return 1; } public static int GenerateExistingLayerAllSeasons(Scene scene,int layer,AiBounds box,double radius) { Generated++; return 1; } }
    internal static class NativeTerrainFloraConfig { internal sealed class Prepared {} public static int Applied; public static Prepared Prepare(Scene scene,AiLayerFloraSpec[] specs)=>new(); public static void AssertExistingEmptyLayerReady(Scene scene,int layer) {} public static void AssertExistingLayerReady(Scene scene,int layer,bool empty) {} public static void ApplyNewLayer(Scene scene,int layer,Prepared prepared) { Applied++; } public static int ApplyExistingLayer(Scene scene,int layer,Prepared prepared) { Applied++; return 4; } public static int ApplyDensities(Scene scene,int layer,Prepared prepared) => 4; }
    internal static class AiLayerFloraFootprint { public static AiBounds? RequireInside(object paint,object heights,int layer,double radius,AiBounds box)=>null; }
    internal static class AiFloraCatalog
    {
        internal sealed class Entry { public string Name; }
        private static readonly Entry Tree = new() { Name = "tree_safe" };
        public static Entry Find(string root,string name)=>name=="tree_safe" ? Tree : null;
        public static Entry[] FindMany(string root,IEnumerable<string> names)=>names.Select(name=>Find(root,name)).ToArray();
    }
    internal static class NativePlacedFlora
    {
        public static bool AutomaticPlacementEnabled;
        public const string PlacementDisabledReason = "独立植被自动放置暂不可用：编辑器可能同时改变 Box 外已有的散射植被。请先手动放置。";
        public static int Added; public static float Scale, Degrees;
        public static AiBounds Measure(Scene scene,AiFloraCatalog.Entry entry,float x,float y,float z,float scale)=>new(x-scale,y-scale,z-scale,x+scale,y+scale,z+scale);
        public static void Add(Scene scene,string kind,float x,float y,float z,float scale,float degrees) { Added++; Scale=scale; Degrees=degrees; }
    }
    internal static class ManagedScriptCatalog { public static string[] Requirements(GameEntity entity)=>entity.HasScript ? new[] { "test_script" } : Array.Empty<string>(); }
    internal static class NativePaintSurface
    {
        public static int Applied; public static bool FailSample; public static string[] ReadLayerNames(Scene scene)=>NativeTerrainLayer.Added == 0 ? new[] { "rock" } : new[] { "rock", NativeTerrainLayer.LastTemplate };
        public static Dictionary<string,double> SamplePoint(Scene scene,float x,float y) => FailSample ? throw new InvalidOperationException() : new() { ["rock"] = 0.25 };
        public sealed class Snapshot { public string Fingerprint()=>"same"; }
        public static Snapshot Capture(Scene scene,string schema)=>new();
        public static Snapshot CaptureSelected(Scene scene,string schema,int slot)=>new();
        public static void ApplySelectedSnapshot(Scene scene,object before,object after,int slot)=>Applied++;
    }
    internal sealed class AiTerrainPaintPlan
    {
        public object Proposed=new(); public int ChangedSamples=1; public double Margin=1; public AiBounds Affected;
        public static AiTerrainPaintPlan Create(object before,int layer,double x,double y,double radius,double strength,AiBounds box,Func<double,double,double> height,bool erase=false)
        { if(!box.ContainsFootprint(x,y,radius,1)) throw new InvalidOperationException("out of bounds"); return new AiTerrainPaintPlan { Affected=new AiBounds(x-radius,y-radius,height(x,y),x+radius,y+radius,height(x,y)) }; }
    }
    internal sealed class AiTerrainLayerPlan
    {
        public object Empty=new(); public AiTerrainPaintPlan Brush; public string Name;
        public static AiTerrainLayerPlan Create(object before,string[] names,string template,double x,double y,double radius,double strength,AiBounds box,Func<double,double,double> height)
        => new() { Name=template, Brush=AiTerrainPaintPlan.Create(before,names.Length+1,x,y,radius,strength,box,height) };
        public void VerifyAdded(object after,string[] names) { if(names.Length!=2 || names[1]!=Name) throw new InvalidOperationException(); }
        public int VerifyPainted(object after,string[] names,Func<double,double,double> height) { VerifyAdded(after,names); return 1; }
    }
    internal static class NativeTerrainLayer { public static int Added; public static string LastTemplate; public static IntPtr AddEmpty(Scene scene,string template,int layers) { Added++; LastTemplate=template; return new IntPtr(1); } public static IntPtr AddEmptyNamed(Scene scene,string template,string name,int layers) { Added++; LastTemplate=name; return new IntPtr(1); } }
    internal static class NativeTerrainBlend
    {
        public static int Applied, ScatterApplied;
        public static bool FailObservation;
        internal static JArray ObserveLayerSettings(Scene scene)
        {
            if (FailObservation) throw new InvalidOperationException("模拟不可读取");
            return new JArray(NativePaintSurface.ReadLayerNames(scene).Select(name => new JObject { ["name"] = name,
                ["seasons"] = new JArray(new JObject { ["seasonIndex"] = 0, ["floraLayerFlag"] = true }) }));
        }
        public static void ApplyNewLayerDefaults(Scene scene,int layer,IntPtr source) { if (source == IntPtr.Zero) throw new Exception(); Applied++; }
        public static void ApplyNewScatterDefaults(Scene scene,int layer,IntPtr source) { if (source == IntPtr.Zero) throw new Exception(); ScatterApplied++; }
        public static void EnableExistingFloraLayer(Scene scene,int layer) { ScatterApplied++; }
    }
    internal static class NativeTerrainFloraObservation
    {
        internal static bool ScatterPresent;
        internal static bool HasUnaccountedInheritedFlora(Scene scene,string layer)=>false;
        internal static JObject Read(Scene scene,string layer,int offset,string revision)
        {
            if (offset > 0 && revision == null) throw new ArgumentException("缺少版本。");
            return new JObject { ["ok"] = true, ["layer"] = layer, ["total"] = ScatterPresent ? 1 : 0,
                ["entries"] = new JArray(new JObject { ["name"] = "flora_grass_a" }) };
        }
    }
    internal static class NativeFloraObservation
    {
        internal static AiFloraRenderSample[] Samples;
        internal static AiFloraRenderSample[] Capture(Scene scene) => Samples;
    }
    internal static class NativeTerrainMaterialBrush { public static void PaintNewLayer(Scene scene,int slot,float x,float y,float radius,float strength)=>NativePaintSurface.Applied++; }
    internal static class NativeTerrainHeight
    {
        public static int Applied, Smoothed, Flattened;
        public static object Capture(Scene scene)=>new();
        public static bool Same(object before,object after)=>true;
        public static int Apply(Scene scene,AiTerrainHeightPlan plan) { Applied++; return 1; }
        public static int ApplySmooth(Scene scene,AiTerrainSmoothPlan plan) { Smoothed++; return 1; }
        public static int ApplyFlatten(Scene scene,AiTerrainFlattenPlan plan) { Flattened++; return 1; }
    }
    internal sealed class AiTerrainHeightPlan
    {
        public double Margin=1; public AiBounds Affected;
        public static AiTerrainHeightPlan Create(object before,double x,double y,double radius,double amount,AiBounds box,bool lower)
        { if(!box.ContainsFootprint(x,y,radius,1)) throw new InvalidOperationException("out of bounds"); return new AiTerrainHeightPlan { Affected=new AiBounds(x-radius,y-radius,5,x+radius,y+radius,6) }; }
    }
    internal sealed class AiTerrainSmoothPlan
    {
        public double Margin=1; public AiBounds Affected;
        public static AiTerrainSmoothPlan Create(object before,double x,double y,double radius,double strength,int passes,AiBounds box)
        { if(!box.ContainsFootprint(x,y,radius,1) || passes < 1 || passes > 4) throw new InvalidOperationException("out of bounds"); return new AiTerrainSmoothPlan { Affected=new AiBounds(x-radius,y-radius,5,x+radius,y+radius,6) }; }
    }
    internal sealed class AiTerrainFlattenPlan
    {
        public double Margin=1; public AiBounds Affected;
        public static AiTerrainFlattenPlan Create(object before,double x,double y,double radius,double strength,int passes,double target,AiBounds box)
        { if(!box.ContainsFootprint(x,y,radius,1) || target < box.MinZ || target > box.MaxZ || passes < 1 || passes > 4) throw new InvalidOperationException("out of bounds"); return new AiTerrainFlattenPlan { Affected=new AiBounds(x-radius,y-radius,Math.Min(5,target),x+radius,y+radius,Math.Max(6,target)) }; }
    }
    internal static class Session { public static bool IsActive; }
    internal static class HostedRoom { public static bool IsRunning; }
    internal static class AutoBackup { public static bool IsWorking; public static bool TryResolve(string name,string path,out string module,out string moduleName) { module=moduleName=null; return false; } }
    internal static class DisconnectSave { public static bool IsWriteInProgress; }
}
