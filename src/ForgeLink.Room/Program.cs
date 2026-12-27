using System.Net;
using System.IO.Compression;
using System.Net.Sockets;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using ForgeLink.Protocol;

namespace ForgeLink.Room;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 5 && args[0] == "--cleanup-temporary")
        {
            if (!int.TryParse(args[3], out var cleanupPid) || !long.TryParse(args[4], out var cleanupStart)) return 1;
            ForgeLink.Editor.TemporaryMaps.CleanupAfterOwnerExit(args[1], args[2], cleanupPid, cleanupStart);
            return 0;
        }
        if (args.Length != 3 || !IPAddress.TryParse(args[0], out var address) ||
            !int.TryParse(args[1], out var port) || port is < 1 or > 65535 ||
            string.IsNullOrWhiteSpace(args[2]) || args[2].Length > 128)
        {
            Console.Error.WriteLine("Usage: ForgeLink.Room <listen-ip> <port> <scene-id>");
            Console.Error.WriteLine("Set FORGELINK_ROOM_KEY to a shared secret (at least 12 characters).");
            return 1;
        }
        if (!IPAddress.IsLoopback(address))
        {
            Console.Error.WriteLine("The room service only accepts loopback bindings; use the Steam relay for internet connections.");
            return 1;
        }
        var key = Environment.GetEnvironmentVariable("FORGELINK_ROOM_KEY");
        if (key is null || Encoding.UTF8.GetByteCount(key) is < 12 or > 256)
        {
            Console.Error.WriteLine("FORGELINK_ROOM_KEY must be 12 to 256 UTF-8 bytes.");
            return 1;
        }
        string[]? managedScripts;
        try { managedScripts = ManagedScriptCatalogWire.Decode(Environment.GetEnvironmentVariable("FORGELINK_MANAGED_SCRIPT_CATALOG")); }
        catch (Exception ex) when (ex is InvalidDataException or DecoderFallbackException) { Console.Error.WriteLine("Invalid managed-script catalogue."); return 1; }
        var listener = new TcpListener(address, port);
        var room = new Room(args[2], key, Environment.GetEnvironmentVariable("FORGELINK_MAP_MODULE_DIR"), Environment.GetEnvironmentVariable("FORGELINK_OWNER_TOKEN"), managedScripts);
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); listener.Stop(); };
        if (int.TryParse(Environment.GetEnvironmentVariable("FORGELINK_PARENT_PID"), out var parentId) && parentId > 0)
        {
            try
            {
                var parent = Process.GetProcessById(parentId);
                _ = Task.Run(async () =>
                {
                    try { await parent.WaitForExitAsync(stop.Token); }
                    catch (OperationCanceledException) { return; }
                    finally { parent.Dispose(); }
                    stop.Cancel(); listener.Stop();
                });
            }
            catch (ArgumentException) { Console.Error.WriteLine("Parent process is no longer running."); return 1; }
        }
        try
        {
            listener.Start();
            Console.WriteLine($"ForgeLink experimental room listening on {address}:{port}; scene: {args[2]}");
            while (!stop.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(stop.Token);
                _ = room.HandleAsync(client, stop.Token);
            }
        }
        catch (OperationCanceledException) { }
        catch (SocketException) when (stop.IsCancellationRequested) { }
        finally { listener.Stop(); }
        return 0;
    }
}

internal sealed record EntityState(string Id, string Prefab, float[] Frame, long Revision,
    bool Existing = false, float[]? AnchorFrame = null, bool Deleted = false, string[]? RequiredScripts = null, string[]? RequiredMeshes = null);
internal sealed record Message(string? Type, int Protocol = 0, string? Key = null,
    string? Scene = null, string? Id = null, string? Prefab = null, float[]? Frame = null,
    long Revision = 0, string? RequestId = null, string? Mode = null, float[]? Pose = null,
    string? ModVersion = null, string? GameVersion = null, string? OwnerToken = null,
    string? TargetPeerId = null, string? TransferId = null, string? Sha256 = null,
    string? Data = null, int Offset = 0, int Size = 0, int NodeX = 0, int NodeY = 0, int TransferVersion = 0, string? TransferKind = null,
    string? PreviousSha256 = null, float[]? AnchorFrame = null, string[]? RequiredScripts = null, string[]? RequiredMeshes = null,
    string? DisplayName = null, MaterialEdit? MaterialEdit = null, int FileIndex = 0, Guid DownloadId = default, bool Height = false,
    int RawSize = 0);

internal sealed partial class Room
{
    private const int MaxLineBytes = 32768;
    private const int MaxEntities = 5000;
    private const int MaxClients = 6;
    private const int MaxMaterialRecords = 2048;
    private const int MaxMaterialSnapshotBytes = 512 * 1024;
    private static readonly string[] AvatarPrefabs = { "crowd_man_a", "crowd_man_b", "crowd_man_c", "crowd_woman_a", "crowd_woman_b", "crowd_woman_c" };
    private readonly string scene;
    private readonly byte[] keyHash;
    private readonly byte[]? ownerHash;
    private readonly string? mapModuleDirectory;
    private readonly string[]? managedScripts;
    private readonly SemaphoreSlim mapTransfer = new(1, 1);
    private readonly MapSnapshotCache snapshots = new();
    private readonly object gate = new();
    private readonly Dictionary<string, EntityState> entities = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MaterialRecord> materials = new(StringComparer.Ordinal);
    private int materialBytes;
    private readonly HashSet<Peer> peers = new();
    private readonly Dictionary<string, TerrainPull> terrainPulls = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TerrainRelay> terrainTransfers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TerrainFlush> terrainFlushes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ObjectBarrier> objectBarriers = new(StringComparer.Ordinal);
    private long revision;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public Room(string scene, string key, string? mapModuleDirectory, string? ownerToken, string[]? managedScripts)
    {
        this.scene = scene;
        this.mapModuleDirectory = mapModuleDirectory;
        this.managedScripts = managedScripts;
        keyHash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        ownerHash = string.IsNullOrEmpty(ownerToken) ? null : SHA256.HashData(Encoding.UTF8.GetBytes(ownerToken));
    }

