using System.Security.Cryptography;
using System.Xml;
using ForgeLink.Editor;

string root = Path.Combine(Environment.CurrentDirectory, "work", "missing-prefab-tests", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
string original = Path.Combine(root,"original.xscene"), local = Path.Combine(root,"scene.xscene");
string content = "<scene name=\"forgelink_test\"><entities>" +
    "<game_entity prefab=\"native_chair\"><transform position=\"7, 8, 9\"/><children><game_entity prefab=\"absent_child\"/></children></game_entity>" +
    "<game_entity prefab=\"absent_root\"><transform position=\"1, 2, 3\"/><tags><tag name=\"keep-in-original\"/></tags></game_entity>" +
    "<game_entity prefab=\"native_barrel\"/></entities></scene>";
File.WriteAllText(original,content); File.Copy(original,local);
string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(original))).ToLowerInvariant();
var map = new PublishedMap { LocalScene="forgelink_test", SceneFile=local, OriginalSceneFile=original, OriginalSceneSha256=hash };
bool Exists(string name) => !name.StartsWith("absent_",StringComparison.Ordinal);
var result=DownloadedSceneFilter.Prepare(map,Exists);
Assert(result.SkippedObjects==2 && result.MissingPrefabs.SequenceEqual(new[] {"absent_child","absent_root"}),"only two missing prefab objects are skipped");
Assert(result.SkippedEntities.Length==2 && result.SkippedEntities.Any(e => e.Prefab=="absent_root" && e.Position[0]==1) &&
    result.SkippedEntities.Any(e => e.Prefab=="native_chair" && e.Position[0]==7),
    "skipped root objects retain identity anchors, including when a nested resource is missing");
var doc=new XmlDocument(); doc.Load(local);
Assert(doc.SelectNodes("/scene/entities/game_entity").Count==1 && doc.SelectSingleNode("//game_entity[@prefab='native_chair']")==null &&
       doc.SelectSingleNode("//game_entity[@prefab='native_barrel']")!=null && doc.SelectSingleNode("//game_entity[@prefab='absent_child']")==null,
       "a root with a missing child is skipped as a unit while other objects remain");
Assert(File.ReadAllText(original)==content,"unaltered downloaded original is retained");
string filtered=File.ReadAllText(local);
var repeated=DownloadedSceneFilter.Prepare(map,_ => true);
Assert(repeated.SkippedObjects==2 && File.ReadAllText(local)==filtered,"a retry preserves the existing filtered copy");
File.AppendAllText(local,"<!--local user edit-->"); string changed=File.ReadAllText(local);
Reject(() => DownloadedSceneFilter.Prepare(map,Exists),"edited local copy must not be overwritten");
Assert(File.ReadAllText(local)==changed && File.ReadAllText(original)==content,"edited local copy and original remain intact");

string second=Path.Combine(root,"already-open.xscene"); File.Copy(original,second);
var openMap=new PublishedMap { LocalScene="forgelink_test", SceneFile=second, OriginalSceneFile=original, OriginalSceneSha256=hash };
Reject(() => DownloadedSceneFilter.Prepare(openMap,Exists,false),"cannot filter an already opened scene");
Assert(File.ReadAllText(second)==content,"already open scene file untouched");
Reject(() => DownloadedSceneFilter.Prepare(openMap,_ => throw new Exception("engine not ready")),"failed availability probe aborts");
Assert(File.ReadAllText(second)==content,"failed check preserves the copy");
File.AppendAllText(original,"<!--tampered-->");
Reject(() => DownloadedSceneFilter.Prepare(map,Exists),"modified original is rejected");
string scriptOriginal=Path.Combine(root,"script-original.xscene"), scriptLocal=Path.Combine(root,"script-local.xscene");
string scriptContent="<scene name=\"forgelink_test\"><entities>" +
    "<game_entity prefab=\"native_barrel\"><transform position=\"4, 5, 6\"/><scripts><script name=\"MissingManagedScript\"/></scripts></game_entity>" +
    "<game_entity prefab=\"missing_mesh_prefab\"><transform position=\"10,11,12\"/></game_entity>" +
    "<game_entity prefab=\"inline_mesh_prefab\"><transform position=\"13,14,15\"/><components><meta_mesh_component name=\"InlineMissingMesh\"/></components></game_entity>" +
    "<game_entity prefab=\"native_chair\"><scripts><script name=\"engine_native_script\"/></scripts></game_entity></entities></scene>";
File.WriteAllText(scriptOriginal,scriptContent); File.Copy(scriptOriginal,scriptLocal);
var scriptMap=new PublishedMap { LocalScene="forgelink_test", SceneFile=scriptLocal, OriginalSceneFile=scriptOriginal,
    OriginalSceneSha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(scriptOriginal))).ToLowerInvariant(), ManagedScripts=new[] {"MissingManagedScript"},
    PrefabResources=new[] { new ForgeLink.Protocol.PrefabResourceInfo { Prefab="missing_mesh_prefab", Meshes=new() {"MissingMesh"}, ManagedScripts=new() } } };
var scriptResult=DownloadedSceneFilter.Prepare(scriptMap,_=>true,true,_=>false,_=>false);
Assert(scriptResult.SkippedObjects==3 && scriptResult.MissingScripts.SequenceEqual(new[] {"MissingManagedScript"}) &&
    scriptResult.MissingMeshes.SequenceEqual(new[] {"InlineMissingMesh","MissingMesh"}) &&
    scriptResult.SkippedEntities.Any(e => e.Position.SequenceEqual(new float[] {4,5,6})),"missing script and declared meshes skip only their objects");
var scriptDoc=new XmlDocument(); scriptDoc.Load(scriptLocal);
Assert(scriptDoc.SelectSingleNode("//game_entity[@prefab='native_chair']")!=null &&
    scriptDoc.SelectSingleNode("//game_entity[@prefab='native_barrel']")==null && File.ReadAllText(scriptOriginal)==scriptContent,
    "native script is not mistaken for a missing managed class");
Console.WriteLine("PASS: missing-prefab filter preserves the original, available objects, local edits and open-scene safety");
static void Assert(bool value,string message) { if(!value) throw new Exception(message); }
static void Reject(Action action,string message) { try { action(); } catch { return; } throw new Exception(message); }
namespace ForgeLink.Editor
{
    internal sealed class PublishedMap
    {
        public string LocalScene, SceneFile, OriginalSceneFile, OriginalSceneSha256;
        public string[] ManagedScripts;
        public ForgeLink.Protocol.PrefabResourceInfo[] PrefabResources;
    }
}
