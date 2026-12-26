using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using ForgeLink.Protocol;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ForgeLink.TerrainEditorTrial
{
    // Isolated trial only. Two loopback clients exercise the actual room relay;
    // they do not create a Steam room or connect to another user's computer.
    internal sealed class TrialRoomTransfer : IDisposable
    {
        private Client owner, guest;
        private string ownerId, guestId, request;
        private bool finished;
        public TerrainPaintPatch Received { get; private set; }
        public TrialRoomTransfer(TerrainPaintPatch patch, TerrainPaintFrame layout, Action<string> log)
        {
            int port;
            string key = Environment.GetEnvironmentVariable("FORGELINK_ROOM_KEY");
            string ownerToken = Environment.GetEnvironmentVariable("FORGELINK_OWNER_TOKEN");
            if (!int.TryParse(Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOM_PORT"), out port) || port < 1 || port > 65535 ||
                string.IsNullOrEmpty(key) || string.IsNullOrEmpty(ownerToken)) throw new InvalidOperationException("Isolated room configuration is unavailable.");
            try
            {
                owner = new Client(port, key, ownerToken); guest = new Client(port, key, null);
                ownerId = (string)owner.Snapshot["peerId"]; guestId = (string)guest.Snapshot["peerId"];
                if (!(bool)owner.Snapshot["isOwner"] || (bool)guest.Snapshot["isOwner"]) throw new InvalidDataException("Isolated room owner check failed.");
                request = Guid.NewGuid().ToString("D");
                owner.Send(new { type = "terrain_request", requestId = request, targetPeerId = guestId, sha256 = layout.Schema });
                owner.Read("terrain_request_started"); guest.Read("terrain_request");
                var sender = new TerrainPaintTransferSender(patch); var descriptor = sender.Descriptor;
                guest.Send(new { type = "terrain_begin", requestId = request, targetPeerId = ownerId, transferId = descriptor.Id,
                    nodeX = descriptor.NodeX, nodeY = descriptor.NodeY, size = descriptor.Size, sha256 = descriptor.Sha256, transferVersion = descriptor.Version });
                JObject begin = owner.Read("terrain_begin");
                var receiver = new TerrainPaintTransferReceiver(new TerrainTransferDescriptor {
                    Version = (int)begin["transferVersion"], Id = (string)begin["transferId"], NodeX = (int)begin["nodeX"], NodeY = (int)begin["nodeY"],
                    Size = (int)begin["size"], Sha256 = (string)begin["sha256"] }, layout);
                owner.Send(new { type = "terrain_ready", requestId = request, targetPeerId = guestId, transferId = descriptor.Id });
                guest.Read("terrain_ready"); int chunks = 0;
                while (!sender.Complete)
                {
                    int offset; byte[] bytes = sender.Next(out offset);
                    guest.Send(new { type = "terrain_chunk", requestId = request, targetPeerId = ownerId, transferId = descriptor.Id,
                        offset, data = Convert.ToBase64String(bytes) });
                    JObject incoming = owner.Read("terrain_chunk");
                    receiver.Append((int)incoming["offset"], Convert.FromBase64String((string)incoming["data"]));
                    int next = checked(offset + bytes.Length);
                    owner.Send(new { type = "terrain_chunk_ack", requestId = request, targetPeerId = guestId, transferId = descriptor.Id, offset = next });
                    if ((int)guest.Read("terrain_chunk_ack")["offset"] != next) throw new InvalidDataException("Isolated room chunk acknowledgement mismatch.");
                    chunks++;
                }
                guest.Send(new { type = "terrain_end", requestId = request, targetPeerId = ownerId, transferId = descriptor.Id });
                owner.Read("terrain_end"); Received = receiver.Finish();
                owner.Send(new { type = "terrain_complete", requestId = request, targetPeerId = guestId, transferId = descriptor.Id });
                guest.Read("terrain_complete");
                guest.Send(new { type = "terrain_done", requestId = request, targetPeerId = ownerId }); owner.Read("terrain_done");
                log("real loopback room received " + chunks + " checked terrain chunks; waiting for editor apply");
            }
            catch { Dispose(); throw; }
        }
        public void ConfirmApplied()
        {
            if (finished) throw new InvalidOperationException("Isolated room transfer was already completed.");
            owner.Send(new { type = "terrain_finish", requestId = request, targetPeerId = guestId });
            guest.Read("terrain_finish");
            guest.Send(new { type = "terrain_finish_ack", requestId = request, targetPeerId = ownerId });
            owner.Read("terrain_finish_ack"); finished = true;
        }
        public void Dispose() { guest?.Dispose(); owner?.Dispose(); guest = null; owner = null; }
        internal sealed class Client : IDisposable
        {
            private readonly TcpClient socket;
            private readonly StreamReader reader;
            private readonly StreamWriter writer;
            public JObject Snapshot { get; }
            public Client(int port, string key, string ownerToken, int timeoutMilliseconds = 5000)
            {
                socket = new TcpClient { NoDelay = true, ReceiveTimeout = timeoutMilliseconds, SendTimeout = timeoutMilliseconds };
                try
                {
                    socket.Connect(IPAddress.Loopback, port);
                    NetworkStream stream = socket.GetStream();
                    reader = new StreamReader(stream, new UTF8Encoding(false), false, 4096, true);
                    writer = new StreamWriter(stream, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
                    Send(new { type = "hello", protocol = VersionInfo.Protocol, modVersion = VersionInfo.ModVersion,
                        gameVersion = VersionInfo.GameVersion, key, scene = "forgelink_trial_scene", ownerToken });
                    Snapshot = Read("snapshot");
                }
                catch { socket.Dispose(); throw; }
            }
            public void Send(object message) { writer.WriteLine(JsonConvert.SerializeObject(message)); }
            public JObject Read(string expected)
            {
                string text = reader.ReadLine();
                if (text == null || text.Length > 32768) throw new IOException("Isolated room disconnected or sent an oversized line.");
                var value = JObject.Parse(text);
                if ((string)value["type"] != expected) throw new InvalidDataException("Unexpected isolated room message: " + (string)value["type"]);
                return value;
            }
            public void Dispose() { try { writer?.Dispose(); } finally { try { reader?.Dispose(); } finally { socket.Dispose(); } } }
        }
    }
}
