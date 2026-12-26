using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using ForgeLink.Protocol;
using Newtonsoft.Json.Linq;

namespace ForgeLink.Editor
{
    internal enum TerrainCommitState { Pending, Succeeded, Failed }
    internal interface ITerrainCommitter
    {
        void Begin(TerrainSnapshot before, TerrainSnapshot proposed);
        TerrainCommitState Poll(out string message);
    }

    // Experimental protocol coordinator. It stages every peer's changes before
    // invoking a separate committer; no native scene is written by this class.
    internal sealed class TerrainSyncClient
    {
        private const long MaxPendingPatchBytes = 64L * 1024 * 1024;
        private readonly bool owner;
        private readonly string localPeer;
        private readonly Func<TerrainSnapshot> capture;
        private readonly Func<object, bool> send;
        private readonly Action<string> status;
        private readonly ITerrainCommitter committer;
        private TerrainSnapshot baseline;
        private readonly Dictionary<string, TerrainSnapshot> peerBaselines = new Dictionary<string, TerrainSnapshot>(StringComparer.Ordinal);
        private readonly Dictionary<string, Pull> pulls = new Dictionary<string, Pull>(StringComparer.Ordinal);
        private readonly Queue<string> remainingPeers = new Queue<string>();
        private Guest guest;
        private Pull collecting;
        private Pull acknowledging;
        private bool waitingPeers, committing;
        private int conflicts, applied;
        private long keepaliveAt;

        private sealed class TransferOut
        {
            public string Request, Peer;
            public Queue<TerrainPatch> Pending;
            public TerrainTransferSender Sender;
            public int PendingEnd = -1;
        }
        private sealed class TransferIn
        {
            public string Id;
            public TerrainTransferReceiver Receiver;
        }
        private sealed class Pull
        {
            public string Peer, Request;
            public TerrainSnapshot Base, NextBase;
            public readonly List<TerrainPatch> Incoming = new List<TerrainPatch>();
            public readonly List<TerrainPatch> Accepted = new List<TerrainPatch>();
            public readonly HashSet<string> Nodes = new HashSet<string>(StringComparer.Ordinal);
            public TransferIn Receiving;
            public TransferOut Sending;
            public bool Done, FinishSent;
            public long IncomingBytes;
        }
        private sealed class Guest
        {
            public string Peer, Request;
            public TerrainSnapshot PendingBase;
            public readonly Dictionary<string, TerrainPatch> Sent = new Dictionary<string, TerrainPatch>(StringComparer.Ordinal);
            public readonly HashSet<string> Acknowledged = new HashSet<string>(StringComparer.Ordinal);
            public TransferOut Sending;
            public TransferIn Receiving;
            public bool Done;
        }