    public async Task HandleAsync(TcpClient socket, CancellationToken serverStop)
    {
        using (socket)
        using (var stop = CancellationTokenSource.CreateLinkedTokenSource(serverStop))
        {
            socket.NoDelay = true;
            var peer = new Peer(socket, stop);
            var writer = peer.WriteAsync();
            try
            {
                using var handshake = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                handshake.CancelAfter(TimeSpan.FromSeconds(25));
                var first = await ReadLineAsync(socket.GetStream(), handshake.Token);
                var hello = first is null ? null : JsonSerializer.Deserialize<Message>(first, Json);
                if (hello is null || (hello.Type != "hello" && hello.Type != "map_download") || hello.Protocol != VersionInfo.Protocol ||
                    (hello.Type == "hello" && hello.Scene != scene) || hello.ModVersion != VersionInfo.ModVersion || hello.GameVersion != VersionInfo.GameVersion ||
                    hello.Key is null || Encoding.UTF8.GetByteCount(hello.Key) > 256 ||
                    !CryptographicOperations.FixedTimeEquals(keyHash, SHA256.HashData(Encoding.UTF8.GetBytes(hello.Key))))
                {
                    peer.Send(new { type = "error", code = "handshake_rejected" });
                    peer.Complete();
                    await writer;
                    return;
                }
                if (hello.OwnerToken is not null)
                {
                    if (hello.Type != "hello" || ownerHash is null || Encoding.UTF8.GetByteCount(hello.OwnerToken) > 256 ||
                        !CryptographicOperations.FixedTimeEquals(ownerHash, SHA256.HashData(Encoding.UTF8.GetBytes(hello.OwnerToken))))
                    {
                        peer.Send(new { type = "error", code = "handshake_rejected" });
                        peer.Complete(); await writer; return;
                    }
                    peer.IsOwner = true;
                }
                if (hello.Type == "map_download")
                {
                    bool sent = await SendMapAsync(peer, socket.GetStream(), hello.DownloadId, stop.Token);
                    if (sent)
                    {
                        // Keep the transport alive until the receiver confirms it
                        // has received and verified every map file. A Steam close
                        // with linger alone is not an application-level receipt.
                        using var ackTimeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                        ackTimeout.CancelAfter(TimeSpan.FromMinutes(3));
                        string? ack;
                        try { ack = await ReadLineAsync(socket.GetStream(), ackTimeout.Token); }
                        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
                        { Console.WriteLine("Map transfer: receipt timeout"); throw; }
                        var receipt = ack is null ? null : JsonSerializer.Deserialize<Message>(ack, Json);
                        if (receipt?.Type != "map_ack") throw new InvalidDataException("Map receipt missing");
                        Console.WriteLine("Map transfer: receipt confirmed");
                        await peer.SendAsync(new { type = "map_acknowledged" }, ackTimeout.Token);
                        // The guest waits for this reply before closing its relay.
                        // Its final message may be lost during shutdown; receiving
                        // EOF is also a valid way to finish this exchange.
                        string? done = await ReadLineAsync(socket.GetStream(), ackTimeout.Token);
                        var finish = done is null ? null : JsonSerializer.Deserialize<Message>(done, Json);
                        if (finish != null && finish.Type != "map_done") throw new InvalidDataException("Invalid map finish message");
                        if (finish != null) snapshots.Take(hello.DownloadId)?.Dispose();
                    }
                    peer.Complete();
                    await writer;
                    return;
                }
                peer.DisplayName = PlayerNames.Clean(hello.DisplayName);
                lock (gate)
                {
                    if (peers.Count >= MaxClients)
                        peer.Send(new { type = "error", code = "room_full" });
                    else if (peer.IsOwner && peers.Any(existing => existing.IsOwner))
                        peer.Send(new { type = "error", code = "handshake_rejected" });
                    else
                    {
                        var available = AvatarPrefabs.Where(name => peers.All(existing => existing.AvatarPrefab != name)).ToArray();
                        peer.AvatarPrefab = available[RandomNumberGenerator.GetInt32(available.Length)];
                        peers.Add(peer);
                        peer.Send(new { type = "snapshot", protocol = VersionInfo.Protocol, modVersion = VersionInfo.ModVersion,
                            gameVersion = VersionInfo.GameVersion, scene, revision, peerId = peer.Id, isOwner = peer.IsOwner,
                            entities = entities.Values.ToArray(), materials = materials.Values.ToArray(), presence = PresenceFor(peer), avatars = AvatarsFor(peer) });
                    }
                }
                lock (gate) { if (!peers.Contains(peer)) peer.Complete(); }
                if (peer.IsCompleted) { await writer; return; }
                Console.WriteLine("Client joined.");
                while (!stop.IsCancellationRequested)
                {
                    var line = await ReadLineAsync(socket.GetStream(), stop.Token);
                    if (line is null) break;
                    var msg = JsonSerializer.Deserialize<Message>(line, Json);
                    if (msg is null) throw new JsonException("Empty message");
                    Handle(peer, msg);
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or JsonException or InvalidDataException)
            {
                Console.WriteLine($"Client disconnected: {ex.GetType().Name}");
            }
            finally
            {
                lock (gate)
                {
                    if (peers.Remove(peer))
                    {
                        CancelTerrainForPeer(peer);
                        RemoveNavigationPeer(peer);
                        RemoveObjectBarrierPeer(peer);
                        Broadcast(new { type = "presence", peerId = peer.Id, id = (string?)null, mode = (string?)null });
                        Broadcast(new { type = "camera_remove", peerId = peer.Id });
                        if (peer.Ready) BroadcastRoster();
                    }
                }
                stop.Cancel();
                peer.Complete();
                try { await writer; } catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException) { }
            }
        }
    }

