using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Newtonsoft.Json.Linq;
using TaleWorlds.Engine;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using ForgeLink.Protocol;

namespace ForgeLink.Editor
{
    internal static class Session
    {
        private const string TagPrefix = "forgelink_";
        private sealed class Entry
        {
            public string Id;
            public string Prefab;
            public long Revision;
            public float[] Confirmed, Anchor, Sent;
            public string Pending;
            public string PendingKind;
            public bool Enqueued;
            public GameEntity Entity;
        }
        private sealed class Presence { public string Id; public string Mode; }
        private sealed class RoomMember { public string Id, Name; public bool IsOwner; }
        private sealed class InitialObject
        {
            public string Id, Prefab;
            public float[] Frame;
        }
        private sealed class InitialCandidate
        {
            public GameEntity Entity;
            public string Id, Prefab;
            public float[] Frame;
            public bool Tagged;
        }
        private sealed class SnapshotObject
        {
            public string Id, Prefab, LocalId;
            public float[] Frame, Before, Anchor;
            public string[] RequiredScripts, RequiredMeshes;
            public long Revision;
            public bool Existing, Deleted, Bound, Skipped, Conflict, PreserveLocal, PreserveMissing;
            public GameEntity Entity;
        }
        private sealed class UnavailableObject
        {
            public string Id, Prefab;
            public float[] Frame, Anchor;
            public long Revision;
            public bool Existing;
            public string[] RequiredScripts, RequiredMeshes;
        }
        private sealed class ResumeRecord
        {
            public string KeyHash, RoomScene, LocalScene, Module;
            public ulong HostId;
            public bool RecoveryPinned;
            public UIntPtr ScenePointer;
            public PaintResumeState Paint, Heights;
            public string NavigationHash;
            public MaterialResumeState Materials;
            public SkippedSceneEntity[] Filtered;
            public Dictionary<UIntPtr, string> Identities;
            public Dictionary<string, ResumeChange> Changes;
        }
        private sealed class ResumeChange
        {
            public string Id, Prefab;
            public float[] Before, Sent, After;
            public bool Created, Deleted, NeverSent;
            public UIntPtr Pointer;
        }
        private static readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>();
        private static readonly Dictionary<string, Presence> peers = new Dictionary<string, Presence>();
        // Store value-only transforms: retaining native GameEntity pointers
        // across editor frames would be unsafe after a local deletion.
        private static readonly Dictionary<string, MatrixFrame> remoteGizmoFrames = new Dictionary<string, MatrixFrame>();
        private static long nextGizmoScan, nextSlowGizmoLog;
        private static readonly List<RoomMember> members = new List<RoomMember>();
        private static readonly Dictionary<string, InitialObject> initialObjects = new Dictionary<string, InitialObject>();
        private static readonly Dictionary<string, string> skippedObjects = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, UnavailableObject> unavailableObjects = new Dictionary<string, UnavailableObject>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> conflictingObjects = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly HashSet<string> retiredRequests = new HashSet<string>(StringComparer.Ordinal);
        private static readonly HashSet<string> warnedMissingPrefabs = new HashSet<string>(StringComparer.Ordinal);
        private static readonly List<SkippedSceneEntity> filteredEntities = new List<SkippedSceneEntity>();
        private static HashSet<string> localManagedScripts;
        private static readonly Dictionary<string, bool> localMeshes = new Dictionary<string, bool>(StringComparer.Ordinal);
        private static readonly HashSet<UIntPtr> baseline = new HashSet<UIntPtr>();
        private static readonly Dictionary<UIntPtr, InitialCandidate> connectionObjects = new Dictionary<UIntPtr, InitialCandidate>();
        // Identities belong to the active editor session, never the scene's tags.
        private static readonly Dictionary<UIntPtr, string> objectIds = new Dictionary<UIntPtr, string>();
        private static readonly Dictionary<string, UIntPtr> objectPointers = new Dictionary<string, UIntPtr>(StringComparer.Ordinal);
        private static RoomConnection connection;
        private static PaintSessionRuntime paint, heights;
        private static NavigationSynchronizer navigation;
        private static bool navigationFailed, navigationAtRisk;
        private static string failedNavigationBasis;
        private static MaterialSynchronizer materialSync;
        private static bool materialFailed;
        private static bool materialLimitReported;
        private static readonly Queue<string> delayedMaterialBarriers = new Queue<string>();
        private static ResumeRecord resume, activeResume;
        private static string connectionKeyHash;
        private static ulong sessionHostId;
        private static bool sessionOwner;
        private static Scene scene;
        private static UIntPtr scenePointer;
        private static string roomScene, localSceneName, localMapModule;
        private static PlacementHistory placements;
        private static readonly HashSet<UIntPtr> unsupportedNew = new HashSet<UIntPtr>();
        internal static int UnsyncedPlacements => unsupportedNew.Count;
        private static bool ready, terrainExpected;
        private static bool membersConfirmed, guestJoined;
        private static float elapsed;
        private static string selectedId;
        private static string selectedMode = "move";
        private static string lastPresence;
        private static PeerAvatars avatars;
        private static string localPeerId;
        private static float cameraElapsed;
        private static float[] lastCamera;
        private static float cameraHeartbeat;
        private static bool cameraWarning;
        private static bool finalSyncRequested;
        private static bool freshlyOpenedDownload;
        private static bool recoveryReplayEnabled;
        private static string finalBarrierId;
        private static bool finalBarrierDone;
        private static long objectGeneration, finalBarrierGeneration;
        public static bool IsActive => System.Threading.Volatile.Read(ref connection) != null;
        public static bool IsReady => ready;
        internal static bool EmptyHostedRoom => ready && sessionOwner && membersConfirmed && guestJoined && members.Count == 1;
        internal static bool HasJoinedGuests => ready && sessionOwner && membersConfirmed && members.Count > 1;
        // Include peers still downloading or joining: their initial room
        // snapshot must see edits made while the host was alone.
        internal static bool HostAlone => ready && sessionOwner && membersConfirmed && members.Count == 1 && !SteamRelay.HasHostPeers;
        internal static bool EmptyRoomSafeToSave => EmptyHostedRoom && connection != null && !connection.Closed &&
            !SteamRelay.HasHostPeers && !connection.HasPendingMessages && !PaintBusy && !MaterialBusy;
        public static string MembersText
        {
            get
            {
                if (!IsActive) return "房间成员：0 / 6（未连接）";
                if (!ready || !membersConfirmed) return "房间成员：正在确认连接……";
                return "已连接协作者：" + members.Count(member => !member.IsOwner) + " / 5（不含房主）\n" + string.Join("\n", members.Select(member =>
                    member.Name + (member.IsOwner ? "（房主）" : "") + (member.Id == localPeerId ? "（我）" : "")));
            }
        }
        public static bool PaintBusy => paint?.Busy == true || heights?.Busy == true;
        internal static bool MaterialBusy => (materialSync != null && !materialSync.IncomingIdle) || navigation?.Busy == true;
        internal static bool NavigationReady => navigation?.Ready == true;
        internal static bool NavigationAvailable => navigation?.CanRequest == true;
        internal static bool NavigationEditing => navigation?.Editing == true;
        internal static string NavigationProgress => navigationFailed ? "导航网格：暂停同步，请保留本地地图" :
            navigation?.Progress ?? "导航网格：准备中";
        internal static void RequestNavigation()
        {
            try { navigation?.Acquire(); }
            catch (Exception ex) { DisableNavigation(ex); }
        }
        internal static void EndNavigation() => navigation?.Release();
        private static void DisableNavigation(Exception ex)
        {
            if (navigationFailed) return;
            navigationAtRisk = navigation?.LocalAtRisk == true;
            failedNavigationBasis = navigation?.ResumeHash;
            navigationFailed = true;
            navigation = null;
            connection?.Send(new { type = "nav_leave" });
            Log.FileOnly("Navigation synchronization suspended: " + ex.GetBaseException().Message);
            Log.Write("导航网格：暂停同步，请保留本地地图");
        }
        internal static string MaterialProgress => !IsActive ? "物件材质：未连接" : materialFailed ? "物件材质：暂不可用" :
            materialSync == null ? "物件材质：准备中" : materialSync.Progress;
        internal static bool DepartureSyncPending => paint?.DepartureSyncPending == true || heights?.DepartureSyncPending == true;
        internal static bool HasPendingIncoming => connection != null && (connection.HasPendingMessages || MaterialBusy);
        internal static void RequestDepartureSync()
        {
            if (!ready || !sessionOwner) return;
            elapsed = Math.Max(elapsed, 0.2f);
            // There is nobody to exchange a new terrain round with after the
            // last collaborator leaves. Finish any round already in flight.
            if (HasJoinedGuests) { paint?.RequestDepartureSync(); heights?.RequestDepartureSync(); }
        }
        internal static bool PaintReady => paint != null && paint.IsReady;
        internal static int PaintCompletedRounds => paint?.CompletedRounds ?? 0;
        internal static bool HeightReady => heights?.IsReady == true;
        internal static int HeightCompletedRounds => heights?.CompletedRounds ?? 0;
        internal static string TerrainProgress => !ready ? "地表材质和地形高度同步准备中。" :
            !terrainExpected ? "当前场景没有地形。" :
            (paint == null ? "地表材质：暂不可用" : !paint.IsReady ? "地表材质：准备中" :
                paint.HasPending ? "地表材质：有未同步的修改" : "地表材质：约每秒同步一次") + "\n" +
            (heights == null ? "地形高度：暂不可用" : !heights.IsReady ? "地形高度：准备中" :
                heights.HasPending ? "地形高度：有未同步的修改" : "地形高度：约每秒同步一次");
        public static Action<bool> OnStopped { get; set; }

        public static void Toggle()
        {
            if (connection != null) { Stop("Disconnected"); return; }
            var current = MBEditor._editorScene;
            if (current == null || current.Pointer == UIntPtr.Zero) { Log.Write("Open a scene first"); return; }
            var config = Config.Load();
            if (!string.Equals(current.GetName(), config.Scene, StringComparison.Ordinal))
            { Log.Write("The open scene name does not match room.json"); return; }
            Connect(config.Host, config.Port, config.Key);
        }

