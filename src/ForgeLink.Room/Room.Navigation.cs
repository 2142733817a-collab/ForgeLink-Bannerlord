using ForgeLink.Protocol;

namespace ForgeLink.Room;

internal sealed partial class Room
{
    // Accessed only under gate. The first mesh comes from the authenticated
    // owner. Thereafter the lease belongs to a connection, never a display name.
    private sealed class NavigationUpload(Peer sender, Message header)
    {
        internal readonly Peer Sender = sender;
        internal readonly Message Header = header;
        internal readonly byte[] Bytes = new byte[header.Size];
        internal int Position;
        internal bool Complete => Position == Bytes.Length;
    }
    private sealed class NavigationRevision(NavigationMeshData mesh, NavigationUpload upload, long number)
    {
        internal readonly long Number = number;
        internal readonly NavigationMeshData Mesh = mesh;
        internal readonly string? Basis = upload.Header.PreviousSha256;
        internal readonly string Transfer = upload.Header.TransferId!;
        internal readonly string Author = upload.Sender.Id;
        internal readonly byte[] Packed = upload.Bytes;
        // Late joiners may have a saved copy several revisions behind.
        internal readonly Lazy<Task<byte[]>> Full = new(() => Task.Run(() => NavigationTransfer.Encode(mesh, null)));
    }
    private sealed class NavigationMember
    {
        internal long Applied;
        internal long Download;
        internal int ExpectedOffset;
        internal bool SendingPatch;
    }
    private readonly Dictionary<Peer, NavigationMember> navMembers = new();
    private Peer? navWriter;
    private string? navLease;
    private NavigationUpload? navUpload;
    private NavigationRevision? navCurrent;
    private bool navClosing;
    private bool NavConfirmed => navCurrent != null &&
        navMembers.Any(pair => pair.Key.IsOwner && pair.Value.Applied == navCurrent.Number);