    private async Task<bool> SendMapAsync(Peer peer, NetworkStream input, Guid downloadId, CancellationToken cancel)
    {
        if (mapModuleDirectory is null)
        { await peer.SendAsync(new { type = "map_error", code = "map_not_saved" }, cancel); return false; }
        if (!await mapTransfer.WaitAsync(0, cancel))
        { await peer.SendAsync(new { type = "map_error", code = "map_busy" }, cancel); return false; }
        MapSnapshot? snapshot = null;
        try
        {
            snapshot = snapshots.Take(downloadId);
            if (snapshot == null)
            {
                // An existing save can take several seconds to settle. Wait here
                // without spending the guest's network reconnection attempts.
                var wait = Stopwatch.StartNew();
                while (true)
                {
                    using var mapGuard = SceneWriteGate.TryEnter(mapModuleDirectory, scene);
                    if (mapGuard != null)
                    {
                        snapshot = await Task.Run(() => MapSnapshot.Capture(mapModuleDirectory, scene, managedScripts, cancel), cancel);
                        break;
                    }
                    if (wait.Elapsed >= TimeSpan.FromSeconds(30))
                    {
                        await peer.SendAsync(new { type = "map_error", code = "map_busy" }, cancel);
                        return false;
                    }
                    await Task.Delay(200, cancel);
                }
            }
            Console.WriteLine("Map transfer: started");
            var manifest = snapshot.Manifest;
            await peer.SendAsync(new { type = "map_manifest", manifest, resumeSupported = true }, cancel);
            using var choiceTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            choiceTimeout.CancelAfter(TimeSpan.FromMinutes(3));
            string? choiceLine = await ReadLineAsync(input, choiceTimeout.Token);
            var choice = choiceLine is null ? null : JsonSerializer.Deserialize<Message>(choiceLine, Json);
            if (choice?.Type != "map_request_files") throw new InvalidDataException("Invalid map choice");
            bool windowed = choice.TransferKind == MapTransfer.WindowedTransfer;
            // The index distinguishes a pending file_end from the next file,
            // including consecutive empty files at the same byte position.
            int start = windowed ? choice.FileIndex : 0;
            int sent = windowed ? choice.Offset : 0;
            if (start < 0 || start > manifest.Files.Count) throw new InvalidDataException("Invalid resume file");
            long skip = sent - manifest.Files.Take(start).Sum(f => f.Size);
            if (skip < 0 || skip > (start == manifest.Files.Count ? 0 : manifest.Files[start].Size))
                throw new InvalidDataException("Invalid resume position");
            int confirmed = sent, milestone = 0;
            if (windowed) Console.WriteLine("Map transfer: windowed");
            if (sent > 0) Console.WriteLine("Map transfer: resumed");
            var stream = snapshot.Data;
            stream.Position = sent;
            var buffer = new byte[MapTransfer.MaxChunkBytes];
            for (int index = start; index < manifest.Files.Count; index++)
            {
                var item = manifest.Files[index];
                long offset = index == start ? skip : 0;
                while (offset < item.Size)
                {
                    int count = (int)Math.Min(buffer.Length, item.Size - offset);
                    await stream.ReadExactlyAsync(buffer.AsMemory(0, count), cancel);
                    byte[]? packed = windowed ? CompressMapChunk(buffer, count) : null;
                    if (packed == null)
                        await peer.SendAsync(new { type = "map_chunk", index, offset, data = Convert.ToBase64String(buffer, 0, count) }, cancel);
                    else
                        await peer.SendAsync(new { type = "map_deflate", index, offset, size = count, data = Convert.ToBase64String(packed) }, cancel);
                    offset += count;
                    sent = checked(sent + count);
                    // Wait for staged bytes, not just writes to the host's local TCP bridge.
                    if (windowed && sent - confirmed >= MapTransfer.WindowBytes)
                    {
                        await peer.SendAsync(new { type = "map_checkpoint", offset = sent }, cancel);
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                        timeout.CancelAfter(TimeSpan.FromMinutes(3));
                        string? line;
                        try { line = await ReadLineAsync(input, timeout.Token); }
                        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
                        { Console.WriteLine("Map transfer: checkpoint timeout"); throw; }
                        var reply = line == null ? null : JsonSerializer.Deserialize<Message>(line, Json);
                        if (reply?.Type != "map_progress" || reply.Offset != sent)
                            throw new InvalidDataException("Invalid map checkpoint");
                        confirmed = sent;
                        while (milestone < 3 && confirmed * 4L >= (milestone + 1) * manifest.TotalBytes)
                            Console.WriteLine($"Map transfer: received {++milestone * 25}%");
                    }
                }
                await peer.SendAsync(new { type = "map_file_end", index }, cancel);
            }
            await peer.SendAsync(new { type = "map_complete" }, cancel);
            Console.WriteLine("Map transfer: all messages queued");
            return true;
        }
        catch (IncompleteFloraException)
        {
            Console.WriteLine("Map transfer: incomplete FLR2 data");
            await peer.SendAsync(new { type = "map_error", code = "incomplete_flora" }, cancel);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            Console.WriteLine("Map transfer: failed " + ex.GetType().Name);
            await peer.SendAsync(new { type = "map_error", code = "map_unavailable_or_changed" }, cancel);
            return false;
        }
        finally
        {
            try { if (snapshot != null) snapshots.Park(downloadId, snapshot); }
            finally { mapTransfer.Release(); }
        }
    }

    private static byte[]? CompressMapChunk(byte[] buffer, int count)
    {
        if (count < 256) return null;
        using var output = new MemoryStream(count);
        using (var encoder = new DeflateStream(output, CompressionLevel.Fastest, true))
            encoder.Write(buffer, 0, count);
        return output.Length + 32 < count ? output.ToArray() : null;
    }