        public static void Connect(string address, int port, string key, string expectedRoomScene = null, string ownerToken = null)
        {
            if (connection != null) throw new InvalidOperationException("Disconnect first");
            var current = MBEditor._editorScene;
            if (current == null || current.Pointer == UIntPtr.Zero) throw new InvalidOperationException("Open a scene first");
            if (string.IsNullOrWhiteSpace(address) || port < 1 || port > 65535 || key == null || System.Text.Encoding.UTF8.GetByteCount(key) < 12 || System.Text.Encoding.UTF8.GetByteCount(key) > 256)
                throw new InvalidOperationException("Enter an address, port and password (12-256 UTF-8 bytes)");
            scene = current;
            scenePointer = current.Pointer;
            localSceneName = current.GetName(); localMapModule = null;
            try { if (ownerToken == null && AutoBackup.TryResolve(localSceneName, current.GetModulePath(), out var module, out _)) localMapModule = module; }
            catch (Exception ex) { Log.FileOnly("临时地图位置无法识别：" + ex.GetType().Name); }
            roomScene = expectedRoomScene ?? current.GetName();
            PrefabNames.StartSession();
            unsupportedNew.Clear();
            placements = new PlacementHistory(roomScene);
            connectionKeyHash = HashKey(key);
            sessionHostId = ownerToken == null ? SteamRelay.GuestHostId : 0;
            activeResume = resume != null && ownerToken == null && resume.ScenePointer == scenePointer &&
                resume.KeyHash == connectionKeyHash && resume.RoomScene == roomScene ? resume : null;
            members.Clear(); membersConfirmed = false; guestJoined = false;
            filteredEntities.Clear();
            if (activeResume?.Filtered != null) filteredEntities.AddRange(activeResume.Filtered);
            localManagedScripts = null; localMeshes.Clear();
            sessionOwner = ownerToken != null;
            avatars = new PeerAvatars(current);
            var original = new List<GameEntity>(); current.GetEntities(ref original);
            baseline.Clear(); connectionObjects.Clear(); objectIds.Clear(); objectPointers.Clear(); freshlyOpenedDownload = false;
            foreach (var entity in original.Where(Valid))
            {
                baseline.Add(entity.Pointer);
                if (!CanShare(entity)) continue;
                var ids = Tags(entity).ToArray();
                if (ids.Length > 1) { Log.FileOnly("已有物件含多个旧版协作标签，暂不识别该物件。"); continue; }
                string prefab = PrefabNames.Get(entity); var frame = ToArray(entity.GetGlobalFrame());
                string resumed = null;
                activeResume?.Identities?.TryGetValue(entity.Pointer, out resumed);
                string id = ids.Length == 1 ? ids[0] : resumed ?? ObjectIdentity.ForExisting(roomScene, prefab, frame);
                if (activeResume?.Changes != null && activeResume.Changes.TryGetValue(id, out var oldChange) && !oldChange.Created && oldChange.Before != null)
                    frame = oldChange.Before;
                connectionObjects.Add(entity.Pointer, new InitialCandidate { Entity = entity, Id = id, Prefab = prefab, Frame = frame, Tagged = ids.Length == 1 });
            }
            connection = new RoomConnection();
            connection.Start(address, port, key, roomScene, ownerToken, SteamRelay.LocalPersonaName());
            Log.Write("Connecting to room...");
        }

        // Called only after this client requested a new, uniquely named
        // download to be opened by the editor; reconnects never use this path.
        public static void ConnectDownloaded(string address, int port, string key, string expectedRoomScene)
        {
            Connect(address, port, key, expectedRoomScene);
            freshlyOpenedDownload = true;
        }
        public static void SetDownloadedSkips(SkippedSceneEntity[] skipped)
        {
            if (connection == null || ready || sessionOwner) throw new InvalidOperationException("无法设置下载地图资源状态。");
            if (skipped != null && (skipped.Length > 100000 || skipped.Any(value => value == null || string.IsNullOrWhiteSpace(value.Prefab) ||
                value.Prefab.Length > 256 || (value.Id == null && value.Position == null) ||
                (value.Id != null && !Guid.TryParseExact(value.Id, "D", out _)) ||
                (value.Position != null && (value.Position.Length != 3 ||
                    value.Position.Any(x => float.IsNaN(x) || float.IsInfinity(x) || Math.Abs(x) > 1000000))))))
                throw new InvalidOperationException("下载地图的缺失物件记录无效。");
            filteredEntities.Clear();
            if (skipped != null) filteredEntities.AddRange(skipped);
        }

