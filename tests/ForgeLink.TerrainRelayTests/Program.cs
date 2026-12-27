using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using ForgeLink.Protocol;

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
    var deadline = DateTime.UtcNow.AddSeconds(8);
    while (true) { try { using var check = new TcpClient(); check.Connect("127.0.0.1", port); break; } catch (SocketException) { if (DateTime.UtcNow > deadline || server.HasExited) throw; Thread.Sleep(30); } }
    using var owner = new Client(port, "owner-only-test-token");
    using var guest = new Client(port, null);
    using var other = new Client(port, null);
    string ownerId = owner.Snapshot.GetProperty("peerId").GetString();
    string guestId = guest.Snapshot.GetProperty("peerId").GetString();
    Assert(owner.Snapshot.GetProperty("isOwner").GetBoolean() && !guest.Snapshot.GetProperty("isOwner").GetBoolean(), "owner is authenticated");

    string flush = Guid.NewGuid().ToString("D");
    guest.Send(new { type="terrain_flush_request", requestId=flush });
    var flushRequest=owner.Read("terrain_flush_request");
    Assert(flushRequest.GetProperty("requestId").GetString()==flush && flushRequest.GetProperty("fromPeerId").GetString()==guestId,
        "guest can request an immediate final round");
    string heightFlush = Guid.NewGuid().ToString("D");
    guest.Send(new { type="terrain_flush_request", requestId=heightFlush, height=true });
    Assert(owner.Read("terrain_flush_request").GetProperty("height").GetBoolean(), "independent height flush");
    guest.Send(new { type="terrain_flush_cancel", requestId=heightFlush });
    Assert(guest.Read("terrain_error").GetProperty("code").GetString()=="invalid_flush_request", "wrong channel cannot cancel height flush");
    owner.Send(new { type="terrain_flush_started", requestId=heightFlush, targetPeerId=guestId, height=true });
    Assert(guest.Read("terrain_flush_started").GetProperty("height").GetBoolean(), "matching height flush survives mismatched cancellation");
    other.Send(new { type="terrain_flush_started", requestId=flush, targetPeerId=guestId });
    Assert(other.Read("terrain_error").GetProperty("code").GetString()=="invalid_flush_request", "another guest cannot acknowledge the flush");
    owner.Send(new { type="terrain_flush_started", requestId=flush, targetPeerId=guestId });
    Assert(guest.Read("terrain_flush_started").GetProperty("requestId").GetString()==flush, "only the owner can start the requested final round");
    owner.Send(new { type="terrain_flush_started", requestId=flush, targetPeerId=guestId });
    Assert(owner.Read("terrain_error").GetProperty("code").GetString()=="invalid_flush_request", "a flush cannot be acknowledged twice");
    string cancelledFlush=Guid.NewGuid().ToString("D");
    guest.Send(new { type="terrain_flush_request", requestId=cancelledFlush });
    owner.Read("terrain_flush_request");
    guest.Send(new { type="terrain_flush_cancel", requestId=cancelledFlush });
    Assert(owner.Read("terrain_flush_cancelled").GetProperty("requestId").GetString()==cancelledFlush,
        "a guest can cancel a pending close request");

    guest.Send(new { type = "terrain_peers" });
    Assert(guest.Read("terrain_error").GetProperty("code").GetString() == "not_owner", "guest cannot request participant list");
    owner.Send(new { type = "terrain_peers" });
    var listed = owner.Read("terrain_peers").GetProperty("peers").EnumerateArray().Select(e => e.GetString()).ToArray();
    Assert(listed.Length == 2 && listed.Contains(guestId), "owner can find both guests");

    string request = Guid.NewGuid().ToString("D");
    string baselineHash = new string('a', 64);
    string previousHash = new string('b', 64);
    owner.Send(new { type = "terrain_request", requestId = request, targetPeerId = guestId, sha256 = baselineHash, previousSha256 = previousHash });
    Assert(owner.Read("terrain_request_started").GetProperty("peerId").GetString() == guestId, "request started for target guest");
    var incomingRequest = guest.Read("terrain_request");
    Assert(incomingRequest.GetProperty("fromPeerId").GetString() == ownerId && incomingRequest.GetProperty("baselineSha256").GetString() == baselineHash &&
        incomingRequest.GetProperty("previousSha256").GetString() == previousHash, "guest gets both proposed baseline identities");
    string heightRequest = Guid.NewGuid().ToString("D");
    owner.Send(new { type="terrain_request", height=true, requestId=heightRequest, targetPeerId=guestId, sha256=baselineHash });
    Assert(owner.Read("terrain_request_started").GetProperty("height").GetBoolean() &&
        guest.Read("terrain_request").GetProperty("height").GetBoolean(), "concurrent height and material requests use distinct channels");
    guest.Send(new { type="terrain_done", requestId=heightRequest, targetPeerId=ownerId });
    Assert(guest.Read("terrain_error").GetProperty("code").GetString()=="unknown_request", "paint messages cannot finish a height request");
    guest.Send(new { type="terrain_begin", height=true, requestId=heightRequest, targetPeerId=ownerId,
        transferId=Guid.NewGuid().ToString("D"), transferVersion=1, nodeX=0, nodeY=0, size=256, sha256=baselineHash });
    var legacy = guest.Read("terrain_error");
    Assert(legacy.GetProperty("height").GetBoolean() && legacy.GetProperty("code").GetString()=="invalid_transfer",
        "height channel rejects legacy chunks before allocation");
    guest.Send(new { type="terrain_cancel", height=true, requestId=heightRequest, targetPeerId=ownerId });
    Assert(guest.Read("terrain_cancelled").GetProperty("height").GetBoolean() &&
        owner.Read("terrain_cancelled").GetProperty("height").GetBoolean(), "height cancellation leaves the original paint request usable");
    Console.WriteLine("PASS: overlapping height and paint requests, tagged flushes, independent cancellation and cross-channel rejection");
    guest.Send(new { type = "terrain_baseline", requestId = request, targetPeerId = ownerId, sha256 = new string('c', 64) });
    Assert(guest.Read("terrain_error").GetProperty("code").GetString() == "invalid_baseline", "unoffered baseline rejected");
    guest.Send(new { type = "terrain_baseline", requestId = request, targetPeerId = ownerId, sha256 = previousHash });
    Assert(owner.Read("terrain_baseline").GetProperty("sha256").GetString() == previousHash, "offered previous baseline is relayed");
    guest.Send(new { type = "terrain_baseline", requestId = request, targetPeerId = ownerId, sha256 = baselineHash });
    Assert(guest.Read("terrain_error").GetProperty("code").GetString() == "invalid_baseline", "duplicate baseline selection rejected");
    owner.Send(new { type = "terrain_request", requestId = Guid.NewGuid().ToString("D"), targetPeerId = guestId, sha256 = baselineHash });
    Assert(owner.Read("terrain_error").GetProperty("code").GetString() == "invalid_request", "duplicate guest request rejected");
    other.Send(new { type = "terrain_done", requestId = request, targetPeerId = ownerId });
    Assert(other.Read("terrain_error").GetProperty("code").GetString() == "unknown_request", "unrelated peer cannot inject data");

    const int axis = 129;
    float[] baseline = Enumerable.Range(0, axis * axis).Select(i => (float)(i % 10)).ToArray();
    float[] changed = baseline.Select(x => x + 1).ToArray();
    var patch = TerrainPatch.FromDifference(1, 2, axis, axis, baseline, changed);
    Transfer(guest, owner, guestId, ownerId, request, patch, testBackpressure: true);
    var paintBase = new TerrainPaintFrame(1, 2, axis, axis, new string('a', 64), new[] { 1, 2 },
        new[] { new float[axis * axis], new float[axis * axis] });
    var paintChanged = paintBase.Clone();
    for (int i = 0; i < 5000; i++) paintChanged.Set(0, i, 0.25f);
    var paintPatch = TerrainPaintPatch.FromDifference(paintBase, paintChanged);
    guest.Send(new { type="terrain_begin", requestId=request, targetPeerId=ownerId, transferId=Guid.NewGuid().ToString("D"),
        nodeX=1, nodeY=2, size=100, sha256=new string('a',64), transferVersion=3 });
    Assert(guest.Read("terrain_error").GetProperty("code").GetString() == "invalid_transfer", "unknown transfer version rejected");
    TransferPaint(guest, owner, guestId, ownerId, request, paintPatch, paintBase);
    guest.Send(new { type = "terrain_done", requestId = request, targetPeerId = ownerId });
    Assert(owner.Read("terrain_done").GetProperty("fromPeerId").GetString() == guestId, "all guest nodes finished");
    Transfer(owner, guest, ownerId, guestId, request, patch, testBackpressure: false);
    TransferPaint(owner, guest, ownerId, guestId, request, paintPatch, paintBase);
    owner.Send(new { type = "terrain_finish", requestId = request, targetPeerId = guestId });
    Assert(guest.Read("terrain_finish").GetProperty("requestId").GetString() == request, "round trip finished");
    guest.Send(new { type="terrain_begin", requestId=request, targetPeerId=ownerId, transferId=Guid.NewGuid().ToString("D"),
        nodeX=1, nodeY=2, size=100, sha256=new string('a',64), transferVersion=2, transferKind="paint_delta" });
    Assert(guest.Read("terrain_error").GetProperty("code").GetString() == "invalid_transfer", "new paint deltas cannot be injected after finish");
    TransferPaint(guest, owner, guestId, ownerId, request, paintPatch, paintBase, "paint_ack");
    guest.Send(new { type = "terrain_finish_ack", requestId = request, targetPeerId = ownerId });
    Assert(owner.Read("terrain_finish_ack").GetProperty("requestId").GetString() == request, "receiver confirmed baseline update");
    owner.Send(new { type = "snapshot" });
    Assert(owner.Read("snapshot").GetProperty("isOwner").GetBoolean(), "room remains usable after terrain transfer");

    string interrupted = Guid.NewGuid().ToString("D");
    owner.Send(new { type = "terrain_request", requestId = interrupted, targetPeerId = guestId, sha256 = baselineHash });
    owner.Read("terrain_request_started"); guest.Read("terrain_request");
    guest.Close();
    var cancelled = owner.Read("terrain_cancelled");
    Assert(cancelled.GetProperty("requestId").GetString() == interrupted && cancelled.GetProperty("code").GetString() == "peer_disconnected", "disconnect cancels incomplete terrain request");
    owner.Send(new { type="terrain_request", requestId=Guid.NewGuid().ToString("D"), targetPeerId=guestId, sha256=baselineHash });
    Assert(owner.Read("terrain_error").GetProperty("code").GetString()=="peer_unavailable", "a peer leaving between enumeration and a request is reported distinctly");
    Console.WriteLine("PASS: terrain height and paint transfer over real TCP, acknowledged chunks, backpressure and disconnect handling; no editor application");
}
finally { if (!server.HasExited) { server.Kill(); server.WaitForExit(); } }