    private void Handle(Peer peer, Message msg)
    {
        lock (gate)
        {
            // The hello only opens a transport. A member counts after their
            // editor has accepted the scene snapshot and acknowledges it.
            if (msg.Type == "peer_ready")
            {
                if (peer.Ready) { Error(peer, msg, "already_ready"); return; }
                peer.Ready = true;
                BroadcastRoster();
                return;
            }
            if (!peer.Ready) { Error(peer, msg, "not_ready"); return; }
            if (msg.Type is not null && msg.Type.StartsWith("nav_", StringComparison.Ordinal))
            { HandleNavigation(peer, msg); return; }
            if (msg.Type is not null && msg.Type.StartsWith("terrain_", StringComparison.Ordinal))
            { HandleTerrain(peer, msg); return; }
            if (msg.Type is "sync_barrier" or "sync_barrier_ack" or "sync_barrier_cancel")
            { HandleObjectBarrier(peer, msg); return; }
            if (msg.Type == "material_update") { HandleMaterial(peer, msg); return; }
            if (msg.Type == "snapshot")
            {
                peer.Send(new { type = "snapshot", protocol = VersionInfo.Protocol, modVersion = VersionInfo.ModVersion,
                    gameVersion = VersionInfo.GameVersion, scene, revision, peerId = peer.Id, isOwner = peer.IsOwner,
                    entities = entities.Values.ToArray(), materials = materials.Values.ToArray(), presence = PresenceFor(peer), avatars = AvatarsFor(peer) });
                return;
            }
            if (msg.Type == "camera")
            {
                if (!ValidPose(msg.Pose)) { Error(peer, msg, "invalid_camera"); return; }
                peer.Pose = msg.Pose;
                Broadcast(new { type = "camera", peerId = peer.Id, prefab = peer.AvatarPrefab, pose = peer.Pose }, peer);
                return;
            }
            if (msg.Type == "presence")
            {
                if (msg.Id is not null && (!IsCanonicalId(msg.Id) || !entities.TryGetValue(msg.Id, out var selected) || selected.Deleted ||
                    msg.Mode is not ("move" or "rotate" or "scale")))
                { Error(peer, msg, "invalid_presence"); return; }
                peer.SelectedId = msg.Id;
                peer.Mode = msg.Id is null ? null : msg.Mode;
                Broadcast(new { type = "presence", peerId = peer.Id, id = peer.SelectedId, mode = peer.Mode }, peer);
                return;
            }
            if (msg.Type is not ("create" or "adopt" or "update" or "delete") ||
                !IsCanonicalId(msg.Id) || !IsCanonicalId(msg.RequestId))
            { Error(peer, msg, "invalid_request"); return; }
            entities.TryGetValue(msg.Id!, out var old);
            bool isCreate = msg.Type is "create" or "adopt";
            if (isCreate && (old is not null || entities.Count >= MaxEntities))
            { Error(peer, msg, old is null ? "room_full" : "already_exists"); return; }
            if (!isCreate && (old is null || old.Deleted)) { Error(peer, msg, "not_found"); return; }
            if (old is not null && msg.Revision != old.Revision) { Error(peer, msg, "revision_conflict"); return; }
            if (isCreate && (!ValidPrefab(msg.Prefab) || !ValidFrame(msg.Frame) ||
                    (msg.Type == "adopt" && !ValidFrame(msg.AnchorFrame)) || !ValidRequiredResources(msg.RequiredScripts) ||
                    !ValidRequiredResources(msg.RequiredMeshes)) ||
                msg.Type == "update" && !ValidFrame(msg.Frame))
            { Error(peer, msg, "invalid_entity"); return; }
            revision++;
            if (msg.Type == "delete")
            {
                // Keep a tombstone for a late joiner whose downloaded map was
                // saved before this deletion, including previously saved new objects.
                entities[msg.Id!] = old! with { Revision = revision, Deleted = true };
                foreach (string key in materials.Where(item => item.Value.Id == msg.Id).Select(item => item.Key).ToArray())
                {
                    materialBytes -= JsonSerializer.SerializeToUtf8Bytes(materials[key], Json).Length;
                    materials.Remove(key);
                }
                foreach (var p in peers.Where(p => p.SelectedId == msg.Id))
                {
                    p.SelectedId = null; p.Mode = null;
                    Broadcast(new { type = "presence", peerId = p.Id, id = (string?)null, mode = (string?)null }, p);
                }
            }
            else if (isCreate)
            {
                entities[msg.Id!] = new EntityState(msg.Id!, msg.Prefab!, msg.Frame!, revision,
                    msg.Type == "adopt", msg.Type == "adopt" ? msg.AnchorFrame : msg.Frame, false,
                    msg.RequiredScripts ?? Array.Empty<string>(), msg.RequiredMeshes ?? Array.Empty<string>());
            }
            else entities[msg.Id!] = old! with { Frame = msg.Frame!, Revision = revision };
            var change = new { type = "change", operation = msg.Type, id = msg.Id,
                requestId = msg.RequestId, revision, entity = msg.Type == "delete" ? null : entities[msg.Id!] };
            foreach (var p in peers) p.Send(change);
        }
    }

    private void HandleMaterial(Peer peer, Message msg)
    {
        void Reject(string code) => peer.Send(new { type = "material_rejected", requestId = msg.RequestId, code });
        if (!IsCanonicalId(msg.Id) || !IsCanonicalId(msg.RequestId) || !MaterialWire.ValidEdit(msg.MaterialEdit))
        { Reject("invalid_material"); return; }
        if (!entities.TryGetValue(msg.Id!, out var entity) || entity.Deleted)
        { Reject("object_unavailable"); return; }
        var edit = msg.MaterialEdit!;
        string key = msg.Id + "|" + MaterialWire.Key(edit.Slot);
        materials.TryGetValue(key, out var previous);
        if (previous != null && !MaterialWire.SameSlot(previous.Slot, edit.Slot))
        { Reject("slot_mismatch"); return; }
        if (edit.Initial && (entity.Existing || previous != null))
        { Reject("invalid_initial"); return; }
        if (!edit.Initial && previous != null && previous.Material != edit.Before)
        {
            if (previous.Material == edit.After)
                peer.Send(new { type = "material_change", requestId = msg.RequestId, record = previous });
            else Reject("material_conflict");
            return;
        }
        var next = new MaterialRecord { Id = msg.Id!, Slot = edit.Slot, Initial = previous?.Initial ?? edit.Initial,
            Anchor = previous == null ? edit.Before : previous.Anchor, Material = edit.After };
        int previousBytes = previous == null ? 0 : JsonSerializer.SerializeToUtf8Bytes(previous, Json).Length;
        int nextBytes = JsonSerializer.SerializeToUtf8Bytes(next, Json).Length;
        if ((previous == null && materials.Count >= MaxMaterialRecords) || materialBytes - previousBytes + nextBytes > MaxMaterialSnapshotBytes)
        { Reject("material_limit"); return; }
        materialBytes += nextBytes - previousBytes;
        materials[key] = next;
        foreach (var target in peers) target.Send(new { type = "material_change", requestId = msg.RequestId, record = next });
    }

    private static bool ValidRequiredResources(string[]? names)
    {
        if (names == null) return true;
        if (names.Length > 64) return false;
        try { ManagedScriptCatalogWire.Validate(names); return true; }
        catch (InvalidDataException) { return false; }
    }

