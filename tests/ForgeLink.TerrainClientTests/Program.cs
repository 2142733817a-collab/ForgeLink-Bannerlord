using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using ForgeLink.Editor;
using Newtonsoft.Json.Linq;
using TaleWorlds.Engine;

var schedule = new TerrainSyncSchedule(1000);
Assert(!schedule.Tick(true, false, 0), "first connection starts the timer");
Assert(!schedule.Tick(true, false, 999), "no automatic sync before one second");
Assert(schedule.Tick(true, false, 1000), "host starts a round after one second");
Assert(!schedule.Tick(true, true, 12000), "busy round is never overlapped");
Assert(schedule.Tick(true, false, 12001), "overdue round starts when prior round finishes");
Assert(!schedule.Tick(false, false, 13000), "guest or disconnected editor cannot start a round");
Assert(!schedule.Tick(true, false, 50000) && schedule.Tick(true, false, 51000), "reconnection starts a new one second timer");

if (args.Length != 1) throw new ArgumentException("Pass path to the room server DLL");
using var reservation = new TcpListener(IPAddress.Loopback, 0);
reservation.Start(); int port = ((IPEndPoint)reservation.LocalEndpoint).Port; reservation.Stop();
var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
info.ArgumentList.Add(Path.GetFullPath(args[0])); info.ArgumentList.Add("127.0.0.1"); info.ArgumentList.Add(port.ToString()); info.ArgumentList.Add("terrain_scene");
info.Environment["FORGELINK_ROOM_KEY"] = "test-secret-long-enough";
info.Environment["FORGELINK_OWNER_TOKEN"] = "owner-only-test-token";
using var server = Process.Start(info) ?? throw new Exception("Could not start room");
try
{
    var until = DateTime.UtcNow.AddSeconds(8);
    while (true) { try { using var check = new TcpClient(); check.Connect("127.0.0.1", port); break; } catch (SocketException) { if (DateTime.UtcNow > until || server.HasExited) throw; Thread.Sleep(30); } }
    using var host = new TestPeer(port, true);
    using var first = new TestPeer(port, false);
    using var second = new TestPeer(port, false);
    var peers = new[] { host, first, second };

    // Host and first guest make different changes to the same point; both
    // guests also make non-overlapping edits in the same terrain node.
    host.Scene.Nodes[0][100] = 15;
    first.Scene.Nodes[0][100] = 17;
    first.Scene.Nodes[0][101] = 18;
    second.Scene.Nodes[0][102] = 19;
    for (int i = 1000; i < 2000; i++) first.Scene.Nodes[0][i] = 20;
    bool editedDuringTransfer = false;
    host.Client.Start();
    Pump(peers, () => host.Messages.Any(s => s.Contains("地形同步完成")), () =>
    {
        if (!editedDuringTransfer && first.Messages.Any(s => s.Contains("正在向房主发送")))
        { first.Scene.Nodes[0][103] = 13; editedDuringTransfer = true; }
    });
    Assert(editedDuringTransfer, "guest changed terrain after its patch was captured");
    Assert(host.Scene.Nodes[0][100] == 15 && first.Scene.Nodes[0][100] == 17, "same-sample conflict retains both values");
    Assert(host.Scene.Nodes[0][101] == 18 && host.Scene.Nodes[0][102] == 19, "non-overlapping guest edits both merged");
    Assert(host.Scene.Nodes[0][103] == 10, "edit made during transfer remains pending");
    Assert(host.Committer.Count == 1 && host.Messages.Any(s => s.Contains("1 个采样点存在冲突")), "one commit and one reported conflict");

    // Resolve the conflict to the host value and send the edit made during the
    // prior transfer. Previously acknowledged edits are not sent a second time.
    first.Scene.Nodes[0][100] = 15;
    host.Messages.Clear();
    host.Client.Start();
    Pump(peers, () => host.Messages.Any(s => s.Contains("地形同步完成")));
    Assert(host.Scene.Nodes[0][103] == 13 && host.Scene.Nodes[0][100] == 15, "pending edit and converged conflict merge on retry");
    Assert(host.Committer.Count == 2, "second synchronization commits only newly pending changes");

    // A failed commit must neither advance baselines nor claim success. The
    // same guest edit must still be available for a later successful retry.
    first.Scene.Nodes[0][104] = 14;
    host.Committer.ShouldFail = true;
    host.Messages.Clear();
    host.Client.Start();
    Pump(peers, () => host.Messages.Any(s => s.Contains("地形应用或保存失败")));
    Pump(peers, () => peers.All(p => !p.Client.Busy));
    Assert(host.Scene.Nodes[0][104] == 10, "failed commit leaves host data unchanged");
    host.Committer.ShouldFail = false;
    host.Messages.Clear();
    host.Client.Start();
    Pump(peers, () => host.Messages.Any(s => s.Contains("地形同步完成")));
    Assert(host.Scene.Nodes[0][104] == 14, "unacknowledged guest edit survives failure and retry");
    Console.WriteLine("PASS: real TCP coordinator with two guests, conflicts, later edits, commit failure and retry; mock scene only");
}
finally { if (!server.HasExited) { server.Kill(); server.WaitForExit(); } }

