using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using ForgeLink.Protocol;
using Newtonsoft.Json.Linq;

namespace ForgeLink.Editor
{
    // All decisions, capture and apply run on the editor tick. Workers see only
    // private byte arrays. Nothing can touch the scene after a disconnect.
    internal sealed class NavigationSynchronizer
    {
        private sealed class Upload
        {
            internal string Id = Guid.NewGuid().ToString("D");
            internal NavigationMeshData Mesh;
            internal Task<byte[]> Encoded;
            internal string Basis;
            internal int Offset, Limit;
            internal bool Started;
        }
        private sealed class Download
        {
            internal bool Patch;
            internal byte[] Packed;
            internal int Size, Offset;
            internal Task<NavigationMeshData> Decoded;
        }
        private readonly bool owner;
        private readonly string peer;
        private readonly Func<NavigationMeshData> capture;
        private readonly Action<string, NavigationMeshData> apply;
        private readonly Action<object> send;
        private readonly Func<bool> canQueue;
        private readonly Func<bool> canAccess;
        private NavigationMeshData local;
        private string protectedBasis, hash, holder, lease, transfer;
        private bool online, confirmed, pending, requesting, leaving, released, final, closing;
        private long revision, nextCheck;
        private Upload outgoing;
        private Download incoming;
        internal NavigationSynchronizer(bool owner, string peer, Func<NavigationMeshData> capture,
            Action<string, NavigationMeshData> apply, Action<object> send, Func<bool> canQueue,
            Func<bool> canAccess, string protectedBasis = null)
        {
            this.owner = owner; this.peer = peer; this.capture = capture; this.apply = apply;
            this.send = send; this.canQueue = canQueue; this.canAccess = canAccess;
            this.protectedBasis = protectedBasis;
        }
        internal string Holder => holder;
        internal long Revision => revision;
        internal string LocalHash => local?.Hash;
        // Do not promote an unconfirmed edit to the safe baseline if another
        // disconnect occurs during recovery or the restore itself is rejected.
        internal string ResumeHash => protectedBasis ?? LocalHash;
        internal bool Ready => online && revision > 0 && incoming == null && local?.Hash == hash;
        internal bool Owns => holder == peer;
        internal bool Editing => Owns && !leaving && !closing && !final;
        internal bool CanRequest => Ready && confirmed && !pending && !requesting && !final && !closing && holder == null;
        internal bool Busy => incoming != null || outgoing != null || pending || leaving ||
            (Ready && !confirmed) || (online && !Ready);
        internal bool Settled => !Busy && !requesting && !Owns && (!owner || !online || (closing && holder == null));
        internal bool LocalAtRisk => Owns || (outgoing != null && revision > 0) ||
            (protectedBasis != null && local != null && protectedBasis != local.Hash);
        internal string Progress => !online ? "导航网格：等待房主" : leaving ? "导航网格：正在交接" :
            requesting ? "导航网格：正在申请" : !Ready ? "导航网格：同步中" :
            Editing ? "导航网格：我正在编辑" : holder != null ? "导航网格：其他成员正在编辑" :
            CanRequest ? "导航网格：可编辑" : "导航网格：等待确认";

