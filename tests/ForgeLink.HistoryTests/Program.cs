using System.Security.Cryptography;
using ForgeLink.Editor;
using Newtonsoft.Json.Linq;

var testRoot = Path.Combine(Environment.CurrentDirectory, "work", "history-tests", Guid.NewGuid().ToString("N"));
var module = Path.Combine(testRoot, "module");
var scene = Path.Combine(module, "SceneObj", "test_scene");
var terrain = Path.Combine(module, "SceneEditData", "test_scene");
Directory.CreateDirectory(scene); Directory.CreateDirectory(terrain);
var sceneFile = Path.Combine(scene, "scene.xscene");
var terrainFile = Path.Combine(terrain, "terrain_ed.bin");
var renderTerrainFile = Path.Combine(scene, "terrain.bin");
string first = null;
for (int i = 1; i <= 12; i++)
{
    File.WriteAllText(sceneFile, "scene " + i);
    File.WriteAllText(terrainFile, "editable terrain " + i);
    File.WriteAllText(renderTerrainFile, "render terrain " + i);
    string saved = HistoryWriter.Capture("test_scene", "my_module", module, "{\"objects\":[" + i + "]}");
    if (i == 1) first = saved;
    Assert(Path.GetFileName(saved) == ((i - 1) % 10 + 1).ToString() &&
        Path.GetFileName(Path.GetDirectoryName(saved)) == "test_scene_1", "numbered slot inside one container");
    Assert(File.ReadAllText(Path.Combine(saved, "SceneObj", "scene.xscene")) == "scene " + i, "scene copy");
    Assert(File.ReadAllText(Path.Combine(saved, "SceneObj", "terrain.bin")) == "render terrain " + i, "render terrain copy");
    Assert(File.ReadAllText(Path.Combine(saved, "SceneEditData", "terrain_ed.bin")) == "editable terrain " + i, "editable terrain copy");
    var manifest = JObject.Parse(File.ReadAllText(Path.Combine(saved, "manifest.json")));
    string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(saved, "shared_state.json")))).ToLowerInvariant();
    Assert((string)manifest["SharedStateSha256"] == hash, "shared state hash");
    Assert((long)manifest["Sequence"] == i, "monotonic history sequence");
    Assert(manifest["Files"].All(f => (string)f["Source"] == null), "no source paths in manifest");
}
Assert(Path.GetFileName(first) == "1" && Path.GetFileName(Path.GetDirectoryName(first)) == "test_scene_1", "first version is inside _1");
var container = Path.Combine(module, "SceneObj", "test_scene_1");
var numbered = Enumerable.Range(1, 10).Select(i => Path.Combine(container, i.ToString())).ToArray();
Assert(numbered.All(Directory.Exists), "ten numbered folders exist");
Assert(numbered.Select(p => (long)JObject.Parse(File.ReadAllText(Path.Combine(p, "manifest.json")))["Sequence"])
    .OrderBy(x => x).SequenceEqual(Enumerable.Range(3, 10).Select(x => (long)x)), "only ten most recent versions remain");
Assert(File.ReadAllText(sceneFile) == "scene 12" && File.ReadAllText(terrainFile) == "editable terrain 12", "source files unchanged");
Assert(!Directory.EnumerateDirectories(container, "test_scene_ForgeLink_待清理_*").Any(), "replaced snapshots cleaned up");

// An added personal file prevents deletion of the oldest owned snapshot.
var oldest = numbered[2];
File.WriteAllText(Path.Combine(oldest, "personal-note.txt"), "keep");
try { HistoryWriter.Capture("test_scene", "my_module", module, "{}"); throw new Exception("unknown backup content accepted"); }
catch (IOException) { }
Assert(File.ReadAllText(Path.Combine(oldest, "personal-note.txt")) == "keep", "unknown backup data preserved");
Assert(File.ReadAllText(Path.Combine(oldest, "SceneObj", "scene.xscene")) == "scene 3", "oldest backup preserved on failure");
File.Delete(Path.Combine(oldest, "personal-note.txt"));
File.WriteAllText(Path.Combine(oldest, "SceneObj", "scene.xscene"), "manually changed backup");
try { HistoryWriter.Capture("test_scene", "my_module", module, "{}"); throw new Exception("modified backup accepted"); }
catch (IOException) { }
Assert(File.ReadAllText(Path.Combine(oldest, "SceneObj", "scene.xscene")) == "manually changed backup", "modified backup preserved on checksum failure");
Assert(File.ReadAllText(sceneFile) == "scene 12", "checksum failure leaves source untouched");