        public TerrainSyncClient(bool owner, string localPeer, TerrainSnapshot baseline, Func<TerrainSnapshot> capture,
            Func<object, bool> send, Action<string> status, ITerrainCommitter committer)
        {
            if (!Canonical(localPeer) || baseline == null || capture == null || send == null || status == null || (owner && committer == null))
                throw new ArgumentException("Invalid terrain coordinator configuration.");
            this.owner = owner; this.localPeer = localPeer; this.baseline = baseline;
            this.capture = capture; this.send = send; this.status = status; this.committer = committer;
        }
        public bool Busy => waitingPeers || collecting != null || committing || acknowledging != null || pulls.Count != 0 || guest != null;
        public void Start()
        {
            if (!owner) throw new InvalidOperationException("只有房主可以发起地形同步。");
            if (Busy) throw new InvalidOperationException("地形同步正在进行。");
            waitingPeers = true; conflicts = 0; applied = 0;
            try { Send(new { type = "terrain_peers" }); }
            catch { waitingPeers = false; throw; }
            status("正在检查房间内的地形参与者……");
        }
        public void Tick()
        {
            if (owner && pulls.Count != 0 && Stopwatch.GetTimestamp() >= keepaliveAt)
            {
                keepaliveAt = Stopwatch.GetTimestamp() + 30L * Stopwatch.Frequency;
                foreach (var pull in pulls.Values.ToArray()) Send(new { type = "terrain_keepalive", requestId = pull.Request, targetPeerId = pull.Peer });
            }
            if (!committing) return;
            var result = committer.Poll(out string message);
            if (result == TerrainCommitState.Pending) return;
            committing = false;
            if (result == TerrainCommitState.Failed) { Abort("地形应用或保存失败：" + message); return; }
            BeginNextAcknowledgement();
        }
        public bool Handle(JObject message)
        {
            string type = (string)message["type"];
            if (type == null || !type.StartsWith("terrain_", StringComparison.Ordinal)) return false;
            try
            {
                if (type == "terrain_error" || type == "terrain_cancelled")
                {
                    string request = (string)message["requestId"];
                    // Late cancellation/error notifications from an earlier pull must
                    // not cancel a new sync; ordinary room traffic stays independent.
                    if (request != null && !pulls.ContainsKey(request) && (guest == null || guest.Request != request)) return true;
                    if (!Busy) return true;
                    Abort("地形同步中断：" + ((string)message["code"] ?? "unknown"), type == "terrain_cancelled" ? request : null);
                    return true;
                }
                if (type == "terrain_peers") { ReceivePeers(message); return true; }
                if (type == "terrain_request_started") return true;
                if (type == "terrain_request") { ReceiveRequest(message); return true; }
                if (type == "terrain_begin") { ReceiveBegin(message); return true; }
                if (type == "terrain_chunk") { ReceiveChunk(message); return true; }
                if (type == "terrain_end") { ReceiveEnd(message); return true; }
                if (type == "terrain_ready" || type == "terrain_chunk_ack" || type == "terrain_complete") { ReceiveSenderControl(type, message); return true; }
                if (type == "terrain_done") { ReceiveGuestDone(message); return true; }
                if (type == "terrain_finish") { ReceiveFinish(message); return true; }
                if (type == "terrain_finish_ack") { ReceiveFinishAck(message); return true; }
                throw new InvalidDataException("未知的地形同步消息。");
            }
            catch (Exception ex) { Abort("地形同步失败：" + ex.Message); return true; }
        }
        public void Close() { Abort(null); peerBaselines.Clear(); }

