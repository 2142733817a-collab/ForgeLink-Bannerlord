using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using ForgeLink.Protocol;
using Newtonsoft.Json.Linq;

namespace ForgeLink.Editor
{
    internal interface IPaintSyncScene
    {
        bool CanAccess();
        TerrainPaintSnapshot Capture();
        void Apply(TerrainPaintSnapshot before, TerrainPaintSnapshot proposed);
    }
    internal interface IIncrementalPaintScene : IPaintSyncScene
    {
        TerrainPaintSnapshot CaptureAgainst(TerrainPaintSnapshot baseline);
    }
    internal sealed class PaintResumeState
    {
        public TerrainPaintSnapshot Current { get; }
        public TerrainPaintSnapshot Previous { get; }
        public PaintResumeState(TerrainPaintSnapshot current, TerrainPaintSnapshot previous)
        { Current = current ?? throw new ArgumentNullException(nameof(current)); Previous = previous; }
    }
    // Experimental session coordinator, under integration test before release.
    // Chunk receipts confirm transport; the final receipt confirms application.
    internal sealed class PaintSyncClient
    {
        private const long MaxPendingBytes = 64L * 1024 * 1024;
        private readonly bool owner;
        private readonly string localPeer;
        private readonly IPaintSyncScene scene;
        private readonly Func<object, bool> send;
        private readonly Action<string> status;
        private readonly Func<string, TerrainPaintSnapshot> findSavedBaseline;
        private readonly TerrainPaintSnapshot initial;
        private TerrainPaintSnapshot guestBaseline;
        private TerrainPaintSnapshot guestPrevious;
        private readonly Dictionary<string, TerrainPaintSnapshot> peerBaselines = new Dictionary<string, TerrainPaintSnapshot>(StringComparer.Ordinal);
        private readonly Dictionary<string, TerrainPaintSnapshot> peerPrevious = new Dictionary<string, TerrainPaintSnapshot>(StringComparer.Ordinal);
        private readonly List<TerrainPaintSnapshot> recentDeparted = new List<TerrainPaintSnapshot>();
        private readonly Queue<string> remaining = new Queue<string>();
        // Only identifiers, never the terrain data of cancelled pulls. A
        // cancellation and a frame already in the room queue can cross.
        private readonly Queue<KeyValuePair<string, string>> retired = new Queue<KeyValuePair<string, string>>();
        private HostState host;
        private GuestState guest;
        private bool waitingPeers;
        private Action pendingWork;
        private long nextKeepalive, waitingSince;
        private bool roundHasPending, roundSkipped, multipleGuests;
        private bool guestHasPending;