    // One unacknowledged chunk per transfer bounds backpressure all the way
    // through the local TCP/Steam bridge. This route only transports data; it
    // does not claim that the editor has applied or saved the terrain.
    private sealed class TerrainPull(Peer owner, Peer guest, string requestId, string baselineHash, string? previousHash, bool height)
    {
        public Peer Owner { get; } = owner;
        public Peer Guest { get; } = guest;
        public string RequestId { get; } = requestId;
        public bool Height { get; } = height;
        public string BaselineHash { get; } = baselineHash;
        public string? PreviousHash { get; } = previousHash;
        public bool BaselineSelected { get; set; }
        public string? GuestOfferedHash { get; set; }
        public string? GuestOfferedPrevious { get; set; }
        public bool GuestOfferAccepted { get; set; }
        public string? GuestAcceptedHash { get; set; }
        public bool GuestDone { get; set; }
        public bool FinishSent { get; set; }
        public long Updated { get; set; } = Stopwatch.GetTimestamp();
    }
    private enum TerrainRelayPhase { WaitingReady, Ready, WaitingChunkAck, WaitingFinish }
    private sealed record TerrainFlush(Peer Owner, Peer Guest, string RequestId, long Created, bool Height);
    private sealed class ObjectBarrier(Peer sender, string requestId, IEnumerable<Peer> targets)
    {
        public Peer Sender { get; } = sender;
        public string RequestId { get; } = requestId;
        public HashSet<Peer> Pending { get; } = new(targets);
    }
    private void HandleObjectBarrier(Peer peer, Message msg)
    {
        if (!IsCanonicalId(msg.RequestId)) { Error(peer, msg, "invalid_request"); return; }
        if (msg.Type == "sync_barrier")
        {
            if (objectBarriers.ContainsKey(msg.RequestId!) || objectBarriers.Values.Any(b => b.Sender == peer) || objectBarriers.Count >= MaxClients)
            { Error(peer, msg, "invalid_request"); return; }
            var barrier = new ObjectBarrier(peer, msg.RequestId!, peers.Where(p => p != peer && p.Ready));
            if (barrier.Pending.Count == 0) { peer.Send(new { type = "sync_barrier_done", requestId = barrier.RequestId }); return; }
            objectBarriers.Add(barrier.RequestId, barrier);
            foreach (var target in barrier.Pending) target.Send(new { type = "sync_barrier", requestId = barrier.RequestId, fromPeerId = peer.Id });
            return;
        }
        if (!objectBarriers.TryGetValue(msg.RequestId!, out var current)) return; // A late acknowledgement after cancellation is harmless.
        if (msg.Type == "sync_barrier_cancel")
        {
            if (current.Sender == peer) objectBarriers.Remove(current.RequestId);
            else Error(peer, msg, "invalid_request");
            return;
        }
        if (!current.Pending.Remove(peer)) { Error(peer, msg, "invalid_request"); return; }
        CompleteObjectBarrier(current);
    }
    private void CompleteObjectBarrier(ObjectBarrier barrier)
    {
        if (barrier.Pending.Count != 0) return;
        objectBarriers.Remove(barrier.RequestId);
        if (peers.Contains(barrier.Sender)) barrier.Sender.Send(new { type = "sync_barrier_done", requestId = barrier.RequestId });
    }
    private void RemoveObjectBarrierPeer(Peer peer)
    {
        foreach (var barrier in objectBarriers.Values.ToArray())
        {
            if (barrier.Sender == peer) objectBarriers.Remove(barrier.RequestId);
            else if (barrier.Pending.Remove(peer)) CompleteObjectBarrier(barrier);
        }
    }
    private sealed class TerrainRelay(TerrainPull pull, Peer sender, Peer receiver, string id, int size)
    {
        public TerrainPull Pull { get; } = pull;
        public Peer Sender { get; } = sender;
        public Peer Receiver { get; } = receiver;
        public string Id { get; } = id;
        public int Size { get; } = size;
        public int Offset { get; set; }
        public int PendingEnd { get; set; }
        public TerrainRelayPhase Phase { get; set; } = TerrainRelayPhase.WaitingReady;
    }
    private void HandleTerrain(Peer peer, Message msg)
    {
        PruneTerrainPulls();
        if (msg.Type == "terrain_flush_request")
        {
            var owner = peers.FirstOrDefault(p => p.IsOwner && p.Ready);
            if (peer.IsOwner || owner is null || !IsCanonicalId(msg.RequestId) || terrainFlushes.Values.Count(f => f.Height == msg.Height) >= MaxClients - 1 ||
                terrainFlushes.ContainsKey(msg.RequestId!) || terrainFlushes.Values.Any(f => f.Guest == peer && f.Height == msg.Height))
            { TerrainError(peer, msg, "invalid_flush_request"); return; }
            var flush = new TerrainFlush(owner, peer, msg.RequestId!, Stopwatch.GetTimestamp(), msg.Height);
            terrainFlushes.Add(flush.RequestId, flush);
            owner.Send(new { type = "terrain_flush_request", height = flush.Height, requestId = flush.RequestId, fromPeerId = peer.Id });
            return;
        }
        if (msg.Type == "terrain_flush_started")
        {
            if (!peer.IsOwner || !IsCanonicalId(msg.RequestId) || !terrainFlushes.TryGetValue(msg.RequestId!, out var flush) || flush.Height != msg.Height ||
                flush.Owner != peer || flush.Guest.Id != msg.TargetPeerId || !peers.Contains(flush.Guest))
            { TerrainError(peer, msg, "invalid_flush_request"); return; }
            terrainFlushes.Remove(flush.RequestId);
            flush.Guest.Send(new { type = "terrain_flush_started", height = flush.Height, requestId = flush.RequestId, fromPeerId = peer.Id });
            return;
        }
        if (msg.Type == "terrain_flush_cancel")
        {
            if (!IsCanonicalId(msg.RequestId) || !terrainFlushes.TryGetValue(msg.RequestId!, out var flush) || flush.Height != msg.Height || flush.Guest != peer)
            { TerrainError(peer, msg, "invalid_flush_request"); return; }
            terrainFlushes.Remove(flush.RequestId);
            if (peers.Contains(flush.Owner)) flush.Owner.Send(new { type = "terrain_flush_cancelled", height = flush.Height, requestId = flush.RequestId });
            return;
        }
        if (msg.Type == "terrain_peers")
        {
            if (!peer.IsOwner) { TerrainError(peer, msg, "not_owner"); return; }
            peer.Send(new { type = "terrain_peers", height = msg.Height, peers = peers.Where(p => p != peer && !p.IsOwner && p.Ready).Select(p => p.Id).ToArray() });
            return;
        }
        if (msg.Type == "terrain_request")
        {
            var guest = peers.FirstOrDefault(p => p.Id == msg.TargetPeerId && p.Ready);
            if (peer.IsOwner && guest is null && IsCanonicalId(msg.RequestId) && IsCanonicalId(msg.TargetPeerId))
            { TerrainError(peer, msg, "peer_unavailable"); return; }
            if (!peer.IsOwner || guest is null || guest == peer || guest.IsOwner || !IsCanonicalId(msg.RequestId) ||
                !ValidTerrainHash(msg.Sha256) || (msg.PreviousSha256 is not null && !ValidTerrainHash(msg.PreviousSha256)) ||
                terrainPulls.Values.Count(p => p.Height == msg.Height) >= MaxClients - 1 || terrainPulls.ContainsKey(msg.RequestId!) ||
                terrainPulls.Values.Any(p => p.Guest == guest && p.Height == msg.Height))
            { TerrainError(peer, msg, "invalid_request"); return; }
            var pull = new TerrainPull(peer, guest, msg.RequestId!, msg.Sha256!, msg.PreviousSha256, msg.Height);
            terrainPulls.Add(pull.RequestId, pull);
            peer.Send(new { type = "terrain_request_started", height = pull.Height, requestId = pull.RequestId, peerId = guest.Id });
            guest.Send(new { type = "terrain_request", height = pull.Height, requestId = pull.RequestId, fromPeerId = peer.Id,
                baselineSha256 = pull.BaselineHash, previousSha256 = pull.PreviousHash });
            return;
        }
        if (!IsCanonicalId(msg.RequestId) || !terrainPulls.TryGetValue(msg.RequestId!, out var current) || current.Height != msg.Height ||
            (current.Owner != peer && current.Guest != peer))
        { TerrainError(peer, msg, "unknown_request"); return; }
        current.Updated = Stopwatch.GetTimestamp();
        Peer other = current.Owner == peer ? current.Guest : current.Owner;
        if (msg.TargetPeerId != other.Id) { TerrainError(peer, msg, "invalid_target"); return; }
        if (msg.Type == "terrain_cancel") { CancelTerrainPull(current, "cancelled"); return; }
        if (msg.Type == "terrain_baseline_offer")
        {
            if (peer != current.Guest || current.GuestDone || current.FinishSent || current.BaselineSelected ||
                current.GuestOfferedHash is not null || terrainTransfers.Values.Any(t => t.Pull == current) || !ValidTerrainHash(msg.Sha256) ||
                (msg.PreviousSha256 is not null && !ValidTerrainHash(msg.PreviousSha256)))
            { TerrainError(peer, msg, "invalid_baseline"); return; }
            current.GuestOfferedHash = msg.Sha256;
            current.GuestOfferedPrevious = msg.PreviousSha256;
            other.Send(new { type = "terrain_baseline_offer", height = current.Height, requestId = current.RequestId, fromPeerId = peer.Id,
                sha256 = msg.Sha256, previousSha256 = msg.PreviousSha256 });
            return;
        }
        if (msg.Type == "terrain_baseline_use")
        {
            if (peer != current.Owner || current.GuestDone || current.FinishSent || current.BaselineSelected || current.GuestOfferAccepted ||
                current.GuestOfferedHash is null || (msg.Sha256 != current.GuestOfferedHash && msg.Sha256 != current.GuestOfferedPrevious) ||
                terrainTransfers.Values.Any(t => t.Pull == current))
            { TerrainError(peer, msg, "invalid_baseline"); return; }
            current.GuestOfferAccepted = true;
            current.GuestAcceptedHash = msg.Sha256;
            other.Send(new { type = "terrain_baseline_use", height = current.Height, requestId = current.RequestId, fromPeerId = peer.Id, sha256 = msg.Sha256 });
            return;
        }
        if (msg.Type == "terrain_baseline")
        {
            if (peer != current.Guest || current.GuestDone || current.FinishSent || current.BaselineSelected ||
                terrainTransfers.Values.Any(t => t.Pull == current) || !ValidTerrainHash(msg.Sha256) ||
                (msg.Sha256 != current.BaselineHash && msg.Sha256 != current.PreviousHash &&
                    (!current.GuestOfferAccepted || msg.Sha256 != current.GuestAcceptedHash)))
            { TerrainError(peer, msg, "invalid_baseline"); return; }
            current.BaselineSelected = true;
            other.Send(new { type = "terrain_baseline", height = current.Height, requestId = current.RequestId, fromPeerId = peer.Id, sha256 = msg.Sha256 });
            return;
        }
        if (msg.Type == "terrain_keepalive")
        {
            if (peer != current.Owner) TerrainError(peer, msg, "not_owner");
            return;
        }
        if (msg.Type == "terrain_done")
        {
            if (peer != current.Guest || current.GuestDone || terrainTransfers.Values.Any(t => t.Pull == current))
            { TerrainError(peer, msg, "invalid_state"); return; }
            current.GuestDone = true;
            other.Send(new { type = "terrain_done", height = current.Height, requestId = current.RequestId, fromPeerId = peer.Id });
            return;
        }
        if (msg.Type == "terrain_finish")
        {
            if (peer != current.Owner || !current.GuestDone || current.FinishSent || terrainTransfers.Values.Any(t => t.Pull == current))
            { TerrainError(peer, msg, "invalid_state"); return; }
            current.FinishSent = true;
            other.Send(new { type = "terrain_finish", height = current.Height, requestId = current.RequestId, fromPeerId = peer.Id });
            return;
        }
        if (msg.Type == "terrain_finish_ack")
        {
            if (peer != current.Guest || !current.FinishSent || terrainTransfers.Values.Any(t => t.Pull == current))
            { TerrainError(peer, msg, "invalid_state"); return; }
            other.Send(new { type = "terrain_finish_ack", height = current.Height, requestId = current.RequestId, fromPeerId = peer.Id });
            terrainPulls.Remove(current.RequestId);
            return;
        }
        if (msg.Type == "terrain_begin")
        {
            bool postFinishAck = current.FinishSent && peer == current.Guest && current.GuestDone &&
                msg.TransferVersion == 2 && msg.TransferKind == "paint_ack";
            bool allowedDirection = postFinishAck || (!current.FinishSent && (peer == current.Guest ? !current.GuestDone : current.GuestDone));
            bool paint = msg.TransferVersion == 2;
            int minBytes = paint ? 64 : 24;
            int maxBytes = paint ? 8 * 1024 * 1024 : 24 + 12 * TerrainPatch.MaxSamples;
            if (!allowedDirection || !IsCanonicalId(msg.TransferId) || terrainTransfers.ContainsKey(msg.TransferId!) ||
                terrainTransfers.Values.Count(t => t.Pull.Height == msg.Height) >= MaxClients - 1 || terrainTransfers.Values.Any(t => t.Pull == current) ||
                (msg.Height && !paint) || msg.TransferVersion is not (0 or 1 or 2) || (!paint && msg.TransferKind is not null) ||
                (paint && msg.TransferKind is not (null or "paint_delta" or "paint_ack")) ||
                (paint && peer == current.Guest && !current.GuestDone && msg.TransferKind == "paint_ack") ||
                msg.Size < minBytes || msg.Size > maxBytes || msg.NodeX < 0 || msg.NodeX > TerrainPatch.MaxNodeIndex ||
                msg.NodeY < 0 || msg.NodeY > TerrainPatch.MaxNodeIndex || !ValidTerrainHash(msg.Sha256))
            { TerrainError(peer, msg, "invalid_transfer"); return; }
            var relay = new TerrainRelay(current, peer, other, msg.TransferId!, msg.Size);
            terrainTransfers.Add(relay.Id, relay);
            other.Send(new { type = "terrain_begin", height = current.Height, requestId = current.RequestId, transferId = relay.Id, fromPeerId = peer.Id,
                nodeX = msg.NodeX, nodeY = msg.NodeY, size = msg.Size, sha256 = msg.Sha256, transferVersion = paint ? 2 : 1, transferKind = msg.TransferKind });
            return;
        }
        if (!IsCanonicalId(msg.TransferId) || !terrainTransfers.TryGetValue(msg.TransferId!, out var t) || t.Pull != current)
        { TerrainError(peer, msg, "unknown_transfer"); return; }
        if (msg.Type == "terrain_ready")
        {
            if (t.Receiver != peer || t.Phase != TerrainRelayPhase.WaitingReady)
            { TerrainError(peer, msg, "invalid_state"); return; }
            t.Phase = TerrainRelayPhase.Ready;
            other.Send(new { type = "terrain_ready", height = current.Height, requestId = current.RequestId, transferId = t.Id, fromPeerId = peer.Id });
            return;
        }
        if (msg.Type == "terrain_chunk")
        {
            if (t.Sender != peer || t.Phase != TerrainRelayPhase.Ready || msg.Offset != t.Offset || !ValidTerrainChunk(msg.Data, out int count) || count > t.Size - t.Offset)
            { TerrainError(peer, msg, "invalid_chunk"); return; }
            t.PendingEnd = t.Offset + count;
            t.Phase = TerrainRelayPhase.WaitingChunkAck;
            other.Send(new { type = "terrain_chunk", height = current.Height, requestId = current.RequestId, transferId = t.Id, fromPeerId = peer.Id, offset = t.Offset, data = msg.Data });
            return;
        }
        if (msg.Type == "terrain_chunk_ack")
        {
            if (t.Receiver != peer || t.Phase != TerrainRelayPhase.WaitingChunkAck || msg.Offset != t.PendingEnd)
            { TerrainError(peer, msg, "invalid_ack"); return; }
            t.Offset = t.PendingEnd;
            t.Phase = TerrainRelayPhase.Ready;
            other.Send(new { type = "terrain_chunk_ack", height = current.Height, requestId = current.RequestId, transferId = t.Id, fromPeerId = peer.Id, offset = t.Offset });
            return;
        }
        if (msg.Type == "terrain_end")
        {
            if (t.Sender != peer || t.Phase != TerrainRelayPhase.Ready || t.Offset != t.Size)
            { TerrainError(peer, msg, "invalid_state"); return; }
            t.Phase = TerrainRelayPhase.WaitingFinish;
            other.Send(new { type = "terrain_end", height = current.Height, requestId = current.RequestId, transferId = t.Id, fromPeerId = peer.Id });
            return;
        }
        if (msg.Type == "terrain_complete")
        {
            if (t.Receiver != peer || t.Phase != TerrainRelayPhase.WaitingFinish)
            { TerrainError(peer, msg, "invalid_state"); return; }
            other.Send(new { type = "terrain_complete", height = current.Height, requestId = current.RequestId, transferId = t.Id, fromPeerId = peer.Id });
            terrainTransfers.Remove(t.Id);
            return;
        }
        TerrainError(peer, msg, "invalid_request");
    }

