using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ForgeLink.Protocol;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;
using Path = System.IO.Path;

namespace ForgeLink.Editor
{
    internal static class MapBootstrap
    {
        private enum Phase { Idle, Downloading, Ready, Opening, Connecting }
        private sealed class Pending
        {
            public int Version = 1;
            public string LocalScene;
            public string RoomScene;
            public string ProtectedCode;
        }
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ForgeLink pending map v1");
        private static readonly object PendingGate = new object();
        private static Phase phase;
        private static SteamRoomCode room;
        private static PublishedMap published;
        private static CancellationTokenSource cancellation;
        private static Task<PublishedMap> task;
        private static DownloadStatus downloadStatus;
        private sealed class DownloadStatus
        {
            public long Bytes, Total;
            private long lastUpdate = Stopwatch.GetTimestamp(), lastBytes, idleSince = Stopwatch.GetTimestamp();
            private volatile TaskCompletionSource<int> pending;
            private int retry;
            private Stopwatch delay;

            public int Reconnect(int attempt, CancellationToken token)
            {
                var request = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                using (token.Register(() => request.TrySetCanceled()))
                {
                    retry = attempt;
                    pending = request;
                    return request.Task.GetAwaiter().GetResult();
                }
            }

            // Only the editor thread may replace the Steam bridge.
            public void Tick(SteamRoomCode code)
            {
                var request = pending;
                if (request != null)
                {
                    if (delay == null)
                    {
                        SteamRelay.Stop();
                        delay = Stopwatch.StartNew();
                        string status = "地图连接中断或房主繁忙，准备重连 " + retry + "/" + MapDownloader.MaxRetries;
                        RoomUI.Status(status);
                        Log.FileOnly(status + "，已接收字节 " + Interlocked.Read(ref Bytes));
                    }
                    if (delay.Elapsed.TotalSeconds < retry * 2) return;
                    pending = null;
                    delay = null;
                    lastBytes = Interlocked.Read(ref Bytes);
                    lastUpdate = idleSince = Stopwatch.GetTimestamp();
                    RoomUI.Status("正在重新连接房主并核对地图……");
                    try { request.TrySetResult(SteamRelay.StartGuest(code)); }
                    catch (Exception ex) { request.TrySetException(ex); }
                    return;
                }
                long now = Stopwatch.GetTimestamp();
                if (now - lastUpdate < Stopwatch.Frequency) return;
                long done = Interlocked.Read(ref Bytes), total = Interlocked.Read(ref Total);
                long rate = (long)(Math.Max(0, done - lastBytes) * (double)Stopwatch.Frequency / (now - lastUpdate) / 1024);
                if (done != lastBytes) idleSince = now;
                lastBytes = done;
                lastUpdate = now;
                long idle = (now - idleSince) / Stopwatch.Frequency;
                if (total > 0 && done == total) RoomUI.Status("地图已接收，正在校验并等待房主确认……");
                else if (idle >= 10) RoomUI.Status((total > 0 ? "地图已接收 " + (done * 100 / total) + "%，" : "") +
                    "等待房主数据 " + idle + " 秒……");
                else if (total > 0) RoomUI.Status("正在下载地图 " + (done * 100 / total) + "%（" +
                    (done / 1024) + " / " + (total / 1024) + " KB） " + rate + " KB/s");
            }
        }
        private static Stopwatch opening;
        private static bool openingFreshScene;
        private static bool restoreChecked;
        private static int generation;
        internal static string ModuleDirectoryOverride = null;

        public static bool Busy => phase == Phase.Downloading || phase == Phase.Opening || phase == Phase.Connecting;
        public static bool CanOpenDownloaded => phase == Phase.Ready && published != null;
        public static bool RequiresGuard => phase == Phase.Downloading || phase == Phase.Connecting;
        private static string ModuleDir => ModuleDirectoryOverride ?? Directory.GetParent(Directory.GetParent(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)).FullName).FullName;
        private static string PendingPath => Path.Combine(ModuleDir, "ModuleData", "ForgeLinkDownloaded", "pending-map.json");