        private void ReceivePeers(JObject m)
        {
            if (!owner || !waitingPeers || !(m["peers"] is JArray list) || list.Count > 5) throw new InvalidDataException("房间参与者列表无效。");
            var unique = new HashSet<string>(StringComparer.Ordinal);
            foreach (var value in list)
            {
                string id = (string)value;
                if (!Canonical(id) || id == localPeer || !unique.Add(id)) throw new InvalidDataException("房间参与者标识无效。");
                remainingPeers.Enqueue(id);
            }
            waitingPeers = false;
            if (remainingPeers.Count == 0) { status("没有其他协作者，地形没有需要拉取的修改。"); return; }
            CollectNext();
        }
        private void CollectNext()
        {
            if (remainingPeers.Count == 0) { PrepareCommit(); return; }
            string peer = remainingPeers.Dequeue();
            if (!peerBaselines.TryGetValue(peer, out var shared)) peerBaselines.Add(peer, shared = baseline.Clone());
            var pull = new Pull { Peer = peer, Request = Guid.NewGuid().ToString("D"), Base = shared.Clone() };
            pulls.Add(pull.Request, pull); collecting = pull; keepaliveAt = Stopwatch.GetTimestamp() + 30L * Stopwatch.Frequency;
            Send(new { type = "terrain_request", requestId = pull.Request, targetPeerId = peer, sha256 = pull.Base.Fingerprint() });
            status("正在获取协作者的地形修改，请暂时不要修改地形……");
        }
        private void ReceiveRequest(JObject m)
        {
            string req = RequiredId(m, "requestId"), peer = RequiredId(m, "fromPeerId"), hash = (string)m["baselineSha256"];
            if (owner || guest != null || peer == localPeer || hash != baseline.Fingerprint())
            {
                Send(new { type = "terrain_cancel", requestId = req, targetPeerId = peer });
                status("地形基线不一致或已有同步进行；请重新下载房主地图后再试。");
                return;
            }
            var operation = new Guest { Peer = peer, Request = req, PendingBase = baseline.Clone() };
            // Register the request before capture: an exception while reading or
            // diffing must cancel the server-side pull instead of leaving it open.
            guest = operation;
            var current = capture(); baseline.RequireSameGeometry(current);
            var patches = new Queue<TerrainPatch>();
            long bytes = 0;
            for (int x = 0; x < baseline.NodesX; x++) for (int y = 0; y < baseline.NodesY; y++)
            {
                var oldNode = baseline.Get(x, y); var newNode = current.Get(x, y);
                var patch = TerrainPatch.FromDifference(x, y, oldNode.Side, oldNode.Side, oldNode.Heights, newNode.Heights);
                if (patch.Count == 0) continue;
                bytes += 24L + 12L * patch.Count;
                if (bytes > MaxPendingPatchBytes) throw new InvalidDataException("地形修改超出单次同步大小限制。");
                operation.Sent.Add(NodeKey(x, y), patch); patches.Enqueue(patch);
            }
            guest.Sending = new TransferOut { Peer = peer, Request = req, Pending = patches };
            BeginNextTransfer(guest.Sending, false);
            status("正在向房主发送地形修改……");
        }
        private void ReceiveBegin(JObject m)
        {
            string req = RequiredId(m, "requestId"), peer = RequiredId(m, "fromPeerId"), id = RequiredId(m, "transferId");
            var descriptor = new TerrainTransferDescriptor { Version = 1, Id = id, NodeX = RequiredInt(m, "nodeX"),
                NodeY = RequiredInt(m, "nodeY"), Size = RequiredInt(m, "size"), Sha256 = (string)m["sha256"] };
            var incoming = new TransferIn { Id = id, Receiver = new TerrainTransferReceiver(descriptor) };
            if (owner)
            {
                var pull = RequirePull(req, peer);
                if (pull != collecting || pull.Done || pull.Receiving != null) throw new InvalidDataException("地形接收顺序无效。");
                pull.IncomingBytes += descriptor.Size;
                if (pull.IncomingBytes > MaxPendingPatchBytes) throw new InvalidDataException("地形修改超出单次同步大小限制。");
                pull.Receiving = incoming;
            }
            else
            {
                var current = RequireGuest(req, peer);
                if (!current.Done || current.Receiving != null) throw new InvalidDataException("地形确认顺序无效。");
                current.Receiving = incoming;
            }
            Send(new { type = "terrain_ready", requestId = req, targetPeerId = peer, transferId = id });
        }
        private void ReceiveChunk(JObject m)
        {
            string req = RequiredId(m, "requestId"), peer = RequiredId(m, "fromPeerId"), id = RequiredId(m, "transferId");
            var incoming = owner ? RequirePull(req, peer).Receiving : RequireGuest(req, peer).Receiving;
            if (incoming == null || incoming.Id != id) throw new InvalidDataException("地形数据分块不匹配。");
            string data = (string)m["data"];
            if (string.IsNullOrEmpty(data) || data.Length > 4 * ((TerrainTransferSender.MaxChunkBytes + 2) / 3)) throw new InvalidDataException("地形数据分块过大。");
            byte[] bytes = Convert.FromBase64String(data);
            if (Convert.ToBase64String(bytes) != data) throw new InvalidDataException("地形数据编码无效。");
            int offset = RequiredInt(m, "offset");
            incoming.Receiver.Append(offset, bytes);
            Send(new { type = "terrain_chunk_ack", requestId = req, targetPeerId = peer, transferId = id, offset = checked(offset + bytes.Length) });
        }
        private void ReceiveEnd(JObject m)
        {
            string req = RequiredId(m, "requestId"), peer = RequiredId(m, "fromPeerId"), id = RequiredId(m, "transferId");
            var incoming = owner ? RequirePull(req, peer).Receiving : RequireGuest(req, peer).Receiving;
            if (incoming == null || incoming.Id != id) throw new InvalidDataException("地形数据结束标记无效。");
            var patch = incoming.Receiver.Finish();
            string key = NodeKey(patch.NodeX, patch.NodeY);
            if (owner)
            {
                var pull = RequirePull(req, peer);
                var baseNode = pull.Base.Get(patch.NodeX, patch.NodeY);
                if (patch.Width != baseNode.Side || patch.Height != baseNode.Side || !pull.Nodes.Add(key))
                    throw new InvalidDataException("地形节点重复或分辨率不匹配。");
                patch.AdvanceBaseline(baseNode.Heights); // Verify expected values before staging.
                pull.Incoming.Add(patch); pull.Receiving = null;
            }
            else
            {
                var current = RequireGuest(req, peer);
                if (!current.Sent.TryGetValue(key, out var original) || !patch.IsSubsetOf(original) || !current.Acknowledged.Add(key))
                    throw new InvalidDataException("房主确认了未发送或重复的地形修改。");
                var node = current.PendingBase.Get(patch.NodeX, patch.NodeY);
                node.Heights = patch.AdvanceBaseline(node.Heights);
                current.Receiving = null;
            }
            Send(new { type = "terrain_complete", requestId = req, targetPeerId = peer, transferId = id });
        }
        private void ReceiveSenderControl(string type, JObject m)
        {
            string req = RequiredId(m, "requestId"), peer = RequiredId(m, "fromPeerId"), id = RequiredId(m, "transferId");
            TransferOut outgoing = owner ? RequirePull(req, peer).Sending : RequireGuest(req, peer).Sending;
            if (outgoing == null || outgoing.Sender == null || outgoing.Sender.Descriptor.Id != id) throw new InvalidDataException("地形发送确认不匹配。");
            if (type == "terrain_ready")
            {
                if (outgoing.PendingEnd != -1) throw new InvalidDataException("地形传输状态无效。");
                SendNextChunk(outgoing); return;
            }
            if (type == "terrain_chunk_ack")
            {
                if (outgoing.PendingEnd < 0 || RequiredInt(m, "offset") != outgoing.PendingEnd) throw new InvalidDataException("地形分块确认位置无效。");
                outgoing.PendingEnd = -1;
                if (outgoing.Sender.Complete) Send(new { type = "terrain_end", requestId = req, targetPeerId = peer, transferId = id });
                else SendNextChunk(outgoing);
                return;
            }
            if (type != "terrain_complete" || !outgoing.Sender.Complete || outgoing.PendingEnd != -1)
                throw new InvalidDataException("地形传输尚未结束。");
            outgoing.Sender = null;
            BeginNextTransfer(outgoing, owner);
        }
        private void BeginNextTransfer(TransferOut outgoing, bool isAcknowledgement)
        {
            if (outgoing.Pending.Count == 0)
            {
                if (isAcknowledgement)
                {
                    var pull = RequirePull(outgoing.Request, outgoing.Peer); pull.FinishSent = true;
                    Send(new { type = "terrain_finish", requestId = outgoing.Request, targetPeerId = outgoing.Peer });
                }
                else
                {
                    var current = RequireGuest(outgoing.Request, outgoing.Peer); current.Done = true;
                    Send(new { type = "terrain_done", requestId = outgoing.Request, targetPeerId = outgoing.Peer });
                }
                return;
            }
            outgoing.Sender = new TerrainTransferSender(outgoing.Pending.Dequeue()); outgoing.PendingEnd = -1;
            var d = outgoing.Sender.Descriptor;
            Send(new { type = "terrain_begin", requestId = outgoing.Request, targetPeerId = outgoing.Peer,
                transferId = d.Id, nodeX = d.NodeX, nodeY = d.NodeY, size = d.Size, sha256 = d.Sha256 });
        }
        private void SendNextChunk(TransferOut outgoing)
        {
            byte[] bytes = outgoing.Sender.Next(out int offset);
            outgoing.PendingEnd = checked(offset + bytes.Length);
            Send(new { type = "terrain_chunk", requestId = outgoing.Request, targetPeerId = outgoing.Peer,
                transferId = outgoing.Sender.Descriptor.Id, offset, data = Convert.ToBase64String(bytes) });
        }
        private void ReceiveGuestDone(JObject m)
        {
            string req = RequiredId(m, "requestId"), peer = RequiredId(m, "fromPeerId");
            var pull = RequirePull(req, peer);
            if (!owner || pull != collecting || pull.Receiving != null || pull.Done) throw new InvalidDataException("地形接收状态无效。");
            pull.Done = true; collecting = null; CollectNext();
        }
        private void PrepareCommit()
        {
            var before = capture(); baseline.RequireSameGeometry(before);
            var proposed = before.Clone();
            foreach (var pull in pulls.Values)
            {
                pull.NextBase = pull.Base.Clone();
                foreach (var patch in pull.Incoming)
                {
                    var node = proposed.Get(patch.NodeX, patch.NodeY);
                    var plan = patch.Analyze(node.Heights);
                    node.Heights = plan.CopyProposedHeights();
                    applied += plan.AppliedCount; conflicts += plan.Conflicts.Count;
                    if (plan.Accepted.Count != 0)
                    {
                        pull.Accepted.Add(plan.Accepted);
                        var next = pull.NextBase.Get(patch.NodeX, patch.NodeY);
                        next.Heights = plan.Accepted.AdvanceBaseline(next.Heights);
                    }
                }
            }
            if (applied == 0) { BeginNextAcknowledgement(); return; }
            committer.Begin(before, proposed); committing = true;
            status("已接收地形修改，正在备份、应用并验证保存……");
        }
        private void BeginNextAcknowledgement()
        {
            if (pulls.Count == 0)
            {
                status(conflicts == 0 ? "地形同步完成，修改已确认。" : "地形同步完成；" + conflicts + " 个采样点存在冲突，双方修改已保留，请调整后重试。");
                return;
            }
            acknowledging = pulls.Values.First();
            acknowledging.Sending = new TransferOut { Request = acknowledging.Request, Peer = acknowledging.Peer,
                Pending = new Queue<TerrainPatch>(acknowledging.Accepted) };
            BeginNextTransfer(acknowledging.Sending, true);
        }
        private void ReceiveFinish(JObject m)
        {
            string req = RequiredId(m, "requestId"), peer = RequiredId(m, "fromPeerId");
            var current = RequireGuest(req, peer);
            if (owner || !current.Done || current.Receiving != null) throw new InvalidDataException("地形同步完成状态无效。");
            Send(new { type = "terrain_finish_ack", requestId = req, targetPeerId = peer });
            baseline = current.PendingBase; guest = null;
            status("房主已确认地形同步；未确认的修改仍保留在本地。");
        }
        private void ReceiveFinishAck(JObject m)
        {
            string req = RequiredId(m, "requestId"), peer = RequiredId(m, "fromPeerId");
            var pull = RequirePull(req, peer);
            if (!owner || pull != acknowledging || !pull.FinishSent) throw new InvalidDataException("地形确认完成状态无效。");
            peerBaselines[peer] = pull.NextBase;
            pulls.Remove(req); acknowledging = null; BeginNextAcknowledgement();
        }
        private Pull RequirePull(string request, string peer)
        {
            if (!owner || !pulls.TryGetValue(request, out var pull) || pull.Peer != peer) throw new InvalidDataException("地形请求与参与者不匹配。");
            return pull;
        }
        private Guest RequireGuest(string request, string peer)
        {
            if (owner || guest == null || guest.Request != request || guest.Peer != peer) throw new InvalidDataException("地形请求与房主不匹配。");
            return guest;
        }
        private void Send(object value) { if (!send(value)) throw new IOException("房间发送队列不可用。"); }
        private void Abort(string message, string alreadyCancelled = null)
        {
            foreach (var pull in pulls.Values.ToArray())
                if (pull.Request != alreadyCancelled) { try { send(new { type = "terrain_cancel", requestId = pull.Request, targetPeerId = pull.Peer }); } catch { } }
            if (guest != null && guest.Request != alreadyCancelled) { try { send(new { type = "terrain_cancel", requestId = guest.Request, targetPeerId = guest.Peer }); } catch { } }
            remainingPeers.Clear(); pulls.Clear(); collecting = null; acknowledging = null; guest = null; waitingPeers = false; committing = false;
            if (!string.IsNullOrEmpty(message)) status(message);
        }
        private static string NodeKey(int x, int y) => x + ":" + y;
        private static bool Canonical(string id) => Guid.TryParseExact(id, "D", out var parsed) && parsed != Guid.Empty && parsed.ToString("D") == id;
        private static string RequiredId(JObject m, string name) { string id = (string)m[name]; if (!Canonical(id)) throw new InvalidDataException("地形请求标识无效。"); return id; }
        private static int RequiredInt(JObject m, string name) => (int?)m[name] ?? throw new InvalidDataException("缺少地形数据字段。");
    }
}