    private void PruneTerrainPulls()
    {
        long now = Stopwatch.GetTimestamp();
        foreach (var flush in terrainFlushes.Values.Where(f => now - f.Created > 120L * Stopwatch.Frequency).ToArray())
        {
            terrainFlushes.Remove(flush.RequestId);
            if (peers.Contains(flush.Guest)) flush.Guest.Send(new { type = "terrain_error", height = flush.Height, requestId = flush.RequestId, code = "flush_timeout" });
            if (peers.Contains(flush.Owner)) flush.Owner.Send(new { type = "terrain_flush_cancelled", height = flush.Height, requestId = flush.RequestId });
        }
        foreach (var pull in terrainPulls.Values.Where(p => now - p.Updated > 120L * Stopwatch.Frequency).ToArray())
            CancelTerrainPull(pull, "timeout");
    }
    private void CancelTerrainForPeer(Peer peer)
    {
        foreach (var flush in terrainFlushes.Values.Where(f => f.Owner == peer || f.Guest == peer).ToArray())
        {
            terrainFlushes.Remove(flush.RequestId);
            if (peer != flush.Guest && peers.Contains(flush.Guest)) flush.Guest.Send(new { type = "terrain_error", height = flush.Height, requestId = flush.RequestId, code = "peer_disconnected" });
            if (peer != flush.Owner && peers.Contains(flush.Owner)) flush.Owner.Send(new { type = "terrain_flush_cancelled", height = flush.Height, requestId = flush.RequestId });
        }
        foreach (var pull in terrainPulls.Values.Where(p => p.Owner == peer || p.Guest == peer).ToArray())
            CancelTerrainPull(pull, "peer_disconnected");
    }
    private void CancelTerrainPull(TerrainPull pull, string reason)
    {
        foreach (string id in terrainTransfers.Values.Where(t => t.Pull == pull).Select(t => t.Id).ToArray()) terrainTransfers.Remove(id);
        terrainPulls.Remove(pull.RequestId);
        if (peers.Contains(pull.Owner)) pull.Owner.Send(new { type = "terrain_cancelled", height = pull.Height, requestId = pull.RequestId, code = reason });
        if (peers.Contains(pull.Guest)) pull.Guest.Send(new { type = "terrain_cancelled", height = pull.Height, requestId = pull.RequestId, code = reason });
    }
    private static void TerrainError(Peer peer, Message msg, string code) =>
        peer.Send(new { type = "terrain_error", height = msg.Height, code, requestId = msg.RequestId, transferId = msg.TransferId });
    private static bool ValidTerrainHash(string? hash) => hash is { Length: 64 } && hash.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static bool ValidTerrainChunk(string? data, out int length)
    {
        length = 0;
        if (string.IsNullOrEmpty(data) || data.Length > 4 * ((TerrainTransferSender.MaxChunkBytes + 2) / 3)) return false;
        try
        {
            byte[] bytes = Convert.FromBase64String(data);
            length = bytes.Length;
            return length is > 0 and <= TerrainTransferSender.MaxChunkBytes && Convert.ToBase64String(bytes) == data;
        }
        catch (FormatException) { return false; }
    }