// Old histories already live in map_1: preserve their contents in place.
var legacyScene = Path.Combine(module, "SceneObj", "legacy"); Directory.CreateDirectory(legacyScene);
File.WriteAllText(Path.Combine(legacyScene, "scene.xscene"), "original legacy map");
var legacy = Path.Combine(module, "SceneObj", "legacy_1"); Directory.CreateDirectory(Path.Combine(legacy, "20200101", "SceneObj"));
File.WriteAllText(Path.Combine(legacy, ".forgelink-history.json"), "{\"Version\":1,\"Module\":\"my_module\",\"Scene\":\"legacy\"}");
File.WriteAllText(Path.Combine(legacy, "20200101", "SceneObj", "scene.xscene"), "older saved scene");
string migrated = HistoryWriter.Capture("legacy", "my_module", module, "{}");
Assert(File.ReadAllText(Path.Combine(legacy, "20200101", "SceneObj", "scene.xscene")) == "older saved scene", "old history preserved in place");
Assert(Path.GetFileName(migrated) == "1" && Path.GetDirectoryName(migrated) == legacy &&
    File.Exists(Path.Combine(migrated, "manifest.json")), "new version stored inside old _1 folder");

var previousScene = Path.Combine(module, "SceneObj", "previous"); Directory.CreateDirectory(previousScene);
File.WriteAllText(Path.Combine(previousScene, "scene.xscene"), "current map");
var previousContainer = Path.Combine(module, "SceneObj", "previous_1"); Directory.CreateDirectory(Path.Combine(previousContainer, "SceneObj"));
File.WriteAllText(Path.Combine(previousContainer, ".forgelink-history.json"), "{\"Version\":2,\"Module\":\"my_module\",\"Scene\":\"previous\"}");
File.WriteAllText(Path.Combine(previousContainer, "manifest.json"), "{\"Version\":1,\"Module\":\"my_module\",\"Scene\":\"previous\",\"Sequence\":1}");
File.WriteAllText(Path.Combine(previousContainer, "SceneObj", "scene.xscene"), "old backup");
var nested = HistoryWriter.Capture("previous", "my_module", module, "{}");
Assert(File.ReadAllText(Path.Combine(previousContainer, "SceneObj", "scene.xscene")) == "old backup" &&
    Path.GetDirectoryName(nested) == previousContainer, "old snapshot root is unchanged and new history is nested");

// Numbered real scenes or unrelated directories are never touched, including
// collisions outside the next slot.
var collisionScene = Path.Combine(module, "SceneObj", "collision"); Directory.CreateDirectory(collisionScene);
File.WriteAllText(Path.Combine(collisionScene, "scene.xscene"), "original");
var collisionBackup = Path.Combine(module, "SceneObj", "collision_1"); Directory.CreateDirectory(collisionBackup);
File.WriteAllText(Path.Combine(collisionBackup, "scene.xscene"), "someone else's scene");
try { HistoryWriter.Capture("collision", "my_module", module, "{}"); throw new Exception("existing scene accepted"); }
catch (IOException) { }
Assert(File.ReadAllText(Path.Combine(collisionBackup, "scene.xscene")) == "someone else's scene", "existing numbered scene unchanged");
Assert(!Directory.Exists(Path.Combine(collisionBackup, "1")), "collision blocks rotation before publishing");
try { HistoryWriter.Capture("missing", "my_module", module, "{}"); throw new Exception("missing scene accepted"); }
catch (IOException) { }
Console.WriteLine("PASS: ten numbered histories, oldest rotation, map and terrain, old history and collision protection");
static void Assert(bool ok, string message) { if (!ok) throw new Exception(message); }
