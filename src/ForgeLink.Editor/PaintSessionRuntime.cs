using System;
using System.Collections.Generic;
using System.Diagnostics;
using ForgeLink.Protocol;
using Newtonsoft.Json.Linq;

namespace ForgeLink.Editor
{
    // Experimental runtime: recover a baseline from the local saved map,
    // then schedule host-initiated rounds. The outer editor session owns the
    // scene adapter and cache and must dispose this object on disconnect.
    internal sealed class PaintSessionRuntime : IDisposable
    {
        private readonly bool owner, automatic, height;
        private readonly string localPeer;
        private readonly IPaintSyncScene scene;
        private readonly SavedPaintBaselines saved;
        private readonly Func<object, bool> send;
        private readonly Action<string> status;
        private readonly PaintResumeState resume;
        private readonly TerrainSyncSchedule schedule = new TerrainSyncSchedule(Stopwatch.Frequency);
        private readonly Queue<JObject> pending = new Queue<JObject>();
        private readonly Dictionary<string, string> urgentGuests = new Dictionary<string, string>(StringComparer.Ordinal);
        private TerrainPaintSnapshot layout;
        private PaintSyncClient client;
        private bool requested, disposed;
        private long nextRetry, nextRefresh, nextFinalRound;
        private string lastError;
        private bool finalRequested, finalStarted, finalComplete, finalRequestSent, finalFailed, urgentOwner, urgentDeparture;
        private string finalRequestId;
        private int finalStartRound;
        public PaintSessionRuntime(bool owner, string localPeer, IPaintSyncScene scene, SavedPaintBaselines saved,
            Func<object, bool> send, Action<string> status, bool automatic = true, PaintResumeState resume = null, bool height = false)
        {
            this.owner = owner; this.localPeer = localPeer ?? throw new ArgumentNullException(nameof(localPeer));
            this.scene = scene ?? throw new ArgumentNullException(nameof(scene));
            this.saved = saved ?? throw new ArgumentNullException(nameof(saved));
            this.send = send ?? throw new ArgumentNullException(nameof(send));
            this.status = status ?? throw new ArgumentNullException(nameof(status));
            this.height = height;
            if (height)
            {
                // Both streams use the same request protocol, with distinct
                // baselines and acknowledgements. Never route by arrival order.
                this.send = value =>
                {
                    var message = JObject.FromObject(value);
                    message["height"] = true;
                    return send(message);
                };
                this.status = message => status(message.Replace("地表材质", "地形高度").Replace("地表", "地形高度"));
            }
            if (owner && resume != null) throw new ArgumentException("The room owner cannot use a guest resume state.");
            this.automatic = automatic; this.resume = resume;
        }
        public bool IsReady => client != null;
        public bool HasPending => client?.LastRoundHasPending == true;
        public bool Busy => !disposed && client != null && client.Busy;
        public int CompletedRounds => client?.CompletedRounds ?? 0;
        public PaintResumeState GuestResume() => owner ? null : client?.GuestResume() ?? resume;
        // This is independent of the close/leave final-sync request: a guest
        // can leave while the rest of the room continues editing.
        public void RequestDepartureSync() { if (!disposed && owner) urgentDeparture = true; }
        public bool DepartureSyncPending => !disposed && owner && (urgentDeparture || Busy);
        public void RequestFinalSync()
        {
            if (disposed) throw new InvalidOperationException("地表同步已关闭。");
            finalRequested = true; finalStarted = false; finalComplete = false; finalRequestSent = false; finalFailed = false;
            finalRequestId = null; urgentOwner = owner; nextFinalRound = 0;
        }
        public bool TryCompleteFinalSync()
        {
            if (!finalRequested || !finalComplete || disposed || client == null || client.Busy) return false;
            if (!client.HasUnsharedChanges()) return true;
            finalComplete = false; finalStarted = false; finalRequestSent = false; finalRequestId = null; urgentOwner = owner;
            nextFinalRound = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
            return false;
        }
        public void CancelFinalSync()
        {
            if (!owner && finalRequestSent && !finalStarted && finalRequestId != null)
                try { send(new { type = "terrain_flush_cancel", requestId = finalRequestId }); } catch { }
            finalRequested = false; finalStarted = false; finalComplete = false; finalRequestSent = false; finalFailed = false;
            finalRequestId = null; urgentOwner = false; nextFinalRound = 0;
        }
        public bool Handle(JObject message)
        {
            string type = (string)message?["type"];
            if (type == null || !type.StartsWith("terrain_", StringComparison.Ordinal)) return false;
            if (height != ((bool?)message["height"] == true)) return false;
            if (disposed) return true;
            if (type == "terrain_flush_request")
            {
                string request = (string)message["requestId"], peer = (string)message["fromPeerId"];
                if (!owner || !Canonical(request) || !Canonical(peer) || peer == localPeer || urgentGuests.Count >= 5 || urgentGuests.ContainsKey(request))
                    throw new InvalidOperationException("关闭前的地表同步请求无效。");
                urgentGuests.Add(request, peer); return true;
            }
            if (type == "terrain_flush_cancelled")
            {
                if (owner) urgentGuests.Remove((string)message["requestId"] ?? "");
                return true;
            }
            if (type == "terrain_flush_started")
            {
                if (!owner && finalRequested && finalRequestSent && !finalStarted && client != null &&
                    (string)message["requestId"] == finalRequestId)
                { finalStartRound = client.CompletedRounds; finalStarted = true; }
                return true;
            }
            if (type == "terrain_error" && finalRequested && !owner && (string)message["requestId"] == finalRequestId)
            { finalFailed = true; status("关闭前地表同步未能开始：" + ((string)message["code"] ?? "unknown")); return true; }
            if (client != null) return client.Handle(message);
            if (pending.Count >= 32) throw new InvalidOperationException("等待地表初始化的消息过多。");
            pending.Enqueue((JObject)message.DeepClone());
            return true;
        }
        public void Tick(bool suspendAutomatic = false, bool suspendStart = false)
        {
            if (disposed) return;
            long now = Stopwatch.GetTimestamp();
            if (client == null)
            {
                if (!requested)
                {
                    if (now < nextRetry || !scene.CanAccess()) return;
                    layout = scene.Capture();
                    if (layout.IsHeight != height) throw new InvalidOperationException("Terrain channel and grid do not match.");
                    if (!saved.Refresh(layout) && saved.Latest == null)
                    { Retry(saved.LastError ?? "已保存的地表数据暂时无法读取。"); return; }
                    requested = true;
                }
                if (saved.IsRefreshing) return;
                var baseline = saved.Latest;
                if (baseline == null) { requested = false; Retry(saved.LastError ?? "已保存的地表数据暂时无法读取。"); return; }
                layout.RequireSameLayout(baseline); layout = baseline;
                client = new PaintSyncClient(owner, localPeer, baseline, scene, send, status, saved.Find, resume);
                while (pending.Count != 0) client.Handle(pending.Dequeue());
                lastError = null; status("地表材质同步已就绪。");
            }
            if (owner && now >= nextRefresh)
            { nextRefresh = now + 5L * Stopwatch.Frequency; saved.Refresh(layout); }
            client.Tick();
            if (finalRequested && !owner && !finalComplete && !finalRequestSent && !finalFailed)
            {
                finalRequestId = Guid.NewGuid().ToString("D");
                if (!send(new { type = "terrain_flush_request", requestId = finalRequestId })) throw new InvalidOperationException("无法请求关闭前地表同步。");
                finalRequestSent = true;
            }
            if (finalRequested && finalStarted && !finalComplete && !client.Busy && client.CompletedRounds > finalStartRound)
            {
                if (!client.HasUnsharedChanges()) finalComplete = true;
                else
                {
                    finalStarted = false; finalRequestSent = false; finalRequestId = null; urgentOwner = owner;
                    // A round with unresolved changes must not be retried on
                    // every editor frame while a room is closing.
                    nextFinalRound = now + Stopwatch.Frequency;
                }
            }
            if (owner && !suspendStart && !client.Busy &&
                ((urgentOwner && now >= nextFinalRound) || urgentDeparture || urgentGuests.Count != 0))
            {
                foreach (var item in urgentGuests)
                    if (!send(new { type = "terrain_flush_started", requestId = item.Key, targetPeerId = item.Value }))
                        throw new InvalidOperationException("无法确认关闭前地表同步请求。");
                urgentGuests.Clear();
                if (urgentOwner) { finalStartRound = client.CompletedRounds; finalStarted = true; urgentOwner = false; }
                urgentDeparture = false;
                client.Start();
            }
            else if (!suspendStart && !suspendAutomatic && automatic && !finalRequested && schedule.Tick(owner, client.Busy, now)) client.Start();
        }
        public void Start()
        {
            if (disposed || client == null) throw new InvalidOperationException("地表同步尚未就绪。");
            client.Start();
        }
        private void Retry(string message)
        {
            nextRetry = Stopwatch.GetTimestamp() + 5L * Stopwatch.Frequency;
            if (message != lastError) { lastError = message; status("地表同步等待地图数据：" + message); }
        }
        public void Dispose()
        {
            if (disposed) return;
            disposed = true; client?.Close(); client = null; pending.Clear(); urgentGuests.Clear(); saved.Dispose();
        }
        private static bool Canonical(string value) => Guid.TryParseExact(value, "D", out var id) && id != Guid.Empty && id.ToString("D") == value;
    }
}