        public static void Start(SteamRoomCode code)
        {
            if (Busy || Session.IsActive || HostedRoom.IsRunning || SteamRelay.Active) throw new InvalidOperationException("请先断开当前房间或取消下载");
            Cancel();
            room = code ?? throw new ArgumentNullException(nameof(code));
            cancellation = new CancellationTokenSource();
            var token = cancellation.Token;
            int currentGeneration = Interlocked.Increment(ref generation);
            int port;
            try { port = SteamRelay.StartGuest(code); }
            catch { cancellation.Cancel(); cancellation = null; room = null; throw; }
            string module = ModuleDir;
            string incoming = Path.Combine(module, "ModuleData", "ForgeLinkDownloaded", "Incoming");
            var status = downloadStatus = new DownloadStatus();
            task = Task.Run(() =>
            {
                int milestone = 0;
                var download = MapDownloader.Download(port, code.Secret, incoming, token, (value, total) =>
                {
                    token.ThrowIfCancellationRequested();
                    long previous = Interlocked.Exchange(ref status.Bytes, value);
                    Interlocked.Exchange(ref status.Total, total);
                    if (value == 0) { milestone = 0; Log.FileOnly("地图清单已核对，总字节 " + total); }
                    else if (value == previous) Log.FileOnly("地图续传起点 " + value);
                    else if (value * 4 >= (milestone + 1) * total)
                    {
                        milestone = (int)(value * 4 / total);
                        Log.FileOnly("地图数据接收进度 " + milestone * 25 + "%");
                    }
                }, attempt => status.Reconnect(attempt, token));
                try
                {
                    token.ThrowIfCancellationRequested();
                    var map = MapPublisher.Publish(download, module);
                    try
                    {
                        lock (PendingGate)
                        {
                            token.ThrowIfCancellationRequested();
                            if (currentGeneration != Volatile.Read(ref generation)) throw new OperationCanceledException(token);
                            WritePending(module, code, map);
                        }
                        return map;
                    }
                    catch { TemporaryMaps.MarkFinished(module, map.LocalScene); throw; }
                }
                finally { TemporaryMaps.CleanupIncoming(module, download.StagingDirectory); }
            }, token);
            phase = Phase.Downloading;
            RoomUI.Status("正在从房主下载临时地图和地形文件……");
        }

        public static void Tick()
        {
            if (phase == Phase.Downloading)
            {
                if (!task.IsCompleted)
                {
                    downloadStatus.Tick(room);
                    return;
                }
                string steamFailure = SteamRelay.LastDisconnect;
                SteamRelay.Stop();
                try
                {
                    published = task.GetAwaiter().GetResult();
                    phase = Phase.Ready;
                    RoomUI.Status("临时地图已下载。请先保存当前场景，然后点击“打开已下载地图并加入”。");
                }
                catch (Exception ex)
                {
                    if (Session.IsActive) Session.Stop("加入房间失败。");
                    SteamRelay.Stop(); NativeToolbarGuard.Release();
                    phase = Phase.Idle; room = null; published = null;
                    string reason = ex is InvalidOperationException || ex is InvalidDataException ? ex.Message : (steamFailure ?? ex.Message);
                    RoomUI.Status("加入房间失败：" + reason);
                    Log.FileOnly("地图核对或下载失败：" + ex.GetType().Name + " " + ex.Message +
                        "；已接收字节 " + Interlocked.Read(ref downloadStatus.Bytes) + "/" + Interlocked.Read(ref downloadStatus.Total));
                }
                finally { task = null; cancellation?.Dispose(); cancellation = null; }
                return;
            }
            if (phase == Phase.Opening)
            {
                var active = MBEditor._editorScene;
                if (active != null && active.Pointer != UIntPtr.Zero && active.GetName() == published.LocalScene && RegisteredPathMatches(published))
                {
                    try
                    {
                        if (!NativeToolbarGuard.TryLock(true, out var error)) throw new InvalidOperationException("无法禁用加入者的保存和运行按钮：" + error);
                        int port = SteamRelay.StartGuest(room);
                        try
                        {
                            if (openingFreshScene) Session.ConnectDownloaded("127.0.0.1", port, room.Secret, published.RoomScene);
                            else Session.Connect("127.0.0.1", port, room.Secret, published.RoomScene);
                            Session.SetDownloadedSkips(published.MissingPrefabs?.SkippedEntities);
                        }
                        catch { if (Session.IsActive) Session.Stop("地图资源检查未完成，房间连接已取消。"); SteamRelay.Stop(); throw; }
                        phase = Phase.Connecting;
                        RoomUI.Status("地图已打开，正在加入房间……");
                    }
                    catch (Exception ex) { SteamRelay.Stop(); NativeToolbarGuard.Release(); phase = Phase.Ready; RoomUI.Status("加入房间失败：" + ex.Message); }
                }
                else if (opening != null && opening.Elapsed > TimeSpan.FromSeconds(45))
                { phase = Phase.Ready; RoomUI.Status("地图尚未打开，请确认编辑器场景后重试。"); }
                return;
            }
            if (phase == Phase.Connecting)
            {
                if (Session.IsReady)
                {
                    bool scriptsUnchecked = published.ManagedScripts == null;
                    ClearPending(); phase = Phase.Idle; room = null; published = null;
                    string status = "已连接房间并打开下载的地图。";
                    if (scriptsUnchecked) status += " 无法核验房主脚本依赖，请确保双方安装相同资源。";
                    RoomUI.Status(status);
                }
                else if (!Session.IsActive && !SteamRelay.Active) { phase = Phase.Ready; RoomUI.Status("连接已断开，可点击“打开已下载地图并加入”重试。"); }
            }
        }