static void TransferPaint(Client senderClient, Client receiverClient, string senderId, string receiverId, string request,
    TerrainPaintPatch patch, TerrainPaintFrame layout, string kind = null)
{
    var sender = new TerrainPaintTransferSender(patch); var desc = sender.Descriptor;
    senderClient.Send(new { type="terrain_begin", requestId=request, targetPeerId=receiverId, transferId=desc.Id,
        nodeX=desc.NodeX, nodeY=desc.NodeY, size=desc.Size, sha256=desc.Sha256, transferVersion=desc.Version, transferKind=kind });
    var begin=receiverClient.Read("terrain_begin");
    Assert(begin.GetProperty("transferVersion").GetInt32() == 2 && begin.GetProperty("fromPeerId").GetString() == senderId,
        "paint format and sender identity preserved");
    if (kind != null) Assert(begin.GetProperty("transferKind").GetString() == kind, "paint acknowledgement type preserved");
    var receiver = new TerrainPaintTransferReceiver(new TerrainTransferDescriptor { Version=begin.GetProperty("transferVersion").GetInt32(),
        Id=begin.GetProperty("transferId").GetString(), NodeX=begin.GetProperty("nodeX").GetInt32(),
        NodeY=begin.GetProperty("nodeY").GetInt32(), Size=begin.GetProperty("size").GetInt32(), Sha256=begin.GetProperty("sha256").GetString() }, layout);
    receiverClient.Send(new { type="terrain_ready", requestId=request, targetPeerId=senderId, transferId=desc.Id });
    senderClient.Read("terrain_ready"); int count=0;
    while (!sender.Complete)
    {
        byte[] chunk=sender.Next(out int offset);
        senderClient.Send(new { type="terrain_chunk", requestId=request, targetPeerId=receiverId, transferId=desc.Id,
            offset, data=Convert.ToBase64String(chunk) });
        var wire=receiverClient.Read("terrain_chunk");
        receiver.Append(wire.GetProperty("offset").GetInt32(), Convert.FromBase64String(wire.GetProperty("data").GetString()));
        int next=offset+chunk.Length;
        receiverClient.Send(new { type="terrain_chunk_ack", requestId=request, targetPeerId=senderId, transferId=desc.Id, offset=next });
        Assert(senderClient.Read("terrain_chunk_ack").GetProperty("offset").GetInt32() == next, "paint chunk acknowledgement is ordered");
        count++;
    }
    Assert(count > 1, "paint payload is split into bounded chunks");
    senderClient.Send(new { type="terrain_end", requestId=request, targetPeerId=receiverId, transferId=desc.Id });
    receiverClient.Read("terrain_end");
    var received=receiver.Finish();
    Assert(received.Count == patch.Count && received.IsSubsetOf(patch), "paint transfer preserves all changed vectors");
    receiverClient.Send(new { type="terrain_complete", requestId=request, targetPeerId=senderId, transferId=desc.Id });
    senderClient.Read("terrain_complete");
}

