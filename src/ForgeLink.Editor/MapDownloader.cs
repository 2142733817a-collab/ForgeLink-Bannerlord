using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using ForgeLink.Protocol;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ForgeLink.Editor
{
    internal sealed class DownloadedMap
    {
        public string StagingDirectory;
        public MapManifest Manifest;
    }

    // Runs on a worker thread over a loopback TCP bridge; the external transport
    // is Steam. Neither the bearer key nor Steam ID is written to disk or logs.
    internal static class MapDownloader
    {
        internal const int MaxRetries = 2;
        private sealed class RoomBusyException : InvalidOperationException
        {
            public RoomBusyException() : base("房主正在保存地图或向其他人发送地图，请稍后重试。") { }
        }

        public static DownloadedMap Download(int port, string key, string stagingRoot, CancellationToken cancel,
            Action<long, long> progress = null, Func<int, int> reconnect = null)
        {
            // One worker owns the staging files for the whole download. A new
            // connection always authenticates and rechecks the manifest first.
            MapStaging staging = null;
            Guid downloadId = Guid.NewGuid();
            try
            {
                for (int attempt = 0; ; attempt++)
                {
                    cancel.ThrowIfCancellationRequested();
                    try { return DownloadAttempt(port, key, stagingRoot, cancel, progress, ref staging, downloadId); }
                    catch (Exception ex) when (reconnect != null && attempt < MaxRetries &&
                        (ex is SocketException || ex is EndOfStreamException || ex is RoomBusyException ||
                         ex is IOException && ex.InnerException is SocketException))
                    {
                        cancel.ThrowIfCancellationRequested();
                        port = reconnect(attempt + 1);
                    }
                }
            }
            finally { staging?.Dispose(); }
        }

        private static DownloadedMap DownloadAttempt(int port, string key, string stagingRoot, CancellationToken cancel,
            Action<long, long> progress, ref MapStaging staging, Guid downloadId)
        {
            if (port < 1 || port > 65535 || string.IsNullOrEmpty(key)) throw new ArgumentException("地图下载连接参数无效");
            using (var socket = new TcpClient { NoDelay = true, ReceiveTimeout = 120000, SendTimeout = 30000 })
            using (cancel.Register(() => { try { socket.Close(); } catch { } }))
            {
                cancel.ThrowIfCancellationRequested();
                var connection = socket.BeginConnect(IPAddress.Loopback, port, null, null);
                using (connection.AsyncWaitHandle)
                {
                    int signaled = WaitHandle.WaitAny(new[] { connection.AsyncWaitHandle, cancel.WaitHandle }, TimeSpan.FromSeconds(8));
                    if (signaled == 1) throw new OperationCanceledException(cancel);
                    if (signaled == WaitHandle.WaitTimeout) throw new IOException("地图下载连接超时", new SocketException((int)SocketError.TimedOut));
                    socket.EndConnect(connection);
                }
                using (var stream = socket.GetStream())
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false), 4096, true) { AutoFlush = true })
                using (var reader = new StreamReader(stream, new UTF8Encoding(false, true), false, 4096, true))
                {
                    writer.WriteLine(JsonConvert.SerializeObject(new { type = "map_download", protocol = VersionInfo.Protocol,
                        modVersion = VersionInfo.ModVersion, gameVersion = VersionInfo.GameVersion, key, downloadId }));
                    JObject first = ReadMessage(reader, cancel);
                    ThrowIfError(first);
                    if ((string)first["type"] != "map_manifest" || !(first["manifest"] is JObject manifestJson)) throw new InvalidDataException("房主未发送有效地图清单");
                    var manifest = manifestJson.ToObject<MapManifest>();
                    MapTransfer.ValidateManifest(manifest);
                    cancel.ThrowIfCancellationRequested();
                    bool resumable = first["resumeSupported"]?.Type == JTokenType.Boolean && (bool)first["resumeSupported"];
                    if (!resumable || staging == null || !MapTransfer.SameFiles(staging.Manifest, manifest))
                    {
                        staging?.Dispose();
                        staging = new MapStaging(stagingRoot, manifest);
                    }
                    long received = staging.Received, confirmed = received;
                    writer.WriteLine(JsonConvert.SerializeObject(new { type = "map_request_files", transferKind = MapTransfer.WindowedTransfer,
                        fileIndex = staging.NextFile, offset = received }));
                    progress?.Invoke(received, manifest.TotalBytes);
                    while (true)
                    {
                        JObject message = ReadMessage(reader, cancel);
                        ThrowIfError(message);
                        string type = (string)message["type"];
                        if (type == "map_checkpoint")
                        {
                            if (message["offset"]?.Type != JTokenType.Integer || (long)message["offset"] != received ||
                                received - confirmed < MapTransfer.WindowBytes)
                                throw new InvalidDataException("地图接收进度不一致");
                            writer.WriteLine(JsonConvert.SerializeObject(new { type = "map_progress", offset = received }));
                            confirmed = received;
                        }
                        else if (type == "map_chunk" || type == "map_deflate")
                        {
                            if (message["index"]?.Type != JTokenType.Integer || message["offset"]?.Type != JTokenType.Integer || message["data"]?.Type != JTokenType.String)
                                throw new InvalidDataException("地图分片格式无效");
                            string encoded = (string)message["data"];
                            if (encoded.Length > ((MapTransfer.MaxChunkBytes + 2) / 3) * 4) throw new InvalidDataException("地图分片过大");
                            byte[] data;
                            try { data = Convert.FromBase64String(encoded); } catch (FormatException) { throw new InvalidDataException("地图分片编码无效"); }
                            if (type == "map_deflate")
                            {
                                if (message["size"]?.Type != JTokenType.Integer) throw new InvalidDataException("缺少地图分片长度");
                                data = InflateChunk(data, (int)message["size"]);
                            }
                            staging.Write((int)message["index"], (long)message["offset"], data);
                            received += data.Length;
                            progress?.Invoke(received, manifest.TotalBytes);
                        }
                        else if (type == "map_file_end")
                        {
                            if (message["index"]?.Type != JTokenType.Integer) throw new InvalidDataException("地图文件结束标记无效");
                            staging.FinishFile((int)message["index"]);
                        }
                        else if (type == "map_complete")
                        {
                            if (received != manifest.TotalBytes) throw new InvalidDataException("地图下载大小不匹配");
                            string root = staging.Finish();
                            // Persist no credential: only the verified file manifest.
                            File.WriteAllText(Path.Combine(root, ".forgelink-incoming"), JsonConvert.SerializeObject(manifest, Formatting.Indented));
                            // Explicit receipt keeps the host's Steam connection
                            // alive until all bytes have actually arrived.
                            writer.WriteLine(JsonConvert.SerializeObject(new { type = "map_ack" }));
                            JObject acknowledgement = ReadMessage(reader, cancel);
                            ThrowIfError(acknowledgement);
                            if ((string)acknowledgement["type"] != "map_acknowledged")
                                throw new InvalidDataException("房主未确认地图接收完成");
                            writer.WriteLine(JsonConvert.SerializeObject(new { type = "map_done" }));
                            staging.Commit();
                            return new DownloadedMap { StagingDirectory = root, Manifest = manifest };
                        }
                        else throw new InvalidDataException("未知的地图下载消息");
                    }
                }
            }
        }
        internal static byte[] InflateChunk(byte[] packed, int size)
        {
            if (size < 1 || size > MapTransfer.MaxChunkBytes || packed.Length == 0 || packed.Length > MapTransfer.MaxChunkBytes)
                throw new InvalidDataException("地图压缩分片长度无效");
            var bytes = new byte[size];
            using (var source = new MemoryStream(packed, false))
            using (var decoder = new DeflateStream(source, CompressionMode.Decompress))
            {
                int offset = 0;
                while (offset < size)
                {
                    int count = decoder.Read(bytes, offset, size - offset);
                    if (count == 0) throw new InvalidDataException("地图压缩分片不完整");
                    offset += count;
                }
                if (decoder.ReadByte() != -1) throw new InvalidDataException("地图解压长度超出声明");
            }
            return bytes;
        }
        private static void ThrowIfError(JObject message)
        {
            string type = (string)message["type"], code = (string)message["code"];
            if (type == "error") throw new InvalidOperationException(code == "handshake_rejected" ? "地图下载被拒绝：请检查房间码和版本。" : "房间拒绝地图下载。");
            if (type != "map_error") return;
            if (code == "map_busy") throw new RoomBusyException();
            if (code == "incomplete_flora") throw new InvalidOperationException(IncompleteFloraException.Text);
            throw new InvalidOperationException(code == "map_not_saved" ? "房主尚未保存地图，请房主先手动保存并重新创建房间。" :
                "房主地图不可用或传输期间发生变化，请保存后重试。");
        }
        private static JObject ReadMessage(StreamReader reader, CancellationToken cancel)
        {
            var line = new StringBuilder();
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                int c;
                try { c = reader.Read(); }
                catch (IOException ex) when (ex.InnerException is SocketException socket && socket.SocketErrorCode == SocketError.TimedOut)
                {
                    cancel.ThrowIfCancellationRequested();
                    throw new IOException("地图传输连续 120 秒未收到数据。请双方保持编辑器正常刷新，检查 Steam 连接后重试。", ex);
                }
                if (c < 0) throw new EndOfStreamException("地图下载连接中断");
                if (c == '\n') break;
                if (line.Length >= 4 * 1024 * 1024) throw new InvalidDataException("地图消息过大");
                line.Append((char)c);
            }
            try { return JObject.Parse(line.ToString()); }
            catch (JsonException) { throw new InvalidDataException("地图消息格式无效"); }
        }
    }
}