        // This is triggered only by an explicit button whose preceding status
        // tells the user to save their current scene before switching.
        public static void OpenDownloaded()
        {
            if (GuestRecovery.IsPending) throw new InvalidOperationException("正在保存掉线前的临时地图，请等待完成。");
            if (!CanOpenDownloaded) throw new InvalidOperationException("尚未下载地图");
            // Also cover downloads retained across a restart or an update.
            MapTransfer.CheckFloraFile(Path.GetDirectoryName(published.SceneFile));
            if (!RegisteredPathMatches(published))
            {
                RoomUI.Status("地图已下载，但编辑器尚未索引。请保存当前工作并重启编辑器，再打开 ForgeTools 面板继续。");
                return;
            }
            var current = MBEditor._editorScene;
            openingFreshScene = false;
            bool alreadyOpen = current != null && current.Pointer != UIntPtr.Zero && current.GetName() == published.LocalScene;
            var localScripts = published.ManagedScripts == null ? null : ManagedScriptCatalog.Capture();
            published.MissingPrefabs = DownloadedSceneFilter.Prepare(published, GameEntity.PrefabExists, !alreadyOpen,
                localScripts == null ? (Func<string, bool>)null : localScripts.Contains, PrefabMeshCatalog.Exists);
            if (published.MissingPrefabs.SkippedObjects != 0)
                Log.FileOnly("下载地图已跳过缺失预制体：" + string.Join(", ", published.MissingPrefabs.MissingPrefabs) +
                    "; 缺失脚本：" + string.Join(", ", published.MissingPrefabs.MissingScripts) +
                    "; 缺失模型：" + string.Join(", ", published.MissingPrefabs.MissingMeshes));
            if (alreadyOpen)
            { opening = Stopwatch.StartNew(); phase = Phase.Opening; return; }
            if (!MBTestRun.OpenScene(published.LocalScene)) throw new InvalidOperationException("编辑器没有接受打开地图的请求");
            openingFreshScene = true;
            opening = Stopwatch.StartNew();
            phase = Phase.Opening;
            RoomUI.Status("正在打开已下载地图……");
        }