    private object[] PresenceFor(Peer receiver) => peers.Where(p => p != receiver && p.SelectedId is not null)
        .Select(p => (object)new { peerId = p.Id, id = p.SelectedId, mode = p.Mode }).ToArray();
    private object[] AvatarsFor(Peer receiver) => peers.Where(p => p != receiver && p.Pose is not null)
        .Select(p => (object)new { peerId = p.Id, prefab = p.AvatarPrefab, pose = p.Pose }).ToArray();

    private void BroadcastRoster()
    {
        var members = peers.Where(p => p.Ready).OrderByDescending(p => p.IsOwner).ThenBy(p => p.Id, StringComparer.Ordinal)
            .Select(p => new { peerId = p.Id, displayName = p.DisplayName, isOwner = p.IsOwner }).ToArray();
        foreach (var member in peers.Where(p => p.Ready)) member.Send(new { type = "roster", members });
    }

    private void Broadcast(object message, Peer? except = null)
    {
        foreach (var peer in peers) if (peer != except) peer.Send(message);
    }

    private static bool ValidPrefab(string? value) => ManagedScriptCatalogWire.ValidPrefabName(value);
    private static bool IsCanonicalId(string? value) => Guid.TryParseExact(value, "D", out var id) &&
        id != Guid.Empty && string.Equals(id.ToString("D"), value, StringComparison.Ordinal);
    // A Bannerlord MatrixFrame is 3 basis vectors plus an origin, each with three components.
    private static bool ValidFrame(float[]? f) => f is { Length: 12 } && f.All(x => float.IsFinite(x) && Math.Abs(x) <= 1_000_000);
    private static bool ValidPose(float[]? f) => ValidFrame(f) &&
        f![3] * f[3] + f[4] * f[4] + f[5] * f[5] > 0.01f &&
        f[6] * f[6] + f[7] * f[7] + f[8] * f[8] > 0.01f;
    private static void Error(Peer p, Message m, string code) => p.Send(new { type = "error", code, requestId = m.RequestId });

