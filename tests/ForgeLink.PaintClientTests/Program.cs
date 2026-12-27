using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using ForgeLink.Editor;
using ForgeLink.Protocol;
using Newtonsoft.Json.Linq;

if (args.Length != 1) throw new ArgumentException("Pass the room server DLL.");
RunReconnectRegression(args[0]);
using var reservation = new TcpListener(IPAddress.Loopback, 0);
reservation.Start(); int port = ((IPEndPoint)reservation.LocalEndpoint).Port; reservation.Stop();
var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
info.ArgumentList.Add(Path.GetFullPath(args[0])); info.ArgumentList.Add("127.0.0.1"); info.ArgumentList.Add(port.ToString()); info.ArgumentList.Add("paint_scene");
info.Environment["FORGELINK_ROOM_KEY"] = "test-secret-long-enough";
info.Environment["FORGELINK_OWNER_TOKEN"] = "owner-only-test-token";
using var server = Process.Start(info) ?? throw new Exception("Could not start room.");
try
{
    var deadline = Stopwatch.StartNew();
    while (true)
    {
        try { using var check = new TcpClient(); check.Connect("127.0.0.1", port); break; }
        catch (SocketException) { if (deadline.Elapsed > TimeSpan.FromSeconds(8) || server.HasExited) throw; Thread.Sleep(20); }
    }
    using var host = new TestPeer(port, true);
    using var first = new TestPeer(port, false);
    using var second = new TestPeer(port, false);
    var peers = new[] { host, first, second };

    host.Scene.Edit(0, 0, 1, 0.4f);
    host.Scene.Edit(0, 0, 3, 0.6f);
    first.Scene.Edit(0, 1, 2, 0.7f);
    first.Scene.Edit(0, 2, 3, 0.8f);
    first.Scene.EditRange(0, 1, 20, 600, 0.5f);
    second.Scene.Edit(1, 1, 4, 0.5f);
    bool laterEdit = false;
    host.Client.Start();
    Pump(peers, () => host.Messages.Any(s => s.StartsWith("地表同步完成")), () =>
    {
        if (!laterEdit && first.Scene.CaptureCount >= 2)
        { first.Scene.Edit(0, 0, 700, 0.3f); laterEdit = true; }
    });
    Assert(laterEdit && host.Scene.Value(0, 0, 700) == 0, "edit made after guest capture remains pending");
    Assert(host.Scene.Value(0, 0, 1) == 0.4f && first.Scene.Value(0, 0, 1) == 0.4f, "host changes propagate to guest");
    Assert(host.Scene.Value(0, 1, 2) == 0.7f && second.Scene.Value(0, 1, 2) == 0.7f, "first guest changes reach host and second guest");
    Assert(host.Scene.Value(1, 1, 4) == 0.5f, "second guest changes reach host");
    Assert(host.Scene.Value(0, 0, 3) == 0.6f && first.Scene.Value(0, 2, 3) == 0.8f, "same-pixel conflicts retain both sides");
    Assert(host.Messages.Any(s => s.Contains("冲突")), "conflicts are reported");

    host.Messages.Clear(); host.Client.Start();
    Pump(peers, () => host.Messages.Any(s => s.StartsWith("地表同步完成")));
    Assert(host.Scene.Value(0, 0, 700) == 0.3f && second.Scene.Value(0, 0, 700) == 0.3f,
        "later edit reaches other peers on the next round");
    Assert(first.Scene.Value(1, 1, 4) == 0.5f, "second guest edit reaches first guest in the next round");

    first.Scene.Edit(0, 1, 800, 0.33f); host.Scene.FailNext = true;
    host.Messages.Clear(); host.Client.Start();
    Pump(peers, () => host.Messages.Any(s => s.Contains("地表同步失败")));
    Pump(peers, () => peers.All(p => !p.Client.Busy));
    Assert(host.Scene.Value(0, 1, 800) == 0, "failed host application leaves guest change pending");
    host.Messages.Clear(); host.Client.Start();
    Pump(peers, () => host.Messages.Any(s => s.StartsWith("地表同步完成")));
    Assert(host.Scene.Value(0, 1, 800) == 0.33f, "guest change is retried after host application failure");

    host.Scene.Edit(1, 0, 801, 0.33f); first.Scene.FailNext = true;
    host.Messages.Clear(); first.Messages.Clear(); host.Client.Start();
    Pump(peers, () => first.Messages.Any(s => s.Contains("地表同步失败")));
    Pump(peers, () => peers.All(p => !p.Client.Busy));
    Assert(first.Scene.Value(1, 0, 801) == 0 && host.Scene.Value(1, 0, 801) == 0.33f,
        "failed guest application preserves the host change");
    host.Messages.Clear(); host.Client.Start();
    Pump(peers, () => host.Messages.Any(s => s.StartsWith("地表同步完成")));
    Assert(first.Scene.Value(1, 0, 801) == 0.33f, "host change is retried after guest application failure");

    first.Scene.Idle = false; host.Messages.Clear(); host.Scene.Edit(1, 0, 802, 0.25f); host.Client.Start();
    Pump(peers, () => first.Client.Busy);
    for (int i = 0; i < 30; i++) { foreach (var peer in peers) peer.Poll(); Thread.Sleep(2); }
    Assert(first.Scene.Value(1, 0, 802) == 0, "busy guest defers native scene access");
    first.Scene.Idle = true;
    Pump(peers, () => host.Messages.Any(s => s.StartsWith("地表同步完成")));
    Assert(first.Scene.Value(1, 0, 802) == 0.25f, "deferred guest synchronization resumes when idle");

    // Simulate the final acknowledgement being lost after both live scenes
    // have applied their changes. The same TCP peers remain connected, so
    // retry can negotiate their last common baseline without discarding edits.
    first.Scene.Edit(0, 2, 810, 0.17f); host.Scene.Edit(1, 1, 811, 0.29f);
    first.DropFinishAckOnce = true; host.Messages.Clear(); host.Client.Start();
    Pump(peers, () => host.Messages.Any(s => s.Contains("地表同步中断")));
    Pump(peers, () => peers.All(p => !p.Client.Busy));
    Assert(host.Scene.Value(0, 2, 810) == 0.17f && first.Scene.Value(1, 1, 811) == 0.29f,
        "both edits remain applied when the last acknowledgement is lost");
    host.Messages.Clear(); host.Client.Start();
    Pump(peers, () => host.Messages.Any(s => s.StartsWith("地表同步完成")));
    Assert(host.Scene.Value(0, 2, 810) == 0.17f && first.Scene.Value(1, 1, 811) == 0.29f &&
        second.Scene.Value(0, 2, 810) == 0.17f && second.Scene.Value(1, 1, 811) == 0.29f,
        "a lost final acknowledgement recovers from the common previous baseline");

    // A late joiner opened a later host-saved map, then the host edited it
    // again. Only a baseline independently known by the host may be used.
    host.Scene.Edit(0, 0, 850, 0.42f);
    var downloaded = host.Scene.Capture();
    host.ResolveBaseline = hash => hash == downloaded.Fingerprint() ? downloaded : null;
    using (var late = new TestPeer(port, false, new FakeScene(downloaded)))
    {
        var latePeers = new[] { host, first, second, late };
        host.Scene.Edit(0, 0, 850, 0.15f); late.Scene.Edit(1, 2, 852, 0.31f);
        host.Messages.Clear(); host.Client.Start();
        Pump(latePeers, () => host.Messages.Any(s => s.StartsWith("地表同步完成")));
        Assert(late.Scene.Value(0, 0, 850) == 0.15f && host.Scene.Value(1, 2, 852) == 0.31f,
            "late joiner uses the known saved baseline to merge both subsequent edits");
    }
    host.ResolveBaseline = null;
    for (int i = 0; i < 100; i++) { foreach (var peer in peers) peer.Poll(); Thread.Sleep(2); }
    var unknownMap = new FakeScene(host.Scene.Capture()); unknownMap.Edit(0, 0, 855, 0.9f);
    using (var unknown = new TestPeer(port, false, unknownMap))
    {
        var unknownPeers = new[] { host, first, second, unknown };
        unknown.Scene.Edit(0, 1, 856, 0.7f); host.Messages.Clear(); host.Client.Start();
        Pump(unknownPeers, () => host.Messages.Any(s => s.Contains("找不到")));
        Pump(unknownPeers, () => unknownPeers.All(p => !p.Client.Busy));
        Assert(host.Scene.Value(0, 1, 856) == 0 && unknown.Scene.Value(0, 1, 856) == 0.7f,
            "an unknown downloaded baseline is rejected without overwriting either scene");
    }
    for (int i = 0; i < 100; i++) { foreach (var peer in peers) peer.Poll(); Thread.Sleep(2); }

    // Lose the final acknowledgement, disconnect that guest, edit while
    // offline and reconnect with its in-memory current/previous baselines.
    var initialForResume = host.Scene.Capture();
    host.ResolveBaseline = hash => hash == initialForResume.Fingerprint() ? initialForResume : null;
    var offlineScene = new FakeScene(initialForResume);
    PaintResumeState resume;
    using (var transient = new TestPeer(port, false, offlineScene))
    {
        var transientPeers = new[] { host, first, second, transient };
        transient.Scene.Edit(0, 1, 860, 0.21f); host.Scene.Edit(1, 2, 861, 0.31f);
        transient.DropFinishAckOnce = true; host.Messages.Clear(); host.Client.Start();
        Pump(transientPeers, () => host.Messages.Any(s => s.Contains("地表同步中断")));
        Pump(transientPeers, () => transientPeers.All(p => !p.Client.Busy));
        resume = transient.Client.GuestResume();
    }
    host.ResolveBaseline = null;
    for (int i = 0; i < 100; i++) { foreach (var peer in peers) peer.Poll(); Thread.Sleep(2); }
    offlineScene.Edit(0, 2, 862, 0.41f); host.Scene.Edit(1, 1, 863, 0.51f);
    using (var rejoined = new TestPeer(port, false, offlineScene, resume))
    {
        var rejoinedPeers = new[] { host, first, second, rejoined };
        host.Messages.Clear(); host.Client.Start();
        Pump(rejoinedPeers, () => host.Messages.Any(s => s.StartsWith("地表同步完成")));
        Assert(host.Scene.Value(0, 1, 860) == 0.21f && host.Scene.Value(0, 2, 862) == 0.41f &&
            rejoined.Scene.Value(1, 2, 861) == 0.31f && rejoined.Scene.Value(1, 1, 863) == 0.51f,
            "reconnected guest recovers a shared previous baseline and sends offline edits");
    }
    for (int i = 0; i < 100; i++) { foreach (var peer in peers) peer.Poll(); Thread.Sleep(2); }

    using var third = new TestPeer(port, false);
    using var fourth = new TestPeer(port, false);
    using var fifth = new TestPeer(port, false);
    peers = new[] { host, first, second, third, fourth, fifth };
    third.Scene.Edit(1, 0, 900, 0.2f);
    fourth.Scene.Edit(1, 1, 901, 0.4f);
    fifth.Scene.Edit(1, 2, 902, 0.6f);
    for (int round = 0; round < 2; round++)
    {
        host.Messages.Clear(); host.Client.Start();
        Pump(peers, () => host.Messages.Any(s => s.StartsWith("地表同步完成")));
    }
    foreach (var peer in peers)
        Assert(peer.Scene.Value(1, 0, 900) == 0.2f && peer.Scene.Value(1, 1, 901) == 0.4f && peer.Scene.Value(1, 2, 902) == 0.6f,
            "edits from all five guests reach all six participants");
    Console.WriteLine("PASS: two-way paint coordinator over real TCP with six participants, later map baseline, conflicts, failures, lost acknowledgement recovery and idle deferral; mock scenes only");

    // Finish sending a stroke, then unplug that guest while the host's brush
    // is down. Room enumeration order is intentionally unspecified.
    for (int i = 1; i < peers.Length; i++) peers[i].Scene.Edit(0, 1, 930 + i, 0.37f);
    host.Scene.Idle = false; host.DoneFrom = null; host.Disconnected = false;
    host.Messages.Clear(); host.Client.Start();
    Pump(peers, () => host.DoneFrom != null);
    int departed = Array.FindIndex(peers, p => p.Id == host.DoneFrom);
    Assert(departed > 0, "the finished delta belongs to a guest");
    peers[departed].Connection.Dispose();
    peers = peers.Where(p => p.Id != host.DoneFrom).ToArray();
    Pump(peers, () => host.Disconnected);
    Assert(host.Scene.Value(0, 1, 930 + departed) == 0, "no mutation while the host is editing");
    host.Scene.Idle = true;
    Pump(peers, () => !host.Client.Busy);
    for (int i = 1; i <= 5; i++)
        Assert(host.Scene.Value(0, 1, 930 + i) == 0.37f,
            "a disconnect must preserve the fully delivered brush and continue the round: missing " + i + ", departed " + departed);
    Console.WriteLine("PASS: a fully delivered guest stroke survives a disconnect while the host editor is busy");

    // A client without a usable layer layout declines the host request.
    // This must not starve clients later in the room's enumeration order.
    bool declined = false;
    TestPeer declinedPeer = null;
    foreach (var p in peers.Skip(1))
    {
        p.Decline = () => { if (declined) return false; declined = true; declinedPeer = p; return true; };
        p.Scene.Edit(0, 1, 950 + Array.IndexOf(peers, p), 0.27f);
    }
    host.Client.Start();
    Pump(peers, () => !host.Client.Busy);
    Assert(declined && host.Client.LastRoundHasPending &&
        Enumerable.Range(1, peers.Length - 1).Count(i => host.Scene.Value(0, 1, 950 + i) == 0.27f) == peers.Length - 2,
        "cancelled guest must not block later guests or cause a false clean round");
    host.Client.Start(); Pump(peers, () => !host.Client.Busy);
    Assert(Enumerable.Range(1, peers.Length - 1).All(i => host.Scene.Value(0, 1, 950 + i) == 0.27f),
        "the skipped guest can participate in the next round");
    Console.WriteLine("PASS: one unavailable guest cannot starve the rest of the room");
    // A late frame was already in the host receive queue when it moved
    // on. Only the cancelled request may be ignored, even across rounds.
    host.Messages.Clear(); host.LastStarted = null; host.Client.Start();
    Pump(peers, () => host.LastStarted != null && host.Client.Busy);
    host.Client.Handle(JObject.FromObject(new { type = "terrain_done", requestId = declinedPeer.DeclinedRequest, fromPeerId = declinedPeer.Id }));
    Assert(host.Client.Busy && !host.Messages.Any(m => m.Contains("失败")), "a late frame from a skipped pull stopped an unrelated request");
    Pump(peers, () => peers.All(p => !p.Client.Busy));
    Console.WriteLine("PASS: stale frames from a skipped request do not interrupt another guest");
    var incomplete = peers[1];
    incomplete.Scene.Edit(0, 0, 971, .61f);
    incomplete.Scene.Edit(1, 0, 972, .62f);
    incomplete.CancelBeforeDoneOnce = true;
    host.Client.Start();
    Pump(peers, () => peers.All(p => !p.Client.Busy));
    Assert(!incomplete.CancelBeforeDoneOnce && host.Client.LastRoundHasPending &&
        host.Scene.Value(0, 0, 971) == 0f && host.Scene.Value(1, 0, 972) == 0f,
        "received nodes cannot be committed before the guest finishes its batch");
    host.Client.Start();
    Pump(peers, () => peers.All(p => !p.Client.Busy));
    Assert(host.Scene.Value(0, 0, 971) == .61f && host.Scene.Value(1, 0, 972) == .62f, "a complete retry should commit both nodes");
    Console.WriteLine("PASS: an incomplete two-node upload stays atomic and can be retried");
    TestPeer holding = null;
    foreach (var p in peers.Skip(1))
    {
        p.Decline = () =>
        {
            if (holding == null) { holding = p; p.Scene.Idle = false; }
            return false;
        };
        p.Scene.Edit(1, 2, 960 + Array.IndexOf(peers, p), .45f);
    }
    host.Messages.Clear(); host.Client.Start();
    Pump(peers, () => peers.All(p => !p.Client.Busy));
    Assert(holding != null && host.Client.LastRoundHasPending && host.Messages.Any(m => m.Contains("下一轮会重试")) &&
        peers.Skip(1).All(p => host.Scene.Value(1, 2, 960 + Array.IndexOf(peers, p)) == (p == holding ? 0f : .45f)),
        "one editor holding a brush must not stall other uploads");
    holding.Scene.Idle = true;
    host.Client.Start(); Pump(peers, () => peers.All(p => !p.Client.Busy));
    Assert(peers.Skip(1).All(p => host.Scene.Value(1, 2, 960 + Array.IndexOf(peers, p)) == .45f),
        "the deferred stroke must be merged when the editor becomes available");
    Console.WriteLine("PASS: a continuously busy guest yields a turn and resumes on the next round");
    // Starting a new brush after uploading must not stall the return phase.
    // Host-side changes have already been committed at this point.
    holding = null;
    host.Scene.Edit(1, 2, 982, .48f);
    foreach (var p in peers.Skip(1))
    {
        p.Decline = null;
        p.OnFinish = () => { if (holding == null) { holding = p; p.Scene.Idle = false; } };
        p.Scene.Edit(0, 1, 982 + Array.IndexOf(peers, p), .46f);
    }
    host.Client.Start();
    Pump(peers, () => peers.All(p => !p.Client.Busy));
    Assert(holding != null && host.Client.LastRoundHasPending &&
        peers.Skip(1).All(p => host.Scene.Value(0, 1, 982 + Array.IndexOf(peers, p)) == .46f &&
            p.Scene.Value(1, 2, 982) == (p == holding ? 0f : .48f)), "waiting for a guest receipt must not starve later guests");
    holding.Scene.Idle = true;
    host.Client.Start();
    Pump(peers, () => peers.All(p => !p.Client.Busy));
    Assert(peers.All(p => p.Scene.Value(1, 2, 982) == .48f), "the guest must retry its unacknowledged host changes");
    Console.WriteLine("PASS: a busy guest after upload cannot block the return phase or lose either side's paint");
}
finally { if (!server.HasExited) { server.Kill(); server.WaitForExit(); } }

