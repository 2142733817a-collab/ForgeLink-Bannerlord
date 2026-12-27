using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using ForgeLink.Editor;
using ForgeLink.Protocol;
using Newtonsoft.Json.Linq;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

// An unattended failure should produce a log and a failing exit code, never
// an application-error dialog on the editor user's desktop.
[System.Runtime.InteropServices.DllImport("kernel32.dll")]
static extern uint GetErrorMode();
[System.Runtime.InteropServices.DllImport("kernel32.dll")]
static extern uint SetErrorMode(uint mode);
if (OperatingSystem.IsWindows()) SetErrorMode(GetErrorMode() | 0x0001u | 0x0002u);

try { RunSessionTests(args); }
catch (Exception ex)
{
    Console.Error.WriteLine("Session tests failed: " + ex);
    Environment.ExitCode = 1;
}

static void RunSessionTests(string[] args)
{
bool benchmark = args.Length == 2 && args[1] == "--benchmark";
if (args.Length != 1 && !benchmark) throw new ArgumentException("Pass the path to ForgeLink.Room.dll [--benchmark]");
var reservation = new TcpListener(IPAddress.Loopback, 0); reservation.Start();
int port = ((IPEndPoint)reservation.LocalEndpoint).Port; reservation.Stop();
var info = new ProcessStartInfo("dotnet") { UseShellExecute=false, RedirectStandardOutput=true, RedirectStandardError=true };
info.ArgumentList.Add(Path.GetFullPath(args[0])); info.ArgumentList.Add("127.0.0.1"); info.ArgumentList.Add(port.ToString()); info.ArgumentList.Add("test_scene");
info.Environment["FORGELINK_ROOM_KEY"]="test-secret-long-enough";
using var server = Process.Start(info) ?? throw new Exception("Could not start room");
using var peer = new RoomConnection();
try
{
    var until = DateTime.UtcNow.AddSeconds(5);
    while (true) { try { using var p = new TcpClient(); p.Connect("127.0.0.1", port); break; } catch (SocketException) { if (DateTime.UtcNow > until || server.HasExited) throw; Thread.Sleep(50); } }
    Config.TestPort=port;
    var scene = new Scene(); MBEditor._editorScene=scene;
    var frame = new MatrixFrame(new Mat3(new Vec3(1,0,0),new Vec3(0,1,0),new Vec3(0,0,1)),new Vec3(1,2,3));
    var old = GameEntity.Instantiate(scene,"old_object",frame,true);
    var secondOldFrame = frame; secondOldFrame.origin.x=30;
    var secondOld = GameEntity.Instantiate(scene,"old_local_object",secondOldFrame,true);
    var neverShared = GameEntity.Instantiate(scene,"old_deleted_directly",new MatrixFrame(frame.rotation,new Vec3(40,2,3)),true);
    if (benchmark)
        for (int i = scene.Entities.Count; i < 10000; i++)
            GameEntity.Instantiate(scene, "bench_root", new MatrixFrame(frame.rotation, new Vec3(i,2,3)), true);
    Session.Toggle();
    var filteredOriginal = new SkippedSceneEntity { Prefab="present_but_filtered", Position=new float[] {500,2,3} };
    Session.SetDownloadedSkips(new[] { filteredOriginal });
    Wait(() => Log.Messages.Any(x => x.StartsWith("Connected")), "session connect");
    peer.Start("127.0.0.1",port,"test-secret-long-enough","test_scene"); Read(peer,"snapshot");
    peer.Send(new {type="peer_ready"});
    var ownCamera=Read(peer,"camera");
    Assert((int)ownCamera["pose"][9]==10 && (int)ownCamera["pose"][10]==20,"local camera broadcast");
    if (benchmark)
    {
        const int rounds = 100;
        Thread.Sleep(260); // Clear the material scanner's initial input debounce.
        for (int i = 0; i < 120; i++) Session.Tick(.21f);
        Assert(Session.MaterialProgress.Contains("已就绪"), "material scan warmed up");
        int scans = scene.Scans;
        var timer = new Stopwatch();
        long start = GC.GetAllocatedBytesForCurrentThread();
        timer.Start();
        for (int i = 0; i < rounds; i++) Session.Tick(.21f);
        timer.Stop();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert(Session.IsReady && scene.Entities.Count == 10000 && !Session.HostAlone, "benchmark session active");
        Assert(scene.Scans - scans == rounds, "one scene enumeration per stationary poll");
        Console.WriteLine($"Fake editor, 10000 stationary objects, {rounds} polls: {timer.Elapsed.TotalMilliseconds / rounds:F3} ms/poll, {bytes / rounds} B/poll on tick thread");
        return;
    }
    var lastCameraField = typeof(Session).GetField("lastCamera", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
    var priorCamera = ((float[])lastCameraField.GetValue(null)).ToArray();
    AiBoxObservation.MainCameraTemporarilyUnavailable = true;
    var ownFrame = scene.LastFinalRenderCameraFrame;
    scene.LastFinalRenderCameraFrame = new MatrixFrame(ownFrame.rotation, new Vec3(90, 91, 92));
    typeof(Session).GetMethod("SendCamera", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).Invoke(null, null);
    Assert(((float[])lastCameraField.GetValue(null)).SequenceEqual(priorCamera), "A temporary AI camera must not be broadcast as the user's camera.");
    scene.LastFinalRenderCameraFrame = ownFrame; AiBoxObservation.MainCameraTemporarilyUnavailable = false;
    GameEntity.MissingPrefabs.Add("missing_remote_item");
    PrefabMeshCatalog.Missing.Add("MissingMesh");
    string missingId=Guid.NewGuid().ToString("D"), missingOldId=Guid.NewGuid().ToString("D"),
        missingScriptId=Guid.NewGuid().ToString("D"), missingMeshId=Guid.NewGuid().ToString("D"), filteredId=Guid.NewGuid().ToString("D");
    int[] missingFrame={1,0,0,0,1,0,0,0,1,300,2,3};
    peer.Send(new {type="create",id=missingId,requestId=Guid.NewGuid().ToString("D"),prefab="missing_remote_item",frame=missingFrame});
    var missingCreate=Read(peer,"change"); Pump(50);
    Assert(Session.IsReady && scene.Entities.All(e => e.GetPrefabName()!="missing_remote_item"),"missing new prefab is skipped without disconnecting");
    peer.Send(new {type="update",id=missingId,requestId=Guid.NewGuid().ToString("D"),revision=(long)missingCreate["entity"]["revision"],
        frame=new[] {1,0,0,0,1,0,0,0,1,301,2,3}});
    var missingUpdate=Read(peer,"change"); Pump(50);
    peer.Send(new {type="adopt",id=missingOldId,requestId=Guid.NewGuid().ToString("D"),prefab="missing_remote_item",
        anchorFrame=new[] {1,0,0,0,1,0,0,0,1,400,2,3},frame=new[] {1,0,0,0,1,0,0,0,1,401,2,3}});
    Read(peer,"change"); Pump(50);
    peer.Send(new {type="create",id=missingScriptId,requestId=Guid.NewGuid().ToString("D"),prefab="present_but_missing_script",
        frame=missingFrame,requiredScripts=new[] {"MissingScript"}});
    Read(peer,"change"); Pump(30);
    peer.Send(new {type="create",id=missingMeshId,requestId=Guid.NewGuid().ToString("D"),prefab="present_but_missing_mesh",
        frame=missingFrame,requiredMeshes=new[] {"MissingMesh"}});
    Read(peer,"change"); Pump(30);
    peer.Send(new {type="adopt",id=filteredId,requestId=Guid.NewGuid().ToString("D"),prefab="present_but_filtered",
        anchorFrame=new[] {1,0,0,0,1,0,0,0,1,500,2,3},frame=new[] {1,0,0,0,1,0,0,0,1,501,2,3}});
    Read(peer,"change"); Pump(30);
    peer.Send(new {type="snapshot"}); var skippedSnapshot=Read(peer,"snapshot");
    Assert(Session.IsReady && ((JArray)skippedSnapshot["entities"]).Any(e => (string)e["id"]==missingId && (bool?)e["deleted"]!=true) &&
        ((JArray)skippedSnapshot["entities"]).Any(e => (string)e["id"]==missingOldId && (bool?)e["deleted"]!=true) &&
        ((JArray)skippedSnapshot["entities"]).Any(e => (string)e["id"]==missingScriptId && (bool?)e["deleted"]!=true) &&
        ((JArray)skippedSnapshot["entities"]).Any(e => (string)e["id"]==missingMeshId && (bool?)e["deleted"]!=true) &&
        ((JArray)skippedSnapshot["entities"]).Any(e => (string)e["id"]==filteredId && (bool?)e["deleted"]!=true),
        "missing prefab, missing script and filtered original never send a deletion to the room");
    string availableScriptId=Guid.NewGuid().ToString("D");
    peer.Send(new {type="create",id=availableScriptId,requestId=Guid.NewGuid().ToString("D"),prefab="present_with_script",
        frame=missingFrame,requiredScripts=new[] {"AvailableScript"}});
    var availableCreate=Read(peer,"change");
    Wait(() => scene.Entities.Any(e => e.GetPrefabName()=="present_with_script"),"prefab with available script is retained");
    peer.Send(new {type="delete",id=availableScriptId,requestId=Guid.NewGuid().ToString("D"),revision=(long)availableCreate["entity"]["revision"]});
    Read(peer,"change"); Wait(() => scene.Entities.All(e => e.GetPrefabName()!="present_with_script"),"available scripted object deletion");
    Assert(scene.Entities.Count==3,"local user sees no self avatar");
    var cameraPose=new[] {1,0,0,0,1,0,0,0,1,41,42,43};
    peer.Send(new {type="camera",pose=cameraPose});
    Wait(() => scene.Entities.Any(e => e.GetPrefabName().StartsWith("crowd_")), "remote person appeared");
    var person=scene.Entities.Single(e => e.GetPrefabName().StartsWith("crowd_"));
    Assert(person.Contour.HasValue, "remote person receives a visible contour");
    var avatarMaterial=person.GetMetaMesh(0).GetMeshAtIndex(0).GetMaterial();
    Assert(avatarMaterial.Pointer!=Material.Shared.Pointer && (avatarMaterial.GetShaderFlags() & 0x100)!=0,
        "remote person uses a private self-illuminated material");
    Assert(Material.Shared.GetShaderFlags()==0, "shared map material is unchanged");
    Assert((person.EntityFlags & EntityFlags.DontSaveToScene)!=0 && (person.EntityFlags & EntityFlags.NonModifiableFromEditor)!=0 &&
           (person.EntityFlags & EntityFlags.PhysicsDisabled)!=0 && (person.BodyFlags & BodyFlags.Disabled)!=0, "avatar is temporary and non-colliding");
    Assert(person.GetGlobalFrame().origin.x==41 && person.GetGlobalFrame().origin.y==42, "remote camera position applied");
    person.SetVisibilityExcludeParents(false); Pump(1); Assert(person.Visible,"temporary person restored after hidden");
    peer.Send(new {type="camera",pose=new[] {0,1,0,-1,0,0,0,0,1,51,52,53}});
    Wait(() => person.GetGlobalFrame().origin.x==51,"remote camera move applied");
    Assert(person.GetGlobalFrame().rotation.f.x==-1 && person.GetGlobalFrame().rotation.f.y==0,"remote camera orientation applied");
    using (var third = new RoomConnection())
    {
        third.Start("127.0.0.1",port,"test-secret-long-enough","test_scene");
        Read(third,"snapshot");
        third.Send(new {type="peer_ready"});
        third.Send(new {type="camera",pose=cameraPose});
        Wait(() => scene.Entities.Count(e => e.GetPrefabName().StartsWith("crowd_"))==2,"second remote person appeared");
        third.Dispose();
        Wait(() => scene.Entities.Count(e => e.GetPrefabName().StartsWith("crowd_"))==1,"departed person removed");
    }
    var remoteId=Guid.NewGuid().ToString("D");
    peer.Send(new {type="create",id=remoteId,requestId=Guid.NewGuid().ToString("D"),prefab="remote_barrel",frame=new[] {1,0,0,0,1,0,0,0,1,2,3,4}});
    var remoteCreated=Read(peer,"change");
    Wait(() => scene.Entities.Any(e => e.GetPrefabName()=="remote_barrel"), "remote create applied");
    peer.Send(new {type="delete",id=remoteId,requestId=Guid.NewGuid().ToString("D"),revision=(long)remoteCreated["entity"]["revision"]});
    Read(peer,"change"); Wait(() => scene.Entities.All(e => e.GetPrefabName()!="remote_barrel"), "remote delete applied");
    string oldId=ObjectIdentity.ForExisting("test_scene","old_object",new float[] {1,0,0,0,1,0,0,0,1,1,2,3});
    Assert(oldId==ObjectIdentity.ForExisting("test_scene","old_object",new float[] {1,0,0,0,1,0,0,0,1,1,2,3}),
        "original objects get a stable identity");
    var child = GameEntity.Instantiate(scene,"child_prefab",frame,true); child.Parent = old;
    var helper = GameEntity.Instantiate(scene,"temporary_prefab",frame,true); helper.EntityFlags = EntityFlags.DontSaveToScene;
    Pump(30);
    Assert(child.Tags.Count==0 && helper.Tags.Count==0, "children and temporary entities are not auto-shared");
    child.Remove(0); helper.Remove(0);
    var oldAnchor=new[] {1,0,0,0,1,0,0,0,1,1,2,3};
    var oldRemoteFrame=new[] {1,0,0,0,1,0,0,0,1,12,2,3};
    peer.Send(new {type="adopt",id=oldId,requestId=Guid.NewGuid().ToString("D"),prefab="old_object",anchorFrame=oldAnchor,frame=oldRemoteFrame});
    var oldAdopt=Read(peer,"change");
    Wait(() => old.GetGlobalFrame().origin.x==12,"remote edit of existing object");
    Assert((string)oldAdopt["operation"]=="adopt" && scene.Entities.Count(e=>e.GetPrefabName()=="old_object")==1,
        "remote existing-object edit reuses the original instead of duplicating it");
    var oldLocalFrame=old.GetGlobalFrame(); oldLocalFrame.origin.x=13; old.SetGlobalFrame(in oldLocalFrame,true);
    var oldUpdate=Read(peer,"change");
    Assert((string)oldUpdate["operation"]=="update" && (string)oldUpdate["id"]==oldId,"local edit of existing object");
    Pump(50);
    peer.Send(new {type="delete",id=oldId,requestId=Guid.NewGuid().ToString("D"),revision=(long)oldUpdate["entity"]["revision"]});
    Read(peer,"change"); Wait(() => !scene.Entities.Contains(old),"remote deletion of existing object");
    using (var late = new RoomConnection())
    {
        late.Start("127.0.0.1",port,"test-secret-long-enough","test_scene");
        var snapshot=Read(late,"snapshot");
        Assert(((JArray)snapshot["entities"]).Any(item => (string)item["id"]==oldId && (bool?)item["deleted"]==true),
            "late join receives a tombstone for an existing object");
    }
    secondOldFrame.origin.x=35; secondOld.SetGlobalFrame(in secondOldFrame,true);
    var localAdopt=Read(peer,"change");
    Assert((string)localAdopt["operation"]=="adopt" && (string)localAdopt["entity"]["prefab"]=="old_local_object",
        "locally moved original object is adopted automatically");
    Pump(50); secondOld.Remove(0);
    var localOldDelete=Read(peer,"change");
    Assert((string)localOldDelete["operation"]=="delete" && (string)localOldDelete["id"]==(string)localAdopt["id"],
        "local deletion of an adopted original is shared");
    neverShared.Remove(0);
    var deletedAdopt=Read(peer,"change");
    Assert((string)deletedAdopt["operation"]=="adopt" && (string)deletedAdopt["entity"]["prefab"]=="old_deleted_directly",
        "a directly deleted original is identified before deletion");
    var deletedDirectly=Read(peer,"change");
    Assert((string)deletedDirectly["operation"]=="delete" && (string)deletedDirectly["id"]==(string)deletedAdopt["id"],
        "a directly deleted original is removed from the room");
    for (int i=0;i<24;i++)
        GameEntity.Instantiate(scene,"crate_a_2阶",new MatrixFrame(frame.rotation,new Vec3(200+i,2,3)),true);
    var bulkIds=new HashSet<string>();
    for (int i=0;i<24;i++)
    {
        var change=Read(peer,"change");
        Assert((string)change["operation"]=="create" && (string)change["entity"]["prefab"]=="crate_a_2阶", "bulk Unicode object create");
        bulkIds.Add((string)change["id"]);
    }
    Assert(bulkIds.Count==24 && Session.IsActive,"bulk object changes are queued without dropping the session");
    Pump(5);
    var history = new List<JObject>();
    foreach (var path in Directory.GetFiles(Path.Combine(Config.DirectoryName,"ObjectRecovery"), "*.jsonl"))
    {
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        while (reader.ReadLine() is string line) history.Add(JObject.Parse(line));
    }
    Assert(history.Count(x => (string)x["prefab"] == "crate_a_2阶" && (string)x["action"] == "local") == 24 &&
        history.Count(x => (string)x["prefab"] == "crate_a_2阶" && (string)x["action"] == "acknowledged") == 24,
        "all crate placements and room receipts recorded");
    Assert(history.Any(x => (string)x["prefab"]=="remote_barrel" && (string)x["action"]=="received") &&
        history.Any(x => (string)x["id"]==remoteId && (string)x["action"]=="delete"), "remote additions and deletes recorded");
    Assert(!history.Any(x => x.ToString().Contains("test-secret")), "placement records do not retain credentials");
    var closingObject=GameEntity.Instantiate(scene,"closing_object",new MatrixFrame(frame.rotation,new Vec3(350,2,3)),true);
    Session.RequestFinalSync();
    Assert(!Session.TryCompleteFinalSync(),"closing waits while a new object is not yet acknowledged");
    var closingCreate=Read(peer,"change");
    Assert((string)closingCreate["entity"]["prefab"]=="closing_object","closing sends the final object change");
    Pump(50);
    Assert(!Session.TryCompleteFinalSync(),"closing requests a peer application barrier");
    var finalBarrier=Read(peer,"sync_barrier");
    Assert(!Session.TryCompleteFinalSync(),"closing waits for the peer to acknowledge applied objects");
    peer.Send(new {type="sync_barrier_ack",requestId=(string)finalBarrier["requestId"]});
    Wait(() => Session.TryCompleteFinalSync(),"final object change acknowledged");
    Session.CancelFinalSync();
    var automatic = GameEntity.Instantiate(scene,"auto_barrel",frame,true);
    var autoCreated = Read(peer,"change");
    Assert((string)autoCreated["operation"]=="create" && (string)autoCreated["entity"]["prefab"]=="auto_barrel", "new root prefab shared without keyboard action");
    Pump(50);
    automatic.Remove(0);
    var autoDeleted = Read(peer,"change");
    Assert((string)autoDeleted["operation"]=="delete", "automatically shared object deletion");
    Pump(50);
    var entity = GameEntity.Instantiate(scene,"barrel_a",frame,true); Utilities.Selected.Add(entity); Session.ShareSelected();
    var created = Read(peer,"change"); string id=(string)created["id"];
    Assert(entity.Tags.All(tag => !tag.StartsWith("forgelink_")), "session identities do not add scene tags");
    // Let the editor process its own create acknowledgment before changing the frame.
    Pump(50);
    frame.origin.x=9; entity.SetGlobalFrame(in frame,true);
    var update=Read(peer,"change"); Assert((string)update["operation"]=="update" && (int)update["entity"]["frame"][9]==9,"local update");
    Pump(50);
    var rev=(long)update["entity"]["revision"];
    var remoteFrame=new[] {1,0,0,0,1,0,0,0,1,12,2,3};
    peer.Send(new {type="update",id,requestId=Guid.NewGuid().ToString("D"),revision=rev,frame=remoteFrame});
    Read(peer,"change"); Wait(() => entity.GetGlobalFrame().origin.x==12,"remote update applied");
    peer.Send(new {type="presence",id,mode="rotate"}); Wait(() => RemoteGizmo.DrawCount>0,"remote gizmo requested");
    int priorScans = scene.Scans, priorDraws = RemoteGizmo.DrawCount;
    Thread.Sleep(220);
    Session.Tick(.21f);
    Assert(scene.Scans == priorScans + 1 && RemoteGizmo.DrawCount > priorDraws, "remote gizmo shares the current poll");
    Utilities.Selected.Clear(); entity.Remove(0);
    priorDraws = RemoteGizmo.DrawCount;
    Session.Tick(.21f);
    Assert(RemoteGizmo.DrawCount == priorDraws, "deleted selection is not drawn from a stale buffer");
    var deletion=Read(peer,"change"); Assert((string)deletion["operation"]=="delete","local delete");
    Pump(50);
    var conflicted=GameEntity.Instantiate(scene,"barrel_a",frame,true); Utilities.Selected.Add(conflicted); Session.ShareSelected();
    var second=Read(peer,"change"); string secondId=(string)second["id"]; Pump(50);
    var local=conflicted.GetGlobalFrame(); local.origin.x=25; conflicted.SetGlobalFrame(in local,true);
    peer.Send(new {type="update",id=secondId,requestId=Guid.NewGuid().ToString("D"),revision=(long)second["entity"]["revision"],frame=remoteFrame});
    var end=DateTime.UtcNow.AddSeconds(5); bool received=false;
    while(DateTime.UtcNow<end) { if(peer.TryRead(out var msg) && (string)msg["type"]=="change") { received=true; break; } Thread.Sleep(5); }
    Assert(received,"remote conflicting update accepted");
    Wait(() => Log.Messages.Any(x => x.Contains("存在不一致") && x.Contains("暂时停止同步")), "conflict detected");
    Assert(conflicted.GetGlobalFrame().origin.x==25,"local conflict edits retained");
    Assert(Session.IsReady, "a conflicting object is isolated without disconnecting the rest of the session");
    Session.Stop("conflict isolation test completed");
    Assert(!scene.Entities.Contains(person),"remote person removed on disconnect");
    // A newly downloaded copy may still contain objects deleted after the
    // host last saved. Snapshot tombstones must remove those originals.
    var downloadedScene=new Scene(); MBEditor._editorScene=downloadedScene;
    var downloadedOld=GameEntity.Instantiate(downloadedScene,"old_object",new MatrixFrame(frame.rotation,new Vec3(1,2,3)),true);
    var downloadedSecond=GameEntity.Instantiate(downloadedScene,"old_local_object",new MatrixFrame(frame.rotation,new Vec3(30,2,3)),true);
    var downloadedDirect=GameEntity.Instantiate(downloadedScene,"old_deleted_directly",new MatrixFrame(frame.rotation,new Vec3(40,2,3)),true);
    var staleNew=GameEntity.Instantiate(downloadedScene,"auto_barrel",new MatrixFrame(frame.rotation,new Vec3(1,2,3)),true);
    staleNew.AddTag("forgelink_"+(string)autoCreated["id"]);
    var ambiguousA=GameEntity.Instantiate(downloadedScene,"duplicate_original",new MatrixFrame(frame.rotation,new Vec3(80,2,3)),true);
    var ambiguousB=GameEntity.Instantiate(downloadedScene,"duplicate_original",new MatrixFrame(frame.rotation,new Vec3(80,2,3)),true);
    Session.Connect("127.0.0.1",port,"test-secret-long-enough");
    Session.SetDownloadedSkips(new[] { filteredOriginal });
    Wait(() => Session.IsReady,"late downloaded scene session connect");
    Assert(!downloadedScene.Entities.Contains(downloadedOld) && !downloadedScene.Entities.Contains(downloadedSecond) &&
        !downloadedScene.Entities.Contains(downloadedDirect) && !downloadedScene.Entities.Contains(staleNew),
        "late downloaded map applies old- and new-object deletion tombstones");
    Assert(ambiguousA.Tags.Count==0 && ambiguousB.Tags.Count==0 && downloadedScene.Entities.Contains(ambiguousA) && downloadedScene.Entities.Contains(ambiguousB),
        "indistinguishable originals remain untouched");
    Assert(downloadedScene.Entities.All(e => e.GetPrefabName()!="missing_remote_item" && e.GetPrefabName()!="present_but_missing_script" &&
        e.GetPrefabName()!="present_but_missing_mesh" && e.GetPrefabName()!="present_but_filtered"),
        "late-join snapshot skips unavailable prefabs, scripts, meshes and filtered originals");
    peer.Send(new {type="snapshot"}); skippedSnapshot=Read(peer,"snapshot");
    Assert(((JArray)skippedSnapshot["entities"]).Any(e => (string)e["id"]==missingId && (bool?)e["deleted"]!=true),
        "late join did not delete the host object");
    peer.Send(new {type="delete",id=missingId,requestId=Guid.NewGuid().ToString("D"),revision=(long)missingUpdate["entity"]["revision"]});
    Read(peer,"change"); Pump(30);
    Assert(Session.IsReady && downloadedScene.Entities.All(e => e.GetPrefabName()!="missing_remote_item"),
        "a later deletion of a skipped object does not disrupt the room");
    Session.RequestFinalSync();
    Assert(!Session.TryCompleteRoomDisconnect() && Session.IsActive, "guest waits for the last application barrier");
    JObject lastBarrier = null;
    var barrierDeadline = DateTime.UtcNow.AddSeconds(5);
    while (lastBarrier == null && DateTime.UtcNow < barrierDeadline)
    {
        Pump(1);
        Assert(!Session.TryCompleteRoomDisconnect(), "guest cannot leave until the barrier is acknowledged");
        while (peer.TryRead(out var item))
            if ((string)item["type"] == "sync_barrier") lastBarrier = item;
    }
    Assert(lastBarrier != null, "late join reached exit barrier");
    peer.Send(new { type = "sync_barrier_ack", requestId = (string)lastBarrier["requestId"] });
    Wait(() => Session.TryCompleteFinalSync(), "guest barrier acknowledged");
    int previousRecoveries = GuestRecovery.Requests;
    var guestConnection = (RoomConnection)typeof(Session).GetField("connection",
        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).GetValue(null);
    bool injected = false;
    downloadedScene.DuringScan = () =>
    {
        downloadedScene.DuringScan = null;
        peer.Send(new { type = "camera", pose = cameraPose });
        injected = SpinWait.SpinUntil(() => guestConnection.HasPendingMessages, 2000);
    };
    Assert(!Session.TryCompleteRoomDisconnect() && injected && Session.IsActive,
        "a packet arriving during the last scan defers guest exit");
    Wait(() => !Session.IsActive || Session.TryCompleteRoomDisconnect(), "clean guest disconnect");
    Assert(!Session.IsActive && GuestRecovery.Requests == previousRecoveries,
        "a clean confirmed guest disconnect does not start recovery");
    Console.WriteLine("PASS: camera packet during final scan, normal guest exit without recovery");
    // Snapshot conflicts isolate the affected original while allowing an
    // independent, unambiguous original to receive its remote transform.
    using (var snapshotListener=new TcpListener(IPAddress.Loopback,0))
    {
        snapshotListener.Start(); int snapshotPort=((IPEndPoint)snapshotListener.LocalEndpoint).Port;
        var protectedScene=new Scene(); MBEditor._editorScene=protectedScene;
        var firstFrame=new MatrixFrame(frame.rotation,new Vec3(101,2,3));
        var secondFrame=new MatrixFrame(frame.rotation,new Vec3(102,2,3));
        var protectedFirst=GameEntity.Instantiate(protectedScene,"protected_first",firstFrame,true);
        var protectedSecond=GameEntity.Instantiate(protectedScene,"protected_second",secondFrame,true);
        float[] firstAnchor={1,0,0,0,1,0,0,0,1,101,2,3}, secondAnchor={1,0,0,0,1,0,0,0,1,102,2,3};
        string firstId=ObjectIdentity.ForExisting("test_scene","protected_first",firstAnchor);
        string protectedSecondId=ObjectIdentity.ForExisting("test_scene","protected_second",secondAnchor);
        protectedSecond.AddTag("forgelink_"+protectedSecondId);
        secondFrame.origin.x=108; protectedSecond.SetGlobalFrame(in secondFrame,true);
        var fakeServer=Task.Run(() => {
            using var client=snapshotListener.AcceptTcpClient();
            using var reader=new StreamReader(client.GetStream(),leaveOpen:true); reader.ReadLine();
            using var writer=new StreamWriter(client.GetStream()) { AutoFlush=true };
            writer.WriteLine(Newtonsoft.Json.JsonConvert.SerializeObject(new {type="snapshot",protocol=VersionInfo.Protocol,modVersion=VersionInfo.ModVersion,
                gameVersion=VersionInfo.GameVersion,scene="test_scene",peerId=Guid.NewGuid().ToString("D"),isOwner=false,
                entities=new[] {
                    new {id=firstId,prefab="protected_first",frame=new float[] {1,0,0,0,1,0,0,0,1,103,2,3},revision=1,existing=true,anchorFrame=firstAnchor},
                    new {id=protectedSecondId,prefab="protected_second",frame=new float[] {1,0,0,0,1,0,0,0,1,104,2,3},revision=2,existing=true,anchorFrame=secondAnchor}
                }}));
            Thread.Sleep(500);
        });
        Session.Connect("127.0.0.1",snapshotPort,"test-secret-long-enough");
        Wait(() => Log.Messages.Any(x => x.Contains("protected_second") && x.Contains("存在不一致")), "snapshot conflict isolated");
        Assert(protectedFirst.GetGlobalFrame().origin.x==103 && protectedSecond.GetGlobalFrame().origin.x==108,
            "snapshot applies an independent object but retains the conflicting local object");
        fakeServer.Wait();
        if (Session.IsActive) Session.Stop("snapshot isolation test completed");
    }
    VerifyDownloadedSnapshot(true, false, true);
    VerifyDownloadedSnapshot(false, false, false);
    VerifyDownloadedSnapshot(true, true, false);
    VerifyHandshakeEdit();
    VerifyLiveReconnect();
    // A handshake rejection can arrive immediately before the server closes.
    // Delay editor ticks until the reader observes EOF, then ensure the queued
    // rejection is handled before reporting the closed socket.
    using (var rejectListener = new TcpListener(IPAddress.Loopback, 0))
    {
        rejectListener.Start();
        int rejectPort = ((IPEndPoint)rejectListener.LocalEndpoint).Port;
        var rejectServer = Task.Run(() => {
            using var client = rejectListener.AcceptTcpClient();
            using var reader = new StreamReader(client.GetStream(), leaveOpen: true);
            reader.ReadLine(); // Consume the hello before closing, avoiding a TCP reset.
            using var writer = new StreamWriter(client.GetStream()) { AutoFlush = true };
            writer.WriteLine("{\"type\":\"error\",\"code\":\"handshake_rejected\"}");
        });
        Session.Connect("127.0.0.1", rejectPort, "test-secret-long-enough");
        var connectionField = typeof(Session).GetField("connection", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        var timeout = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < timeout && !((RoomConnection)connectionField.GetValue(null)).Closed) Thread.Sleep(5);
        Assert(((RoomConnection)connectionField.GetValue(null)).Closed, "rejected connection closed before tick");
        Session.Tick(.05f);
        Assert(Log.Messages.Any(x => x.Contains("连接被拒绝")), "queued handshake rejection survives disconnect");
        rejectServer.Wait();
    }
    // A shallow native MetaMesh copy must never mutate the original mesh or its material.
    MetaMesh.ShareMeshesOnCopy=true;
    var safetyScene=new Scene(); var safetyAvatars=new PeerAvatars(safetyScene);
    safetyAvatars.Set(Guid.NewGuid().ToString("D"),"crowd_man_a",new float[] {1,0,0,0,1,0,0,0,1,1,2,3});
    var safetyPerson=safetyScene.Entities.Single();
    Assert(safetyPerson.Contour.HasValue && safetyPerson.GetMetaMesh(0).GetMeshAtIndex(0).GetMaterial().Pointer==Material.Shared.Pointer,
        "shared meshes use the entity contour without mutating their material");
    Assert(Material.Shared.GetShaderFlags()==0,"shared mesh fallback preserved global material");
    safetyAvatars.Clear(true); MetaMesh.ShareMeshesOnCopy=false;
    VerifyMaterialRotation();
    VerifyFrames();
    Console.WriteLine("PASS: fake editor: existing and new objects, late-join deletions, conflict safety, bulk queuing and avatar behavior");
}
finally { Session.Stop("test end"); peer.Dispose(); if (!server.HasExited) { server.Kill(); server.WaitForExit(); } }
}

static void Assert(bool condition,string message) { if(!condition) throw new Exception(message + "; logs: " + string.Join(" | ",Log.Messages)); }
static void VerifyFrames()
{
    var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
    var matches = typeof(Session).GetMethod("MatchesFrame", flags).CreateDelegate<Func<float[],MatrixFrame,bool>>();
    var decode = typeof(Session).GetMethod("ToFrame", flags).CreateDelegate<Func<float[],MatrixFrame>>();
    var wire = Enumerable.Range(0,12).Select(i => i * .2f).ToArray();
    var original = decode(wire);
    Assert(matches(wire, original) && !matches(null, original) && !matches(new float[11], original), "frame shape");
    for (int i=0; i<12; i++)
    {
        var changed = (float[])wire.Clone();
        changed[i] += .00005f;
        Assert(matches(changed, original), "frame noise tolerance " + i);
        changed[i] -= .0002f;
        Assert(!matches(changed, original), "frame component " + i);
    }
}
static void VerifyMaterialRotation()
{
    var scene = new Scene();
    var a = GameEntity.Instantiate(scene,"a",default,true);
    var b = GameEntity.Instantiate(scene,"b",default,true);
    var sync = new MaterialSynchronizer(scene, e => true, p => p.ToString(), (id,e) => true, () => true, _ => true, () => {});
    Thread.Sleep(260);
    sync.Tick(scene.Entities);
    var previous = a.Pointer;
    a.Remove(0);
    var c = GameEntity.Instantiate(scene,"c",default,true);
    scene.Entities.Reverse();
    sync.BeginFinal();
    for (int i = 0; i < 3; i++) sync.Tick(scene.Entities);
    var roots = sync.ExportResume().Roots;
    Assert(!roots.ContainsKey(previous) && roots.ContainsKey(c.Pointer) && roots.ContainsKey(b.Pointer) &&
        sync.IsSettled(scene.Entities), "material scan must replace stale roots even at equal counts");
    c.Remove(0); b.Remove(0); sync.Tick(scene.Entities);
    Assert(sync.ExportResume().Roots.Count == 0, "material scan empties removed scene");
}
static void VerifyDownloadedSnapshot(bool fresh, bool editDuringHandshake, bool shouldApply)
{
    using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
    var savedScene = new Scene(); MBEditor._editorScene = savedScene;
    var rotation = new Mat3(new Vec3(1,0,0),new Vec3(0,1,0),new Vec3(0,0,1));
    var item = GameEntity.Instantiate(savedScene,"saved_original",new MatrixFrame(rotation,new Vec3(108,2,3)),true);
    float[] anchor = {1,0,0,0,1,0,0,0,1,102,2,3};
    string id = ObjectIdentity.ForExisting("test_scene","saved_original",anchor);
    item.AddTag("forgelink_" + id);
    using var release = new ManualResetEventSlim();
    var server = Task.Run(() => {
        using var socket = listener.AcceptTcpClient();
        using var reader = new StreamReader(socket.GetStream(),leaveOpen:true); reader.ReadLine(); release.Wait();
        using var writer = new StreamWriter(socket.GetStream()) { AutoFlush=true };
        writer.WriteLine(Newtonsoft.Json.JsonConvert.SerializeObject(new {type="snapshot",protocol=VersionInfo.Protocol,
            modVersion=VersionInfo.ModVersion,gameVersion=VersionInfo.GameVersion,scene="test_scene",
            peerId=Guid.NewGuid().ToString("D"),isOwner=false,entities=new[] {
                new { id,prefab="saved_original",frame=new float[] {1,0,0,0,1,0,0,0,1,104,2,3},revision=2,existing=true,anchorFrame=anchor }
            }}));
        Thread.Sleep(500);
    });
    int port = ((IPEndPoint)listener.LocalEndpoint).Port;
    if (fresh) Session.ConnectDownloaded("127.0.0.1",port,"test-secret-long-enough","test_scene");
    else Session.Connect("127.0.0.1",port,"test-secret-long-enough","test_scene");
    if (editDuringHandshake) { var local = item.GetGlobalFrame(); local.origin.x = 109; item.SetGlobalFrame(in local,true); }
    release.Set();
    var until = DateTime.UtcNow.AddSeconds(5); Exception conflict = null;
    while (!Session.IsReady && conflict == null && DateTime.UtcNow < until)
    {
        try { Session.Tick(.05f); } catch (Exception ex) { conflict = ex; Session.Fail("expected snapshot conflict"); }
        Thread.Sleep(5);
    }
    if (shouldApply)
        Assert(Session.IsReady && item.GetGlobalFrame().origin.x == 104, "fresh saved intermediate catches up to latest room object");
    else
        Assert(Session.IsReady && conflict == null && item.GetGlobalFrame().origin.x == (editDuringHandshake ? 109 : 108),
            "an untrusted or newly edited object stays unchanged and is isolated while the session continues");
    Session.Stop("downloaded snapshot test finished"); server.Wait();
}
static void VerifyLiveReconnect()
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    SteamRelay.Port = ((IPEndPoint)listener.LocalEndpoint).Port;
    var code = SteamRoomCode.Create(76561198000000002);
    var scene = new Scene { Pointer = (UIntPtr)123 };
    MBEditor._editorScene = scene;
    var rotation = new Mat3(new Vec3(1,0,0),new Vec3(0,1,0),new Vec3(0,0,1));
    var item = GameEntity.Instantiate(scene,"unsent",new MatrixFrame(rotation,new Vec3(201,2,3)),true);
    var adopted = new TaskCompletionSource<JObject>();
    var room = Task.Run(() => {
        for (int i = 0; i < 3; i++)
        {
            using var socket = listener.AcceptTcpClient();
            socket.ReceiveTimeout = 10000;
            using var reader = new StreamReader(socket.GetStream(), leaveOpen:true);
            var hello = JObject.Parse(reader.ReadLine());
            Assert((string)hello["type"] == "hello" && (string)hello["key"] == code.Secret, "reuse room without map download");
            if (i == 1) continue; // Drop the first retry before the snapshot.
            using var writer = new StreamWriter(socket.GetStream()) { AutoFlush = true };
            writer.WriteLine(Newtonsoft.Json.JsonConvert.SerializeObject(new {type="snapshot", protocol=VersionInfo.Protocol,
                modVersion=VersionInfo.ModVersion,gameVersion=VersionInfo.GameVersion,scene="test_scene",
                peerId=Guid.NewGuid().ToString("D"),isOwner=false,entities=Array.Empty<object>()}));
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                var msg = JObject.Parse(line);
                if ((string)msg["type"] == "adopt") adopted.TrySetResult(msg);
            }
        }
    });
    Session.OnStopped = GuestReconnect.OnStopped;
    Session.Connect("127.0.0.1", SteamRelay.StartGuest(code), code.Secret);
    Wait(() => Session.IsReady, "guest ready before simulated timeout");
    var moved = item.GetGlobalFrame(); moved.origin.x=209; item.SetGlobalFrame(in moved,true);
    GuestRecovery.IsPending = true;
    Session.TransportLost("Steam timeout");
    long t = Stopwatch.GetTimestamp(), second = Stopwatch.Frequency;
    GuestReconnect.Tick(t);
    Assert(GuestReconnect.Pending && SteamRelay.Calls == 1, "wait for guest recovery before reconnect");
    GuestRecovery.IsPending = false; GuestRecovery.SaveConfirmed = true;
    GuestReconnect.Tick(t);
    GuestReconnect.Tick(t + 3 * second);
    Wait(() => !Session.IsActive, "retry handshake interrupted");
    Assert(GuestReconnect.Pending && SteamRelay.Calls == 2, "retry retained after early EOF");
    GuestReconnect.Tick(t + 4 * second);
    GuestReconnect.Tick(t + 10 * second);
    Wait(() => Session.IsReady, "second retry restored session");
    GuestReconnect.Tick(t + 11 * second);
    Wait(() => adopted.Task.IsCompleted, "local movement survives failed handshake");
    var update = adopted.Task.Result;
    Assert(!GuestReconnect.Pending && (float)update["anchorFrame"][9] == 201 && (float)update["frame"][9] == 209,
        "reconnect keeps both original anchor and unsent local edit");
    Session.Stop("intentional disconnect");
    Assert(!GuestReconnect.Pending && SteamRelay.Calls == 3, "explicit disconnect does not reconnect");
    Session.OnStopped = null;
    room.GetAwaiter().GetResult();
    Console.WriteLine("PASS: live reconnect after failed handshake, pending edit replay and manual disconnect");
}
static void VerifyHandshakeEdit()
{
    using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
    var scene = new Scene(); MBEditor._editorScene = scene;
    var rotation = new Mat3(new Vec3(1,0,0),new Vec3(0,1,0),new Vec3(0,0,1));
    var item = GameEntity.Instantiate(scene,"during_handshake",new MatrixFrame(rotation,new Vec3(201,2,3)),true);
    using var release = new ManualResetEventSlim();
    var server = Task.Run(() => {
        using var socket = listener.AcceptTcpClient();
        using var reader = new StreamReader(socket.GetStream(),leaveOpen:true); reader.ReadLine(); release.Wait();
        using var writer = new StreamWriter(socket.GetStream()) { AutoFlush=true };
        writer.WriteLine(Newtonsoft.Json.JsonConvert.SerializeObject(new {type="snapshot",protocol=VersionInfo.Protocol,
            modVersion=VersionInfo.ModVersion,gameVersion=VersionInfo.GameVersion,scene="test_scene",
            peerId=Guid.NewGuid().ToString("D"),isOwner=false,entities=Array.Empty<object>()}));
        string line; while ((line=reader.ReadLine()) != null) { var msg=JObject.Parse(line); if ((string)msg["type"]=="adopt") return msg; }
        return null;
    });
    Session.Connect("127.0.0.1",((IPEndPoint)listener.LocalEndpoint).Port,"test-secret-long-enough");
    var moved = item.GetGlobalFrame(); moved.origin.x=202; item.SetGlobalFrame(in moved,true); release.Set();
    Wait(() => server.IsCompleted,"edit during handshake is sent");
    var result=server.Result;
    Assert(result != null && (float)result["anchorFrame"][9]==201 && (float)result["frame"][9]==202,
        "an edit made while connecting retains its original anchor and new position");
    Session.Stop("handshake edit test finished");
}
static void Pump(int iterations) { for (int i=0;i<iterations;i++) { Session.Tick(.05f); Thread.Sleep(5); } }
static void Wait(Func<bool> condition,string message) { var end=DateTime.UtcNow.AddSeconds(5); while(!condition() && DateTime.UtcNow<end) Pump(1); Assert(condition(),message); }
static JObject Read(RoomConnection peer,string type)
{
    JObject message=null; var end=DateTime.UtcNow.AddSeconds(5);
    while(DateTime.UtcNow<end) { Pump(1); if(peer.TryRead(out var m) && (string)m["type"]==type) { message=m; break; } }
    Assert(message!=null,"waiting for " + type); return message;
}