static void Transfer(Client senderClient, Client receiverClient, string senderId, string receiverId, string request, TerrainPatch patch, bool testBackpressure)
{
    var sender = new TerrainTransferSender(patch);
    var desc = sender.Descriptor;
    senderClient.Send(new { type="terrain_begin", requestId=request, targetPeerId=receiverId, transferId=desc.Id,
        nodeX=desc.NodeX, nodeY=desc.NodeY, size=desc.Size, sha256=desc.Sha256 });
    var begin = receiverClient.Read("terrain_begin");
    Assert(begin.GetProperty("fromPeerId").GetString() == senderId, "sender identity preserved");
    var receiver = new TerrainTransferReceiver(new TerrainTransferDescriptor { Version=1, Id=begin.GetProperty("transferId").GetString(),
        NodeX=begin.GetProperty("nodeX").GetInt32(), NodeY=begin.GetProperty("nodeY").GetInt32(), Size=begin.GetProperty("size").GetInt32(), Sha256=begin.GetProperty("sha256").GetString() });
    receiverClient.Send(new { type="terrain_ready", requestId=request, targetPeerId=senderId, transferId=desc.Id });
    senderClient.Read("terrain_ready");
    int count=0;
    while (!sender.Complete)
    {
        byte[] chunk = sender.Next(out int offset);
        string encoded = Convert.ToBase64String(chunk);
        senderClient.Send(new { type="terrain_chunk", requestId=request, targetPeerId=receiverId, transferId=desc.Id, offset, data=encoded });
        var wire = receiverClient.Read("terrain_chunk");
        receiver.Append(wire.GetProperty("offset").GetInt32(), Convert.FromBase64String(wire.GetProperty("data").GetString()));
        if (testBackpressure && count == 0)
        {
            senderClient.Send(new { type="terrain_chunk", requestId=request, targetPeerId=receiverId, transferId=desc.Id, offset, data=encoded });
            Assert(senderClient.Read("terrain_error").GetProperty("code").GetString() == "invalid_chunk", "second unacknowledged chunk rejected");
        }
        int next=offset+chunk.Length;
        receiverClient.Send(new { type="terrain_chunk_ack", requestId=request, targetPeerId=senderId, transferId=desc.Id, offset=next });
        Assert(senderClient.Read("terrain_chunk_ack").GetProperty("offset").GetInt32() == next, "acknowledgement advances exactly one chunk");
        count++;
    }
    Assert(count > 20, "large payload split into bounded chunks");
    senderClient.Send(new { type="terrain_end", requestId=request, targetPeerId=receiverId, transferId=desc.Id });
    receiverClient.Read("terrain_end");
    Assert(receiver.Finish().Count == patch.Count, "received patch passes integrity checks");
    receiverClient.Send(new { type="terrain_complete", requestId=request, targetPeerId=senderId, transferId=desc.Id });
    senderClient.Read("terrain_complete");
}
static void Assert(bool ok, string message) { if (!ok) throw new Exception(message); }

