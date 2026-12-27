using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using ForgeLink.Editor;
using ForgeLink.Protocol;
using Newtonsoft.Json.Linq;

if (args.Length != 1) throw new ArgumentException("Pass the room server DLL.");
using var reserve = new TcpListener(IPAddress.Loopback, 0);
reserve.Start(); int port = ((IPEndPoint)reserve.LocalEndpoint).Port; reserve.Stop();
var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
start.ArgumentList.Add(Path.GetFullPath(args[0])); start.ArgumentList.Add("127.0.0.1"); start.ArgumentList.Add(port.ToString()); start.ArgumentList.Add("paint_runtime_scene");
start.Environment["FORGELINK_ROOM_KEY"] = "test-secret-long-enough";
start.Environment["FORGELINK_OWNER_TOKEN"] = "owner-only-test-token";
using var server = Process.Start(start) ?? throw new Exception("Could not start room.");
try
{
    var deadline = Stopwatch.StartNew();
    while (true)
    {
        try { using var check = new TcpClient(); check.Connect("127.0.0.1", port); break; }
        catch (SocketException) { if (deadline.Elapsed > TimeSpan.FromSeconds(8) || server.HasExited) throw; Thread.Sleep(20); }
    }
    using var host = new RuntimePeer(port, true);
    using var guest = new RuntimePeer(port, false);
    var peers = new[] { host, guest };
    host.Scene.Edit(1, 0, 0.35f); guest.Scene.Edit(2, 1, 0.65f);
    host.Heights.Edit(-1, 1, 31.31f); guest.Heights.Edit(-1, 0, -2.65f);
    var firstRound = Stopwatch.StartNew();
    Pump(peers, () => host.Runtime.CompletedRounds >= 1 && !host.Runtime.Busy &&
        host.HeightRuntime.CompletedRounds >= 1 && !host.HeightRuntime.Busy, 20);
    Assert(firstRound.Elapsed >= TimeSpan.FromMilliseconds(900) && firstRound.Elapsed < TimeSpan.FromSeconds(5),
        "automatic synchronization starts on the one-second schedule");
    Assert(host.Scene.Value(2, 1) == 0.65f && guest.Scene.Value(1, 0) == 0.35f,
        "saved baselines and the automatic runtime merge both sides");
    Assert(host.Heights.Value(-1, 0) == -2.65f && guest.Heights.Value(-1, 1) == 31.31f,
        "height changes of both signs arrive independently of simultaneous material edits");

    // Emulate a host save, then let a later guest download that version.
    var savedLater = host.Scene.Capture(); host.Save(savedLater);
    using var later = new RuntimePeer(port, false, savedLater, host.Heights.Capture());
    peers = new[] { host, guest, later };
    host.Scene.Edit(1, 2, 0.25f); later.Scene.Edit(2, 3, 0.75f);
    host.Heights.Edit(-1, 2, 12.25f); later.Heights.Edit(-1, 3, 45.75f);
    Pump(peers, () => host.Scene.Value(2, 3) == 0.75f && later.Scene.Value(1, 2) == 0.25f &&
        host.Heights.Value(-1, 3) == 45.75f && later.Heights.Value(-1, 2) == 12.25f &&
        host.Runtime.CompletedRounds >= 2 && !host.Runtime.Busy && !host.HeightRuntime.Busy, 35);
    Assert(host.Scene.Value(2, 3) == 0.75f && later.Scene.Value(1, 2) == 0.25f,
        "a later guest can use the host's refreshed saved baseline");

    // A guest asks for a new round even if another one is already in flight.
    host.Runtime.Start();
    guest.Scene.Edit(1, 1, 0.13f); host.Scene.Edit(2, 0, 0.43f);
    guest.Heights.Edit(-1, 1, 30.975f); host.Heights.Edit(-1, 0, -2.875f);
    guest.Runtime.RequestFinalSync(); guest.HeightRuntime.RequestFinalSync();
    Pump(peers, () => guest.Runtime.TryCompleteFinalSync() && guest.HeightRuntime.TryCompleteFinalSync(), 30);
    Assert(host.Scene.Value(1, 1) == 0.13f && guest.Scene.Value(2, 0) == 0.43f,
        "guest final synchronization follows an in-flight round and exchanges both edits");
    Assert(host.Heights.Value(-1, 1) == 30.975f && guest.Heights.Value(-1, 0) == -2.875f,
        "guest height flush also passes the two-channel save barrier");
    guest.Runtime.CancelFinalSync(); guest.HeightRuntime.CancelFinalSync();

    guest.Scene.Edit(1, 3, 0.23f);
    guest.Heights.Edit(-1, 0, -2.8f);
    host.Runtime.RequestFinalSync(); host.HeightRuntime.RequestFinalSync();
    Pump(peers, () => host.Runtime.TryCompleteFinalSync() && host.HeightRuntime.TryCompleteFinalSync(), 30);
    Assert(host.Scene.Value(1, 3) == 0.23f && later.Scene.Value(1, 3) == 0.23f,
        "host final synchronization waits until each participant has the change");
    Assert(host.Heights.Value(-1, 0) == -2.8f && later.Heights.Value(-1, 0) == -2.8f,
        "host final synchronization propagates all heights to the later guest");
    host.Runtime.CancelFinalSync(); host.HeightRuntime.CancelFinalSync();

    host.Scene.Edit(1, 0, 0.99f); guest.Scene.Edit(1, 0, 0.01f);
    host.Heights.Edit(-1, 2, 13.25f); guest.Heights.Edit(-1, 2, 11.25f);
    guest.Runtime.RequestFinalSync(); guest.HeightRuntime.RequestFinalSync();
    var conflictWait=Stopwatch.StartNew();
    while (conflictWait.Elapsed < TimeSpan.FromSeconds(3)) { foreach (var peer in peers) peer.Poll(); Thread.Sleep(5); }
    Assert(!guest.Runtime.TryCompleteFinalSync() && host.Scene.Value(1,0)==0.99f && guest.Scene.Value(1,0)==0.01f,
        "unresolved close-time conflicts never report successful synchronization");
    Assert(!guest.HeightRuntime.TryCompleteFinalSync() && host.Heights.Value(-1,2)==13.25f && guest.Heights.Value(-1,2)==11.25f,
        "unresolved height conflicts preserve both values");
    guest.Runtime.CancelFinalSync(); guest.HeightRuntime.CancelFinalSync();
    Console.WriteLine("PASS: concurrent material/height scheduling, saved-map joining, final-round requests and conflict safety over real TCP; mock scenes only");
}
finally { if (!server.HasExited) { server.Kill(); server.WaitForExit(); } }