static void Pump(TestPeer[] peers, Func<bool> done, Action step = null)
{
    var deadline = Stopwatch.StartNew();
    while (deadline.Elapsed < TimeSpan.FromSeconds(25))
    {
        foreach (var peer in peers) peer.Poll(); step?.Invoke();
        if (done()) return;
        if (peers.Any(p => p.Connection.Closed)) throw new Exception("Room disconnected: " + string.Join(", ", peers.Select(p => p.Connection.Failure)));
        Thread.Sleep(2);
    }
    throw new Exception("Paint synchronization timed out: " + string.Join(" | ", peers.SelectMany(p => p.Messages)));
}
static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }
static void RunReconnectRegression(string roomDll)
{
    using var reservation = new TcpListener(IPAddress.Loopback, 0);
    reservation.Start(); int port = ((IPEndPoint)reservation.LocalEndpoint).Port; reservation.Stop();
    var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
    info.ArgumentList.Add(Path.GetFullPath(roomDll)); info.ArgumentList.Add("127.0.0.1"); info.ArgumentList.Add(port.ToString()); info.ArgumentList.Add("paint_scene");
    info.Environment["FORGELINK_ROOM_KEY"] = "test-secret-long-enough";
    info.Environment["FORGELINK_OWNER_TOKEN"] = "owner-only-test-token";
    using var server = Process.Start(info) ?? throw new Exception("Could not start reconnect test room.");
    try
    {
        var deadline = Stopwatch.StartNew();
        while (true)
        {
            try { using var check = new TcpClient(); check.Connect("127.0.0.1", port); break; }
            catch (SocketException) { if (deadline.Elapsed > TimeSpan.FromSeconds(8) || server.HasExited) throw; Thread.Sleep(20); }
        }
        using var host = new TestPeer(port, true);
        var guestScene = new FakeScene(host.Scene.Capture());
        PaintResumeState resume;
        using (var guest = new TestPeer(port, false, guestScene))
        {
            var peers = new[] { host, guest };
            guest.Scene.Edit(0, 1, 920, 0.21f);
            host.Client.Start(); Pump(peers, () => host.Messages.Any(s => s.StartsWith("地表同步完成")));
            Assert(host.Scene.Value(0, 1, 920) == 0.21f, "guest edit is acknowledged before disconnect");
            resume = guest.Client.GuestResume();
        }
        for (int i = 0; i < 100; i++) { host.Poll(); Thread.Sleep(2); }
        host.Scene.Edit(0, 1, 920, 0.81f);
        guestScene.Edit(1, 2, 921, 0.41f);
        using (var rejoined = new TestPeer(port, false, guestScene, resume))
        {
            var peers = new[] { host, rejoined };
            host.Messages.Clear(); host.Client.Start();
            Pump(peers, () => host.Messages.Any(s => s.StartsWith("地表同步完成")));
            Assert(rejoined.Scene.Value(0, 1, 920) == 0.81f && host.Scene.Value(1, 2, 921) == 0.41f,
                "reconnect selects the latest shared baseline for changes to previously synchronized samples");
        }
        Console.WriteLine("PASS: reconnect prefers the latest shared baseline for already synchronized samples");
    }
    finally { if (!server.HasExited) { server.Kill(); server.WaitForExit(); } }
}

