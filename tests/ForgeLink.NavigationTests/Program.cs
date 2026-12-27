using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using ForgeLink.Editor;
using ForgeLink.Protocol;
using Newtonsoft.Json.Linq;

internal static class Program
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
    private static void Reject(Action operation)
    {
        try { operation(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Invalid navigation data accepted");
    }

    private static NavigationMeshData Mesh(int faces, int id = 4)
    {
        using var memory = new MemoryStream();
        using var writer = new BinaryWriter(memory);
        writer.Write(NavigationMeshData.Magic);
        writer.Write(faces * 3);
        var heights = new Random(47);
        for (int i = 0; i < faces; i++)
            for (int j = 0; j < 3; j++)
            {
                writer.Write((float)((i % 256) * 2 + (j == 1 ? 1 : 0)));
                writer.Write((float)((i / 256) * 2 + (j == 2 ? 1 : 0)));
                writer.Write(heights.NextSingle() + 8);
            }
        writer.Write(faces * 3);
        for (int i = 0; i < faces; i++)
            for (int j = 0; j < 3; j++)
            {
                writer.Write(-1); writer.Write(i * 3 + j); writer.Write(i * 3 + (j + 1) % 3);
                writer.Write(-1L); writer.Write(0);
            }
        writer.Write(faces);
        for (int i = 0; i < faces; i++)
        {
            writer.Write(3);
            for (int j = 0; j < 6; j++) writer.Write(i * 3 + j % 3);
            writer.Write(2); writer.Write(0); writer.Write(i == 0 ? id : 2);
            writer.Write(0f); writer.Write(-1); writer.Write((byte)0);
        }
        writer.Write(32);
        writer.Write(new byte[256]);
        return NavigationMeshData.Parse(memory.ToArray());
    }
    private static void Codec()
    {
        var empty = NavigationMeshData.Empty();
        var one = Mesh(1);
        var many = Mesh(6400);
        Check(empty.Hash == Mesh(0).Hash, "Empty hash mismatch");
        foreach (var basis in new[] {null, empty, one, many})
            foreach (var sample in new[] {empty, one, many, Mesh(6400, 17)})
            {
                var packed = NavigationTransfer.Encode(sample, basis);
                var decoded = NavigationTransfer.Decode(packed, sample.Bytes.Length, sample.Hash, basis);
                Check(sample.Bytes.SequenceEqual(decoded.Bytes), "Full or patch mismatch");
            }
        int change = NavigationTransfer.Encode(Mesh(6400, 17), many).Length;
        int complete = NavigationTransfer.Encode(many, null).Length;
        Check(change < complete / 8 && complete > NavigationTransfer.Window * NavigationTransfer.Chunk, "Poor patch or small test");
        foreach (var pair in new[] { (0,0), (4,int.MaxValue), (8,0x7f800000), (44,-1), (52,4), (56,0),
            (120,0), (124,int.MaxValue), (128,7), (132,3), (136,0), (144,2), (152,1), (156,3), (160,-1),
            (164,0x7fc00000), (172,2), (173,31), (177,1), (181,1) })
        {
            var data = (byte[])one.Bytes.Clone();
            BitConverter.GetBytes(pair.Item2).CopyTo(data, pair.Item1);
            Reject(() => NavigationMeshData.Parse(data));
        }
        Reject(() => NavigationMeshData.Parse(one.Bytes[..^1]));
        Reject(() => NavigationMeshData.Parse(one.Bytes.Append((byte)0).ToArray()));
        var raw = NavigationTransfer.Encode(one, null);
        Reject(() => NavigationTransfer.Decode(raw, one.Bytes.Length, empty.Hash, null));
        Reject(() => NavigationTransfer.Decode(raw, one.Bytes.Length - 1, one.Hash, null));
        Reject(() => NavigationTransfer.Decode(raw, one.Bytes.Length + 1, one.Hash, null));
        Reject(() => NavigationTransfer.Decode(raw, one.Bytes.Length, one.Hash, many));
        Reject(() => NavigationTransfer.Append(new byte[8], 0, 1, Convert.ToBase64String(new byte[8])));
        Console.WriteLine($"PASS codec, invalid topology, wrong base, truncation. One face ID update {change} vs {complete} bytes.");
    }

    private sealed class Editor : IDisposable
    {
        internal readonly RoomConnection Net = new();
        internal NavigationMeshData Mesh;
        internal NavigationSynchronizer Sync;
        internal string Id;
        internal int Applied, SentChunks;
        internal bool BlockApply, BlockChunks, Closed;
        private readonly bool owner;
        private readonly string resume;
        internal Editor(int port, bool owner, NavigationMeshData mesh, string resume = null)
        {
            Mesh = mesh; this.owner = owner; this.resume = resume;
            Net.Start("127.0.0.1", port, "navigation-room-test", "ft_nav_test", owner ? "navigation-owner-test" : null);
        }
        private void Send(object data)
        {
            if ((string)JObject.FromObject(data)["type"] == "nav_chunk")
            {
                if (BlockChunks && SentChunks >= 1) return;
                SentChunks++;
            }
            Check(Net.Send(data), "Cannot send");
        }
        internal void Tick()
        {
            if (Closed) return;
            if (Net.Closed) throw new Exception(Net.Failure ?? "Test connection closed");
            while (Net.TryRead(out var m))
            {
                string type = (string)m["type"];
                if (type == "snapshot")
                {
                    Id = (string)m["peerId"];
                    Check(owner == (bool)m["isOwner"], "Authentication mismatch");
                    Send(new { type = "peer_ready" });
                    Sync = new NavigationSynchronizer(owner, Id, () => Mesh, (previous, proposed) =>
                    {
                        Check(Mesh.Hash == previous && !BlockApply, "Would overwrite an unconfirmed edit");
                        Mesh = proposed; Applied++;
                    }, Send, () => Net.CanQueue, () => !BlockApply, resume);
                }
                else if (type == "error") throw new Exception("Room rejected " + m["code"]);
                else if (type.StartsWith("nav_", StringComparison.Ordinal)) Sync.Handle(m);
            }
            Sync?.Tick();
        }
        public void Dispose() { if (Closed) return; Closed = true; Net.Dispose(); }
    }
    private static void Room(string path)
    {
        using var reserve = new TcpListener(IPAddress.Loopback, 0);
        reserve.Start(); int port = ((IPEndPoint)reserve.LocalEndpoint).Port; reserve.Stop();
        var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[]{Path.GetFullPath(path), "127.0.0.1", port.ToString(), "ft_nav_test"}) info.ArgumentList.Add(arg);
        info.Environment["FORGELINK_ROOM_KEY"] = "navigation-room-test";
        info.Environment["FORGELINK_OWNER_TOKEN"] = "navigation-owner-test";
        using var server = Process.Start(info);
        try
        {
            var watch = Stopwatch.StartNew();
            while (true)
            {
                try { using var check = new TcpClient(); check.Connect(IPAddress.Loopback, port); break; }
                catch (SocketException) { if (watch.ElapsedMilliseconds > 8000 || server.HasExited) throw; Thread.Sleep(30); }
            }
            var empty = NavigationMeshData.Empty();
            using var owner = new Editor(port, true, empty);
            using var guest = new Editor(port, false, empty);
            using var other = new Editor(port, false, empty);
            var editors = new List<Editor>{owner,guest,other};
            bool Free() => editors.All(e => e.Closed || e.Sync?.CanRequest == true);
            void Until(Func<bool> done, string step)
            {
                var timer = Stopwatch.StartNew();
                do
                {
                    foreach (var e in editors) e.Tick();
                    Check(editors.Count(e => !e.Closed && e.Sync?.Editing == true) <= 1, "Double grant " + step);
                    if (done()) return;
                    if (timer.ElapsedMilliseconds > 12000)
                        throw new Exception("Timeout: " + step + " " + string.Join(" / ", editors.Select(e =>
                            e.Sync?.Progress + " v" + e.Sync?.Revision + " owns=" + e.Sync?.Owns + " busy=" + e.Sync?.Busy)));
                    Thread.Sleep(2);
                } while (true);
            }
            Until(Free, "initial roster");
            Check(guest.Sync.Acquire() && other.Sync.Acquire(), "Both should be able to request when idle");
            Until(() => editors.All(e => e.Sync.Holder != null), "simultaneous acquisition");
            var first = guest.Sync.Editing ? guest : other;
            var second = first == guest ? other : guest;
            Check(!second.Sync.Acquire() && !owner.Sync.Acquire() && first.Sync.Editing, "Guest did not exclude the other editors");
            first.Mesh = Mesh(8000);
            owner.BlockApply = true;
            first.Sync.Release();
            Until(() => second.Mesh.Hash == first.Mesh.Hash && first.Sync.Revision == 2, "live distribution");
            Check(!owner.Sync.CanRequest && !second.Sync.CanRequest && first.Sync.Owns, "Premature handoff before host write");
            owner.BlockApply = false;
            Until(Free, "handoff after acknowledgment");
            Check(owner.Mesh.Hash == first.Mesh.Hash && first.SentChunks > NavigationTransfer.Window, "Large upload failed");
            Console.WriteLine("PASS simultaneous guest requests, one writer, multi-window update, owner acknowledgment before handoff.");
            Check(owner.Sync.Acquire(), "Owner should acquire");
            Until(() => owner.Sync.Editing && !first.Sync.CanRequest && !second.Sync.CanRequest, "owner acquisition");
            owner.Mesh = Mesh(8000, 63);
            Until(() => first.Mesh.Hash == owner.Mesh.Hash && second.Mesh.Hash == owner.Mesh.Hash, "live property change");
            Check(owner.Sync.Editing && owner.SentChunks < 5, "Expected live patch while retaining lease");
            using var late = new Editor(port, false, empty);
            editors.Add(late);
            Until(() => late.Sync?.Ready == true, "late join");
            Check(late.Mesh.Hash == owner.Mesh.Hash && !late.Sync.CanRequest, "Late join skipped latest mesh or lock");
            owner.Sync.Release();
            Until(Free, "owner release");
            Check(second.Sync.Acquire(), "Handoff failed");
            Until(() => second.Sync.Editing && !owner.Sync.CanRequest, "second guest acquisition");
            second.Mesh = empty;
            second.Sync.Release();
            Until(Free, "delete");
            Check(editors.All(e => e.Mesh.Hash == empty.Hash), "Delete failed");
            Console.WriteLine("PASS owner edit, live face ID patch, late join, second guest takeover and deletion.");
            Check(late.Sync.Acquire(), "Missing lease before departure");
            Until(() => late.Sync.Editing && !owner.Sync.CanRequest, "disconnect acquisition");
            late.BlockChunks = true; late.SentChunks = 0; late.Mesh = Mesh(8000, 81);
            Until(() => late.SentChunks == 1, "begin partial upload");
            Until(() => owner.Sync.Busy, "host sees pending transfer before saving");
            string baseline = late.Sync.ResumeHash;
            var unfinished = late.Mesh;
            late.Dispose();
            Until(Free, "release lost connection");
            Check(owner.Mesh.Hash == empty.Hash && first.Mesh.Hash == empty.Hash, "Partial upload changed live mesh");
            Check(first.Sync.Acquire(), "Could not acquire after lost connection");
            Until(() => first.Sync.Editing && !owner.Sync.CanRequest, "last acquisition");
            first.Mesh = Mesh(4);
            owner.Sync.RequestFinalSync();
            Until(() => owner.Sync.Settled && !first.Sync.Owns && first.Mesh.Hash == owner.Mesh.Hash, "owner closing");
            Check(!second.Sync.CanRequest, "Granted a lock while closing");
            owner.Sync.CancelFinalSync();
            Until(Free, "cancel close");
            Console.WriteLine("PASS incomplete upload discarded, released on disconnect, final edit drained on host close, cancel and resume.");
            for (int attempt = 0; attempt < 2; attempt++)
            {
                using var reconnect = new Editor(port, false, unfinished, baseline);
                Until(() =>
                {
                    try { reconnect.Tick(); }
                    catch (IOException ex) when (ex.Message.Contains("Unacknowledged local navigation"))
                    {
                        return true;
                    }
                    return false;
                }, "retain unconfirmed edit on reconnect " + attempt);
                Check(reconnect.Sync.LocalAtRisk && reconnect.Applied == 0 && reconnect.Mesh.Hash == unfinished.Hash &&
                    reconnect.Sync.ResumeHash == empty.Hash, "An unconfirmed edit became the recovery baseline");
                baseline = reconnect.Sync.ResumeHash;
            }
            using var healthy = new Editor(port, false, empty, baseline);
            editors.Add(healthy);
            Until(Free, "catch up after a clean reconnect");
            Check(healthy.Mesh.Hash == owner.Mesh.Hash && !healthy.Sync.LocalAtRisk && healthy.Applied == 1, "Clean reconnect failed");
            Console.WriteLine("PASS two interrupted reconnects keep the unsent local mesh, clean reconnect catches up.");
        }
        finally
        {
            if (!server.HasExited) server.Kill(true);
            server.WaitForExit();
        }
    }
    public static int Main(string[] args)
    {
        try
        {
            if (args.Length != 1 || !File.Exists(args[0])) throw new ArgumentException("Pass the Room DLL path.");
            Codec();
            Room(args[0]);
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