        internal bool Acquire()
        {
            if (!CanRequest) return false;
            if (capture().Hash != local.Hash) throw new InvalidOperationException("Local navigation changed without a lease.");
            requesting = true;
            send(new { type = "nav_acquire", revision, sha256 = hash });
            return true;
        }
        internal void Release()
        {
            if (!Owns || leaving) return;
            leaving = true;
            nextCheck = 0;
        }
        internal void RequestFinalSync()
        {
            if (final) return;
            final = true;
            if (owner && local != null) send(new { type = "nav_drain" });
            Release();
        }
        internal void CancelFinalSync()
        {
            if (!final) return;
            final = false;
            if (owner && local != null) send(new { type = "nav_resume" });
        }
        internal void Tick()
        {
            if (local == null)
            {
                if (!canAccess()) return;
                local = capture();
                send(new { type = "nav_join" });
                if (owner && final) send(new { type = "nav_drain" });
                return;
            }
            if (incoming?.Decoded != null && incoming.Decoded.IsCompleted && canAccess())
            {
                var mesh = incoming.Decoded.GetAwaiter().GetResult();
                apply(local.Hash, mesh);
                local = mesh;
                incoming = null;
                Acknowledge();
            }
            if (outgoing != null) { PumpUpload(); return; }
            if (!Owns || !Ready || !confirmed || released || !canAccess() || Stopwatch.GetTimestamp() < nextCheck) return;
            var snapshot = capture();
            nextCheck = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 3 / 4;
            if (snapshot.Hash != local.Hash)
            {
                QueueUpload(snapshot, local);
                if (leaving) nextCheck = 0;
            }
            else if (leaving)
            {
                released = true;
                send(new { type = "nav_release", revision, sha256 = hash, requestId = lease });
            }
        }
        private void QueueUpload(NavigationMeshData snapshot, NavigationMeshData basis)
        {
            outgoing = new Upload { Mesh = snapshot, Basis = basis?.Hash,
                Encoded = Task.Run(() => NavigationTransfer.Encode(snapshot, basis)) };
        }
        private void PumpUpload()
        {
            var upload = outgoing;
            if (!upload.Encoded.IsCompleted || !canQueue()) return;
            var bytes = upload.Encoded.GetAwaiter().GetResult();
            if (!upload.Started)
            {
                upload.Started = true;
                send(new { type = "nav_begin", revision, requestId = lease, transferId = upload.Id,
                    sha256 = upload.Mesh.Hash, previousSha256 = upload.Basis, size = bytes.Length, rawSize = upload.Mesh.Bytes.Length });
            }
            while (upload.Offset < upload.Limit && canQueue())
            {
                int length = Math.Min(NavigationTransfer.Chunk, bytes.Length - upload.Offset);
                send(new { type = "nav_chunk", transferId = upload.Id, offset = upload.Offset,
                    data = Convert.ToBase64String(bytes, upload.Offset, length) });
                upload.Offset += length;
            }
        }
        internal void Handle(JObject message)
        {
            switch ((string)message["type"])
            {
                case "nav_state": ReadState(message); break;
                case "nav_denied": requesting = false; break;
                case "nav_send":
                    if (outgoing == null || !outgoing.Started || (string)message["transferId"] != outgoing.Id ||
                        (int?)message["offset"] != outgoing.Offset || outgoing.Offset != outgoing.Limit)
                        throw new InvalidDataException("Invalid navigation window.");
                    outgoing.Limit = Math.Min(outgoing.Offset + NavigationTransfer.Window * NavigationTransfer.Chunk,
                        outgoing.Encoded.GetAwaiter().GetResult().Length);
                    break;
                case "nav_receive":
                case "nav_data":
                    if ((long?)message["revision"] == revision && (string)message["transferId"] == transfer) Receive(message);
                    break;
                case "nav_error": throw new InvalidDataException("Navigation rejected: " + (string)message["code"]);
                default: throw new InvalidDataException("Unexpected navigation message.");
            }
        }
        private void ReadState(JObject m)
        {
            long number = (long)m["revision"];
            online = (bool)m["online"];
            confirmed = (bool)m["confirmed"];
            pending = (bool)m["pending"];
            closing = (bool)m["closing"];
            bool held = Owns;
            holder = (string)m["peerId"];
            lease = (string)m["requestId"];
            if (!online)
            {
                if (held || outgoing != null) throw new IOException("Navigation owner left during upload.");
                revision = 0; hash = transfer = null; incoming = null; requesting = false;
                return;
            }
            if (local == null || number < revision || (holder == null) != (lease == null) ||
                (holder != null && (!Guid.TryParseExact(holder, "D", out _) || !Guid.TryParseExact(lease, "D", out _))))
                throw new InvalidDataException("Invalid navigation lease.");
            if (Owns)
            {
                if (!held && !requesting) throw new InvalidOperationException("Unexpected navigation grant.");
                requesting = false;
                if (final || closing) Release();
            }
            else if (held)
            {
                if (!released || outgoing != null) throw new IOException("Unconfirmed navigation release.");
                leaving = released = false;
            }
            if (number == 0)
            {
                if (owner && outgoing == null) QueueUpload(local, null);
                return;
            }
            if (number == revision) return;
            revision = number;
            transfer = (string)m["transferId"];
            hash = (string)m["sha256"];
            if (!NavigationTransfer.ValidHash(hash) || !Guid.TryParseExact(transfer, "D", out _))
                throw new InvalidDataException("Invalid navigation revision.");
            if (outgoing != null)
            {
                if (outgoing.Id != transfer || outgoing.Mesh.Hash != hash || (string)m["author"] != peer)
                    throw new IOException("Navigation commit did not match the submission.");
                local = outgoing.Mesh;
                outgoing = null;
                return;
            }
            incoming = null;
            // A reconnect may still have an unsubmitted mesh on this machine.
            // Preserve it instead of replacing it with the host's last save.
            if (protectedBasis != null && local.Hash != protectedBasis && local.Hash != hash)
                throw new IOException("Unacknowledged local navigation retained.");
            protectedBasis = null;
            if (local.Hash == hash) Acknowledge();
            else
            {
                if (Owns) throw new InvalidOperationException("A stale editor received a navigation grant.");
                incoming = new Download();
                ReadWindow(0);
            }
        }
        private void Acknowledge() => send(new { type = "nav_ack", revision, sha256 = hash });
        private void ReadWindow(int offset) => send(new { type = "nav_get", transferId = transfer, revision,
            sha256 = hash, previousSha256 = local.Hash, offset });
        private void Receive(JObject message)
        {
            if (incoming == null || incoming.Decoded != null) throw new InvalidDataException("Unrequested navigation content.");
            if ((string)message["type"] == "nav_receive")
            {
                int packed = (int)message["size"], size = (int)message["rawSize"];
                string previous = (string)message["previousSha256"];
                if (incoming.Packed != null || (string)message["sha256"] != hash ||
                    (previous != null && previous != local.Hash) || packed < 1 || packed > NavigationTransfer.MaxPacked ||
                    size < NavigationMeshData.EmptyBytes || size > NavigationMeshData.MaxBytes)
                    throw new InvalidDataException("Invalid navigation download.");
                incoming.Patch = previous != null;
                incoming.Size = size;
                incoming.Packed = new byte[packed];
                return;
            }
            var download = incoming;
            if (download.Packed == null) throw new InvalidDataException("Missing navigation header.");
            download.Offset = NavigationTransfer.Append(download.Packed, download.Offset, (int)message["offset"], (string)message["data"]);
            if (download.Offset == download.Packed.Length)
            {
                string expected = hash;
                var basis = download.Patch ? local : null;
                download.Decoded = Task.Run(() => NavigationTransfer.Decode(download.Packed, download.Size, expected, basis));
            }
            else if (download.Offset % (NavigationTransfer.Window * NavigationTransfer.Chunk) == 0)
                ReadWindow(download.Offset);
        }
    }
}