static void Pump(RuntimePeer[] peers, Func<bool> done, int seconds)
{
    var timer = Stopwatch.StartNew();
    while (timer.Elapsed < TimeSpan.FromSeconds(seconds))
    {
        foreach (var peer in peers) peer.Poll();
        if (done()) return;
        if (peers.Any(p => p.Connection.Closed)) throw new IOException("Runtime test room disconnected.");
        Thread.Sleep(5);
    }
    throw new Exception("Runtime synchronization timed out: " + string.Join(" | ", peers.SelectMany(p => p.Messages)));
}
static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }

sealed class RuntimePeer : IDisposable
{
    private const string Xml = "<scene><terrain><layers><layer name='soil'/><layer name='snow'/></layers></terrain></scene>";
    private readonly string directory, sceneFile, terrainFile;
    public readonly RoomConnection Connection = new();
    public readonly RuntimeScene Scene;
    public readonly PaintSessionRuntime Runtime;
    public readonly RuntimeScene Heights;
    public readonly PaintSessionRuntime HeightRuntime;
    public readonly List<string> Messages = new();
    public RuntimePeer(int port, bool owner, TerrainPaintSnapshot initial = null, TerrainPaintSnapshot heights = null)
    {
        directory = Path.Combine(Path.GetTempPath(), "ForgeLinkRuntimeTest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory); sceneFile = Path.Combine(directory, "scene.xscene"); terrainFile = Path.Combine(directory, "terrain_ed.bin");
        File.WriteAllText(sceneFile, Xml);
        using var schemaStream = new MemoryStream(Encoding.UTF8.GetBytes(Xml));
        string schema = TerrainPaintSchema.Fingerprint(schemaStream);
        Scene = new RuntimeScene(initial ?? new TerrainPaintSnapshot(1, 1, 100, new[] {
            new TerrainPaintFrame(0, 0, 2, 2, schema, new[] { 1, 2 }, new[] { new float[4], new float[4] }) }));
        Heights = new RuntimeScene(heights ?? new TerrainPaintSnapshot(1, 1, 100, new[] {
            TerrainPaintFrame.TakeHeights(0, 0, 2, 2, schema, new[] { -2f, 30f, 12f, 46f }) }));
        Save(Scene.Capture());
        Connection.Start("127.0.0.1", port, "test-secret-long-enough", "paint_runtime_scene", owner ? "owner-only-test-token" : null);
        JObject snapshot = null; var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromSeconds(8))
        {
            if (Connection.TryRead(out var msg) && (string)msg["type"] == "snapshot") { snapshot = msg; break; }
            if (Connection.Closed) throw new IOException("Runtime test handshake failed.");
            Thread.Sleep(5);
        }
        if (snapshot == null || (bool)snapshot["isOwner"] != owner) throw new IOException("Runtime test role is invalid.");
        Runtime = new PaintSessionRuntime(owner, (string)snapshot["peerId"], Scene,
            new SavedPaintBaselines(sceneFile, terrainFile), Connection.Send, Messages.Add);
        HeightRuntime = new PaintSessionRuntime(owner, (string)snapshot["peerId"], Heights,
            new SavedPaintBaselines(sceneFile, terrainFile), Connection.Send, Messages.Add, height: true);
        if (!Connection.Send(new { type = "peer_ready" })) throw new IOException("Runtime peer readiness failed.");
    }
    public void Save(TerrainPaintSnapshot snapshot) { File.WriteAllBytes(terrainFile, Packed(snapshot, Heights.Capture())); }
    public void Poll()
    {
        while (Connection.TryRead(out var message))
            if (!Runtime.Handle(message)) HeightRuntime.Handle(message);
        Runtime.Tick(); HeightRuntime.Tick();
    }
    public void Dispose()
    {
        Runtime?.Dispose(); HeightRuntime?.Dispose(); Connection.Dispose(); File.Delete(sceneFile); File.Delete(terrainFile); Directory.Delete(directory);
    }
    private static byte[] Packed(TerrainPaintSnapshot snapshot, TerrainPaintSnapshot heights)
    {
        var node = snapshot.Get(0, 0);
        using var data = new MemoryStream(); using (var writer = new BinaryWriter(data, Encoding.UTF8, true))
        {
            writer.Write(1); writer.Write(1); writer.Write(0); writer.Write(0); writer.Write(new byte[16]);
            writer.Write(2); writer.Write(2); writer.Write(new byte[64]); writer.Write(2); writer.Write(2);
            writer.Write(new byte[16]); writer.Write(2); writer.Write(2); writer.Write(new byte[120]);
            foreach (float value in heights.Get(0, 0).CopyLayer(0)) writer.Write(value);
            writer.Write(2);
            for (int id = 1; id <= 2; id++) { writer.Write(id); for (int i = 0; i < 4; i++) writer.Write(node.Get(id, i)); }
        }
        byte[] payload = data.ToArray(), compressed = new byte[K4os.Compression.LZ4.LZ4Codec.MaximumOutputSize(payload.Length)];
        int length = K4os.Compression.LZ4.LZ4Codec.Encode(payload, 0, payload.Length, compressed, 0, compressed.Length);
        if (length < 1) throw new IOException("Could not encode the test scene.");
        using var output = new MemoryStream(); using (var writer = new BinaryWriter(output, Encoding.UTF8, true))
        {
            writer.Write(0x31304b4f); writer.Write((long)length + 40); writer.Write(2L); writer.Write((long)payload.Length);
            writer.Write((long)length + 40); writer.Write(new byte[16]); writer.Write(compressed, 0, length);
        }
        return output.ToArray();
    }
}
sealed class RuntimeScene : IPaintSyncScene
{
    private TerrainPaintSnapshot current;
    public RuntimeScene(TerrainPaintSnapshot initial) { current = initial; }
    public bool CanAccess() => true;
    public TerrainPaintSnapshot Capture() => current;
    public void Apply(TerrainPaintSnapshot before, TerrainPaintSnapshot proposed)
    { if (before.Fingerprint() != current.Fingerprint()) throw new InvalidOperationException("Mock scene changed during application."); current = proposed; }
    public void Edit(int id, int index, float value) { var node = current.Get(0, 0); node.Set(id == -1 ? 0 : id - 1, index, value); current = current.WithNode(node); }
    public float Value(int id, int index) => current.Get(0, 0).Get(id, index);
}
