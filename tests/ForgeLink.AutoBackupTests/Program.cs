using System.Reflection;
using ForgeLink.Editor;
using ForgeLink.Protocol;
using TaleWorlds.MountAndBlade;

var root=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..",".."));
string module="test_"+Guid.NewGuid().ToString("N"); string scene="test_scene";
var moduleDir=Path.Combine(root,"Modules",module); var sceneDir=Path.Combine(moduleDir,"SceneObj",scene);
Directory.CreateDirectory(sceneDir); File.WriteAllText(Path.Combine(sceneDir,"scene.xscene"),"saved version");
Config.DirectoryName=Path.Combine(root,"test-history",module);
MBEditor._editorScene=new TaleWorlds.Engine.Scene { Name=scene, ModulePath=moduleDir };
MBTestRun.OnSave=()=>File.WriteAllText(Path.Combine(sceneDir,"scene.xscene"),"latest saved version");
var folder=Path.Combine(moduleDir,"SceneObj",scene+"_1");
var first=Path.Combine(folder,"1");
AutoBackup.Tick(false, false);
typeof(AutoBackup).GetField("nextDue",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,0L);
AutoBackup.Tick(false, false);
Assert(!Directory.Exists(folder),"disconnected editor does not create a backup");
AutoBackup.Tick(true, false);
typeof(AutoBackup).GetField("nextDue",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,0L);
AutoBackup.Tick(true, false);
Assert(!Directory.Exists(folder),"connected guest does not create a backup");
Assert(MBTestRun.Calls==0,"guests and disconnected editors cannot trigger automatic save");
AutoBackup.Tick(true, true);
Assert(!Directory.Exists(folder),"no backup before interval");
typeof(AutoBackup).GetField("nextDue",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,0L);
Session.PaintBusy=true;
AutoBackup.Tick(true,true);
Assert(!Directory.Exists(folder) && MBTestRun.Calls==0,"history and automatic save wait for terrain synchronization");
Assert(AutoBackup.WaitingForTerrain, "prevent overlapping automatic height and paint rounds from starving a due backup");
Session.PaintBusy=false;
var downloadGate=SceneWriteGate.TryEnter(moduleDir, scene);
Assert(downloadGate!=null,"test download holds the map gate");
AutoBackup.Tick(true, true);
var end=DateTime.UtcNow.AddSeconds(10);
while(!Log.Messages.Any(m => m.StartsWith("History captured")) && DateTime.UtcNow<end) { Thread.Sleep(20); AutoBackup.Tick(true, true); }
Assert(Log.Messages.Any(m => m.StartsWith("History captured")),"timed history complete");
Assert(Log.FileOnlyMessages.Any(m => m.StartsWith("History captured")),"successful backup is logged without a UI notification");
Assert(Log.FileOnlyMessages.Any(m => m.StartsWith("History snapshot on editor thread:")),"snapshot timing recorded");
Assert(Log.FileOnlyMessages.Any(m => m == "History disk copy started"),"disk copy start recorded");
Assert(File.Exists(Path.Combine(first,"manifest.json")),"numbered history manifest present");
Assert(File.Exists(Path.Combine(first,"SceneObj","scene.xscene")),"saved map inside numbered history");
Assert(File.ReadAllText(Path.Combine(first,"SceneObj","scene.xscene"))=="saved version","history is preserved before save");
Assert(MBTestRun.Calls==0,"automatic save waits while a download holds the map gate");
Assert(!AutoBackup.WaitingForTerrain && !AutoBackup.IsSaving,"terrain sync may continue while the download holds the gate");
downloadGate.Dispose();
Session.PaintBusy=true; AutoBackup.Tick(true,true);
Assert(MBTestRun.Calls==0,"completed history does not save while terrain synchronization is busy");
typeof(AutoBackup).GetField("nextGateTry",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,0L);
AutoBackup.Tick(true,true);
Assert(AutoBackup.WaitingForTerrain, "both terrain streams drain before a pending save");
Session.PaintBusy=false;
end=DateTime.UtcNow.AddSeconds(5);
while(MBTestRun.Calls==0 && DateTime.UtcNow<end) { Thread.Sleep(20); AutoBackup.Tick(true,true); }
Assert(MBTestRun.Calls==1 && File.ReadAllText(Path.Combine(sceneDir,"scene.xscene"))=="latest saved version","host requests one editor save after history completes");
Assert(AutoBackup.IsSaving && !AutoBackup.WaitingForTerrain, "new terrain rounds pause only through the native save");
end=DateTime.UtcNow.AddSeconds(8);
while((int)typeof(AutoBackup).GetField("saveVerifying",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null)!=0 && DateTime.UtcNow<end) { Thread.Sleep(20); AutoBackup.Tick(true,true); }
AutoBackup.Tick(true,true);
Assert(Log.FileOnlyMessages.Any(m => m.StartsWith("Automatic save: observed stable")),"save holds the gate until file changes stabilize");
var foreign=Path.Combine(folder,"2");
Directory.CreateDirectory(foreign);
typeof(AutoBackup).GetField("nextDue",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,0L);
AutoBackup.Tick(true,true);
end=DateTime.UtcNow.AddSeconds(10);
while(!Log.Messages.Any(m => m.StartsWith("History failed; automatic save skipped")) && DateTime.UtcNow<end) { Thread.Sleep(20); AutoBackup.Tick(true,true); }
Assert(Log.Messages.Any(m => m.StartsWith("History failed; automatic save skipped")) && MBTestRun.Calls==1,"backup failure prevents automatic save");
Directory.Delete(foreign,false); // The test created this empty, unique directory.
MBTestRun.Accept=false;
typeof(AutoBackup).GetField("nextDue",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,0L);
AutoBackup.Tick(true,true);
end=DateTime.UtcNow.AddSeconds(10);
while(!Log.Messages.Any(m => m.StartsWith("自动保存未被编辑器接受")) && DateTime.UtcNow<end) { Thread.Sleep(20); AutoBackup.Tick(true,true); }
Assert(MBTestRun.Calls==2 && Log.Messages.Any(m => m.StartsWith("自动保存未被编辑器接受")),"rejected editor save is reported");
Assert(File.Exists(Path.Combine(folder,"2","manifest.json")),"previous history remains after rejected save");
MBTestRun.Accept=true;
typeof(AutoBackup).GetField("nextDue",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,0L);
AutoBackup.Tick(true,true);
AutoBackup.Tick(false,false);
end=DateTime.UtcNow.AddSeconds(10);
while(Log.Messages.Count(m => m.StartsWith("History captured"))<3 && DateTime.UtcNow<end) { Thread.Sleep(20); AutoBackup.Tick(false,false); }
Assert(Log.Messages.Count(m => m.StartsWith("History captured"))==3 && MBTestRun.Calls==2,"disconnect while backup runs prevents stale auto-save");
AutoBackup.Tick(false, false);
AutoBackup.Tick(true, true);
var next = (long)typeof(AutoBackup).GetField("nextDue",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null);
Assert(next > System.Diagnostics.Stopwatch.GetTimestamp(), "reconnecting starts a fresh five minute interval");
AutoBackup.Tick(true, false);
Assert((long)typeof(AutoBackup).GetField("nextDue",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null) == 0L, "guest role resets backup timer");
Console.WriteLine("PASS: host-only five-minute backup before save, failure handling and disconnect safety using a fake editor");
static void Assert(bool condition,string text) { if (!condition) throw new Exception(text + ": " + string.Join(" | ",Log.Messages)); }