sealed class Client : IDisposable
{
    private readonly TcpClient socket;
    private readonly StreamReader reader;
    private readonly StreamWriter writer;
    public JsonElement Snapshot { get; }
    public Client(int port, string ownerToken)
    {
        socket = new TcpClient { NoDelay = true, ReceiveTimeout = 8000, SendTimeout = 8000 };
        socket.Connect("127.0.0.1", port);
        var stream=socket.GetStream();
        reader=new StreamReader(stream, leaveOpen:true);
        writer=new StreamWriter(stream, new System.Text.UTF8Encoding(false), leaveOpen:true) { AutoFlush=true };
        Send(new { type="hello", protocol=VersionInfo.Protocol, modVersion=VersionInfo.ModVersion,
            gameVersion=VersionInfo.GameVersion, key="test-secret-long-enough", scene="terrain_scene", ownerToken });
        Snapshot=Read("snapshot");
        Send(new { type="peer_ready" });
        Read("roster");
    }
    public void Send(object message) => writer.WriteLine(JsonSerializer.Serialize(message));
    public JsonElement Read(string expected)
    {
        while (true)
        {
            string line=reader.ReadLine() ?? throw new IOException("Unexpected room disconnect");
            using var json=JsonDocument.Parse(line);
            var value=json.RootElement.Clone();
            string type=value.GetProperty("type").GetString();
            if (type == expected) return value;
            // A departing peer broadcasts these independently of terrain relay
            // messages; they may be interleaved after terrain_cancelled.
            if (type is "presence" or "camera_remove" or "roster") continue;
            throw new Exception("Expected " + expected + ", got " + value);
        }
    }
    public void Close() => socket.Close();
    public void Dispose() { writer.Dispose(); reader.Dispose(); socket.Dispose(); }
}