sealed class TestPeer : IDisposable
{
    public readonly string Id;
    public string DoneFrom;
    public bool Disconnected;
    public Func<bool> Decline;
    public Action OnFinish;
    public readonly RoomConnection Connection = new();
    public readonly FakeScene Scene;
    public readonly PaintSyncClient Client;
    public readonly List<string> Messages = new();
    public bool DropFinishAckOnce;
    public bool CancelBeforeDoneOnce;
    public string DeclinedRequest, LastStarted;
    public Func<string, TerrainPaintSnapshot> ResolveBaseline;
    public TestPeer(int port, bool owner, FakeScene scene = null, PaintResumeState resume = null)
    {
        Scene = scene ?? new FakeScene();
        Connection.Start("127.0.0.1", port, "test-secret-long-enough", "paint_scene", owner ? "owner-only-test-token" : null);
        JObject snapshot = null; var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromSeconds(8))
        {
            if (Connection.TryRead(out var message) && (string)message["type"] == "snapshot") { snapshot = message; break; }
            if (Connection.Closed) throw new Exception("Could not connect: " + Connection.Failure);
            Thread.Sleep(2);
        }
        if (snapshot == null || (bool)snapshot["isOwner"] != owner) throw new Exception("Incorrect authenticated room role.");
        Id = (string)snapshot["peerId"];
        Client = new PaintSyncClient(owner, (string)snapshot["peerId"], Scene.Capture(), Scene, Send, Messages.Add,
            hash => ResolveBaseline?.Invoke(hash), resume);
        if (!Connection.Send(new { type = "peer_ready" })) throw new IOException("Paint peer readiness failed.");
        // A new TCP connection has a new peer id. Don't start the owner's
        // next pull until the room has actually admitted this editor.
        deadline.Restart();
        while (deadline.Elapsed < TimeSpan.FromSeconds(8))
        {
            if (Connection.TryRead(out var message) && (string)message["type"] == "roster" &&
                message["members"].Any(m => (string)m["peerId"] == (string)snapshot["peerId"])) return;
            if (Connection.Closed) break;
            Thread.Sleep(2);
        }
        throw new IOException("Missing ready roster.");
    }
    private bool Send(object value)
    {
        var message = JObject.FromObject(value);
        if ((DropFinishAckOnce && (string)message["type"] == "terrain_finish_ack") ||
            (CancelBeforeDoneOnce && (string)message["type"] == "terrain_done"))
        {
            DropFinishAckOnce = CancelBeforeDoneOnce = false;
            return Connection.Send(new { type = "terrain_cancel", requestId = (string)message["requestId"], targetPeerId = (string)message["targetPeerId"] });
        }
        return Connection.Send(value);
    }
    public void Poll()
    {
        while (Connection.TryRead(out var message))
        {
            string type = (string)message["type"];
            if (type == "terrain_request_started") LastStarted = (string)message["requestId"];
            if (type == "terrain_finish") OnFinish?.Invoke();
            if (type == "terrain_done") DoneFrom = (string)message["fromPeerId"];
            if (type == "terrain_cancelled" && (string)message["code"] == "peer_disconnected") Disconnected = true;
            if (type == "terrain_request" && Decline?.Invoke() == true)
            {
                DeclinedRequest = (string)message["requestId"];
                Connection.Send(new { type = "terrain_cancel", requestId = (string)message["requestId"], targetPeerId = (string)message["fromPeerId"] });
                continue;
            }
            Client.Handle(message);
        }
        Client.Tick();
    }
    public void Dispose() { Client.Close(); Connection.Dispose(); }
}
sealed class FakeScene : IPaintSyncScene
{
    private const int Side = 32;
    private TerrainPaintSnapshot current;
    public bool Idle = true, FailNext;
    public int CaptureCount;
    public FakeScene()
    {
        string schema = new('a', 64);
        var frames = new List<TerrainPaintFrame>();
        for (int x = 0; x < 2; x++) frames.Add(new TerrainPaintFrame(x, 0, Side, Side, schema, new[] { 1, 2, 3 },
            new[] { new float[Side * Side], new float[Side * Side], new float[Side * Side] }));
        current = new TerrainPaintSnapshot(2, 1, 100, frames);
    }
    public FakeScene(TerrainPaintSnapshot snapshot) { current = snapshot ?? throw new ArgumentNullException(nameof(snapshot)); }
    public bool CanAccess() => Idle;
    public TerrainPaintSnapshot Capture() { CaptureCount++; return current; }
    public void Apply(TerrainPaintSnapshot before, TerrainPaintSnapshot proposed)
    {
        if (current.Fingerprint() != before.Fingerprint()) throw new InvalidOperationException("Mock scene changed during apply.");
        if (FailNext && before.Fingerprint() != proposed.Fingerprint()) { FailNext = false; throw new IOException("simulated application failure"); }
        current = proposed;
    }
    public void Edit(int x, int layer, int index, float value)
    { var frame = current.Get(x, 0); frame.Set(layer, index, value); current = current.WithNode(frame); }
    public void EditRange(int x, int layer, int start, int count, float value)
    { var frame = current.Get(x, 0); for (int i = start; i < start + count; i++) frame.Set(layer, i, value); current = current.WithNode(frame); }
    public float Value(int x, int layer, int index) => current.Get(x, 0).Get(layer + 1, index);
}