namespace TaleWorlds.Engine
{
    public sealed class Scene
    {
        public UIntPtr Pointer=(UIntPtr)1; public string Name,ModulePath;
        public string GetName()=>Name; public string GetModulePath()=>ModulePath;
    }
}
namespace TaleWorlds.MountAndBlade
{
    public static class MBEditor
    {
        public static TaleWorlds.Engine.Scene _editorScene;
        public static bool IsEditModeOn=true;
        public static bool IsEditorMissionOn()=>false;
    }
    public static class MBTestRun
    {
        public static bool Accept=true;
        public static int Calls;
        public static Action OnSave;
        public static bool SaveScene() { Calls++; if (!Accept) return false; OnSave?.Invoke(); return true; }
    }
}
namespace ForgeLink.Editor
{
    internal static class Config { public static string DirectoryName; }
    internal static class Log { public static readonly System.Collections.Concurrent.ConcurrentQueue<string> Messages=new(); public static readonly System.Collections.Concurrent.ConcurrentQueue<string> FileOnlyMessages=new(); public static void Write(string message)=>Messages.Enqueue(message); public static void FileOnly(string message) { Messages.Enqueue(message); FileOnlyMessages.Enqueue(message); } }
    internal static class Session { public static bool PaintBusy, MaterialBusy; public static object RecoveryState(TaleWorlds.Engine.Scene scene)=>new { scope="test" }; }
    internal static class RoomUI { public static bool DisconnectPending; }
    internal static class EditorTick { public static bool ClosePending; }
    internal static class DisconnectSave { public static bool IsWriteInProgress; }
    internal static class DepartureCheckpoint { public static bool IsPending; }
}