    private static async Task<string?> ReadLineAsync(NetworkStream stream, CancellationToken cancel)
    {
        using var bytes = new MemoryStream();
        var b = new byte[1];
        while (await stream.ReadAsync(b, cancel) != 0)
        {
            if (b[0] == '\n') return Encoding.UTF8.GetString(bytes.ToArray());
            if (bytes.Length >= MaxLineBytes) throw new InvalidDataException("Line too long");
            bytes.WriteByte(b[0]);
        }
        if (bytes.Length != 0) throw new InvalidDataException("Truncated line");
        return null;
    }

    private sealed class Peer(TcpClient socket, CancellationTokenSource stop)
    {
        public string Id { get; } = Guid.NewGuid().ToString("D");
        public bool IsOwner { get; set; }
        public bool Ready { get; set; }
        public string DisplayName { get; set; } = PlayerNames.Fallback;
        public string AvatarPrefab { get; set; } = "";
        public float[]? Pose { get; set; }
        public string? SelectedId { get; set; }
        public string? Mode { get; set; }
        private readonly Channel<string> outgoing = Channel.CreateBounded<string>(new BoundedChannelOptions(256)
        { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
        public bool IsCompleted { get; private set; }
        public void Send(object value)
        {
            if (!outgoing.Writer.TryWrite(JsonSerializer.Serialize(value, Json) + "\n")) stop.Cancel();
        }
        public async Task SendAsync(object value, CancellationToken cancel) =>
            await outgoing.Writer.WriteAsync(JsonSerializer.Serialize(value, Json) + "\n", cancel);
        public void Complete() { IsCompleted = true; outgoing.Writer.TryComplete(); }
        public async Task WriteAsync()
        {
            try
            {
                await foreach (var line in outgoing.Reader.ReadAllAsync(stop.Token))
                    await socket.GetStream().WriteAsync(Encoding.UTF8.GetBytes(line), stop.Token);
            }
            catch
            {
                try { stop.Cancel(); } catch (ObjectDisposedException) { }
                throw;
            }
        }
    }
}