        public static void RestorePending()
        {
            if (restoreChecked || phase != Phase.Idle) return;
            restoreChecked = true;
            string path = PendingPath;
            if (!File.Exists(path)) return;
            try
            {
                var info = new FileInfo(path);
                if (info.Length > 16384 || (info.Attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("待加入记录无效");
                var item = JsonConvert.DeserializeObject<Pending>(File.ReadAllText(path));
                if (item == null || item.Version != 1 || !Regex.IsMatch(item.LocalScene ?? "", "^forgelink_[0-9a-f]{32}$")) throw new InvalidDataException("待加入记录无效");
                MapTransfer.ValidateScene(item.RoomScene);
                string sceneFile = Path.Combine(ModuleDir, "SceneObj", item.LocalScene, "scene.xscene");
                string metadata = Path.Combine(ModuleDir, "ModuleData", "ForgeLinkDownloaded", item.LocalScene + ".json");
                if (!File.Exists(sceneFile) || !File.Exists(metadata)) throw new InvalidDataException("已下载地图不存在");
                var metadataInfo = new FileInfo(metadata);
                if ((metadataInfo.Attributes & FileAttributes.ReparsePoint) != 0 || metadataInfo.Length > 8L * 1024 * 1024) throw new InvalidDataException("地图记录无效");
                var mapMetadata = JObject.Parse(File.ReadAllText(metadata));
                if ((string)mapMetadata["localScene"] != item.LocalScene || (string)mapMetadata["roomScene"] != item.RoomScene ||
                    !Regex.IsMatch((string)mapMetadata["originalSceneSha256"] ?? "", "^[0-9a-f]{64}$"))
                    throw new InvalidDataException("地图原始副本记录无效，请重新下载");
                string original = Path.Combine(ModuleDir, "ModuleData", "ForgeLinkDownloaded", item.LocalScene + ".original.xscene");
                if (!File.Exists(original)) throw new InvalidDataException("地图原始副本不存在，请重新下载");
                string[] scripts = mapMetadata["managedScripts"] == null || mapMetadata["managedScripts"].Type == JTokenType.Null
                    ? null : mapMetadata["managedScripts"].ToObject<string[]>();
                if (scripts != null) ManagedScriptCatalogWire.Validate(scripts);
                var prefabResources = mapMetadata["prefabResources"] == null || mapMetadata["prefabResources"].Type == JTokenType.Null
                    ? null : mapMetadata["prefabResources"].ToObject<PrefabResourceInfo[]>();
                PrefabResourceIndex.Validate(prefabResources);
                byte[] encoded = Convert.FromBase64String(item.ProtectedCode ?? "");
                string code = Encoding.UTF8.GetString(ProtectedData.Unprotect(encoded, Entropy, DataProtectionScope.CurrentUser));
                room = SteamRoomCode.Parse(code);
                published = new PublishedMap { LocalScene = item.LocalScene, RoomScene = item.RoomScene, SceneFile = sceneFile,
                    OriginalSceneFile = original, OriginalSceneSha256 = (string)mapMetadata["originalSceneSha256"], ManagedScripts = scripts,
                    PrefabResources = prefabResources };
                phase = Phase.Ready;
                RoomUI.Status("发现上次下载的地图。请先保存当前场景，再点击“打开已下载地图并加入”。");
            }
            catch (Exception ex) { Log.FileOnly("无法恢复已下载地图：" + ex.GetType().Name); }
        }

        public static void Cancel(bool preservePending = false)
        {
            lock (PendingGate)
            {
                Interlocked.Increment(ref generation);
                try { cancellation?.Cancel(); } catch { }
                if (!preservePending) ClearPending();
            }
            if (!preservePending && published != null) TemporaryMaps.MarkFinished(ModuleDir, published.LocalScene);
            if (phase == Phase.Downloading || phase == Phase.Opening || phase == Phase.Connecting) SteamRelay.Stop();
            phase = Phase.Idle; task = null; room = null; published = null; opening = null; openingFreshScene = false;
        }

        private static bool RegisteredPathMatches(PublishedMap map)
        {
            if (!Utilities.TryGetFullFilePathOfScene(map.LocalScene, out var raw) || string.IsNullOrEmpty(raw)) return false;
            if (raw.StartsWith("$BASE/", StringComparison.Ordinal) || raw.StartsWith("$BASE\\", StringComparison.Ordinal))
                raw = Path.Combine(Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..")), raw.Substring(6));
            string actual = Path.GetFullPath(raw).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string expected = Path.GetFullPath(Path.GetDirectoryName(map.SceneFile)).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase) || actual.StartsWith(expected + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        private static void WritePending(string module, SteamRoomCode code, PublishedMap map)
        {
            string directory = Path.Combine(module, "ModuleData", "ForgeLinkDownloaded");
            Directory.CreateDirectory(directory);
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) throw new IOException("地图记录目录不能是链接");
            string target = Path.Combine(directory, "pending-map.json");
            if (File.Exists(target) && (File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0) throw new IOException("地图记录不能是链接");
            var data = new Pending { LocalScene = map.LocalScene, RoomScene = map.RoomScene,
                ProtectedCode = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(code.Value), Entropy, DataProtectionScope.CurrentUser)) };
            string temporary = Path.Combine(directory, ".pending-" + Guid.NewGuid().ToString("N") + ".tmp");
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(file, new UTF8Encoding(false))) writer.Write(JsonConvert.SerializeObject(data));
            if (File.Exists(target)) File.Replace(temporary, target, null); else File.Move(temporary, target);
        }
        private static void ClearPending()
        {
            try { if (File.Exists(PendingPath) && (File.GetAttributes(PendingPath) & FileAttributes.ReparsePoint) == 0) File.Delete(PendingPath); } catch { }
        }
    }
}
