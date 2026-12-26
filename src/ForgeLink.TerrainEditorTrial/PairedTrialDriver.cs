using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using ForgeLink.Protocol;
using Newtonsoft.Json.Linq;
using TaleWorlds.Engine;
using Path = System.IO.Path;

namespace ForgeLink.TerrainEditorTrial
{
    // Development-only experiment. Each instance runs inside a different
    // copied editor runtime; neither uses a user's scene or a Steam room.
    internal sealed class PairedTrialDriver : IDisposable
    {
        private const string SceneName = "forgelink_trial_scene";
        private readonly string role, pairDirectory, schema, terrainFile, originalTerrainHash;
        private readonly Action<string> log;
        private readonly float[] initial;
        private readonly int side;
        private TrialRoomTransfer.Client client;
        private string self, other, request;
        private float[] baseline, pending;
        private int phase;
        private long nextTick;
        public float[] Expected { get; private set; }
        public PairedTrialDriver(Scene scene, string root, Action<string> log)
        {
            this.log = log;
            role = Environment.GetEnvironmentVariable("FORGELINK_TRIAL_PAIR_ROLE");
            if (role != "guest" && role != "owner") throw new InvalidOperationException("Invalid isolated paired-test role.");
            pairDirectory = Path.GetFullPath(Environment.GetEnvironmentVariable("FORGELINK_TRIAL_PAIR_DIR") ?? "");
            string baseDirectory = Path.GetDirectoryName(root.TrimEnd('\\', '/'));
            string pairRoot = Path.GetDirectoryName(pairDirectory);
            if (Path.GetFileName(pairDirectory) != "pair-control" || Path.GetDirectoryName(pairRoot) != baseDirectory ||
                !Path.GetFileName(pairRoot).StartsWith("trial-", StringComparison.Ordinal) || !Directory.Exists(pairDirectory) ||
                (File.GetAttributes(pairDirectory) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Invalid isolated paired-test coordination directory.");
            string sceneFile = Path.Combine(root, "Modules", "ForgeLinkTerrainTrial", "SceneObj", SceneName, "scene.xscene");
            terrainFile = Path.Combine(root, "Modules", "ForgeLinkTerrainTrial", "SceneEditData", SceneName, "terrain_ed.bin");
            using (var file = File.OpenRead(sceneFile)) schema = TerrainPaintSchema.Fingerprint(file);
            originalTerrainHash = FileHash(terrainFile);
            initial = NativeTerrainTrial.CaptureTestLayer(scene, log); baseline = (float[])initial.Clone();
            side = (int)Math.Sqrt(initial.Length);
            if (side * side != initial.Length || side < 2 || side > 1025) throw new InvalidOperationException("Unexpected paired test dimensions.");
            if (role == "guest")
            {
                NativeTerrainTrial.PaintOne(scene, log); Pause(2000); phase = 1;
                log("paired guest painted its unsaved copied scene");
            }
            else
            {
                Connect(true); WriteReady("owner-ready"); phase = 10;
                log("paired owner captured its unsaved copied scene");
            }
        }
        public bool Tick(Scene scene)
        {
            if (Stopwatch.GetTimestamp() < nextTick) return false;
            if (scene == null || scene.GetName() != SceneName) throw new InvalidOperationException("Paired test lost its copied scene.");
            if (role == "guest")
            {
                if (phase == 1)
                {
                    pending = NativeTerrainTrial.CaptureTestLayer(scene, log);
                    if (Difference(initial, pending) == 0) throw new InvalidOperationException("Paired guest paint did not change samples.");
                    RequireUnsaved(); Connect(false); WriteReady("guest-ready"); phase = 2; return false;
                }
                if (phase == 2)
                {
                    if (!File.Exists(Path.Combine(pairDirectory, "owner-ready"))) return false;
                    JObject incoming = client.Read("terrain_request");
                    request = Id(incoming, "requestId"); other = Id(incoming, "fromPeerId");
                    RequireBaseline(incoming, baseline);
                    var patch = TerrainPaintPatch.FromDifference(Frame(baseline), Frame(pending));
                    SendPatch(patch); client.Send(new { type = "terrain_done", requestId = request, targetPeerId = other });
                    client.Read("terrain_finish");
                    client.Send(new { type = "terrain_finish_ack", requestId = request, targetPeerId = other });
                    baseline = pending; pending = null; phase = 3;
                    log("paired guest's unsaved paint was acknowledged by the other editor"); return false;
                }
                if (phase == 3)
                {
                    JObject incoming = client.Read("terrain_request");
                    request = Id(incoming, "requestId"); if (Id(incoming, "fromPeerId") != other) throw new InvalidDataException("Paired owner changed.");
                    RequireBaseline(incoming, baseline); RequireUnsaved();
                    if (Difference(baseline, NativeTerrainTrial.CaptureTestLayer(scene, log)) != 0) throw new InvalidOperationException("Paired guest changed before reverse test.");
                    client.Send(new { type = "terrain_done", requestId = request, targetPeerId = other });
                    var patch = ReceivePatch(Frame(baseline));
                    var plan = patch.Analyze(Frame(baseline));
                    if (plan.Conflicts.Count != 0 || plan.Applied == 0) throw new InvalidDataException("Reverse test patch did not merge.");
                    pending = Values(plan.Proposed());
                    NativeTerrainTrial.ApplyTestValues(scene, SceneName, baseline, pending, log);
                    phase = 4; Pause(2000); return false;
                }
                if (phase == 4)
                {
                    if (Difference(pending, NativeTerrainTrial.CaptureTestLayer(scene, log)) != 0) throw new InvalidOperationException("Paired guest apply did not match.");
                    client.Read("terrain_finish");
                    client.Send(new { type = "terrain_finish_ack", requestId = request, targetPeerId = other });
                    RequireUnsaved(); Expected = pending; phase = 5;
                    log("paired guest applied the owner's unsaved erase before either test scene was saved"); return true;
                }
            }
            else
            {
                if (phase == 10)
                {
                    if (!File.Exists(Path.Combine(pairDirectory, "guest-ready"))) return false;
                    client.Send(new { type = "terrain_peers" });
                    var peers = client.Read("terrain_peers")["peers"] as JArray;
                    if (peers == null || peers.Count != 1) throw new InvalidOperationException("Paired room does not contain exactly one guest.");
                    other = (string)peers[0]; if (!Guid.TryParseExact(other, "D", out _)) throw new InvalidDataException("Invalid paired guest identity.");
                    StartRequest(baseline);
                    var patch = ReceivePatch(Frame(baseline));
                    client.Read("terrain_done");
                    var plan = patch.Analyze(Frame(baseline));
                    if (plan.Conflicts.Count != 0 || plan.Applied == 0) throw new InvalidDataException("First paired patch did not merge.");
                    pending = Values(plan.Proposed()); RequireUnsaved();
                    NativeTerrainTrial.ApplyTestValues(scene, SceneName, baseline, pending, log);
                    phase = 11; Pause(2000); return false;
                }
                if (phase == 11)
                {
                    if (Difference(pending, NativeTerrainTrial.CaptureTestLayer(scene, log)) != 0) throw new InvalidOperationException("Paired owner apply did not match.");
                    client.Send(new { type = "terrain_finish", requestId = request, targetPeerId = other });
                    client.Read("terrain_finish_ack"); baseline = pending; pending = null;
                    log("paired owner applied and acknowledged the guest's unsaved paint");
                    NativeTerrainTrial.EraseOne(scene, log); phase = 12; Pause(2000); return false;
                }
                if (phase == 12)
                {
                    pending = NativeTerrainTrial.CaptureTestLayer(scene, log);
                    if (Difference(baseline, pending) == 0) throw new InvalidOperationException("Paired owner erase did not change samples.");
                    RequireUnsaved(); StartRequest(baseline); client.Read("terrain_done");
                    SendPatch(TerrainPaintPatch.FromDifference(Frame(baseline), Frame(pending)));
                    client.Send(new { type = "terrain_finish", requestId = request, targetPeerId = other });
                    client.Read("terrain_finish_ack"); Expected = pending; phase = 13;
                    log("paired owner's unsaved erase was acknowledged by the other editor"); return true;
                }
            }
            return phase == 5 || phase == 13;
        }
        private void Connect(bool isOwner)
        {
            int port;
            if (!int.TryParse(Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOM_PORT"), out port) || port < 1 || port > 65535)
                throw new InvalidOperationException("Missing isolated paired-test room.");
            string key = Environment.GetEnvironmentVariable("FORGELINK_ROOM_KEY");
            string token = isOwner ? Environment.GetEnvironmentVariable("FORGELINK_OWNER_TOKEN") : null;
            if (string.IsNullOrEmpty(key) || (isOwner && string.IsNullOrEmpty(token))) throw new InvalidOperationException("Missing isolated room credentials.");
            client = new TrialRoomTransfer.Client(port, key, token, 30000);
            self = Id(client.Snapshot, "peerId");
            if ((bool)client.Snapshot["isOwner"] != isOwner) throw new InvalidDataException("Invalid isolated room role.");
        }
        private void StartRequest(float[] shared)
        {
            request = Guid.NewGuid().ToString("D");
            client.Send(new { type = "terrain_request", requestId = request, targetPeerId = other, sha256 = Fingerprint(shared) });
            client.Read("terrain_request_started");
        }
        private void RequireBaseline(JObject message, float[] shared)
        {
            if ((string)message["baselineSha256"] != Fingerprint(shared)) throw new InvalidDataException("Paired test baselines differ.");
        }
        private void SendPatch(TerrainPaintPatch patch)
        {
            var sender = new TerrainPaintTransferSender(patch); var d = sender.Descriptor;
            client.Send(new { type = "terrain_begin", requestId = request, targetPeerId = other, transferId = d.Id,
                nodeX = d.NodeX, nodeY = d.NodeY, size = d.Size, sha256 = d.Sha256, transferVersion = d.Version });
            client.Read("terrain_ready");
            while (!sender.Complete)
            {
                int offset; byte[] bytes = sender.Next(out offset);
                client.Send(new { type = "terrain_chunk", requestId = request, targetPeerId = other, transferId = d.Id, offset, data = Convert.ToBase64String(bytes) });
                if ((int)client.Read("terrain_chunk_ack")["offset"] != checked(offset + bytes.Length)) throw new InvalidDataException("Paired chunk acknowledgement mismatch.");
            }
            client.Send(new { type = "terrain_end", requestId = request, targetPeerId = other, transferId = d.Id });
            client.Read("terrain_complete");
        }
        private TerrainPaintPatch ReceivePatch(TerrainPaintFrame layout)
        {
            JObject begin = client.Read("terrain_begin");
            if (Id(begin, "fromPeerId") != other || Id(begin, "requestId") != request) throw new InvalidDataException("Paired transfer identity mismatch.");
            var d = new TerrainTransferDescriptor { Version = (int)begin["transferVersion"], Id = Id(begin, "transferId"), NodeX = (int)begin["nodeX"],
                NodeY = (int)begin["nodeY"], Size = (int)begin["size"], Sha256 = (string)begin["sha256"] };
            var receiver = new TerrainPaintTransferReceiver(d, layout); int offset = 0;
            client.Send(new { type = "terrain_ready", requestId = request, targetPeerId = other, transferId = d.Id });
            while (offset < d.Size)
            {
                JObject message = client.Read("terrain_chunk");
                if ((int)message["offset"] != offset) throw new InvalidDataException("Paired chunk order mismatch.");
                byte[] bytes = Convert.FromBase64String((string)message["data"]); receiver.Append(offset, bytes); offset = checked(offset + bytes.Length);
                client.Send(new { type = "terrain_chunk_ack", requestId = request, targetPeerId = other, transferId = d.Id, offset });
            }
            client.Read("terrain_end"); var patch = receiver.Finish();
            client.Send(new { type = "terrain_complete", requestId = request, targetPeerId = other, transferId = d.Id });
            return patch;
        }
        private TerrainPaintFrame Frame(float[] values)
        { return new TerrainPaintFrame(1, 1, side, side, schema, new[] { 2 }, new[] { values }); }
        private static float[] Values(TerrainPaintFrame frame)
        { var result = new float[frame.Samples]; for (int i = 0; i < result.Length; i++) result[i] = frame.Get(2, i); return result; }
        private static int Difference(float[] a, float[] b)
        { if (a == null || b == null || a.Length != b.Length) throw new InvalidDataException("Paired sample lengths differ."); int n = 0; for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) n++; return n; }
        private string Fingerprint(float[] values)
        {
            byte[] prefix = Encoding.ASCII.GetBytes(schema); byte[] bytes = new byte[checked(prefix.Length + values.Length * 4)];
            Buffer.BlockCopy(prefix, 0, bytes, 0, prefix.Length); Buffer.BlockCopy(values, 0, bytes, prefix.Length, values.Length * 4);
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }
        private static string FileHash(string path)
        { using (var sha = SHA256.Create()) using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) return BitConverter.ToString(sha.ComputeHash(file)); }
        private void RequireUnsaved()
        { if (FileHash(terrainFile) != originalTerrainHash) throw new InvalidOperationException("Paired source file was saved before synchronization."); }
        private void WriteReady(string name) { File.WriteAllText(Path.Combine(pairDirectory, name), "ready"); }
        private void Pause(int milliseconds) { nextTick = Stopwatch.GetTimestamp() + Stopwatch.Frequency * milliseconds / 1000; }
        private static string Id(JObject message, string property)
        { string value = (string)message[property]; if (!Guid.TryParseExact(value, "D", out Guid id) || id == Guid.Empty || id.ToString("D") != value) throw new InvalidDataException("Invalid paired message identity."); return value; }
        public void Dispose() { client?.Dispose(); client = null; }
    }
}