        private sealed class Item { public TerrainPaintPatch Patch; public string Kind; }
        private sealed class Outgoing
        {
            public string Request, Peer;
            public Queue<Item> Pending;
            public TerrainPaintTransferSender Sender;
            public int PendingEnd = -1;
            public int Completion; // 1: guest done; 2: host finish; 3: guest finish acknowledgement.
        }
        private sealed class Incoming
        {
            public string Id, Kind;
            public TerrainPaintTransferReceiver Receiver;
        }
        private sealed class HostState
        {
            public string Peer, Request;
            public TerrainPaintSnapshot Base;
            public TerrainPaintSnapshot Previous;
            public readonly List<TerrainPaintPatch> GuestChanges = new List<TerrainPaintPatch>();
            public readonly List<TerrainPaintPatch> GuestReceipt = new List<TerrainPaintPatch>();
            public readonly HashSet<string> ChangeNodes = new HashSet<string>(StringComparer.Ordinal);
            public readonly HashSet<string> ReceiptNodes = new HashSet<string>(StringComparer.Ordinal);
            public Incoming Receiving;
            public Outgoing Sending;
            public TerrainPaintHostOffer Offer;
            public long ReceivedBytes;
            public bool GuestDone, FinishSent, BaselineSelected, Departed;
        }
        private sealed class GuestState
        {
            public string Peer, Request;
            public TerrainPaintSnapshot Base;
            public TerrainPaintPatchSet Sent;
            public readonly List<TerrainPaintPatch> Confirmed = new List<TerrainPaintPatch>();
            public readonly List<TerrainPaintPatch> HostChanges = new List<TerrainPaintPatch>();
            public readonly HashSet<string> ConfirmedNodes = new HashSet<string>(StringComparer.Ordinal);
            public readonly HashSet<string> HostNodes = new HashSet<string>(StringComparer.Ordinal);
            public Incoming Receiving;
            public Outgoing Sending;
            public TerrainPaintGuestReceipt Receipt;
            public long ReceivedBytes;
            public bool Done, SawHostDelta, FinishReceived, WaitingBaseline;
        }
        public PaintSyncClient(bool owner, string localPeer, TerrainPaintSnapshot baseline, IPaintSyncScene scene,
            Func<object, bool> send, Action<string> status, Func<string, TerrainPaintSnapshot> findSavedBaseline = null, PaintResumeState resume = null)
        {
            if (!Canonical(localPeer) || baseline == null || scene == null || send == null || status == null)
                throw new ArgumentException("Invalid paint synchronization configuration.");
            if (owner && resume != null) throw new ArgumentException("Only a guest can resume a guest baseline.");
            if (resume != null)
            {
                baseline.RequireSameLayout(resume.Current);
                if (resume.Previous != null) baseline.RequireSameLayout(resume.Previous);
            }
            this.owner = owner; this.localPeer = localPeer; initial = baseline;
            guestBaseline = resume?.Current ?? baseline; guestPrevious = resume?.Previous;
            this.scene = scene; this.send = send; this.status = status; this.findSavedBaseline = findSavedBaseline;
        }
        public bool Busy => waitingPeers || host != null || guest != null || pendingWork != null;
        public int CompletedRounds { get; private set; }
        public bool LastRoundHasPending { get; private set; }
        public PaintResumeState GuestResume() => owner ? null : new PaintResumeState(guestBaseline, guestPrevious);
        private TerrainPaintSnapshot CaptureAgainst(TerrainPaintSnapshot known) =>
            scene is IIncrementalPaintScene incremental ? incremental.CaptureAgainst(known) : scene.Capture();
        public bool HasUnsharedChanges()
        {
            if (!scene.CanAccess()) return true;
            var actual = CaptureAgainst(owner ? initial : guestBaseline); initial.RequireSameLayout(actual);
            string hash = actual.Fingerprint();
            if (!owner) return LastRoundHasPending || hash != guestBaseline.Fingerprint();
            return LastRoundHasPending || peerBaselines.Values.Any(value => value.Fingerprint() != hash);
        }
        public void Start()
        {
            if (!owner) throw new InvalidOperationException("只有房主可以发起地表同步。");
            if (Busy) throw new InvalidOperationException("地表同步正在进行。");
            remaining.Clear(); waitingPeers = true; roundHasPending = roundSkipped = multipleGuests = false;
            try { Send(new { type = "terrain_peers" }); }
            catch { waitingPeers = false; throw; }
        }
        public void Tick()
        {
            try
            {
                long now = Stopwatch.GetTimestamp();
                // A guest can hold a brush or modal dialog for minutes. Give
                // other editors a turn while waiting for the first delta or
                // the first receipt. Never interrupt an active batch or
                // pending host-side work. A retry uses the last shared base.
                if (owner && multipleGuests && host != null && !host.Departed &&
                    host.Receiving == null && host.Sending == null && pendingWork == null &&
                    ((!host.GuestDone && host.GuestChanges.Count == 0) || (host.FinishSent && host.GuestReceipt.Count == 0)) &&
                    now - waitingSince >= 8L * Stopwatch.Frequency)
                {
                    SkipPeer(null, true);
                    return;
                }
                if (owner && host != null && !host.Departed && now >= nextKeepalive)
                {
                    nextKeepalive = now + 30L * Stopwatch.Frequency;
                    Send(new { type = "terrain_keepalive", requestId = host.Request, targetPeerId = host.Peer });
                }
                if (pendingWork == null || !scene.CanAccess()) return;
                Action work = pendingWork; pendingWork = null; work();
            }
            catch (Exception ex) { Abort("地表同步失败：" + ex.Message); }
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
                    if (request != null && (host == null || host.Request != request) && (guest == null || guest.Request != request)) return true;
                    string code = (string)message["code"];
                    if (owner && host != null && request == host.Request &&
                        ((type == "terrain_error" && code == "peer_unavailable") || (type == "terrain_cancelled" && code == "peer_disconnected")))
                    {
                        // The complete guest batch can be waiting for mouse-up.
                        // Keep its own request and baseline until it is merged.
                        // A queued action must never run against the next peer.
                        if (host.GuestDone && pendingWork != null && host.GuestChanges.Count != 0)
                            host.Departed = true;
                        else FinishDepartedPeer();
                        return true;
                    }
                    if (owner && host != null && request == host.Request && type == "terrain_cancelled")
                    {
                        SkipPeer("地表同步中断：" + (code ?? "unknown"), false);
                        return true;
                    }
                    if (Busy) Abort("地表同步中断：" + ((string)message["code"] ?? "unknown"), type == "terrain_cancelled" ? request : null);
                    return true;
                }
                if (type == "terrain_peers") { ReceivePeers(message); return true; }
                if (owner && retired.Count != 0)
                {
                    string request = (string)message["requestId"];
                    string peer = (string)message[type == "terrain_request_started" ? "peerId" : "fromPeerId"];
                    foreach (var pull in retired)
                        if (pull.Key == request && pull.Value == peer) return true;
                }
                if (type == "terrain_request_started") { ReceiveStarted(message); return true; }
                if (type == "terrain_request") { ReceiveRequest(message); return true; }
                if (type == "terrain_baseline_offer") { ReceiveBaselineOffer(message); return true; }
                if (type == "terrain_baseline_use") { ReceiveBaselineUse(message); return true; }
                if (type == "terrain_baseline") { ReceiveBaseline(message); return true; }
                if (type == "terrain_begin") { ReceiveBegin(message); return true; }
                if (type == "terrain_chunk") { ReceiveChunk(message); return true; }
                if (type == "terrain_end") { ReceiveEnd(message); return true; }
                if (type == "terrain_ready" || type == "terrain_chunk_ack" || type == "terrain_complete") { ReceiveControl(type, message); return true; }
                if (type == "terrain_done") { ReceiveGuestDone(message); return true; }
                if (type == "terrain_finish") { ReceiveFinish(message); return true; }
                if (type == "terrain_finish_ack") { ReceiveFinishAck(message); return true; }
                throw new InvalidDataException("未知的地表同步消息。");
            }
            catch (Exception ex) { Abort("地表同步失败：" + ex.Message); return true; }
        }
        public void Close() { Abort(null); peerBaselines.Clear(); peerPrevious.Clear(); recentDeparted.Clear(); retired.Clear(); guestPrevious = null; }
        private void ReceivePeers(JObject message)
        {
            if (!owner || !waitingPeers || !(message["peers"] is JArray peers) || peers.Count > 5)
                throw new InvalidDataException("地表参与者列表无效。");
            var unique = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in peers)
            {
                string peer = (string)item;
                if (!Canonical(peer) || peer == localPeer || !unique.Add(peer)) throw new InvalidDataException("地表参与者标识无效。");
                remaining.Enqueue(peer);
            }
            foreach (string departed in peerBaselines.Keys.Where(peer => !unique.Contains(peer)).ToArray())
            {
                if (peerPrevious.TryGetValue(departed, out var previous)) RememberDeparted(previous);
                RememberDeparted(peerBaselines[departed]);
                peerBaselines.Remove(departed); peerPrevious.Remove(departed);
            }
            multipleGuests = unique.Count > 1;
            waitingPeers = false; BeginNextPeer();
        }
        private void RememberDeparted(TerrainPaintSnapshot baseline)
        {
            string hash = baseline.Fingerprint();
            recentDeparted.RemoveAll(value => value.Fingerprint() == hash);
            recentDeparted.Add(baseline);
            while (recentDeparted.Count > 12) recentDeparted.RemoveAt(0);
        }
        private void RetireHostRequest()
        {
            retired.Enqueue(new KeyValuePair<string, string>(host.Request, host.Peer));
            while (retired.Count > 12) retired.Dequeue();
        }
        private void FinishDepartedPeer()
        {
            RetireHostRequest();
            if (host.Previous != null) RememberDeparted(host.Previous);
            RememberDeparted(host.Base);
            peerBaselines.Remove(host.Peer); peerPrevious.Remove(host.Peer);
            pendingWork = null; host = null; BeginNextPeer();
        }
        private void SkipPeer(string message, bool cancel)
        {
            if (cancel) Send(new { type = "terrain_cancel", requestId = host.Request, targetPeerId = host.Peer });
            RetireHostRequest();
            roundHasPending = roundSkipped = true;
            pendingWork = null; host = null;
            if (!string.IsNullOrEmpty(message)) status(message);
            BeginNextPeer();
        }
        private void BeginNextPeer()
        {
            if (remaining.Count == 0)
            {
                CompletedRounds++;
                LastRoundHasPending = roundHasPending;
                status(roundSkipped ? "部分协作者的地表尚未同步，下一轮会重试。" :
                    !roundHasPending ? "地表同步完成。" : "地表同步完成；部分采样存在冲突或后续修改，双方内容已保留。");
                return;
            }
            string peer = remaining.Dequeue();
            if (!peerBaselines.TryGetValue(peer, out var baseline)) peerBaselines.Add(peer, baseline = initial);
            peerPrevious.TryGetValue(peer, out var previous);
            host = new HostState { Peer = peer, Request = Guid.NewGuid().ToString("D"), Base = baseline, Previous = previous };
            waitingSince = Stopwatch.GetTimestamp();
            nextKeepalive = waitingSince + 30L * Stopwatch.Frequency;
            Send(new { type = "terrain_request", requestId = host.Request, targetPeerId = peer, sha256 = baseline.Fingerprint(),
                previousSha256 = previous?.Fingerprint() });
        }
        private void ReceiveStarted(JObject message)
        {
            if (!owner || host == null || Id(message, "requestId") != host.Request || Id(message, "peerId") != host.Peer)
                throw new InvalidDataException("地表请求确认不匹配。");
            waitingSince = Stopwatch.GetTimestamp();
        }
        private void ReceiveRequest(JObject message)
        {
            string request = Id(message, "requestId"), peer = Id(message, "fromPeerId");
            string primary = (string)message["baselineSha256"], previous = (string)message["previousSha256"];
            TerrainPaintSnapshot selected = null;
            if (primary == guestBaseline.Fingerprint() || previous == guestBaseline.Fingerprint()) selected = guestBaseline;
            if (owner || guest != null || peer == localPeer)
            {
                Send(new { type = "terrain_cancel", requestId = request, targetPeerId = peer });
                status("地表基线不同或同步正忙；本地修改已保留。"); return;
            }
            if (selected == null)
            {
                // A reconnect can receive the room's original baseline even
                // though both peers also retained a newer acknowledged one.
                // Offer the newer baseline first; the owner can fall back to
                // guestPrevious when it no longer knows the newer snapshot.
                guest = new GuestState { Peer = peer, Request = request, Base = guestBaseline, WaitingBaseline = true };
                Send(new { type = "terrain_baseline_offer", requestId = request, targetPeerId = peer, sha256 = guestBaseline.Fingerprint(),
                    previousSha256 = guestPrevious?.Fingerprint() });
                return;
            }
            guestBaseline = selected;
            guest = new GuestState { Peer = peer, Request = request, Base = selected };
            Send(new { type = "terrain_baseline", requestId = request, targetPeerId = peer, sha256 = selected.Fingerprint() });
            pendingWork = CaptureGuest;
        }
        private void ReceiveBaselineOffer(JObject message)
        {
            var current = RequireHost(Id(message, "requestId"), Id(message, "fromPeerId"));
            if (current.BaselineSelected || current.GuestDone || current.Receiving != null) throw new InvalidDataException("地表基线提议顺序无效。");
            string hash = (string)message["sha256"], previous = (string)message["previousSha256"];
            TerrainPaintSnapshot match = FindKnownBaseline(hash);
            if (match == null && previous != null) { match = FindKnownBaseline(previous); if (match != null) hash = previous; }
            if (match == null || match.Fingerprint() != hash)
            {
                SkipPeer("找不到与协作者地图一致的地表基线；双方修改已保留。", true);
                return;
            }
            initial.RequireSameLayout(match);
            current.Base = match; peerBaselines[current.Peer] = match;
            waitingSince = Stopwatch.GetTimestamp();
            Send(new { type = "terrain_baseline_use", requestId = current.Request, targetPeerId = current.Peer, sha256 = hash });
        }
        private TerrainPaintSnapshot FindKnownBaseline(string hash)
        {
            if (hash == null) return null;
            TerrainPaintSnapshot match = initial.Fingerprint() == hash ? initial : null;
            if (match == null) match = peerBaselines.Values.FirstOrDefault(value => value.Fingerprint() == hash);
            if (match == null) match = peerPrevious.Values.FirstOrDefault(value => value.Fingerprint() == hash);
            if (match == null) match = recentDeparted.FirstOrDefault(value => value.Fingerprint() == hash);
            if (match == null && findSavedBaseline != null) match = findSavedBaseline(hash);
            return match;
        }
        private void ReceiveBaselineUse(JObject message)
        {
            var current = RequireGuest(Id(message, "requestId"), Id(message, "fromPeerId"));
            string hash = (string)message["sha256"];
            if (!current.WaitingBaseline) throw new InvalidDataException("房主接受地表基线的顺序无效。");
            if (hash != guestBaseline.Fingerprint())
            {
                if (guestPrevious == null || hash != guestPrevious.Fingerprint()) throw new InvalidDataException("房主接受了不匹配的地表基线。");
                guestBaseline = guestPrevious;
            }
            current.WaitingBaseline = false; current.Base = guestBaseline;
            Send(new { type = "terrain_baseline", requestId = current.Request, targetPeerId = current.Peer, sha256 = hash });
            pendingWork = CaptureGuest;
        }
        private void ReceiveBaseline(JObject message)
        {
            var current = RequireHost(Id(message, "requestId"), Id(message, "fromPeerId"));
            if (current.BaselineSelected || current.GuestDone || current.Receiving != null)
                throw new InvalidDataException("地表基线确认顺序无效。");
            string hash = (string)message["sha256"];
            if (hash == current.Base.Fingerprint()) { }
            else if (current.Previous != null && hash == current.Previous.Fingerprint())
                peerBaselines[current.Peer] = current.Base = current.Previous;
            else throw new InvalidDataException("协作者选择了未提供的地表基线。");
            current.BaselineSelected = true;
            waitingSince = Stopwatch.GetTimestamp();
        }
        private void CaptureGuest()
        {
            if (guest == null) throw new InvalidOperationException("地表客方状态已失效。");
            TerrainPaintSnapshot current = CaptureAgainst(guest.Base); guest.Base.RequireSameLayout(current);
            guest.Sent = TerrainPaintPatchSet.Difference(guest.Base, current);
            guest.Sending = CreateOutgoing(guest.Request, guest.Peer, guest.Sent, "paint_delta", 1);
            BeginNextTransfer(guest.Sending);
        }
        private void ReceiveBegin(JObject message)
        {
            string request = Id(message, "requestId"), peer = Id(message, "fromPeerId"), id = Id(message, "transferId");
            int x = Integer(message, "nodeX"), y = Integer(message, "nodeY"); string kind = (string)message["transferKind"];
            TerrainPaintSnapshot baseline;
            if (owner)
            {
                var current = RequireHost(request, peer);
                if (!current.BaselineSelected || current.Receiving != null || (!current.GuestDone && kind != "paint_delta") ||
                    (current.GuestDone && (!current.FinishSent || kind != "paint_ack")))
                    throw new InvalidDataException("地表接收阶段无效。");
                baseline = current.Base; current.ReceivedBytes += Integer(message, "size");
                if (current.ReceivedBytes > MaxPendingBytes) throw new InvalidDataException("地表数据过大。");
            }
            else
            {
                var current = RequireGuest(request, peer);
                if (!current.Done || current.FinishReceived || current.Receiving != null || (kind != "paint_ack" && kind != "paint_delta") ||
                    (kind == "paint_ack" && current.SawHostDelta)) throw new InvalidDataException("地表回传阶段无效。");
                if (kind == "paint_delta") current.SawHostDelta = true;
                baseline = current.Base; current.ReceivedBytes += Integer(message, "size");
                if (current.ReceivedBytes > MaxPendingBytes) throw new InvalidDataException("地表数据过大。");
            }
            var d = new TerrainTransferDescriptor { Version = Integer(message, "transferVersion"), Id = id, NodeX = x, NodeY = y,
                Size = Integer(message, "size"), Sha256 = (string)message["sha256"] };
            var incoming = new Incoming { Id = id, Kind = kind, Receiver = new TerrainPaintTransferReceiver(d, baseline.BorrowNode(x, y)) };
            if (owner) host.Receiving = incoming; else guest.Receiving = incoming;
            Send(new { type = "terrain_ready", requestId = request, targetPeerId = peer, transferId = id });
        }
        private void ReceiveChunk(JObject message)
        {
            string request = Id(message, "requestId"), peer = Id(message, "fromPeerId"), id = Id(message, "transferId");
            Incoming incoming = owner ? RequireHost(request, peer).Receiving : RequireGuest(request, peer).Receiving;
            if (incoming == null || incoming.Id != id) throw new InvalidDataException("地表分块身份不匹配。");
            string text = (string)message["data"];
            if (string.IsNullOrEmpty(text) || text.Length > 4 * ((TerrainTransferSender.MaxChunkBytes + 2) / 3)) throw new InvalidDataException("地表分块过大。");
            byte[] bytes = Convert.FromBase64String(text);
            if (Convert.ToBase64String(bytes) != text) throw new InvalidDataException("地表分块编码无效。");
            int offset = Integer(message, "offset"); incoming.Receiver.Append(offset, bytes);
            Send(new { type = "terrain_chunk_ack", requestId = request, targetPeerId = peer, transferId = id, offset = checked(offset + bytes.Length) });
        }
        private void ReceiveEnd(JObject message)
        {
            string request = Id(message, "requestId"), peer = Id(message, "fromPeerId"), id = Id(message, "transferId");
            Incoming incoming = owner ? RequireHost(request, peer).Receiving : RequireGuest(request, peer).Receiving;
            if (incoming == null || incoming.Id != id) throw new InvalidDataException("地表传输结束标识无效。");
            var patch = incoming.Receiver.Finish(); string node = patch.NodeX + ":" + patch.NodeY;
            if (patch.Count == 0) throw new InvalidDataException("不能传输空的地表差量。");
            if (owner)
            {
                var current = RequireHost(request, peer);
                if (incoming.Kind == "paint_delta")
                {
                    if (!current.ChangeNodes.Add(node)) throw new InvalidDataException("地表节点重复。");
                    current.GuestChanges.Add(patch);
                }
                else
                {
                    if (!current.ReceiptNodes.Add(node)) throw new InvalidDataException("地表确认节点重复。");
                    current.GuestReceipt.Add(patch);
                }
                current.Receiving = null;
            }
            else
            {
                var current = RequireGuest(request, peer);
                if (incoming.Kind == "paint_ack")
                {
                    if (!current.ConfirmedNodes.Add(node)) throw new InvalidDataException("房主确认节点重复。");
                    current.Confirmed.Add(patch);
                }
                else
                {
                    if (!current.HostNodes.Add(node)) throw new InvalidDataException("房主修改节点重复。");
                    current.HostChanges.Add(patch);
                }
                current.Receiving = null;
            }
            Send(new { type = "terrain_complete", requestId = request, targetPeerId = peer, transferId = id });
        }
        private void ReceiveControl(string type, JObject message)
        {
            string request = Id(message, "requestId"), peer = Id(message, "fromPeerId"), id = Id(message, "transferId");
            Outgoing outgoing = owner ? RequireHost(request, peer).Sending : RequireGuest(request, peer).Sending;
            if (outgoing == null || outgoing.Sender == null || outgoing.Sender.Descriptor.Id != id)
                throw new InvalidDataException("地表发送确认不匹配。");
            if (type == "terrain_ready")
            {
                if (outgoing.PendingEnd != -1) throw new InvalidDataException("地表发送状态无效。");
                SendNextChunk(outgoing); return;
            }
            if (type == "terrain_chunk_ack")
            {
                if (outgoing.PendingEnd < 0 || Integer(message, "offset") != outgoing.PendingEnd) throw new InvalidDataException("地表分块确认无效。");
                outgoing.PendingEnd = -1;
                if (outgoing.Sender.Complete) Send(new { type = "terrain_end", requestId = request, targetPeerId = peer, transferId = id });
                else SendNextChunk(outgoing);
                return;
            }
            if (type != "terrain_complete" || !outgoing.Sender.Complete || outgoing.PendingEnd != -1)
                throw new InvalidDataException("地表传输尚未完成。");
            outgoing.Sender = null; BeginNextTransfer(outgoing);
        }
        private void ReceiveGuestDone(JObject message)
        {
            string request = Id(message, "requestId"), peer = Id(message, "fromPeerId");
            var current = RequireHost(request, peer);
            if (!current.BaselineSelected || current.GuestDone || current.Receiving != null || pendingWork != null) throw new InvalidDataException("客方地表传输状态无效。");
            current.GuestDone = true; pendingWork = ApplyGuestChanges;
        }
        private void ApplyGuestChanges()
        {
            var current = host ?? throw new InvalidOperationException("地表房主状态已失效。");
            var incoming = new TerrainPaintPatchSet(current.GuestChanges);
            var before = CaptureAgainst(current.Base); current.Base.RequireSameLayout(before);
            var preparation = TerrainPaintTransaction.PrepareHost(current.Base, before, incoming);
            if (preparation.Applied != 0) scene.Apply(before, preparation.ProposedHost);
            var actual = preparation.Applied != 0 ? CaptureAgainst(preparation.ProposedHost) : before;
            current.Offer = preparation.ConfirmHostActual(actual);
            if (preparation.Conflicts != 0 || incoming.Items.Sum(p => p.Count) != current.Offer.ConfirmedGuest.Items.Sum(p => p.Count))
                roundHasPending = true;
            if (current.Departed)
            {
                // Do not invent an acknowledgement for an offline editor.
                // Its last shared baseline is still needed if it reconnects.
                FinishDepartedPeer();
                return;
            }
            var items = new Queue<Item>();
            foreach (var patch in current.Offer.ConfirmedGuest.Items) items.Enqueue(new Item { Patch = patch, Kind = "paint_ack" });
            foreach (var patch in current.Offer.HostChanges.Items) items.Enqueue(new Item { Patch = patch, Kind = "paint_delta" });
            current.Sending = new Outgoing { Request = current.Request, Peer = current.Peer, Pending = items, Completion = 2 };
            BeginNextTransfer(current.Sending);
        }
        private void ReceiveFinish(JObject message)
        {
            string request = Id(message, "requestId"), peer = Id(message, "fromPeerId");
            var current = RequireGuest(request, peer);
            if (!current.Done || current.FinishReceived || current.Receiving != null || pendingWork != null)
                throw new InvalidDataException("地表完成状态无效。");
            current.FinishReceived = true; pendingWork = ApplyHostChanges;
        }
        private void ApplyHostChanges()
        {
            var current = guest ?? throw new InvalidOperationException("地表客方状态已失效。");
            var before = CaptureAgainst(current.Base); current.Base.RequireSameLayout(before);
            var preparation = TerrainPaintTransaction.PrepareGuest(current.Base, before, current.Sent,
                new TerrainPaintPatchSet(current.Confirmed), new TerrainPaintPatchSet(current.HostChanges));
            if (preparation.Applied != 0) scene.Apply(before, preparation.ProposedGuest);
            var actual = preparation.Applied != 0 ? CaptureAgainst(preparation.ProposedGuest) : before;
            current.Receipt = preparation.ConfirmGuestActual(actual);
            guestHasPending = preparation.Conflicts != 0 ||
                current.Sent.Items.Sum(p => p.Count) != current.Confirmed.Sum(p => p.Count) ||
                current.HostChanges.Sum(p => p.Count) != current.Receipt.Accepted.Items.Sum(p => p.Count);
            current.Sending = CreateOutgoing(current.Request, current.Peer, current.Receipt.Accepted, "paint_ack", 3);
            BeginNextTransfer(current.Sending);
            if (preparation.Conflicts != 0) status("地表存在 " + preparation.Conflicts + " 个冲突采样，本地修改已保留。");
        }
        private void ReceiveFinishAck(JObject message)
        {
            string request = Id(message, "requestId"), peer = Id(message, "fromPeerId");
            var current = RequireHost(request, peer);
            if (!current.FinishSent || current.Receiving != null || current.Offer == null) throw new InvalidDataException("客方地表确认状态无效。");
            var receipt = new TerrainPaintPatchSet(current.GuestReceipt);
            int offered = current.Offer.HostChanges.Items.Sum(p => p.Count), accepted = receipt.Items.Sum(p => p.Count);
            if (accepted > offered) throw new InvalidDataException("客方确认数量无效。");
            if (offered != accepted) roundHasPending = true;
            peerPrevious[peer] = current.Base;
            peerBaselines[peer] = current.Offer.ConfirmGuestReceipt(receipt);
            host = null; BeginNextPeer();
        }
        private static Outgoing CreateOutgoing(string request, string peer, TerrainPaintPatchSet patches, string kind, int completion)
        {
            var items = new Queue<Item>();
            foreach (var patch in patches.Items) items.Enqueue(new Item { Patch = patch, Kind = kind });
            return new Outgoing { Request = request, Peer = peer, Pending = items, Completion = completion };
        }
        private void BeginNextTransfer(Outgoing outgoing)
        {
            if (outgoing.Pending.Count == 0)
            {
                if (outgoing.Completion == 1)
                {
                    var current = RequireGuest(outgoing.Request, outgoing.Peer); current.Done = true; current.Sending = null;
                    Send(new { type = "terrain_done", requestId = outgoing.Request, targetPeerId = outgoing.Peer });
                }
                else if (outgoing.Completion == 2)
                {
                    var current = RequireHost(outgoing.Request, outgoing.Peer); current.FinishSent = true; current.Sending = null;
                    waitingSince = Stopwatch.GetTimestamp();
                    Send(new { type = "terrain_finish", requestId = outgoing.Request, targetPeerId = outgoing.Peer });
                }
                else if (outgoing.Completion == 3)
                {
                    var current = RequireGuest(outgoing.Request, outgoing.Peer);
                    if (current.Receipt == null) throw new InvalidOperationException("客方地表确认缺失。");
                    Send(new { type = "terrain_finish_ack", requestId = outgoing.Request, targetPeerId = outgoing.Peer });
                    guestPrevious = current.Base; guestBaseline = current.Receipt.Baseline; guest = null; CompletedRounds++;
                    LastRoundHasPending = guestHasPending; guestHasPending = false;
                }
                else throw new InvalidOperationException("地表传输结束阶段无效。");
                return;
            }
            var item = outgoing.Pending.Dequeue(); outgoing.Sender = new TerrainPaintTransferSender(item.Patch); outgoing.PendingEnd = -1;
            var d = outgoing.Sender.Descriptor;
            Send(new { type = "terrain_begin", requestId = outgoing.Request, targetPeerId = outgoing.Peer, transferId = d.Id,
                nodeX = d.NodeX, nodeY = d.NodeY, size = d.Size, sha256 = d.Sha256, transferVersion = d.Version, transferKind = item.Kind });
        }
        private void SendNextChunk(Outgoing outgoing)
        {
            int offset; byte[] bytes = outgoing.Sender.Next(out offset); outgoing.PendingEnd = checked(offset + bytes.Length);
            Send(new { type = "terrain_chunk", requestId = outgoing.Request, targetPeerId = outgoing.Peer,
                transferId = outgoing.Sender.Descriptor.Id, offset, data = Convert.ToBase64String(bytes) });
        }
        private HostState RequireHost(string request, string peer)
        { if (!owner || host == null || host.Request != request || host.Peer != peer) throw new InvalidDataException("地表房主请求不匹配。"); return host; }
        private GuestState RequireGuest(string request, string peer)
        { if (owner || guest == null || guest.Request != request || guest.Peer != peer) throw new InvalidDataException("地表客方请求不匹配。"); return guest; }
        private void Send(object value) { if (!send(value)) throw new IOException("房间发送队列不可用。"); }
        private void Abort(string message, string cancelled = null)
        {
            if (host != null) RetireHostRequest();
            if (host != null && host.Request != cancelled) { try { send(new { type = "terrain_cancel", requestId = host.Request, targetPeerId = host.Peer }); } catch { } }
            if (guest != null && guest.Request != cancelled) { try { send(new { type = "terrain_cancel", requestId = guest.Request, targetPeerId = guest.Peer }); } catch { } }
            remaining.Clear(); host = null; guest = null; waitingPeers = false; pendingWork = null;
            guestHasPending = false;
            if (!string.IsNullOrEmpty(message)) status(message);
        }
        private static bool Canonical(string value) => Guid.TryParseExact(value, "D", out var id) && id != Guid.Empty && id.ToString("D") == value;
        private static string Id(JObject message, string name)
        { string value = (string)message[name]; if (!Canonical(value)) throw new InvalidDataException("地表请求标识无效。"); return value; }
        private static int Integer(JObject message, string name) => (int?)message[name] ?? throw new InvalidDataException("地表数据字段缺失。");
    }
}