    private void NavigationState(Peer? only = null)
    {
        var state = new { type = "nav_state", revision = navCurrent?.Number ?? 0, sha256 = navCurrent?.Mesh.Hash,
            transferId = navCurrent?.Transfer, author = navCurrent?.Author, peerId = navWriter?.Id,
            requestId = navLease, confirmed = NavConfirmed, pending = navUpload != null,
            closing = navClosing, online = navMembers.Keys.Any(p => p.IsOwner) };
        if (only != null) only.Send(state);
        else foreach (var peer in navMembers.Keys) peer.Send(state);
    }
    private void RemoveNavigationPeer(Peer peer)
    {
        if (!navMembers.Remove(peer)) return;
        if (peer.IsOwner)
        {
            navCurrent = null; navLease = null; navWriter = null; navUpload = null; navClosing = false;
            foreach (var member in navMembers.Values) { member.Applied = 0; member.Download = 0; }
        }
        else if (peer == navWriter)
        {
            navWriter = null; navLease = null;
            // A complete submission is already in the room. Finish checking it
            // before another editor can take over, even if its author left.
            if (navUpload?.Complete != true) navUpload = null;
        }
        NavigationState();
    }
    private static void NavigationError(Peer peer, string code) => peer.Send(new { type = "nav_error", code });
    private void HandleNavigation(Peer peer, Message m)
    {
        if (m.Type == "nav_join")
        {
            if (navMembers.TryAdd(peer, new NavigationMember()) && peer.IsOwner) NavigationState();
            else NavigationState(peer);
            return;
        }
        if (!navMembers.TryGetValue(peer, out var member)) { NavigationError(peer, "not_registered"); return; }
        if (m.Type == "nav_leave") { RemoveNavigationPeer(peer); return; }
        if (peer.IsOwner && m.Type is ("nav_drain" or "nav_resume"))
        {
            navClosing = m.Type == "nav_drain";
            NavigationState();
            return;
        }
        if (m.Type == "nav_chunk") { ReceiveNavigationChunk(peer, m); return; }
        if (m.Type == "nav_begin") { BeginNavigationUpload(peer, m); return; }
        var revision = navCurrent;
        bool current = revision != null && m.Revision == revision.Number && m.Sha256 == revision.Mesh.Hash;
        if (m.Type == "nav_acquire")
        {
            if (navClosing || !current || member.Applied != m.Revision || !NavConfirmed || navWriter != null || navUpload != null)
            {
                peer.Send(new { type = "nav_denied" });
                NavigationState(peer);
                return;
            }
            navWriter = peer;
            navLease = Guid.NewGuid().ToString("D");
            NavigationState();
            return;
        }
        if (!current) { NavigationState(peer); return; }
        switch (m.Type)
        {
            case "nav_ack":
                if (member.Applied != m.Revision)
                {
                    member.Applied = m.Revision;
                    if (peer.IsOwner) NavigationState();
                }
                break;
            case "nav_release":
                if (navWriter != peer || m.RequestId != navLease || !NavConfirmed || navUpload != null)
                { NavigationError(peer, "not_releasable"); return; }
                navWriter = null; navLease = null;
                NavigationState();
                break;
            case "nav_get":
                SendNavigationWindow(peer, member, revision!, m);
                break;
            default:
                NavigationError(peer, "unsupported");
                break;
        }
    }
    private void BeginNavigationUpload(Peer peer, Message m)
    {
        bool seed = navCurrent == null;
        if (navUpload != null || !IsCanonicalId(m.TransferId) || !NavigationTransfer.ValidHash(m.Sha256) ||
            m.Size < 1 || m.Size > NavigationTransfer.MaxPacked ||
            m.RawSize < NavigationMeshData.EmptyBytes || m.RawSize > NavigationMeshData.MaxBytes ||
            (seed ? !peer.IsOwner || m.PreviousSha256 != null || m.Revision != 0 :
                navWriter != peer || m.RequestId != navLease || m.Revision != navCurrent!.Number || !NavConfirmed ||
                m.PreviousSha256 != navCurrent.Mesh.Hash || m.Sha256 == navCurrent.Mesh.Hash ||
                navMembers[peer].Applied != m.Revision))
        { NavigationError(peer, "upload_refused"); return; }
        navUpload = new NavigationUpload(peer, m);
        NavigationState();
        peer.Send(new { type = "nav_send", transferId = m.TransferId, offset = 0 });
    }
    private void ReceiveNavigationChunk(Peer peer, Message m)
    {
        var upload = navUpload;
        if (upload == null || upload.Sender != peer || upload.Header.TransferId != m.TransferId || upload.Complete)
        { NavigationError(peer, "unexpected_chunk"); return; }
        try { upload.Position = NavigationTransfer.Append(upload.Bytes, upload.Position, m.Offset, m.Data!); }
        catch (Exception ex) when (ex is InvalidDataException or FormatException)
        {
            navUpload = null;
            NavigationError(peer, "invalid_chunk");
            NavigationState();
            return;
        }
        if (!upload.Complete)
        {
            if (upload.Position % (NavigationTransfer.Chunk * NavigationTransfer.Window) == 0)
                peer.Send(new { type = "nav_send", transferId = m.TransferId, offset = upload.Position });
            return;
        }
        _ = CheckNavigationUploadAsync(upload, navCurrent);
    }
    private async Task CheckNavigationUploadAsync(NavigationUpload upload, NavigationRevision? basis)
    {
        NavigationMeshData? result = null;
        try
        {
            result = await Task.Run(() => NavigationTransfer.Decode(upload.Bytes, upload.Header.RawSize,
                upload.Header.Sha256!, basis?.Mesh));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException or OverflowException) { }
        lock (gate)
        {
            if (navUpload != upload || navCurrent != basis) return;
            navUpload = null;
            if (result == null)
            {
                if (navMembers.ContainsKey(upload.Sender)) NavigationError(upload.Sender, "invalid_mesh");
            }
            else
            {
                navCurrent = new NavigationRevision(result, upload, (basis?.Number ?? 0) + 1);
                if (navMembers.TryGetValue(upload.Sender, out var member)) member.Applied = navCurrent.Number;
            }
            NavigationState();
        }
    }
    private void SendNavigationWindow(Peer peer, NavigationMember member, NavigationRevision revision, Message m)
    {
        if (m.TransferId != revision.Transfer) { NavigationState(peer); return; }
        if (m.Offset == 0)
        {
            if (member.Download == revision.Number) { NavigationError(peer, "duplicate_download"); return; }
            member.Download = revision.Number;
            member.ExpectedOffset = 0;
            member.SendingPatch = revision.Basis != null && m.PreviousSha256 == revision.Basis;
        }
        if (member.Download != revision.Number || member.ExpectedOffset != m.Offset || m.Offset < 0)
        { NavigationError(peer, "download_offset"); return; }
        member.ExpectedOffset = -1;
        if (member.SendingPatch || revision.Basis == null)
            WriteNavigationWindow(peer, member, revision, revision.Packed, m.Offset);
        else _ = SendFullNavigationAsync(peer, member, revision, m.Offset);
    }
    private async Task SendFullNavigationAsync(Peer peer, NavigationMember member, NavigationRevision revision, int offset)
    {
        try
        {
            var data = await revision.Full.Value;
            lock (gate)
                if (navCurrent == revision && navMembers.TryGetValue(peer, out var active) && active == member)
                    WriteNavigationWindow(peer, member, revision, data, offset);
        }
        catch (Exception)
        {
            lock (gate) if (navMembers.ContainsKey(peer)) NavigationError(peer, "snapshot_failure");
        }
    }
    private static void WriteNavigationWindow(Peer peer, NavigationMember member, NavigationRevision revision, byte[] bytes, int offset)
    {
        if (offset == 0) peer.Send(new { type = "nav_receive", revision = revision.Number, transferId = revision.Transfer,
            size = bytes.Length, rawSize = revision.Mesh.Bytes.Length, sha256 = revision.Mesh.Hash,
            previousSha256 = member.SendingPatch ? revision.Basis : null });
        for (int i = 0; i < NavigationTransfer.Window && offset < bytes.Length; i++)
        {
            int length = Math.Min(bytes.Length - offset, NavigationTransfer.Chunk);
            peer.Send(new { type = "nav_data", revision = revision.Number, transferId = revision.Transfer,
                offset, data = Convert.ToBase64String(bytes, offset, length) });
            offset += length;
        }
        member.ExpectedOffset = offset == bytes.Length ? -1 : offset;
    }
}