        public static void Stop(string reason) => StopCore(reason, false);
        internal static void TransportLost(string reason) => StopCore(reason, true);
        private static void StopCore(string reason, bool transportLost, bool confirmedGuestExit = false)
        {
            if (connection == null) return;
            DepartureCheckpoint.Reset();
            bool fullySynced = confirmedGuestExit && !transportLost && !sessionOwner && ready &&
                finalSyncRequested && finalBarrierDone && !connection.Closed && finalBarrierGeneration == objectGeneration;
            if (!fullySynced && !sessionOwner && ready && finalSyncRequested && finalBarrierDone && !connection.Closed)
                try { fullySynced = TryCompleteFinalSync(); } catch { }
            ResetFinalSync(false);
            var activeScene = MBEditor._editorScene;
            bool sceneStillOpen = activeScene != null && activeScene.Pointer != UIntPtr.Zero && activeScene.Pointer == scenePointer;
            var paintResume = sceneStillOpen && !sessionOwner ? paint?.GuestResume() : null;
            var heightResume = sceneStillOpen && !sessionOwner ? heights?.GuestResume() : null;
            var materialResume = sceneStillOpen && !sessionOwner ? materialSync?.ExportResume() : null;
            Dictionary<string, ResumeChange> changes = null;
            bool recoveryPinned = false;
            if (sceneStillOpen && !sessionOwner && ready)
                try { changes = CapturePendingChanges(); }
                catch (Exception ex) { Log.FileOnly("断线物件记录失败，临时地图仍会保留：" + ex.Message); }
            if (!sessionOwner && ready)
            {
                if ((!fullySynced || unsupportedNew.Count != 0) && sceneStillOpen)
                    recoveryPinned = GuestRecovery.Request(localMapModule, localSceneName, scenePointer, roomScene, sessionHostId,
                        changes?.Values.Select(change => new RecoveryOperation { Id = change.Id, Prefab = change.Prefab,
                            Before = change.Before, Sent = change.Sent, After = change.After, Created = change.Created,
                            Deleted = change.Deleted, NeverSent = change.NeverSent }).ToList());
                else TemporaryMaps.MarkFinished(localMapModule, localSceneName);
            }
            // A failed handshake has no new object identities or edits to
            // export. Preserve the original checkpoint across retries.
            if (sceneStillOpen && !sessionOwner && ready)
            {
                resume = new ResumeRecord { ScenePointer = scenePointer, KeyHash = connectionKeyHash, RoomScene = roomScene,
                    LocalScene = localSceneName, Module = localMapModule, HostId = sessionHostId,
                    RecoveryPinned = recoveryPinned,
                    Paint = paintResume ?? activeResume?.Paint, Heights = heightResume ?? activeResume?.Heights,
                    NavigationHash = navigation?.ResumeHash ?? failedNavigationBasis ?? activeResume?.NavigationHash,
                    Materials = materialResume ?? activeResume?.Materials, Filtered = filteredEntities.ToArray(),
                    Identities = new Dictionary<UIntPtr, string>(objectIds), Changes = changes ?? activeResume?.Changes };
            }
            else if (!sceneStillOpen && resume != null && resume.ScenePointer == scenePointer) resume = null;
            bool canRetry = transportLost && !sessionOwner && sceneStillOpen &&
                (ready ? recoveryPinned && changes != null : activeResume != null && activeResume.RecoveryPinned);
            paint?.Dispose(); paint = null;
            heights?.Dispose(); heights = null;
            navigation = null; navigationFailed = navigationAtRisk = false; failedNavigationBasis = null;
            materialSync = null; materialFailed = false; materialLimitReported = false; delayedMaterialBarriers.Clear();
            connection.Dispose(); connection = null;
            placements?.Dispose(); placements = null;
            unsupportedNew.Clear();
            avatars?.Clear(sceneStillOpen); avatars = null; localPeerId = null;
            cameraElapsed = 0; cameraHeartbeat = 0; lastCamera = null; cameraWarning = false;
            entries.Clear(); peers.Clear(); members.Clear(); membersConfirmed = false; guestJoined = false; initialObjects.Clear(); skippedObjects.Clear(); unavailableObjects.Clear();
            remoteGizmoFrames.Clear(); nextGizmoScan = nextSlowGizmoLog = 0;
            sparePoll = null;
            conflictingObjects.Clear(); retiredRequests.Clear(); warnedMissingPrefabs.Clear();
            filteredEntities.Clear(); localManagedScripts = null; localMeshes.Clear();
            baseline.Clear(); connectionObjects.Clear(); objectIds.Clear(); objectPointers.Clear(); freshlyOpenedDownload = false;
            scene = null; scenePointer = UIntPtr.Zero; roomScene = null; localSceneName = null; localMapModule = null;
            ready = false; terrainExpected = false; selectedId = null; lastPresence = null; elapsed = 0;
            activeResume = null; connectionKeyHash = null; sessionOwner = false; sessionHostId = 0; recoveryReplayEnabled = false;
            GuestRecoveryReplay.Reset();
            objectGeneration = 0;
            OnStopped?.Invoke(canRetry);
            Log.Write(reason);
        }
        public static void Fail(string reason)
        {
            if (connection == null) Log.Write(reason);
            else Stop(reason);
        }
        public static bool CanResume(string key)
        {
            var active = MBEditor._editorScene;
            return connection == null && resume != null && active != null && active.Pointer != UIntPtr.Zero &&
                active.Pointer == resume.ScenePointer && active.GetName() == resume.LocalScene && resume.KeyHash == HashKey(key);
        }
        public static string ResumeScene => resume?.RoomScene;
        public static void PrepareResume(ulong hostId)
        {
            if (resume == null || hostId == 0 || (resume.HostId != 0 && resume.HostId != hostId))
                throw new InvalidOperationException("房主身份与恢复记录不一致，请重新下载地图。");
        }
        public static void RequestFinalSync()
        {
            if (connection == null) throw new InvalidOperationException("房间连接已断开。");
            CancelFinalSync();
            finalSyncRequested = true;
            paint?.RequestFinalSync();
            heights?.RequestFinalSync();
            navigation?.RequestFinalSync();
            materialSync?.BeginFinal();
        }
        public static bool TryCompleteFinalSync()
        {
            if (!finalSyncRequested || connection == null || !ready || scene == null || connection.HasPendingMessages) return false;
            if (navigationAtRisk || navigation?.Settled == false) return false;
            // Local edits remain in the host scene. With no remote peer, do
            // not require a terrain round or a full material scan to close.
            if (HostAlone) return !PaintBusy && !MaterialBusy;
            if (paint != null) { if (!paint.TryCompleteFinalSync()) return false; }
            else if (scene.ContainsTerrain) return false;
            if (heights != null) { if (!heights.TryCompleteFinalSync()) return false; }
            else if (scene.ContainsTerrain) return false;
            var all = new List<GameEntity>(); scene.GetEntities(ref all); var live = Scan(all);
            if (materialFailed || (materialSync != null && !materialSync.IsSettled(all))) return false;
            foreach (var item in entries.Values)
            {
                if (item.Pending != null || !live.TryGetValue(item.Id, out var entity) ||
                    !MatchesFrame(item.Confirmed, entity.GetGlobalFrame())) return false;
            }
            foreach (var item in initialObjects.Values)
            {
                if (!live.TryGetValue(item.Id, out var entity) ||
                    !MatchesFrame(item.Frame, entity.GetGlobalFrame())) return false;
            }
            foreach (var entity in all.Where(Valid))
                if (!baseline.Contains(entity.Pointer) && !objectIds.ContainsKey(entity.Pointer) && CanShare(entity)) return false;
            if (finalBarrierId == null)
            {
                finalBarrierId = Guid.NewGuid().ToString("D"); finalBarrierGeneration = objectGeneration; finalBarrierDone = false;
                Send(new { type = "sync_barrier", requestId = finalBarrierId });
                return false;
            }
            if (!finalBarrierDone) return false;
            if (finalBarrierGeneration != objectGeneration)
            { finalBarrierId = null; finalBarrierDone = false; return false; }
            return true;
        }
        // The last scene scan may take long enough for more packets to arrive.
        // Drain those on the next editor tick. Once a guest is confirmed, stop
        // in this same call without a second scan that could race a new packet.
        // The host remains active until the native save has been requested.
        internal static bool TryCompleteRoomDisconnect()
        {
            if (!TryCompleteFinalSync()) return false;
            if (sessionOwner) return true;
            if (connection == null || connection.Closed || connection.HasPendingMessages) return false;
            StopCore("已断开连接", false, true);
            return true;
        }
        public static void CancelFinalSync() => ResetFinalSync(true);
        private static void ResetFinalSync(bool resumeNavigation)
        {
            if (finalBarrierId != null && !finalBarrierDone && connection != null)
                try { connection.Send(new { type = "sync_barrier_cancel", requestId = finalBarrierId }); } catch { }
            finalBarrierId = null; finalBarrierDone = false;
            finalSyncRequested = false;
            paint?.CancelFinalSync();
            heights?.CancelFinalSync();
            if (resumeNavigation)
                try { navigation?.CancelFinalSync(); } catch (Exception ex) { DisableNavigation(ex); }
            materialSync?.CancelFinal();
        }
        private static string HashKey(string key)
        {
            if (key == null) return null;
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(key)));
        }

        public static void ShareSelected()
        {
            if (!ready) { Log.Write("Connect to a room before sharing"); return; }
            var selected = Selection();
            if (selected.Count != 1) { Log.Write("Select exactly one prefab to share"); return; }
            var entity = selected[0];
            objectIds.TryGetValue(entity.Pointer, out var identity);
            if (identity != null && initialObjects.TryGetValue(identity, out var initial)) { Adopt(initial, entity); return; }
            if (identity != null) { Log.Write("This object already has a ForgeTools identity"); return; }
            if (baseline.Contains(entity.Pointer)) { Log.Write("This existing object cannot be identified uniquely for synchronization."); return; }
            if (!CanShare(entity)) { Log.Write("Selected object has no supported prefab name or is not an editable root prefab"); return; }
            Share(entity);
        }

        private static bool EditableRoot(GameEntity entity)
        {
            if (!Valid(entity) || (entity.Parent != null && entity.Parent.Pointer != UIntPtr.Zero) ||
                (entity.EntityFlags & (EntityFlags.DontSaveToScene | EntityFlags.NonModifiableFromEditor | EntityFlags.IsHelper)) != 0) return false;
            return true;
        }
        private static bool CanShare(GameEntity entity)
        {
            return EditableRoot(entity) && ManagedScriptCatalogWire.ValidPrefabName(PrefabNames.Get(entity));
        }
        private static bool CanShareNew(GameEntity entity)
        {
            if (!EditableRoot(entity)) return false;
            if (ManagedScriptCatalogWire.ValidPrefabName(PrefabNames.Get(entity))) return true;
            string raw = entity.GetPrefabName();
            if (!string.IsNullOrEmpty(raw) && unsupportedNew.Add(entity.Pointer))
            {
                placements.Write("unresolved", Guid.NewGuid().ToString("D"), raw, ToArray(entity.GetGlobalFrame()));
                if (unsupportedNew.Count == 1) Log.Write("新增物件名称无法识别，尚未同步。请保留本机地图并检查双方资源。");
            }
            return false;
        }

        private static void Share(GameEntity entity)
        {
            var prefab = PrefabNames.Get(entity);
            var id = Guid.NewGuid().ToString("D");
            var request = Guid.NewGuid().ToString("D");
            var frame = ToArray(entity.GetGlobalFrame());
            placements.Write("local", id, prefab, frame);
            var requiredScripts = ManagedScriptCatalog.Requirements(entity);
            var requiredMeshes = PrefabMeshCatalog.Requirements(entity);
            AssignIdentity(id, entity);
            var entry = new Entry { Id = id, Prefab = prefab, Entity = entity, Confirmed = frame, Sent = frame, Pending = request, PendingKind = "create" };
            entries.Add(id, entry);
            materialSync?.MarkLocalNew(entity);
            Send(new { type = "create", id, requestId = request, prefab, frame, requiredScripts, requiredMeshes });
            entry.Enqueued = true;
            Log.Write("Sharing " + prefab + "; waiting for room confirmation");
        }

        private static void Adopt(InitialObject initial, GameEntity entity)
        {
            if (initial == null || entries.ContainsKey(initial.Id)) throw new InvalidOperationException("Existing object is already shared.");
            if (entity != null && (!Valid(entity) || !string.Equals(PrefabNames.Get(entity), initial.Prefab, StringComparison.Ordinal)))
                throw new InvalidOperationException("The existing object no longer matches its original prefab.");
            var frame = entity == null ? initial.Frame : ToArray(entity.GetGlobalFrame());
            var requiredScripts = entity == null ? Array.Empty<string>() : ManagedScriptCatalog.Requirements(entity);
            var requiredMeshes = entity == null ? Array.Empty<string>() : PrefabMeshCatalog.Requirements(entity);
            var request = Guid.NewGuid().ToString("D");
            entries.Add(initial.Id, new Entry { Id = initial.Id, Prefab = initial.Prefab, Entity = entity,
                Confirmed = frame, Anchor = initial.Frame, Sent = frame, Pending = request, PendingKind = "adopt" });
            initialObjects.Remove(initial.Id);
            Send(new { type = "adopt", id = initial.Id, requestId = request, prefab = initial.Prefab, frame, anchorFrame = initial.Frame, requiredScripts, requiredMeshes });
        }

        private static void InitializeExisting()
        {
            var timer = Stopwatch.StartNew();
            initialObjects.Clear();
            var all = new List<GameEntity>(); scene.GetEntities(ref all);
            var liveByPointer = all.Where(Valid).ToDictionary(entity => entity.Pointer);
            var candidates = new List<InitialCandidate>();
            foreach (var pair in connectionObjects)
            {
                var original = pair.Value;
                liveByPointer.TryGetValue(pair.Key, out var entity);
                if (entity != null)
                {
                    var tags = Tags(entity).ToArray();
                    if (!CanShare(entity) || PrefabNames.Get(entity) != original.Prefab ||
                        tags.Length != (original.Tagged ? 1 : 0) || (original.Tagged && tags[0] != original.Id))
                        throw new InvalidOperationException("An existing object changed identity while the room was connecting.");
                }
                candidates.Add(new InitialCandidate { Entity = entity, Id = original.Id, Prefab = original.Prefab, Frame = original.Frame, Tagged = original.Tagged });
            }
            int ambiguous = 0;
            foreach (var group in candidates.GroupBy(item => item.Id, StringComparer.Ordinal))
            {
                if (group.Count() > 1)
                {
                    if (group.Any(item => item.Tagged)) throw new InvalidOperationException("Existing objects have duplicate ForgeTools identities.");
                    ambiguous += group.Count(); continue;
                }
                var item = group.First();
                initialObjects.Add(item.Id, new InitialObject { Id = item.Id, Prefab = item.Prefab, Frame = item.Frame });
                if (item.Entity != null) AssignIdentity(item.Id, item.Entity);
            }
            if (activeResume?.Changes != null)
                foreach (var change in activeResume.Changes.Values.Where(value => !value.Created && value.Deleted && value.Before != null))
                    if (!initialObjects.ContainsKey(change.Id))
                        initialObjects.Add(change.Id, new InitialObject { Id = change.Id, Prefab = change.Prefab, Frame = change.Before });
            // Remove only tags produced by older ForgeLink versions. Other
            // scene tags are not touched; the user saves the scene normally.
            foreach (var entity in all.Where(Valid))
            {
                foreach (var legacyId in Tags(entity).ToArray()) entity.RemoveTag(TagPrefix + legacyId);
            }
            if (ambiguous != 0) Log.FileOnly("有 " + ambiguous + " 个原有物件的预制件和位置完全相同，无法安全区分，已暂不自动同步。");
            Log.FileOnly("Existing object identities: " + initialObjects.Count + "; ambiguous=" + ambiguous + "; elapsed=" + timer.ElapsedMilliseconds + "ms");
        }

        private static GameEntity ResolveExisting(string id, string prefab, float[] anchor, Dictionary<string, GameEntity> live, out string localId)
        {
            localId = null;
            if (live.TryGetValue(id, out var found))
            {
                if (!string.Equals(PrefabNames.Get(found), prefab, StringComparison.Ordinal))
                    throw new InvalidOperationException("A shared object identity belongs to a different prefab.");
                localId = id;
                return found;
            }
            var candidates = initialObjects.Values.Where(item => item.Prefab == prefab && Equal(item.Frame, anchor) && live.ContainsKey(item.Id)).ToArray();
            if (candidates.Length > 1) throw new InvalidOperationException("More than one existing object matches the shared anchor.");
            if (candidates.Length == 0) return null;
            localId = candidates[0].Id;
            return live[localId];
        }

        private static void BindExisting(string id, string localId, GameEntity entity, Dictionary<string, GameEntity> live)
        {
            if (localId == id) return;
            if (localId == null || !initialObjects.TryGetValue(localId, out var initial) || !live.ContainsKey(localId))
                throw new InvalidOperationException("The original object identity is no longer available.");
            if (initialObjects.ContainsKey(id)) throw new InvalidOperationException("The shared object identity is already in use.");
            ReassignIdentity(localId, id, entity);
            live.Remove(initial.Id); live.Add(id, entity); initialObjects.Remove(initial.Id);
            initial.Id = id; initialObjects.Add(id, initial);
        }

        private static void SetFrame(GameEntity entity, float[] frame)
        {
            var target = ToFrame(frame);
            entity.SetGlobalFrame(in target, true);
            entity.UpdateTriadFrameForEditor();
            entity.UpdateTriadFrameForEditorForAllChildren();
            // Draw the new transform immediately without another scene scan.
            if (objectIds.TryGetValue(entity.Pointer, out var id) && remoteGizmoFrames.ContainsKey(id))
                remoteGizmoFrames[id] = target;
        }

        public static void Tick(float dt)
        {
            if (connection == null) return;
            var current = MBEditor._editorScene;
            if (current == null || current.Pointer == UIntPtr.Zero || current.Pointer != scenePointer)
            { Stop("Scene changed; session closed"); return; }
            int count = 0;
            JObject message;
            while (connection != null && count++ < 100 && connection.TryRead(out message)) Handle(message);
            if (connection != null && connection.Closed && !connection.HasPendingMessages) { TransportLost(SteamRelay.LastDisconnect ?? ("Connection closed: " + (connection.Failure ?? "disconnected"))); return; }
            if (connection != null && connection.Closed) return; // Drain the remaining batch next tick.
            if (connection == null || !ready) return;
            bool hostAlone = HostAlone;
            // Finish queued writes even when the last collaborator has left.
            TickTerrain(paint, false, hostAlone);
            TickTerrain(heights, true, hostAlone);
            try { navigation?.Tick(); }
            catch (Exception ex) { DisableNavigation(ex); }
            if (!hostAlone)
            {
                cameraElapsed += Math.Max(0, dt);
                cameraHeartbeat += Math.Max(0, dt);
                if (cameraElapsed >= 0.2f) { cameraElapsed = 0; SendCamera(); }
            }
            else { cameraElapsed = 0; cameraHeartbeat = 0; lastCamera = null; lastPresence = null; }
            try { avatars?.RefreshVisibility(); }
            catch (Exception ex) { if (!cameraWarning) { cameraWarning = true; Log.Write("人物物件显示失败：" + ex.Message); } }
            if (Input.IsKeyPressed(InputKey.T)) selectedMode = "move";
            if (Input.IsKeyPressed(InputKey.R)) selectedMode = "rotate";
            if (Input.IsKeyPressed(InputKey.Y)) selectedMode = "scale";
            elapsed += Math.Max(0, dt);
            if (elapsed >= 0.2f)
            {
                elapsed = 0;
                PollScene(hostAlone);
                if (connection == null) return;
                try { GuestRecoveryReplay.Tick(); }
                catch (Exception ex) { GuestRecoveryReplay.Reset(); Log.FileOnly("恢复任务暂停，临时地图继续保留：" + ex.Message); }
            }
            DrawRemoteGizmos();
        }

        // Reuse capacity only. Release every native wrapper even on errors, and
        // leave the buffers unavailable to any nested editor callback.
        private sealed class PollBuffers
        {
            internal List<GameEntity> All = new List<GameEntity>();
            internal readonly Dictionary<string, GameEntity> Live = new Dictionary<string, GameEntity>();
        }
        private static PollBuffers sparePoll;
        private static void PollScene(bool hostAlone)
        {
            var buffers = sparePoll ?? new PollBuffers();
            sparePoll = null;
            try
            {
                scene.GetEntities(ref buffers.All);
                if (!hostAlone)
                {
                    Scan(buffers.All, buffers.Live);
                    PollLocal(buffers.All, buffers.Live);
                    if (connection == null) return;
                    SendPresence(buffers.All);
                    if (peers.Count != 0) SampleRemoteGizmos(buffers.Live);
                }
                else materialSync?.Prioritize(EditorSelection.Capture(buffers.All));
                if (materialSync != null)
                    try { materialSync.Tick(buffers.All, !hostAlone); }
                    catch (Exception ex) { DisableMaterials("物件材质同步暂不可用：" + ex.Message); }
                if (!materialFailed && (materialSync == null || materialSync.IncomingIdle))
                    while (delayedMaterialBarriers.Count != 0) Send(new { type = "sync_barrier_ack", requestId = delayedMaterialBarriers.Dequeue() });
            }
            finally
            {
                buffers.All?.Clear();
                buffers.Live.Clear();
                if (connection != null && buffers.All != null) sparePoll = buffers;
            }
        }

        private static void Handle(JObject m)
        {
            var type = (string)m["type"];
            if (type == "error")
            {
                string code = (string)m["code"];
                string rejectedRequest = (string)m["requestId"];
                bool conflictError = code == "revision_conflict" || code == "not_found" || code == "already_exists";
                if (conflictError && rejectedRequest != null && retiredRequests.Remove(rejectedRequest)) return;
                if (ready && conflictError && rejectedRequest != null)
                {
                    var pendingEntry = entries.Values.FirstOrDefault(value => value.Pending == rejectedRequest);
                    if (pendingEntry != null)
                    {
                        PauseConflict(pendingEntry.Id, pendingEntry.Prefab, pendingEntry.Id, pendingEntry.Pending);
                        retiredRequests.Remove(rejectedRequest);
                        objectGeneration++; return;
                    }
                }
                Stop(code == "room_full" ? "房间已满：最多同时 6 人（包含房主）。" :
                    code == "handshake_rejected" ? "连接被拒绝，请检查游戏和模组版本、场景名及密码。" :
                    "Room rejected operation: " + code + ". Local edits were not discarded.");
                return;
            }
            if (type == "snapshot") { ApplySnapshot(m); return; }
            if (!ready) { Stop("Unexpected room message before snapshot"); return; }
            if (type == "roster") { ApplyRoster(m); return; }
            if (type != null && type.StartsWith("nav_", StringComparison.Ordinal))
            {
                try { navigation?.Handle(m); }
                catch (Exception ex) { DisableNavigation(ex); }
                return;
            }
            if (type == "material_rejected")
            {
                materialSync?.Reject((string)m["requestId"]);
                if ((string)m["code"] == "material_limit" && !materialLimitReported)
                {
                    materialLimitReported = true;
                    Log.Write("房间材质记录已满，后续更换暂不同步；房主保存后可重新创建房间。");
                }
                return;
            }
            if (type == "material_change")
            {
                try { materialSync?.Receive(m); }
                catch (Exception ex) { DisableMaterials("物件材质同步暂不可用：" + ex.Message); }
                return;
            }
            if (type != null && type.StartsWith("terrain_", StringComparison.Ordinal))
            {
                bool height = (bool?)m["height"] == true;
                var channel = height ? heights : paint;
                try
                {
                    if (channel != null) channel.Handle(m);
                    else CancelPaintRequest(m);
                }
                catch (Exception ex) { DisableTerrain(height, ex); CancelPaintRequest(m); }
                return;
            }
            if (type == "camera") { SetCamera(m); return; }
            if (type == "camera_remove") { var peerId = (string)m["peerId"]; if (peerId != null && peerId != localPeerId) avatars?.Remove(peerId); return; }
            if (type == "presence") { SetPresence(m); return; }
            if (type == "sync_barrier")
            {
                string barrier = (string)m["requestId"], sender = (string)m["fromPeerId"];
                if (!Guid.TryParseExact(barrier, "D", out _) || !Guid.TryParseExact(sender, "D", out _))
                    throw new InvalidOperationException("Invalid final synchronization barrier.");
                if (materialFailed || (materialSync != null && !materialSync.IncomingIdle)) delayedMaterialBarriers.Enqueue(barrier);
                else Send(new { type = "sync_barrier_ack", requestId = barrier });
                return;
            }
            if (type == "sync_barrier_done")
            {
                if (finalSyncRequested && (string)m["requestId"] == finalBarrierId) finalBarrierDone = true;
                return;
            }
            if (type != "change") { Stop("Unexpected room message"); return; }
            var operation = (string)m["operation"];
            var id = (string)m["id"];
            var request = (string)m["requestId"];
            if (id == null || request == null || (operation != "create" && operation != "adopt" && operation != "update" && operation != "delete"))
            { Stop("Malformed change"); return; }
            if (skippedObjects.TryGetValue(id, out var skippedPrefab))
            {
                retiredRequests.Remove(request);
                if (operation == "delete")
                {
                    unavailableObjects.Remove(id);
                    if (!conflictingObjects.ContainsKey(id)) skippedObjects.Remove(id);
                }
                else if ((string)m["entity"]?["prefab"] != skippedPrefab)
                    throw new InvalidOperationException("已暂停同步的物件身份发生变化，已停止以保护地图。");
                else if (!conflictingObjects.ContainsKey(id) && sessionOwner)
                {
                    var skippedData = m["entity"] as JObject ?? throw new InvalidOperationException("未同步物件数据无效。");
                    var skippedFrame = ReadFrame(skippedData);
                    var anchorToken = skippedData["anchorFrame"];
                    var skippedAnchor = anchorToken == null || anchorToken.Type == JTokenType.Null ? null : ReadFrame(skippedData, "anchorFrame");
                    long skippedRevision = (long?)skippedData["revision"] ?? 0;
                    if (skippedRevision <= 0) throw new InvalidOperationException("未同步物件版本无效。");
                    RememberUnavailable(id, skippedPrefab, (bool?)skippedData["existing"] ?? false, skippedFrame, skippedAnchor,
                        skippedRevision, ReadRequiredScripts(skippedData), ReadRequiredNames(skippedData, "requiredMeshes"));
                }
                objectGeneration++; return;
            }
            entries.TryGetValue(id, out var entry);
            bool own = entry != null && entry.Pending == request;
            if (entry != null && !own)
            {
                var live = Scan();
                if (!live.TryGetValue(id, out var current))
                {
                    PauseConflict(id, entry.Prefab, id, entry.Pending);
                    objectGeneration++; return;
                }
                entry.Entity = current;
            }
            if (entry != null && !own && (entry.Pending != null || HasLocalChanges(entry)))
            {
                PauseConflict(id, entry.Prefab, id, entry.Pending);
                objectGeneration++; return;
            }
            if (operation == "delete")
            {
                placements.Write("delete", id, entry?.Prefab, null);
                if (entry != null && !own && Valid(entry.Entity)) entry.Entity.Remove(0);
                UnassignIdentity(id);
                entries.Remove(id); initialObjects.Remove(id); objectGeneration++;
                return;
            }
            var data = m["entity"] as JObject;
            if (data == null) { Stop("Malformed entity change"); return; }
            var frame = ReadFrame(data);
            var prefab = (string)data["prefab"];
            var version = (long?)data["revision"] ?? 0;
            if (version <= 0 || string.IsNullOrWhiteSpace(prefab)) { Stop("Invalid entity data"); return; }
            if (operation == "create") placements.Write(own ? "acknowledged" : "received", id, prefab, frame);
            else if (operation == "update") placements.Write("update", id, prefab, frame);
            var requiredScripts = ReadRequiredScripts(data);
            var requiredMeshes = ReadRequiredNames(data, "requiredMeshes");
            if (entry == null)
            {
                GameEntity entity;
                if (operation == "adopt")
                {
                    var anchor = ReadFrame(data, "anchorFrame"); var live = Scan();
                    entity = ResolveExisting(id, prefab, anchor, live, out var localId);
                    if (!Valid(entity))
                    {
                        if (SkipUnavailable(id, prefab, anchor, requiredScripts, requiredMeshes))
                        {
                            RememberUnavailable(id, prefab, true, frame, anchor, version, requiredScripts, requiredMeshes);
                            objectGeneration++; return;
                        }
                        PauseConflict(id, prefab, localId, null); objectGeneration++; return;
                    }
                    if (!HasRequiredScripts(requiredScripts) || !HasRequiredMeshes(requiredMeshes))
                    { PauseConflict(id, prefab, localId, null); objectGeneration++; return; }
                    var local = ToArray(entity.GetGlobalFrame());
                    if (!Equal(local, anchor) && !Equal(local, frame))
                    { PauseConflict(id, prefab, localId, null); objectGeneration++; return; }
                    BindExisting(id, localId, entity, live);
                    if (!Equal(local, frame)) SetFrame(entity, frame);
                    initialObjects.Remove(id);
                }
                else if (operation == "create")
                {
                    if (Scan().ContainsKey(id)) { Stop("A newly shared object identity already exists locally."); return; }
                    if (SkipUnavailable(id, prefab, null, requiredScripts, requiredMeshes))
                    {
                        RememberUnavailable(id, prefab, false, frame, null, version, requiredScripts, requiredMeshes);
                        objectGeneration++; return;
                    }
                    entity = Instantiate(id, prefab, frame);
                    materialSync?.MarkRemoteFresh(entity);
                }
                else { Stop("Update for unknown shared entity"); return; }
                entry = new Entry { Id = id, Prefab = prefab, Entity = entity };
                entries.Add(id, entry);
            }
            else if (!own)
            {
                if (!Valid(entry.Entity)) { Stop("Shared entity missing locally"); return; }
                if (!Equal(entry.Confirmed, frame)) SetFrame(entry.Entity, frame);
            }
            entry.Confirmed = frame; entry.Revision = version;
            if (own) { entry.Pending = null; entry.PendingKind = null; entry.Sent = null; entry.Anchor = null; }
            objectGeneration++;
        }

        private static void ApplySnapshot(JObject snapshot)
        {
            if (ready) { Stop("Unexpected second snapshot; reconnect to reconcile safely"); return; }
            if ((int?)snapshot["protocol"] != VersionInfo.Protocol || (string)snapshot["modVersion"] != VersionInfo.ModVersion ||
                (string)snapshot["gameVersion"] != VersionInfo.GameVersion || (string)snapshot["scene"] != roomScene || !Guid.TryParseExact((string)snapshot["peerId"], "D", out _))
                throw new InvalidOperationException("Room protocol version or peer identity mismatch");
            if (activeResume?.RecoveryPinned == true && sessionHostId != 0)
                GuestRecoveryJournal.MarkSourceAttempted(activeResume.Module, activeResume.LocalScene, activeResume.RoomScene, sessionHostId);
            localPeerId = (string)snapshot["peerId"];
            InitializeExisting();
            var existing = Scan();
            var data = snapshot["entities"] as JArray ?? throw new InvalidOperationException("Malformed snapshot");
            var snapshotIds = new HashSet<string>(StringComparer.Ordinal);
            var matched = new HashSet<UIntPtr>();
            var planned = new List<SnapshotObject>();
            foreach (JObject obj in data)
            {
                string id = (string)obj["id"], prefab = (string)obj["prefab"];
                var frame = ReadFrame(obj);
                var revision = (long?)obj["revision"] ?? 0;
                if (!Guid.TryParseExact(id, "D", out _) || string.IsNullOrWhiteSpace(prefab) || revision <= 0 || !snapshotIds.Add(id))
                    throw new InvalidOperationException("Invalid snapshot entity");
                bool wasExisting = (bool?)obj["existing"] ?? false;
                bool deleted = (bool?)obj["deleted"] ?? false;
                var anchorToken = obj["anchorFrame"];
                var anchor = anchorToken == null || anchorToken.Type == JTokenType.Null ? frame : ReadFrame(obj, "anchorFrame");
                var requiredScripts = ReadRequiredScripts(obj);
                var requiredMeshes = ReadRequiredNames(obj, "requiredMeshes");
                string localId = id;
                GameEntity entity;
                if (wasExisting) entity = ResolveExisting(id, prefab, anchor, existing, out localId);
                else existing.TryGetValue(id, out entity);
                ResumeChange recovery = null;
                activeResume?.Changes?.TryGetValue(id, out recovery);
                if (recovery != null && recovery.Prefab == prefab && recovery.Deleted && entity == null &&
                    !deleted && (Equal(recovery.Before, frame) || Equal(recovery.Sent, frame)))
                {
                    // The server has the unchanged original; retain the local
                    // deletion so the normal revision-checked path can send it.
                    planned.Add(new SnapshotObject { Id = id, Prefab = prefab, LocalId = localId, Frame = frame,
                        Revision = revision, Existing = wasExisting, PreserveMissing = true });
                    continue;
                }
                // A newly created room object may already exist in the saved
                // download. Without a persistent scene tag, identical objects
                // cannot safely be distinguished; do not duplicate or bind it.
                if (!wasExisting && entity == null && !deleted)
                {
                    var possible = initialObjects.Values.Where(value => value.Prefab == prefab &&
                        Equal(value.Frame, frame) && existing.ContainsKey(value.Id)).ToArray();
                    if (possible.Length != 0)
                    {
                        planned.Add(new SnapshotObject { Id = id, Prefab = prefab,
                            LocalId = possible.Length == 1 ? possible[0].Id : null, Frame = frame,
                            Revision = revision, Skipped = true, Conflict = true });
                        continue;
                    }
                }
                bool skipMissing = entity == null && ShouldSkipUnavailable(id, prefab, wasExisting ? anchor : null, requiredScripts, requiredMeshes);
                if (skipMissing)
                {
                    planned.Add(new SnapshotObject { Id = id, Prefab = prefab, LocalId = localId, Frame = frame,
                        Anchor = anchor, RequiredScripts = requiredScripts, RequiredMeshes = requiredMeshes,
                        Revision = revision, Existing = wasExisting, Deleted = deleted, Skipped = true });
                    continue;
                }
                if (entity != null)
                {
                    if (!HasRequiredScripts(requiredScripts) || !HasRequiredMeshes(requiredMeshes))
                    {
                        if (!matched.Add(entity.Pointer) || !string.Equals(PrefabNames.Get(entity), prefab, StringComparison.Ordinal))
                            throw new InvalidOperationException("Existing shared entity belongs to a different prefab.");
                        planned.Add(new SnapshotObject { Id = id, Prefab = prefab, LocalId = localId, Frame = frame,
                            Revision = revision, Existing = wasExisting, Deleted = deleted, Skipped = true, Conflict = true, Entity = entity });
                        continue;
                    }
                    if (!matched.Add(entity.Pointer) || !string.Equals(PrefabNames.Get(entity), prefab, StringComparison.Ordinal))
                        throw new InvalidOperationException("Existing shared entity belongs to a different prefab.");
                    var local = ToArray(entity.GetGlobalFrame());
                    bool unchangedDownloaded = freshlyOpenedDownload && localId == id &&
                        connectionObjects.TryGetValue(entity.Pointer, out var downloaded) && downloaded.Tagged &&
                        downloaded.Id == id && downloaded.Prefab == prefab && Equal(local, downloaded.Frame);
                    bool preserveLocal = recovery != null && recovery.Prefab == prefab && !recovery.Deleted && !deleted &&
                        (Equal(recovery.Before, frame) || Equal(recovery.Sent, frame)) && localId == id;
                    if (!Equal(local, frame) && !Equal(local, anchor) && !unchangedDownloaded && !preserveLocal)
                    {
                        planned.Add(new SnapshotObject { Id = id, Prefab = prefab, LocalId = localId, Frame = frame,
                            Revision = revision, Existing = wasExisting, Deleted = deleted, Skipped = true, Conflict = true, Entity = entity });
                        continue;
                    }
                }
                else if (wasExisting && !deleted)
                {
                    // A saved download can already contain the moved object.
                    // Without a durable identity it may also be a different
                    // object at the same frame, so retain it and pause locally.
                    var possible = initialObjects.Values.Where(value => value.Prefab == prefab &&
                        Equal(value.Frame, frame) && existing.ContainsKey(value.Id)).ToArray();
                    planned.Add(new SnapshotObject { Id = id, Prefab = prefab,
                        LocalId = possible.Length == 1 ? possible[0].Id : localId, Frame = frame,
                        Revision = revision, Existing = true, Skipped = true, Conflict = true });
                    continue;
                }
                bool keepLocal = entity != null && recovery != null && recovery.Prefab == prefab && !recovery.Deleted && !deleted &&
                    (Equal(recovery.Before, frame) || Equal(recovery.Sent, frame)) && localId == id;
                planned.Add(new SnapshotObject { Id = id, Prefab = prefab, LocalId = localId, Frame = frame,
                    Revision = revision, Existing = wasExisting, Deleted = deleted, Entity = entity, PreserveLocal = keepLocal });
            }
            var created = new List<GameEntity>();
            var changed = new List<SnapshotObject>();
            try
            {
                foreach (var item in planned.Where(value => !value.Deleted && !value.Skipped))
                {
                    if (item.PreserveMissing) continue;
                    if (item.Entity == null)
                    {
                        item.Entity = Instantiate(item.Id, item.Prefab, item.Frame); created.Add(item.Entity);
                    }
                    else
                    {
                        if (item.Existing && item.LocalId != item.Id)
                        { BindExisting(item.Id, item.LocalId, item.Entity, existing); item.Bound = true; }
                        item.Before = ToArray(item.Entity.GetGlobalFrame());
                        if (!item.PreserveLocal && !Equal(item.Before, item.Frame)) { changed.Add(item); SetFrame(item.Entity, item.Frame); }
                    }
                }
            }
            catch
            {
                foreach (var item in changed.AsEnumerable().Reverse()) try { SetFrame(item.Entity, item.Before); } catch { }
                foreach (var entity in created.AsEnumerable().Reverse()) try { UnassignIdentityForPointer(entity.Pointer); entity.Remove(0); } catch { }
                foreach (var item in planned.Where(value => value.Bound).Reverse())
                    try { BindExisting(item.LocalId, item.Id, item.Entity, existing); } catch { }
                throw;
            }
            foreach (var item in planned.Where(value => value.Deleted && !value.Skipped))
            {
                if (item.Entity != null) { item.Entity.Remove(0); existing.Remove(item.LocalId ?? item.Id); }
                UnassignIdentity(item.LocalId ?? item.Id);
                initialObjects.Remove(item.LocalId ?? item.Id);
            }
            foreach (var item in planned.Where(value => !value.Deleted && !value.Skipped))
            {
                initialObjects.Remove(item.Id);
                entries.Add(item.Id, new Entry { Id = item.Id, Prefab = item.Prefab, Entity = item.Entity, Confirmed = item.Frame, Revision = item.Revision });
            }
            if (activeResume?.Changes != null)
                foreach (var change in activeResume.Changes.Values.Where(value => value.Created && !value.Deleted && !snapshotIds.Contains(value.Id)))
                    if (objectPointers.TryGetValue(change.Id, out var pointer) && pointer == change.Pointer)
                    {
                        initialObjects.Remove(change.Id); UnassignIdentity(change.Id); baseline.Remove(pointer);
                    }
            if (snapshot["presence"] is JArray presence) foreach (JObject p in presence) SetPresence(p);
            if (snapshot["avatars"] is JArray remoteAvatars) foreach (JObject p in remoteAvatars) SetCamera(p);
            foreach (var item in planned.Where(value => value.Conflict)) PauseConflict(item.Id, item.Prefab, item.LocalId, null);
            foreach (var item in planned.Where(value => value.Skipped && !value.Conflict && !value.Deleted))
            {
                RecordSkipped(item.Id, item.Prefab);
                RememberUnavailable(item.Id, item.Prefab, item.Existing, item.Frame, item.Anchor, item.Revision, item.RequiredScripts, item.RequiredMeshes);
            }
            ready = true;
            Log.Write("Connected; shared objects: " + entries.Count);
            if (skippedObjects.Count != 0) Log.FileOnly("本机暂未同步 " + skippedObjects.Count + " 个物件；不会发送删除。");
            bool? owner = (bool?)snapshot["isOwner"];
            if (owner == null) throw new InvalidOperationException("Room role is missing.");
            sessionOwner = owner.Value;
            if (!sessionOwner) TemporaryMaps.MarkActive(localMapModule, localSceneName);
            try
            {
                materialSync = new MaterialSynchronizer(scene, CanShare, MaterialIdentity, EnsureMaterialShared,
                    () => connection != null && connection.CanQueue, value => connection != null && connection.Send(value),
                    () => objectGeneration++, activeResume?.Materials);
                foreach (var entity in created) materialSync.MarkRemoteFresh(entity);
                materialSync.ReceiveSnapshot(snapshot["materials"] as JArray);
                if (finalSyncRequested) materialSync.BeginFinal();
            }
            catch (Exception ex) { DisableMaterials("物件材质同步暂不可用：" + ex.Message); }
            Send(new { type = "peer_ready" });
            navigation = EditorNavigation.Create(scene, sessionOwner, localPeerId, connection, activeResume?.NavigationHash);
            if (finalSyncRequested) navigation?.RequestFinalSync();
            if (sessionOwner) activeResume = null;
            recoveryReplayEnabled = !sessionOwner && activeResume == null &&
                TemporaryMaps.IsOwnedTemporaryScene(localMapModule, localSceneName, roomScene);
            if (recoveryReplayEnabled)
                try { GuestRecoveryReplay.Start(localMapModule, localSceneName, roomScene, sessionHostId, TryReplayRecovery); }
                catch (Exception ex) { Log.FileOnly("无法启动恢复任务，临时地图继续保留：" + ex.Message); }
            // The native scene is only queried on the editor tick. The room
            // window can read the cached state even while a scene unloads.
            terrainExpected = scene.ContainsTerrain;
            if (terrainExpected)
            {
                paint = StartTerrain(false);
                heights = StartTerrain(true);
            }
        }

        private static PaintSessionRuntime StartTerrain(bool height)
        {
            try
            {
                if (!AutoBackup.TryResolve(scene.GetName(), scene.GetModulePath(), out var moduleDirectory, out _))
                    throw new InvalidOperationException("当前地图没有可读取的已保存场景。");
                string name = scene.GetName();
                string sceneFile = System.IO.Path.Combine(moduleDirectory, "SceneObj", name, "scene.xscene");
                string terrainFile = System.IO.Path.Combine(moduleDirectory, "SceneEditData", name, "terrain_ed.bin");
                var adapter = new EditorPaintScene(() => MBEditor._editorScene, sceneFile, height);
                var cache = new SavedPaintBaselines(sceneFile, terrainFile);
                var channel = new PaintSessionRuntime(sessionOwner, localPeerId, adapter, cache,
                    value => connection != null && connection.Send(value), PaintStatus, true,
                    height ? activeResume?.Heights : activeResume?.Paint, height);
                if (finalSyncRequested) channel.RequestFinalSync();
                return channel;
            }
            catch (Exception ex) { DisableTerrain(height, ex); return null; }
        }
        private static void TickTerrain(PaintSessionRuntime channel, bool height, bool hostAlone)
        {
            if (channel == null) return;
            bool saving = sessionOwner && AutoBackup.IsSaving;
            bool yieldToSave = sessionOwner && AutoBackup.WaitingForTerrain;
            try { channel.Tick(DepartureCheckpoint.IsPending || hostAlone || yieldToSave || saving,
                DisconnectSave.IsWriteInProgress || hostAlone || saving); }
            catch (Exception ex) { DisableTerrain(height, ex); }
        }

        private static void PaintStatus(string message)
        {
            if (message == "地表同步完成。" || message == "地形高度同步完成。") Log.FileOnly(message);
            else Log.Write(message);
        }
        private static void DisableTerrain(bool height, Exception ex)
        {
            if (height) { heights?.Dispose(); heights = null; }
            else { paint?.Dispose(); paint = null; }
            Log.Write((height ? "地形高度同步暂不可用：" : "地表同步暂不可用：") + ex.Message);
        }
        private static void DisableMaterials(string message)
        { materialSync = null; materialFailed = true; Log.Write(message); }
        private static string MaterialIdentity(UIntPtr pointer)
        {
            if (!objectIds.TryGetValue(pointer, out var id) || skippedObjects.ContainsKey(id)) return null;
            return id;
        }
        private static bool EnsureMaterialShared(string id, GameEntity entity)
        {
            if (connection == null || !ready || skippedObjects.ContainsKey(id)) return false;
            if (entries.TryGetValue(id, out var shared)) return shared.Pending == null;
            if (!initialObjects.TryGetValue(id, out var original)) return false;
            Adopt(original, entity);
            return false;
        }
        private static void CancelPaintRequest(JObject message)
        {
            if ((string)message["type"] != "terrain_request") return;
            string request = (string)message["requestId"], peer = (string)message["fromPeerId"];
            if (Guid.TryParseExact(request, "D", out _) && Guid.TryParseExact(peer, "D", out _))
                connection?.Send(new { type = "terrain_cancel", requestId = request, targetPeerId = peer,
                    height = (bool?)message["height"] == true });
        }

        private static string[] ReadRequiredScripts(JObject entity)
        {
            return ReadRequiredNames(entity, "requiredScripts");
        }
        private static void ApplyRoster(JObject message)
        {
            var data = message["members"] as JArray ?? throw new InvalidOperationException("房间成员列表无效。");
            if (data.Count < 1 || data.Count > 6) throw new InvalidOperationException("房间成员数量无效。");
            var next = new List<RoomMember>(); var ids = new HashSet<string>(StringComparer.Ordinal); int owners = 0;
            foreach (var token in data)
            {
                if (!(token is JObject item)) throw new InvalidOperationException("房间成员资料无效。");
                string id = (string)item["peerId"], name = (string)item["displayName"];
                bool? isOwner = (bool?)item["isOwner"];
                if (!Guid.TryParseExact(id, "D", out var parsed) || parsed == Guid.Empty || parsed.ToString("D") != id ||
                    !ids.Add(id) || name == null || PlayerNames.Clean(name) != name || isOwner == null)
                    throw new InvalidOperationException("房间成员资料无效。");
                if (isOwner.Value) owners++;
                next.Add(new RoomMember { Id = id, Name = name, IsOwner = isOwner.Value });
            }
            if (owners > 1 || !ids.Contains(localPeerId)) throw new InvalidOperationException("房间成员身份无效。");
            bool guestDeparted = ready && sessionOwner && membersConfirmed &&
                members.Any(member => !member.IsOwner && !ids.Contains(member.Id));
            members.Clear(); members.AddRange(next); membersConfirmed = true;
            if (sessionOwner && next.Any(member => member.Id != localPeerId)) guestJoined = true;
            if (guestDeparted) DepartureCheckpoint.Request();
        }
        private static string[] ReadRequiredNames(JObject entity, string property)
        {
            if (entity[property] == null || entity[property].Type == JTokenType.Null) return Array.Empty<string>();
            if (!(entity[property] is JArray array) || array.Count > 64 || array.Any(value => value.Type != JTokenType.String))
                throw new InvalidOperationException("物件资源依赖无效。");
            var scripts = array.Select(value => (string)value).ToArray();
            ManagedScriptCatalogWire.Validate(scripts); return scripts;
        }
        private static bool HasRequiredScripts(string[] required)
        {
            if (required.Length == 0) return true;
            if (localManagedScripts == null) localManagedScripts = ManagedScriptCatalog.Capture();
            return required.All(localManagedScripts.Contains);
        }
        private static bool HasRequiredMeshes(string[] required)
        {
            foreach (string name in required)
            {
                if (!localMeshes.TryGetValue(name, out bool available))
                { available = PrefabMeshCatalog.Exists(name); localMeshes.Add(name, available); }
                if (!available) return false;
            }
            return true;
        }
        private static bool ShouldSkipUnavailable(string id, string prefab, float[] anchor, string[] requiredScripts, string[] requiredMeshes)
        {
            bool missing = !GameEntity.PrefabExists(prefab) || !HasRequiredScripts(requiredScripts) || !HasRequiredMeshes(requiredMeshes) ||
                filteredEntities.Any(value => string.Equals(value.Prefab, prefab, StringComparison.Ordinal) &&
                    ((value.Id != null && value.Id == id) || (anchor != null && value.Position != null &&
                    Math.Abs(anchor[9] - value.Position[0]) <= .002f && Math.Abs(anchor[10] - value.Position[1]) <= .002f &&
                    Math.Abs(anchor[11] - value.Position[2]) <= .002f)));
            return missing;
        }
        private static bool SkipUnavailable(string id, string prefab, float[] anchor, string[] requiredScripts, string[] requiredMeshes)
        {
            if (!ShouldSkipUnavailable(id, prefab, anchor, requiredScripts, requiredMeshes)) return false;
            RecordSkipped(id, prefab);
            return true;
        }
        private static void RecordSkipped(string id, string prefab)
        {
            skippedObjects[id] = prefab;
            if (warnedMissingPrefabs.Add(prefab)) Log.Write("本机缺少物件 " + prefab + " 的资源或脚本，已跳过，不会发送删除。");
        }
        private static void RememberUnavailable(string id, string prefab, bool existing, float[] frame, float[] anchor,
            long revision, string[] requiredScripts, string[] requiredMeshes)
        {
            if (!sessionOwner) return;
            unavailableObjects[id] = new UnavailableObject { Id = id, Prefab = prefab, Existing = existing,
                Frame = frame == null ? null : (float[])frame.Clone(), Anchor = anchor == null ? null : (float[])anchor.Clone(), Revision = revision,
                RequiredScripts = requiredScripts == null ? Array.Empty<string>() : (string[])requiredScripts.Clone(),
                RequiredMeshes = requiredMeshes == null ? Array.Empty<string>() : (string[])requiredMeshes.Clone() };
        }
        private static void PauseConflict(string id, string prefab, string localId, string pendingRequest)
        {
            if (pendingRequest != null) retiredRequests.Add(pendingRequest);
            entries.Remove(id);
            if (localId != null) initialObjects.Remove(localId);
            initialObjects.Remove(id);
            skippedObjects[id] = prefab;
            if (!conflictingObjects.ContainsKey(id))
            {
                conflictingObjects.Add(id, prefab);
                Log.FileOnly("物件“" + prefab + "”存在不一致，已保留本地内容并暂时停止同步该物件。");
            }
        }

        private static GameEntity Instantiate(string id, string prefab, float[] frame)
        {
            var entity = GameEntity.Instantiate(scene, prefab, ToFrame(frame), true);
            if (!Valid(entity)) throw new InvalidOperationException("Could not instantiate prefab " + prefab);
            try
            {
                AssignIdentity(id, entity);
                entity.UpdateTriadFrameForEditor();
                entity.UpdateTriadFrameForEditorForAllChildren();
                return entity;
            }
            catch { try { UnassignIdentity(id); entity.Remove(0); } catch { } throw; }
        }

        private static void PollLocal(List<GameEntity> all, Dictionary<string, GameEntity> live)
        {
            int budget = 8;
            foreach (var item in entries.Values)
            {
                if (item.Pending != null) continue;
                if (!live.TryGetValue(item.Id, out var entity))
                {
                    if (budget == 0 || !connection.CanQueue) return;
                    var request = Guid.NewGuid().ToString("D"); item.Pending = request; item.PendingKind = "delete";
                    Send(new { type = "delete", id = item.Id, requestId = request, revision = item.Revision });
                    budget--;
                    continue;
                }
                item.Entity = entity;
                var current = entity.GetGlobalFrame();
                if (!MatchesFrame(item.Confirmed, current))
                {
                    if (budget == 0 || !connection.CanQueue) return;
                    var frame = ToArray(current);
                    var request = Guid.NewGuid().ToString("D"); item.Pending = request; item.PendingKind = "update"; item.Sent = frame;
                    Send(new { type = "update", id = item.Id, requestId = request, revision = item.Revision, frame });
                    budget--;
                }
            }
            // Adopt removes from initialObjects. Stage only the changed roots within
            // this tick's remaining send budget, then mutate after enumeration.
            if (budget == 0 || !connection.CanQueue) return;
            List<InitialObject> changed = null;
            foreach (var original in initialObjects.Values)
            {
                if (live.TryGetValue(original.Id, out var entity))
                {
                    if (!string.Equals(PrefabNames.Get(entity), original.Prefab, StringComparison.Ordinal))
                        throw new InvalidOperationException("An original object changed its prefab and cannot be synchronized safely.");
                    if (MatchesFrame(original.Frame, entity.GetGlobalFrame())) continue;
                }
                if (changed == null) changed = new List<InitialObject>(budget);
                changed.Add(original);
                if (changed.Count == budget) break;
            }
            if (changed != null)
                foreach (var original in changed)
                {
                    if (!connection.CanQueue) return;
                    live.TryGetValue(original.Id, out var entity);
                    Adopt(original, entity);
                    if (--budget == 0) return;
                }
            // Only top-level editable prefabs created after connection are safe
            // to introduce. Remote objects already have a session identity; temporary
            // camera avatars and helpers are excluded by their flags.
            foreach (var entity in all.Where(Valid))
                if (!baseline.Contains(entity.Pointer) && !objectIds.ContainsKey(entity.Pointer) && CanShareNew(entity))
                {
                    if (budget == 0 || !connection.CanQueue) return;
                    Share(entity); budget--;
                }
        }

        private static Dictionary<string, ResumeChange> CapturePendingChanges()
        {
            var result = new Dictionary<string, ResumeChange>(StringComparer.Ordinal);
            var all = new List<GameEntity>(); scene.GetEntities(ref all);
            var live = Scan(all);
            foreach (var entry in entries.Values)
            {
                bool exists = live.TryGetValue(entry.Id, out var entity);
                var current = exists ? entity.GetGlobalFrame() : default;
                bool created = entry.PendingKind == "create";
                var before = entry.PendingKind == "adopt" ? entry.Anchor : entry.Confirmed;
                if (!created && exists && MatchesFrame(before, current) &&
                    (entry.Pending == null || Equal(entry.Sent, before))) continue;
                result[entry.Id] = new ResumeChange { Id = entry.Id, Prefab = entry.Prefab, Before = before, Sent = entry.Sent, After = exists ? ToArray(current) : null,
                    Created = created, Deleted = !exists, NeverSent = created && !entry.Enqueued, Pointer = exists ? entity.Pointer : UIntPtr.Zero };
            }
            foreach (var original in initialObjects.Values)
            {
                bool exists = live.TryGetValue(original.Id, out var entity);
                var current = exists ? entity.GetGlobalFrame() : default;
                if (exists && MatchesFrame(original.Frame, current)) continue;
                result[original.Id] = new ResumeChange { Id = original.Id, Prefab = original.Prefab, Before = original.Frame,
                    After = exists ? ToArray(current) : null,
                    Deleted = !exists, Pointer = exists ? entity.Pointer : UIntPtr.Zero };
            }
            foreach (var entity in all.Where(Valid))
            {
                if (baseline.Contains(entity.Pointer) || objectIds.ContainsKey(entity.Pointer) || !CanShareNew(entity)) continue;
                string id = Guid.NewGuid().ToString("D");
                AssignIdentity(id, entity);
                var frame = ToArray(entity.GetGlobalFrame());
                placements.Write("pending", id, PrefabNames.Get(entity), frame);
                result[id] = new ResumeChange { Id = id, Prefab = PrefabNames.Get(entity), Before = frame, After = frame,
                    Created = true, NeverSent = true, Pointer = entity.Pointer };
            }
            return result;
        }

        private static bool TryReplayRecovery(RecoveryOperationRef item, ulong hostId)
        {
            if (!ready || sessionOwner || !recoveryReplayEnabled || item == null || hostId == 0 || hostId != sessionHostId) return false;
            var op = item.Operation;
            var all = new List<GameEntity>(); scene.GetEntities(ref all);
            var candidates = all.Where(entity => CanShare(entity) && PrefabNames.Get(entity) == op.Prefab).ToArray();
            var atTarget = op.After == null ? Array.Empty<GameEntity>() :
                candidates.Where(entity => Equal(ToArray(entity.GetGlobalFrame()), op.After)).ToArray();

            if (op.Created)
            {
                // Only a create that never entered the send queue is certain
                // to be absent from the previous room. A transmitted create
                // with no receipt could already have been moved or deleted.
                if (!op.NeverSent || op.Deleted || atTarget.Length != 0 || !GameEntity.PrefabExists(op.Prefab)) return false;
                if (!GuestRecoveryJournal.MarkAttempt(item, hostId)) return false;
                var entity = GameEntity.Instantiate(scene, op.Prefab, ToFrame(op.After), true);
                if (!Valid(entity)) throw new InvalidOperationException("恢复预制体无法创建。");
                entity.UpdateTriadFrameForEditor(); entity.UpdateTriadFrameForEditorForAllChildren();
                // The next PollLocal treats this as a new root and shares it.
                return true;
            }

            var atSource = candidates.Where(entity => Equal(ToArray(entity.GetGlobalFrame()), op.Before) ||
                (op.Sent != null && Equal(ToArray(entity.GetGlobalFrame()), op.Sent))).ToArray();
            if (atSource.Length != 1 || atTarget.Length > 1) return false;
            var source = atSource[0];
            if (atTarget.Length == 1 && atTarget[0].Pointer != source.Pointer) return false;
            if (source.IsSelectedOnEditor() || !objectIds.TryGetValue(source.Pointer, out var id) || skippedObjects.ContainsKey(id)) return false;
            var current = ToArray(source.GetGlobalFrame());
            if (entries.TryGetValue(id, out var shared))
            {
                if (shared.Pending != null || !Equal(shared.Confirmed, current)) return false;
            }
            else if (!initialObjects.TryGetValue(id, out var original) || !Equal(original.Frame, current)) return false;
            if (!GuestRecoveryJournal.MarkAttempt(item, hostId)) return false;
            if (op.Deleted) source.Remove(0);
            else if (!Equal(current, op.After)) SetFrame(source, op.After);
            return true;
        }
        private static void SendPresence(IReadOnlyList<GameEntity> localEntities)
        {
            if (connection == null || !connection.CanQueue) return;
            var selection = EditorSelection.Capture(localEntities);
            materialSync?.Prioritize(selection);
            string selectedIdentity = selection.Count == 1 && objectIds.TryGetValue(selection[0].Pointer, out var known) ? known : null;
            if (selection.Count == 1)
            {
                string originalId = selectedIdentity != null && initialObjects.ContainsKey(selectedIdentity) ? selectedIdentity : null;
                if (originalId != null) Adopt(initialObjects[originalId], selection[0]);
            }
            selectedId = selectedIdentity != null && entries.ContainsKey(selectedIdentity) &&
                entries[selectedIdentity].PendingKind != "create" && entries[selectedIdentity].PendingKind != "adopt" ? selectedIdentity : null;
            var state = selectedId == null ? "" : selectedId + ":" + selectedMode;
            if (state == lastPresence) return;
            lastPresence = state;
            Send(new { type = "presence", id = selectedId, mode = selectedId == null ? null : selectedMode });
        }
        private static void SetPresence(JObject m)
        {
            string peer = (string)m["peerId"], id = (string)m["id"], mode = (string)m["mode"];
            if (string.IsNullOrWhiteSpace(peer)) return;
            if (id == null)
            {
                if (peers.Remove(peer)) nextGizmoScan = 0;
            }
            else
            {
                if (!peers.TryGetValue(peer, out var previous) || previous.Id != id) nextGizmoScan = 0;
                peers[peer] = new Presence { Id = id, Mode = mode };
            }
        }
        private static void DrawRemoteGizmos()
        {
            if (peers.Count == 0)
            {
                if (remoteGizmoFrames.Count != 0) remoteGizmoFrames.Clear();
                nextGizmoScan = 0;
                return;
            }
            // A selection can arrive between polls, or editor time may be paused.
            if (Stopwatch.GetTimestamp() >= nextGizmoScan) SampleRemoteGizmos(null);
            foreach (var presence in peers.Values)
                if (presence.Id != null && remoteGizmoFrames.TryGetValue(presence.Id, out var frame))
                    RemoteGizmo.Draw(frame);
        }
        private static void SampleRemoteGizmos(Dictionary<string, GameEntity> visible)
        {
            long now = Stopwatch.GetTimestamp();
            // Regular polls provide a fresh index. Fall back to a separate scan
            // only on a selection change or if editor polling stalls.
            if (visible == null) visible = Scan();
            remoteGizmoFrames.Clear();
            foreach (var presence in peers.Values)
                if (presence.Id != null && visible.TryGetValue(presence.Id, out var entity))
                    remoteGizmoFrames[presence.Id] = entity.GetGlobalFrame();
            long finished = Stopwatch.GetTimestamp();
            nextGizmoScan = finished + Math.Max(1, Stopwatch.Frequency * 2 / 5);
            if (finished - now >= Stopwatch.Frequency / 40 && finished >= nextSlowGizmoLog)
            {
                nextSlowGizmoLog = finished + 30L * Stopwatch.Frequency;
                Log.FileOnly("同步性能：读取协作者选中物件耗时 " +
                    ((finished - now) * 1000L / Stopwatch.Frequency) + " ms。");
            }
        }
        private static void SendCamera()
        {
            try
            {
                if (AiBoxObservation.MainCameraTemporarilyUnavailable) return;
                if (connection == null || !connection.CanQueue) return;
                var camera = ToArray(scene.LastFinalRenderCameraFrame);
                if (camera.Any(x => float.IsNaN(x) || float.IsInfinity(x) || Math.Abs(x) > 1000000) ||
                    camera[3] * camera[3] + camera[4] * camera[4] + camera[5] * camera[5] < 0.01f ||
                    camera[6] * camera[6] + camera[7] * camera[7] + camera[8] * camera[8] < 0.01f) return;
                if (lastCamera != null && Equal(lastCamera, camera) && cameraHeartbeat < 2f) return;
                Send(new { type = "camera", pose = camera });
                lastCamera = camera; cameraHeartbeat = 0;
            }
            catch (Exception ex) { if (!cameraWarning) { cameraWarning = true; Log.Write("无法读取编辑器视角：" + ex.Message); } }
        }
        private static void SetCamera(JObject message)
        {
            string peerId = (string)message["peerId"];
            if (peerId == localPeerId) return;
            var pose = message["pose"]?.ToObject<float[]>();
            if (pose == null || pose.Length != 12 || pose.Any(x => float.IsNaN(x) || float.IsInfinity(x) || Math.Abs(x) > 1000000))
                throw new InvalidOperationException("Invalid remote camera frame");
            try { avatars?.Set(peerId, (string)message["prefab"], pose); }
            catch (Exception ex) { if (!cameraWarning) { cameraWarning = true; Log.Write("无法显示其他玩家人物：" + ex.Message); } }
        }
        // This is a recovery record for session objects, not a full scene serialization.
        // It may contain edits still waiting for acknowledgement. It never modifies the scene.
        public static object RecoveryState(Scene current)
        {
            var all = new List<GameEntity>(); current.GetEntities(ref all);
            var objects = new List<object>();
            var seen = new HashSet<string>();
            if (scene != null && scene.Pointer == current.Pointer)
            {
                foreach (var item in Scan(all))
                {
                    seen.Add(item.Key);
                    objects.Add(new { id = item.Key, prefab = PrefabNames.Get(item.Value), frame = ToArray(item.Value.GetGlobalFrame()), deleted = false });
                }
            }
            if (scene != null && scene.Pointer == current.Pointer)
                foreach (var entry in entries.Values.Where(e => !seen.Contains(e.Id)))
                    objects.Add(new { id = entry.Id, prefab = entry.Prefab, frame = entry.Confirmed, deleted = true });
            var unavailable = sessionOwner ? unavailableObjects.Values.Select(item => new { id = item.Id, prefab = item.Prefab,
                frame = item.Frame, anchorFrame = item.Anchor, revision = item.Revision, existing = item.Existing,
                requiredScripts = item.RequiredScripts, requiredMeshes = item.RequiredMeshes }).ToArray() : Array.Empty<object>();
            return new { version = 1, scene = current.GetName(), capturedUtc = DateTime.UtcNow.ToString("O"),
                roomConnected = connection != null && ready, scope = "ForgeTools session objects plus unavailable-object recovery metadata", objects, unavailable };
        }
        private static void Send(object message)
        {
            if (connection == null || !connection.Send(message)) throw new InvalidOperationException("Room send queue unavailable");
        }
        private static Dictionary<string, GameEntity> Scan()
        {
            var all = new List<GameEntity>(); scene.GetEntities(ref all);
            return Scan(all);
        }
        private static Dictionary<string, GameEntity> Scan(List<GameEntity> all, Dictionary<string, GameEntity> found = null)
        {
            if (found == null) found = new Dictionary<string, GameEntity>(Math.Min(all.Count, objectIds.Count));
            foreach (var entity in all)
            {
                if (!Valid(entity) || !objectIds.TryGetValue(entity.Pointer, out var id)) continue;
                if (found.ContainsKey(id)) throw new InvalidOperationException("Duplicate ForgeTools identity on scene objects");
                found.Add(id, entity);
            }
            return found;
        }
        private static void AssignIdentity(string id, GameEntity entity)
        {
            if (string.IsNullOrEmpty(id) || !Valid(entity)) throw new InvalidOperationException("Invalid object identity.");
            if (objectIds.TryGetValue(entity.Pointer, out var other) && other != id)
                throw new InvalidOperationException("Object already has a different session identity.");
            if (objectPointers.TryGetValue(id, out var pointer) && pointer != entity.Pointer)
                throw new InvalidOperationException("Session identity already belongs to another object.");
            objectIds[entity.Pointer] = id; objectPointers[id] = entity.Pointer;
        }
        private static void UnassignIdentity(string id)
        {
            if (id == null || !objectPointers.TryGetValue(id, out var pointer)) return;
            remoteGizmoFrames.Remove(id);
            objectPointers.Remove(id);
            if (objectIds.TryGetValue(pointer, out var mapped) && mapped == id) objectIds.Remove(pointer);
        }
        private static void UnassignIdentityForPointer(UIntPtr pointer)
        {
            if (objectIds.TryGetValue(pointer, out var id)) UnassignIdentity(id);
        }
        private static void ReassignIdentity(string previous, string next, GameEntity entity)
        {
            if (!Valid(entity) || !objectIds.TryGetValue(entity.Pointer, out var current) || current != previous)
                throw new InvalidOperationException("The original object identity is no longer available.");
            if (objectPointers.TryGetValue(next, out var pointer) && pointer != entity.Pointer)
                throw new InvalidOperationException("The room object identity is already in use.");
            UnassignIdentity(previous);
            try { AssignIdentity(next, entity); }
            catch { AssignIdentity(previous, entity); throw; }
        }
        private static IEnumerable<string> Tags(GameEntity entity) => entity.Tags.Where(t => t != null && t.StartsWith(TagPrefix, StringComparison.Ordinal))
            .Select(t => t.Substring(TagPrefix.Length)).Where(id => Guid.TryParseExact(id, "D", out var parsed) && parsed != Guid.Empty && parsed.ToString("D") == id);
        private static List<GameEntity> Selection()
        {
            var all = new List<GameEntity>();
            if (scene != null && scene.Pointer != UIntPtr.Zero) scene.GetEntities(ref all);
            return EditorSelection.Capture(all);
        }
        private static bool Valid(GameEntity entity) => entity != null && entity.Pointer != UIntPtr.Zero;
        private static bool HasLocalChanges(Entry e) => !Valid(e.Entity) || !MatchesFrame(e.Confirmed, e.Entity.GetGlobalFrame());
        private static bool Equal(float[] a, float[] b)
        {
            if (a == null || b == null || a.Length != 12 || b.Length != 12) return false;
            for (int i = 0; i < 12; i++)
                if (Different(a[i], b[i])) return false;
            return true;
        }
        private static bool Different(float a, float b) => Math.Abs(a - b) > 0.0001f;
        // Keep the wire order in ToArray, without allocating for unchanged scene objects.
        private static bool MatchesFrame(float[] a, MatrixFrame f) =>
            a != null && a.Length == 12 &&
            !Different(a[0], f.rotation.s.x) && !Different(a[1], f.rotation.s.y) && !Different(a[2], f.rotation.s.z) &&
            !Different(a[3], f.rotation.f.x) && !Different(a[4], f.rotation.f.y) && !Different(a[5], f.rotation.f.z) &&
            !Different(a[6], f.rotation.u.x) && !Different(a[7], f.rotation.u.y) && !Different(a[8], f.rotation.u.z) &&
            !Different(a[9], f.origin.x) && !Different(a[10], f.origin.y) && !Different(a[11], f.origin.z);
        private static float[] ReadFrame(JObject o, string property = "frame")
        {
            var frame = o[property]?.ToObject<float[]>();
            if (frame == null || frame.Length != 12 || frame.Any(x => float.IsNaN(x) || float.IsInfinity(x) || Math.Abs(x) > 1000000))
                throw new InvalidOperationException("Invalid frame");
            return frame;
        }
        private static float[] ToArray(MatrixFrame f) => new[] { f.rotation.s.x, f.rotation.s.y, f.rotation.s.z, f.rotation.f.x, f.rotation.f.y, f.rotation.f.z, f.rotation.u.x, f.rotation.u.y, f.rotation.u.z, f.origin.x, f.origin.y, f.origin.z };
        private static MatrixFrame ToFrame(float[] f) => new MatrixFrame(new Mat3(new Vec3(f[0], f[1], f[2]), new Vec3(f[3], f[4], f[5]), new Vec3(f[6], f[7], f[8])), new Vec3(f[9], f[10], f[11]));
    }
}
