using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ForgeLink.Protocol;

namespace ForgeLink.Editor
{
    internal sealed class RoomConnection : IDisposable
    {
        private readonly BlockingCollection<string> outgoing = new BlockingCollection<string>(256);
        private readonly ConcurrentQueue<JObject> incoming = new ConcurrentQueue<JObject>();
        private TcpClient socket;
        private volatile bool closed;
        private int queued;
        public string Failure { get; private set; }

        public void Start(string address, int port, string key, string scene, string ownerToken = null, string displayName = null)
        {
            var thread = new Thread(() => Run(address, port, key, scene, ownerToken, displayName)) { IsBackground = true, Name = "ForgeLink network" };
            thread.Start();
        }
        public bool Send(object message)
        {
            if (closed || outgoing.IsAddingCompleted) return false;
            try { return outgoing.TryAdd(JsonConvert.SerializeObject(message)); }
            catch (InvalidOperationException) { return false; }
        }
        public bool TryRead(out JObject message)
        {
            if (incoming.TryDequeue(out message)) { Interlocked.Decrement(ref queued); return true; }
            return false;
        }
        public bool Closed => closed;
        public bool HasPendingMessages => !incoming.IsEmpty;
        public bool CanQueue => !closed && !outgoing.IsAddingCompleted && outgoing.Count < 128;
        private void Run(string address, int port, string key, string scene, string ownerToken, string displayName)
        {
            try
            {
                // Guest hello can be queued behind up to 40 seconds of Steam
                // negotiation before the host can even begin its snapshot.
                socket = new TcpClient { NoDelay = true, ReceiveTimeout = ownerToken == null ? 75000 : 45000 };
                var connect = socket.BeginConnect(address, port, null, null);
                using (var wait = connect.AsyncWaitHandle)
                    if (!wait.WaitOne(TimeSpan.FromSeconds(8))) throw new IOException("Connection timed out");
                socket.EndConnect(connect);
                if (closed) { socket.Close(); return; }
                var stream = socket.GetStream();
                var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
                writer.WriteLine(JsonConvert.SerializeObject(new { type = "hello", protocol = VersionInfo.Protocol,
                    modVersion = VersionInfo.ModVersion, gameVersion = VersionInfo.GameVersion, key, scene, ownerToken, displayName }));
                var sender = new Thread(() => WriteLoop(writer)) { IsBackground = true, Name = "ForgeLink sender" };
                sender.Start();
                using (var reader = new StreamReader(stream, Encoding.UTF8, false, 4096, true))
                {
                    // Snapshots may be larger than operation messages, but must remain bounded.
                    while (!closed)
                    {
                        var line = ReadLineBounded(reader, 4 * 1024 * 1024);
                        if (line == null) throw new IOException("Room closed the connection");
                        if (Interlocked.Increment(ref queued) > 1024) throw new IOException("Incoming queue is full");
                        incoming.Enqueue(JObject.Parse(line));
                        socket.ReceiveTimeout = 0;
                    }
                }
            }
            catch (Exception ex) { if (!closed) Failure = ex.Message; }
            finally { Dispose(); }
        }
        private void WriteLoop(StreamWriter writer)
        {
            try { foreach (var line in outgoing.GetConsumingEnumerable()) writer.WriteLine(line); }
            catch (Exception ex) { if (!closed) Failure = ex.Message; Dispose(); }
        }
        private static string ReadLineBounded(StreamReader reader, int limit)
        {
            var line = new StringBuilder();
            while (true)
            {
                int c = reader.Read();
                if (c < 0) { if (line.Length != 0) throw new IOException("Truncated room message"); return null; }
                if (c == '\n') return line.ToString();
                if (line.Length >= limit) throw new IOException("Room message is too large");
                line.Append((char)c);
            }
        }
        public void Dispose()
        {
            closed = true;
            try { outgoing.CompleteAdding(); } catch (InvalidOperationException) { }
            try { socket?.Close(); } catch (IOException) { }
        }
    }
}