static void Pump(TestPeer[] peers, Func<bool> done, Action step = null)
{
    var deadline = Stopwatch.StartNew();
    while (deadline.Elapsed < TimeSpan.FromSeconds(15))
    {
        foreach (var peer in peers) peer.Poll();
        step?.Invoke();
        if (done()) return;
        if (peers.Any(p => p.Connection.Closed)) throw new Exception("Room connection closed: " + string.Join(", ", peers.Select(p => p.Connection.Failure)));
        Thread.Sleep(2);
    }
    throw new Exception("Synchronization timed out: " + string.Join(" | ", peers.SelectMany(p => p.Messages)));
}
static void Assert(bool ok, string message) { if (!ok) throw new Exception(message); }

sealed class TestPeer : IDisposable
{
    public readonly RoomConnection Connection = new();
    public readonly Scene Scene = new(1, 1, 129);
    public readonly List<string> Messages = new();
    public readonly MockCommitter Committer;
    public readonly TerrainSyncClient Client;
    public TestPeer(int port, bool owner)
    {
        Connection.Start("127.0.0.1", port, "test-secret-long-enough", "terrain_scene", owner ? "owner-only-test-token" : null);
        JObject snapshot = null;
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromSeconds(8))
        {
            if (Connection.TryRead(out var m) && (string)m["type"] == "snapshot") { snapshot = m; break; }
            if (Connection.Closed) throw new Exception("Peer failed to connect: " + Connection.Failure);
            Thread.Sleep(2);
        }
        if (snapshot == null || (bool)snapshot["isOwner"] != owner) throw new Exception("Missing owner-authenticated snapshot");
        Committer = owner ? new MockCommitter(Scene) : null;
        Client = new TerrainSyncClient(owner, (string)snapshot["peerId"], TerrainSnapshot.Capture(Scene),
            () => TerrainSnapshot.Capture(Scene), Connection.Send, Messages.Add, Committer);
        if (!Connection.Send(new { type = "peer_ready" })) throw new IOException("Cannot complete terrain room admission.");
        deadline.Restart();
        while (deadline.Elapsed < TimeSpan.FromSeconds(8))
        {
            if (Connection.TryRead(out var message) && (string)message["type"] == "roster" &&
                message["members"].Any(m => (string)m["peerId"] == (string)snapshot["peerId"])) return;
            if (Connection.Closed) break;
            Thread.Sleep(2);
        }
        throw new IOException("No terrain room admission confirmation.");
    }
    public void Poll()
    {
        while (Connection.TryRead(out var m)) Client.Handle(m);
        Client.Tick();
    }
    public void Dispose() { Client.Close(); Connection.Dispose(); }
}
sealed class MockCommitter : ITerrainCommitter
{
    private readonly Scene scene;
    private TerrainSnapshot proposed;
    public bool ShouldFail;
    public int Count;
    public MockCommitter(Scene scene) { this.scene = scene; }
    public void Begin(TerrainSnapshot before, TerrainSnapshot next) { proposed = next; }
    public TerrainCommitState Poll(out string message)
    {
        if (ShouldFail) { proposed = null; message = "simulated failure"; return TerrainCommitState.Failed; }
        for (int x = 0; x < proposed.NodesX; x++) for (int y = 0; y < proposed.NodesY; y++)
            scene.Nodes[x * proposed.NodesY + y] = (float[])proposed.Get(x, y).Heights.Clone();
        proposed = null; Count++; message = ""; return TerrainCommitState.Succeeded;
    }
}
namespace TaleWorlds.Library { public struct Vec2i { public int X, Y; public Vec2i(int x, int y) { X=x; Y=y; } } }
namespace TaleWorlds.Engine
{
    public sealed class Scene
    {
        private readonly int nx, ny, side;
        public UIntPtr Pointer = (UIntPtr)1;
        public bool ContainsTerrain = true;
        public float[][] Nodes;
        public Scene(int x, int y, int side) { nx=x; ny=y; this.side=side; Nodes=Enumerable.Range(0, x*y).Select(_ => Enumerable.Repeat(10f, side*side).ToArray()).ToArray(); }
        public void GetTerrainData(out TaleWorlds.Library.Vec2i dimension, out float size, out int layers, out int version)
        { dimension=new(nx,ny); size=200; layers=12; version=1; }
        public void GetTerrainNodeData(int x, int y, out int count, out float step, out float min, out float max)
        { count=side; step=1.5625f; min=0; max=90; }
        public float[] GetTerrainHeightData(int x, int y) => (float[])Nodes[x*ny+y].Clone();
    }
}
