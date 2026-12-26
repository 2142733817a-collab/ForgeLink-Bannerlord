using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using ForgeLink.Editor;
using ForgeLink.Protocol;
using Newtonsoft.Json.Linq;
using TaleWorlds.Engine;
using Path = System.IO.Path;

namespace ForgeLink.TerrainEditorTrial
{
    // Two actual editor processes, copied scenes and the same coordinator and
    // native surface code intended for the product. Loopback only; no Steam.
    internal sealed class PairedCoordinatorDriver : IDisposable
    {
        private readonly string role, pairDirectory, sceneFile, terrainFile, originalTerrainHash;
        private readonly Func<Scene> activeScene;
        private readonly Action<string> log;
        private readonly TerrainPaintSnapshot initial;
        private readonly TerrainPaintSnapshot savedForLateJoin;
        private readonly SavedPaintBaselines savedCache;
        private readonly EditorPaintScene paintScene;
        private readonly TerrainSyncSchedule automaticSchedule;
        private readonly bool automatic, useRuntime;
        private readonly float[] initialLayer;
        private RoomConnection connection;
        private PaintSyncClient coordinator;
        private PaintSessionRuntime runtime;
        private int phase;
        private long nextTick;
        private string failure;
        private float[] firstResult;
        public float[] Expected { get; private set; }
        public PairedCoordinatorDriver(Scene scene, string root, Func<Scene> activeScene, Action<string> log)
        {
            this.activeScene = activeScene; this.log = log;
            automatic = File.Exists(Path.Combine(root, "paint-auto-coordinator-paired-trial"));
            useRuntime = File.Exists(Path.Combine(root, "paint-runtime-paired-trial"));
            if (automatic) automaticSchedule = new TerrainSyncSchedule(Stopwatch.Frequency);
            role = Environment.GetEnvironmentVariable("FORGELINK_TRIAL_PAIR_ROLE");
            if (role != "guest" && role != "owner") throw new InvalidOperationException("Invalid coordinator-test role.");
            pairDirectory = Path.GetFullPath(Environment.GetEnvironmentVariable("FORGELINK_TRIAL_PAIR_DIR") ?? "");
            string baseDirectory = Path.GetDirectoryName(root.TrimEnd('\\', '/'));
            string pairRoot = Path.GetDirectoryName(pairDirectory);
            if (Path.GetFileName(pairDirectory) != "pair-control" || Path.GetDirectoryName(pairRoot) != baseDirectory ||
                !Path.GetFileName(pairRoot).StartsWith("trial-", StringComparison.Ordinal) || !Directory.Exists(pairDirectory) ||
                (File.GetAttributes(pairDirectory) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Invalid isolated coordinator-test directory.");
            sceneFile = Path.Combine(root, "Modules", "ForgeLinkTerrainTrial", "SceneObj", "forgelink_trial_scene", "scene.xscene");
            terrainFile = Path.Combine(root, "Modules", "ForgeLinkTerrainTrial", "SceneEditData", "forgelink_trial_scene", "terrain_ed.bin");
            originalTerrainHash = FileHash(terrainFile);
            paintScene = new EditorPaintScene(activeScene, sceneFile);
            var liveInitial = paintScene.Capture(); initial = liveInitial;
            if (role == "owner" && File.Exists(Path.Combine(root, "paint-late-join-paired-trial")))
            {
                if (useRuntime) throw new InvalidOperationException("Choose only one coordinator test mode.");
                using (var saved = File.OpenRead(terrainFile)) savedForLateJoin = TerrainPaintSaved.Read(saved, liveInitial);
                string older = Path.Combine(root, "Modules", "ForgeLinkTerrainTrial", "SceneEditData", "forgelink_trial_reopen", "terrain_ed.bin");
                using (var oldFile = File.OpenRead(older)) initial = TerrainPaintSaved.Read(oldFile, liveInitial);
                if (savedForLateJoin.Fingerprint() != liveInitial.Fingerprint() || initial.Fingerprint() == liveInitial.Fingerprint())
                    throw new InvalidOperationException("Late-join trial requires different old and current saved baselines.");
                savedCache = new SavedPaintBaselines(sceneFile, terrainFile);
                if (!savedCache.Refresh(liveInitial)) throw new InvalidOperationException("Could not start the late-join saved-baseline cache.");
                log("coordinator owner retained an older baseline and verified the later saved scene");
            }
            log("coordinator live layer names match saved scene");
            initialLayer = NativeTerrainTrial.CaptureTestLayer(scene, log);
            if (role == "guest")
            {
                NativeTerrainTrial.PaintOne(scene, log); phase = 1; Pause(2000);
                log("coordinator guest painted before saving");
            }
            else { Connect(true); phase = 10; log("coordinator owner captured its initial scene"); }
        }
        public bool Tick(Scene scene)
        {
            if (scene == null || scene.Pointer == UIntPtr.Zero || activeScene()?.Pointer != scene.Pointer)
                throw new InvalidOperationException("Coordinator test lost its copied scene.");
            if (Stopwatch.GetTimestamp() < nextTick) return false;
            Pump();
            if (failure != null) throw new InvalidOperationException(failure);
            if (role == "guest")
            {
                if (phase == 1)
                {
                    firstResult = NativeTerrainTrial.CaptureTestLayer(scene, log);
                    if (Difference(initialLayer, firstResult) == 0) throw new InvalidOperationException("Coordinator guest paint did not change samples.");
                    RequireUnsaved(); Connect(false); phase = 2; return false;
                }
                if (phase == 2 && Ready)
                {
                    WriteReady("guest-coordinator-ready"); phase = 3; return false;
                }
                if (phase == 3 && Ready && CompletedRounds >= 2 && !Busy)
                {
                    Expected = NativeTerrainTrial.CaptureTestLayer(scene, log);
                    if (Difference(firstResult, Expected) == 0) throw new InvalidOperationException("Coordinator guest did not receive the reverse edit.");
                    RequireUnsaved(); log("coordinator guest received the owner's unsaved edit"); phase = 4; return true;
                }
                return phase == 4;
            }
            if (phase == 10 && Ready)
            {
                if (savedCache != null && savedCache.IsRefreshing) return false;
                if (savedCache != null && savedCache.Find(savedForLateJoin.Fingerprint()) == null)
                    throw new InvalidOperationException("Saved-baseline cache did not reproduce the later map: " + savedCache.LastError);
                if (savedCache != null) log("coordinator background saved-baseline cache verified");
                WriteReady("owner-coordinator-ready"); phase = 11; return false;
            }
            if (phase == 11 && File.Exists(Path.Combine(pairDirectory, "guest-coordinator-ready")))
            {
                phase = 12;
                if (automatic) log("coordinator waiting for first automatic round");
                else { Start(); log("coordinator owner started first round"); }
                return false;
            }
            if (phase == 12 && CompletedRounds >= 1 && !Busy)
            {
                firstResult = NativeTerrainTrial.CaptureTestLayer(scene, log);
                if (Difference(initialLayer, firstResult) == 0) throw new InvalidOperationException("Coordinator owner did not receive guest paint.");
                RequireUnsaved(); NativeTerrainTrial.EraseOne(scene, log); phase = 13; Pause(2000);
                log("coordinator owner received guest paint and erased before saving"); return false;
            }
            if (phase == 13)
            {
                var edited = NativeTerrainTrial.CaptureTestLayer(scene, log);
                if (Difference(firstResult, edited) == 0) throw new InvalidOperationException("Coordinator owner erase did not change samples.");
                RequireUnsaved(); phase = 14;
                if (automatic) log("coordinator waiting for reverse automatic round");
                else { Start(); log("coordinator owner started reverse round"); }
                return false;
            }
            if (phase == 14 && CompletedRounds >= 2 && !Busy)
            {
                Expected = NativeTerrainTrial.CaptureTestLayer(scene, log); RequireUnsaved();
                log("coordinator owner received confirmation of the unsaved reverse edit"); phase = 15; return true;
            }
            return phase == 15;
        }
        private bool Ready => useRuntime ? runtime?.IsReady == true : coordinator != null;
        private bool Busy => useRuntime ? runtime.Busy : coordinator.Busy;
        private int CompletedRounds => useRuntime ? runtime.CompletedRounds : coordinator.CompletedRounds;
        private void Start() { if (useRuntime) runtime.Start(); else coordinator.Start(); }
        private void Connect(bool isOwner)
        {
            int port;
            if (!int.TryParse(Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOM_PORT"), out port) || port < 1 || port > 65535)
                throw new InvalidOperationException("Missing coordinator-test room.");
            string key = Environment.GetEnvironmentVariable("FORGELINK_ROOM_KEY");
            string token = isOwner ? Environment.GetEnvironmentVariable("FORGELINK_OWNER_TOKEN") : null;
            if (string.IsNullOrEmpty(key) || (isOwner && string.IsNullOrEmpty(token))) throw new InvalidOperationException("Missing coordinator-test credentials.");
            connection = new RoomConnection(); connection.Start("127.0.0.1", port, key, "forgelink_trial_scene", token);
        }
        private void Pump()
        {
            if (connection == null) return;
            JObject message; int count = 0;
            while (count++ < 100 && connection.TryRead(out message))
            {
                string type = (string)message["type"];
                if (coordinator == null && runtime == null)
                {
                    if (type != "snapshot" || (bool?)message["isOwner"] != (role == "owner"))
                        throw new InvalidDataException("Coordinator-test handshake failed.");
                    if (useRuntime) runtime = new PaintSessionRuntime(role == "owner", (string)message["peerId"], paintScene,
                        new SavedPaintBaselines(sceneFile, terrainFile), connection.Send, Report, automatic);
                    else coordinator = new PaintSyncClient(role == "owner", (string)message["peerId"], initial, paintScene, connection.Send, Report,
                        hash => savedCache?.Find(hash));
                }
                else if (!(useRuntime ? runtime.Handle(message) : coordinator.Handle(message))) throw new InvalidDataException("Unexpected coordinator-test message.");
            }
            if (useRuntime) runtime?.Tick(); else coordinator?.Tick();
            if (!useRuntime && automatic && role == "owner" && coordinator != null && (phase == 12 || phase == 14) &&
                automaticSchedule.Tick(true, coordinator.Busy, Stopwatch.GetTimestamp()))
            { coordinator.Start(); log("coordinator automatic five-second round started"); }
            if (connection.Closed && !connection.HasPendingMessages) throw new IOException("Coordinator-test room disconnected: " + connection.Failure);
        }
        private void Report(string text)
        {
            log("coordinator status: " + text);
            if (text.Contains("失败") || text.Contains("中断") || text.Contains("基线不同") || text.Contains("找不到")) failure = text;
        }
        private void RequireUnsaved()
        { if (FileHash(terrainFile) != originalTerrainHash) throw new InvalidOperationException("Coordinator test was saved before both transfers completed."); }
        private void WriteReady(string name) { File.WriteAllText(Path.Combine(pairDirectory, name), "ready"); }
        private void Pause(int milliseconds) { nextTick = Stopwatch.GetTimestamp() + Stopwatch.Frequency * milliseconds / 1000; }
        private static int Difference(float[] first, float[] second)
        { if (first == null || second == null || first.Length != second.Length) throw new InvalidDataException("Coordinator sample lengths differ."); int n = 0; for (int i = 0; i < first.Length; i++) if (first[i] != second[i]) n++; return n; }
        private static string FileHash(string path)
        { using (var sha = SHA256.Create()) using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) return BitConverter.ToString(sha.ComputeHash(file)); }
        public void Dispose() { runtime?.Dispose(); coordinator?.Close(); connection?.Dispose(); savedCache?.Dispose(); runtime = null; coordinator = null; connection = null; }
    }
}
