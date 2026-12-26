using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using ForgeLink.Editor;
using Newtonsoft.Json.Linq;

if (args.Length != 1) throw new ArgumentException("Pass the path to ForgeLink.Room.dll");
var reservation = new TcpListener(IPAddress.Loopback, 0);
reservation.Start();
int port = ((IPEndPoint)reservation.LocalEndpoint).Port;
reservation.Stop();
var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
info.ArgumentList.Add(Path.GetFullPath(args[0])); info.ArgumentList.Add("127.0.0.1"); info.ArgumentList.Add(port.ToString()); info.ArgumentList.Add("test_scene");
info.Environment["FORGELINK_ROOM_KEY"] = "test-secret-long-enough";
info.Environment["FORGELINK_OWNER_TOKEN"] = "host-only-test-token";
using var server = Process.Start(info) ?? throw new Exception("Could not start room");
using var a = new RoomConnection();
using var b = new RoomConnection();
try
{
    // Wait for the process to start listening without consuming a room connection.
    var deadline = DateTime.UtcNow.AddSeconds(5);
    while (true)
    {
        try { using var probe = new TcpClient(); probe.Connect("127.0.0.1", port); break; }
        catch (SocketException) { if (DateTime.UtcNow > deadline || server.HasExited) throw; Thread.Sleep(50); }
    }
    a.Start("127.0.0.1", port, "test-secret-long-enough", "test_scene", "host-only-test-token");
    b.Start("127.0.0.1", port, "test-secret-long-enough", "test_scene");
    var hostSnapshot = Read(a); var guestSnapshot = Read(b);
    Expect(hostSnapshot, "snapshot"); Expect(guestSnapshot, "snapshot");
    Assert((bool)hostSnapshot["isOwner"] && !(bool)guestSnapshot["isOwner"], "host identity authenticated separately from the room key");
    Assert(a.Send(new { type = "snapshot" }) && (string)Read(a)["code"] == "not_ready", "snapshot acceptance is required");
    Ready(a);
    Ready(b, a);
    using (var wrongOwner = new RoomConnection())
    {
        wrongOwner.Start("127.0.0.1", port, "test-secret-long-enough", "test_scene", "wrong-owner-token");
        var rejected = Read(wrongOwner);
        Assert((string)rejected["type"] == "error" && (string)rejected["code"] == "handshake_rejected", "invalid host token rejected");
    }
    using (var duplicateOwner = new RoomConnection())
    {
        duplicateOwner.Start("127.0.0.1", port, "test-secret-long-enough", "test_scene", "host-only-test-token");
        var rejected = Read(duplicateOwner);
        Assert((string)rejected["type"] == "error" && (string)rejected["code"] == "handshake_rejected", "second host identity rejected");
    }
    var id = Guid.NewGuid().ToString("D");
    var requestId = Guid.NewGuid().ToString("D");
    Assert(a.Send(new { type = "create", id, requestId, prefab = "barrel_a", frame = new[] { 1,0,0,0,1,0,0,0,1,1,2,3 } }), "send create");
    var changeA = Read(a); var changeB = Read(b);
    Expect(changeA, "change"); Expect(changeB, "change");
    Assert((string)changeA["requestId"] == requestId && (long)changeB["entity"]["revision"] == 1, "create broadcast");
    Assert(a.Send(new { type = "presence", id, mode = "rotate" }), "send presence");
    var presence = Read(b); Expect(presence, "presence"); Assert((string)presence["id"] == id, "presence identity");
    Assert(b.Send(new { type = "update", id, requestId = Guid.NewGuid().ToString("D"), revision = 1, frame = new[] { 1,0,0,0,1,0,0,0,1,4,5,6 } }), "send update");
    Assert((int)Read(a)["entity"]["frame"][9] == 4, "received update"); Expect(Read(b), "change");
    using var c = new RoomConnection();
    c.Start("127.0.0.1", port, "test-secret-long-enough", "test_scene");
    Expect(Read(c), "snapshot");
    Ready(c, a, b);
    var barrierId = Guid.NewGuid().ToString("D");
    var precedingId = Guid.NewGuid().ToString("D");
    Assert(a.Send(new { type = "create", id = precedingId, requestId = Guid.NewGuid().ToString("D"), prefab = "barrel_a", frame = new[] { 1,0,0,0,1,0,0,0,1,7,8,9 } }), "send preceding change");
    Assert(a.Send(new { type = "sync_barrier", requestId = barrierId }), "send barrier");
    Expect(Read(a), "change");
    foreach (var recipient in new[] { b, c })
    {
        var before = Read(recipient); var marker = Read(recipient);
        Assert((string)before["type"] == "change" && (string)before["id"] == precedingId &&
            (string)marker["type"] == "sync_barrier" && (string)marker["requestId"] == barrierId,
            "barrier is ordered after the preceding edit for every participant");
    }
    a.Send(new { type = "sync_barrier_ack", requestId = barrierId });
    Assert((string)Read(a)["code"] == "invalid_request", "sender cannot acknowledge its own barrier");
    b.Send(new { type = "sync_barrier_ack", requestId = barrierId });
    Thread.Sleep(150);
    Assert(!a.TryRead(out _), "barrier waits for every participant");
    c.Send(new { type = "sync_barrier_ack", requestId = barrierId });
    var done = Read(a); Assert((string)done["type"] == "sync_barrier_done" && (string)done["requestId"] == barrierId, "barrier finishes after all acknowledgements");

    var cancelledId = Guid.NewGuid().ToString("D");
    a.Send(new { type = "sync_barrier", requestId = cancelledId });
    Expect(Read(b), "sync_barrier"); Expect(Read(c), "sync_barrier");
    a.Send(new { type = "sync_barrier_cancel", requestId = cancelledId });
    var departingId = Guid.NewGuid().ToString("D");
    a.Send(new { type = "sync_barrier", requestId = departingId });
    Assert((string)Read(b)["requestId"] == departingId && (string)Read(c)["requestId"] == departingId, "cancel releases the sender for a new barrier");
    b.Send(new { type = "sync_barrier_ack", requestId = cancelledId });
    b.Send(new { type = "sync_barrier_ack", requestId = departingId });
    Thread.Sleep(150);
    Assert(!a.TryRead(out _), "late cancelled acknowledgement does not complete a different barrier");
    c.Dispose();
    done = Read(a);
    Assert((string)done["type"] == "sync_barrier_done" && (string)done["requestId"] == departingId, "departure releases the remaining barrier wait");
    JObject rosterAfterDeparture;
    do { rosterAfterDeparture = Read(b); } while ((string)rosterAfterDeparture["type"] != "roster");
    var crates = new HashSet<string>();
    for (int i = 0; i < 24; i++)
    {
        var crateId = Guid.NewGuid().ToString("D");
        crates.Add(crateId);
        Assert(b.Send(new { type = "create", id = crateId, requestId = Guid.NewGuid().ToString("D"),
            prefab = "crate_b_equipment_3阶", frame = new[] {1,0,0,0,1,0,0,0,1,400+i,3,4} }), "guest creates crate");
        Expect(Read(b), "change");
        var change = Read(a);
        while ((string)change["type"] != "change") change = Read(a);
        Assert((string)change["id"] == crateId && (string)change["entity"]["prefab"] == "crate_b_equipment_3阶",
            "host receives the original crate name");
    }
    b.Dispose();
    for (int i = 0; ; i++)
    {
        Assert(i < 20, "host gets empty roster");
        var next = Read(a);
        if ((string)next["type"] == "roster" && ((JArray)next["members"]).Count == 1) break;
    }
    Assert(!server.HasExited && !a.Closed, "last guest departure leaves the host online");
    using var returning = new RoomConnection();
    returning.Start("127.0.0.1", port, "test-secret-long-enough", "test_scene");
    var restored = Read(returning);
    Expect(restored, "snapshot");
    Assert(((JArray)restored["entities"]).Count(e => crates.Contains((string)e["id"]) &&
        (string)e["prefab"] == "crate_b_equipment_3阶" && (bool?)e["deleted"] != true) == 24,
        "all guest crates survive departure and rejoin");
    Ready(returning, a);
    Console.WriteLine("PASS: host authentication, object updates, ordered barriers, last guest leaves and rejoins same room");
}
finally
{
    a.Dispose(); b.Dispose();
    if (!server.HasExited) { server.Kill(); server.WaitForExit(); }
}

static void Ready(RoomConnection joining, params RoomConnection[] existing)
{
    Assert(joining.Send(new { type = "peer_ready" }), "send peer readiness");
    foreach (var client in existing.Append(joining))
    {
        var roster = Read(client);
        Expect(roster, "roster");
        Assert(((JArray)roster["members"]).Count == existing.Length + 1, "ready roster count");
    }
}
static JObject Read(RoomConnection client)
{
    var until = DateTime.UtcNow.AddSeconds(5);
    while (DateTime.UtcNow < until)
    {
        if (client.TryRead(out var value)) return value;
        if (client.Closed) throw new Exception("Client closed: " + client.Failure);
        Thread.Sleep(10);
    }
    throw new Exception("Timeout waiting for room message");
}
static void Expect(JObject message, string type) => Assert((string)message["type"] == type, "expected " + type + ": " + message);
static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }
