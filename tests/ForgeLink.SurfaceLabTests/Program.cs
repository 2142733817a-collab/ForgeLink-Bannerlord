using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using ForgeLink.Editor;
using ForgeLink.Protocol;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// A Windows machine without a graphical Steam session can still run the real
// paint runtime against two native files produced by the isolated editor.
// Only typed test events cross the SFTP inbox and command stdout. No SSH forwarding,
// game files, user maps, owner credentials or network listeners on the guest.
internal static class Program
{
    private const string Scene = "forgelink_trial_scene";
    private static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;
    private static string Xml => Path.Combine(Root, "scene.xscene");
    private static string Bin => Path.Combine(Root, "terrain_ed.bin");
    private static int Main(string[] args)
    {
        try
        {
            Console.InputEncoding = new UTF8Encoding(false);
            Console.OutputEncoding = new UTF8Encoding(false);
            if (args.Length == 2 && args[0] == "guest" && Guid.TryParseExact(args[1], "N", out var run)) RunGuest(run);
            else if (args.Length == 2 && args[0] == "native" && Guid.TryParseExact(args[1], "N", out run)) ReadNativeReplies(run);
            else if (args.Length == 1 && args[0] == "inspect") { new Samples(); HeightSamples.Open()?.ValidateRecording(); }
            else if (args.Length == 1 && args[0] == "owner") RunOwner();
            else if (args.Length == 3 && (args[0] == "pair" || args[0] == "native-pair")) Pair(args[1], args[2], args[0] == "native-pair");
            else throw new ArgumentException("Expected inspect, owner, guest/native <run> or pair/native-pair <host-alias> <guest-directory>.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine("FAILED: " + ex); return 1; }
    }

    private sealed class Samples : IPaintSyncScene
    {
        private TerrainPaintSnapshot state;
        private readonly TerrainPaintSnapshot brushes;
        public Samples()
        {
            string schema; using (var input = File.OpenRead(Xml)) schema = TerrainPaintSchema.Fingerprint(input);
            // The only fixture is the 2x2 scene made by LanSurfaceTrial.
            var frames = new List<TerrainPaintFrame>();
            for (int x = 0; x < 2; x++) for (int y = 0; y < 2; y++)
                frames.Add(new TerrainPaintFrame(x, y, 129, 129, schema, new[] { 1, 2 },
                    new[] { new float[129 * 129], new float[129 * 129] }));
            var layout = new TerrainPaintSnapshot(2, 2, 100f, frames);
            using (var input = File.OpenRead(Bin)) state = TerrainPaintSaved.Read(input, layout);
            using (var input = File.OpenRead(Path.Combine(Root, "brush.bin")))
                brushes = TerrainPaintSaved.Read(input, layout);
            var brush = brushes.Get(0, 0);
            if (Step() != 0 || !brush.CopyLayer(1).Any(v => v > 0f)) throw new InvalidDataException("Missing isolated native brush fixture.");
            Console.Error.WriteLine("Guest fixture " + state.Fingerprint() + " native stroke " + brush.CopyLayer(1).Count(v => v > 0));
        }
        public bool CanAccess() => true;
        public TerrainPaintSnapshot Capture() => state;
        public void Apply(TerrainPaintSnapshot before, TerrainPaintSnapshot proposed)
        {
            before.RequireSameLayout(proposed);
            if (state.Fingerprint() != before.Fingerprint()) throw new InvalidOperationException("Guest changed during apply.");
            state = proposed;
        }
        public int Step()
        {
            for (int i = 0; i < 4; i++)
                if (!state.BorrowNode(i % 2, i / 2).CopyLayer(1).Any(v => v > 0f)) return i;
            return 4;
        }
        public void Stroke(int step)
        {
            if (step != Step() || step < 0 || step >= 4) throw new InvalidOperationException("Unexpected turn.");
            // Height fixtures include the four independently recorded
            // material strokes, allowing byte-for-byte role reversal checks.
            var brush = brushes.Get(step % 2, step / 2);
            if (!brush.CopyLayer(1).Any(w => w > 0f))
            {
                if (File.Exists(Path.Combine(Root, "stroke-0.txt"))) throw new InvalidDataException("Missing recorded material stroke.");
                brush = brushes.Get(0, 0);
            }
            state = state.WithNode(new TerrainPaintFrame(step % 2, step / 2, brush.Width, brush.Height, brush.Schema,
                brush.LayerIds(), new[] { brush.CopyLayer(0), brush.CopyLayer(1) }));
        }
    }
    private sealed class HeightSamples : IPaintSyncScene
    {
        private TerrainPaintSnapshot state;
        private int turn;
        private readonly string[] expected = new string[4];
        public static HeightSamples Open() => File.Exists(Path.Combine(Root, "stroke-0.txt")) ? new HeightSamples() : null;
        private HeightSamples()
        {
            string schema;
            using (var file = File.OpenRead(Xml)) schema = TerrainPaintSchema.Fingerprint(file);
            var frames = new List<TerrainPaintFrame>();
            for (int x = 0; x < 2; x++) for (int y = 0; y < 2; y++)
                frames.Add(TerrainPaintFrame.TakeHeights(x, y, 129, 129, schema, new float[129 * 129]));
            using (var file = File.OpenRead(Bin)) state = TerrainPaintSaved.Read(file, new TerrainPaintSnapshot(2, 2, 100f, frames));
            for (int i = 0; i < 4; i++)
            {
                expected[i] = File.ReadAllText(Path.Combine(Root, "stroke-" + i + ".txt"));
                if (!Regex.IsMatch(expected[i], @"\A[a-f0-9]{64}\z")) throw new InvalidDataException("Invalid recorded brush fingerprint.");
            }
        }
        public bool CanAccess() => true;
        public TerrainPaintSnapshot Capture() => state;
        public void Apply(TerrainPaintSnapshot before, TerrainPaintSnapshot proposed)
        {
            before.ValidateHeightUpdate(proposed);
            if (before.Fingerprint() != state.Fingerprint()) throw new InvalidOperationException("Heights changed during apply.");
            state = proposed;
        }
        private void Replay()
        {
            var proposed = state;
            for (int x = 0; x < 2; x++) for (int y = 0; y < 2; y++)
            {
                var path = Path.Combine(Root, "stroke-" + turn + "-" + x + "-" + y + ".bin");
                if (!File.Exists(path)) continue;
                var node = state.Get(x, y);
                var patch = TerrainPaintPatch.Decode(File.ReadAllBytes(path), node);
                var plan = patch.Analyze(node);
                if (plan.Applied != patch.Count) throw new InvalidDataException("Recorded brush baseline mismatch.");
                proposed = proposed.WithNode(plan.Proposed());
            }
            Apply(state, proposed);
            if (state.Fingerprint() != expected[turn]) throw new InvalidDataException("Recorded stroke verification failed.");
        }
        public void ValidateRecording()
        {
            for (turn = 0; turn < 4; turn++) Replay();
            Console.Error.WriteLine("Native height recording verified " + state.Fingerprint());
        }
        private int lastReplay = -1;
        public bool ReplayToPassiveOwner(PaintSessionRuntime channel)
        {
            if (channel.CompletedRounds <= lastReplay || channel.HasPending) return false;
            if (turn == 4) return true;
            Replay();
            Trace("Replayed height stroke " + turn + " " + state.Fingerprint());
            lastReplay = channel.CompletedRounds;
            turn++;
            return false;
        }
        public bool Advance(bool guest)
        {
            if (turn == 4) return true;
            if (((turn & 1) == 0) == guest) Replay();
            if (state.Fingerprint() != expected[turn]) return false;
            Trace("Verified height stroke " + turn + " " + state.Fingerprint());
            turn++;
            return turn == 4;
        }
    }
    private static void Write(TextWriter output, object value)
    {
        output.WriteLine(JsonConvert.SerializeObject(value, Formatting.None, new JsonSerializerSettings { StringEscapeHandling = StringEscapeHandling.EscapeNonAscii }));
        output.Flush();
    }
    private static string Type(JObject value) => (string)value["type"] ?? "";
    private static void Trace(string text) => File.AppendAllText(Path.Combine(Root, "pair-events.log"),
        DateTime.UtcNow.ToString("O") + " " + text + Environment.NewLine);
    private static void RunOwner()
    {
        var samples = new Samples();
        var heights = HeightSamples.Open();
        var timer = Stopwatch.StartNew();
        PaintSessionRuntime session = null, heightSession = null;
        using (var room = new RoomConnection())
        try
        {
            room.Start("127.0.0.1", int.Parse(Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOM_PORT")),
                Environment.GetEnvironmentVariable("FORGELINK_ROOM_KEY"), Scene, Environment.GetEnvironmentVariable("FORGELINK_OWNER_TOKEN"));
            bool responding = false;
            while (!room.Closed && timer.Elapsed.TotalSeconds < 55)
            {
                while (room.TryRead(out var item))
                {
                    if (Type(item) == "snapshot" && session == null && (bool)item["isOwner"])
                    {
                        session = new PaintSessionRuntime(true, (string)item["peerId"], samples, new SavedPaintBaselines(Xml, Bin), room.Send,
                            s => Console.Error.WriteLine("Owner: " + s));
                        if (heights != null) heightSession = new PaintSessionRuntime(true, (string)item["peerId"], heights,
                            new SavedPaintBaselines(Xml, Bin), room.Send, s => Console.Error.WriteLine("Owner: " + s), height: true);
                        room.Send(new { type = "peer_ready" });
                    }
                    else if (Type(item) == "roster") responding = ((JArray)item["members"]).Count > 1;
                    else if (session?.Handle(item) != true) heightSession?.Handle(item);
                }
                session?.Tick(!responding);
                heightSession?.Tick(!responding);
                if (session != null && session.IsReady && !session.Busy &&
                    (heightSession == null || (heightSession.IsReady && !heightSession.Busy)))
                {
                    int step = samples.Step();
                    if (step == 1 || step == 3) samples.Stroke(step);
                    if (step == 4 && (heights == null || heights.Advance(false)) && !responding)
                    {
                        if (heights != null) Console.WriteLine("OWNER heights=" + heights.Capture().Fingerprint());
                        Console.WriteLine("OWNER hash=" + samples.Capture().Fingerprint()); return;
                    }
                }
                Thread.Sleep(3);
            }
            throw new TimeoutException("Owner did not complete the terrain exchange.");
        }
        finally { session?.Dispose(); heightSession?.Dispose(); }
    }
    private static BlockingCollection<JObject> ReadEvents(TextReader input)
    {
        var queue = new BlockingCollection<JObject>(64);
        new Thread(() =>
        {
            try
            {
                var line = new StringBuilder();
                for (int c; (c = input.Read()) >= 0; )
                {
                    if (c == '\n')
                    {
                        queue.Add(JObject.Parse(line.ToString())); line.Clear();
                    }
                    else if (line.Length < 262144) line.Append((char)c);
                    else throw new InvalidDataException("Oversized lab message.");
                }
            }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); }
            finally { queue.CompleteAdding(); }
        }) { IsBackground = true }.Start();
        return queue;
    }
    // Windows OpenSSH can leave an exec command blocked after the first
    // stdin write. Publish complete numbered test events with SFTP rename.
    private static BlockingCollection<JObject> ReadInbox(Guid run)
    {
        var queue = new BlockingCollection<JObject>(64);
        new Thread(() =>
        {
            try
            {
                var timer = Stopwatch.StartNew();
                for (int n = 0; n < 1024 && timer.Elapsed.TotalSeconds < 155; n++)
                {
                    var path = Path.Combine(Root, run.ToString("N") + "-" + n + ".json");
                    while (!File.Exists(path) && timer.Elapsed.TotalSeconds < 155) Thread.Sleep(6);
                    var info = new FileInfo(path);
                    if (!info.Exists || info.Length > 262144 || (info.Attributes & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidDataException("Invalid test event file.");
                    queue.Add(JObject.Parse(File.ReadAllText(path)));
                }
            }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); }
            finally { queue.CompleteAdding(); }
        }) { IsBackground = true }.Start();
        return queue;
    }
    private static void RunGuest(Guid run)
    {
        Trace("Guest started");
        var events = ReadInbox(run);
        if (!events.TryTake(out var init, 30000) || Type(init) != "lab_start" ||
            (string)init["version"] != VersionInfo.ModVersion || !Guid.TryParseExact((string)init["id"], "D", out var peerId))
            throw new InvalidDataException("Missing matching test scene.");
        var samples = new Samples();
        var heights = HeightSamples.Open();
        var passive = (bool?)init["passiveHeights"] == true;
        bool owner = (bool?)init["owner"] == true;
        if (owner && (passive || heights == null)) throw new InvalidDataException("Invalid reverse test configuration.");
        var timer = Stopwatch.StartNew();
        using (var heightSession = heights == null ? null : new PaintSessionRuntime(owner, peerId.ToString("D"), heights,
            new SavedPaintBaselines(Xml, Bin), message => { Write(Console.Out, message); return true; },
            message => { Trace("Guest: " + message); Console.Error.WriteLine("Guest: " + message); }, height: true))
        using (var session = new PaintSessionRuntime(owner, peerId.ToString("D"), samples,
            new SavedPaintBaselines(Xml, Bin), message => { Trace("Guest emits " + Type(JObject.FromObject(message))); Write(Console.Out, message); return true; },
            message => { Trace("Guest: " + message); Console.Error.WriteLine("Guest: " + message); }))
        {
            bool admitted = false, reported = false;
            int finalHeightRound = -1;
            while (timer.Elapsed.TotalSeconds < 130 && !events.IsCompleted)
            {
                while (events.TryTake(out var item))
                {
                    Trace("Guest received " + Type(item));
                    if (Type(item) == "lab_stop" && reported) return;
                    if (!Type(item).StartsWith("terrain_", StringComparison.Ordinal)) throw new InvalidDataException("Unexpected test event.");
                    if (!session.Handle(item)) heightSession?.Handle(item);
                }
                session.Tick();
                heightSession?.Tick();
                if (session.IsReady && !session.Busy && (heightSession == null || (heightSession.IsReady && !heightSession.Busy)))
                {
                    int step = samples.Step();
                    if (step < 4 && ((step & 1) != 0) == owner)
                    {
                        samples.Stroke(step);
                        Console.Error.WriteLine("Guest native stroke " + step + " t=" + timer.ElapsedMilliseconds);
                    }
                    if (!admitted) { Write(Console.Out, new { type = "lab_ready" }); Trace("Guest ready"); admitted = true; }
                    if (step == 4 && !reported && (heights == null ||
                        (passive ? heights.ReplayToPassiveOwner(heightSession) : heights.Advance(!owner))))
                    {
                        if (owner)
                        {
                            // The remote owner supplies the last stroke. Only
                            // exit after the joining editor has acknowledged it.
                            if (finalHeightRound == -1) finalHeightRound = heightSession.CompletedRounds;
                            if (heightSession.CompletedRounds <= finalHeightRound || heightSession.HasPending) { Thread.Sleep(3); continue; }
                        }
                        Write(Console.Out, new { type = "lab_result", hash = samples.Capture().Fingerprint(), rounds = session.CompletedRounds,
                            heightHash = heights?.Capture().Fingerprint(), heightRounds = heightSession?.CompletedRounds ?? 0,
                            elapsed = timer.ElapsedMilliseconds });
                        reported = true;
                    }
                }
                Thread.Sleep(3);
            }
            throw new TimeoutException("Guest did not finish all four turns.");
        }
    }

    private static void ReadNativeReplies(Guid run)
    {
        string folder = Path.Combine(Root, "work", "s");
        var watch = Stopwatch.StartNew();
        string trial = null;
        while (watch.Elapsed.TotalSeconds < 140)
        {
            if (Directory.Exists(folder))
                trial = Directory.EnumerateDirectories(folder, "trial-*")
                    .Where(d => Regex.IsMatch(Path.GetFileName(d), @"\Atrial-[a-f0-9]{32}\z") &&
                        (File.GetAttributes(d) & FileAttributes.ReparsePoint) == 0 &&
                        File.Exists(Path.Combine(d, "surface-file-guest")) &&
                        File.Exists(Path.Combine(d, "surface-ready")) &&
                        File.GetLastWriteTimeUtc(Path.Combine(d, "surface-ready")) > DateTime.UtcNow.AddMinutes(-5) &&
                        !File.Exists(Path.Combine(d, "surface-link")))
                    .OrderByDescending(Directory.GetCreationTimeUtc).FirstOrDefault();
            if (trial != null) break;
            Thread.Sleep(100);
        }
        if (trial == null) throw new TimeoutException("No waiting native test editor.");
        string link = Path.Combine(trial, "surface-link");
        File.WriteAllText(link + ".part", run.ToString("N"), Encoding.ASCII);
        File.Move(link + ".part", link);
        for (int i = 0; i < 1024; i++)
        {
            string path = Path.Combine(trial, run.ToString("N") + "-reply-" + i + ".json");
            while (!File.Exists(path) && watch.Elapsed.TotalSeconds < 210) Thread.Sleep(8);
            var file = new FileInfo(path);
            if (!file.Exists || file.Length > 262144 || (file.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("No valid native reply.");
            var reply = JObject.Parse(File.ReadAllText(path));
            string type = Type(reply);
            if (type != "lab_ready" && type != "lab_result" && !type.StartsWith("terrain_", StringComparison.Ordinal))
                throw new InvalidDataException("Invalid native reply type.");
            Write(Console.Out, reply);
            if (type == "lab_result") return;
        }
        throw new InvalidDataException("Too many native replies.");
    }
    private static void Pair(string alias, string directory, bool native)
    {
        if (!Regex.IsMatch(alias, @"\A[A-Za-z0-9][A-Za-z0-9_-]{0,48}\z") ||
            !Regex.IsMatch(directory, @"\A[A-Za-z]:\\Users\\[A-Za-z0-9_-]+\\AppData\\Local\\Temp\\" +
                (native ? @"f[a-f0-9]{6}\z" : @"ft-surface-[a-f0-9]{8}\z")))
            throw new ArgumentException("Use a verified SSH alias and an isolated lab path.");
        var run = Guid.NewGuid().ToString("N");
        var info = new ProcessStartInfo("ssh.exe", "-o BatchMode=yes -o StrictHostKeyChecking=yes -o ConnectTimeout=8 -T " +
            alias + " " + directory + @"\ForgeLink.SurfaceLabTests.exe " + (native ? "native " : "guest ") + run) {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        var transfer = new ProcessStartInfo("sftp.exe", "-q -o BatchMode=yes -o StrictHostKeyChecking=yes -o ConnectTimeout=8 -b - " + alias) {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = Root,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        using (var ssh = Process.Start(info))
        using (var sftp = Process.Start(transfer))
        using (var guest = new RoomConnection())
        {
            ssh.ErrorDataReceived += (_, e) => { if (e.Data != null) Console.Error.WriteLine(e.Data); };
            ssh.BeginErrorReadLine();
            sftp.BeginOutputReadLine();
            sftp.ErrorDataReceived += (_, e) => { if (e.Data != null) Console.Error.WriteLine(e.Data); };
            sftp.BeginErrorReadLine();
            int packet = 0;
            void Publish(object data)
            {
                if (packet >= 1024 || sftp.HasExited) throw new IOException("Test event upload failed.");
                string name = run + "-" + packet++ + ".json";
                string dest = directory.Replace('\\', '/') + "/" + name;
                File.WriteAllText(Path.Combine(Root, name), JsonConvert.SerializeObject(data), new UTF8Encoding(false));
                sftp.StandardInput.WriteLine("put " + name + " " + dest + ".part");
                sftp.StandardInput.WriteLine("rename " + dest + ".part " + dest);
                sftp.StandardInput.Flush();
            }
            try
            {
                var events = ReadEvents(ssh.StandardOutput);
                var timer = Stopwatch.StartNew();
                bool owner = !native && Environment.GetEnvironmentVariable("FORGELINK_TRIAL_REMOTE_OWNER") == "1";
                guest.Start("127.0.0.1", int.Parse(Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOM_PORT")),
                    Environment.GetEnvironmentVariable("FORGELINK_ROOM_KEY"), Scene,
                    owner ? Environment.GetEnvironmentVariable("FORGELINK_OWNER_TOKEN") : null);
                bool started = false, ready = false;
                while (timer.Elapsed.TotalSeconds < 210 && !events.IsCompleted && !sftp.HasExited)
                {
                    if (guest.Closed) throw new IOException("Lab guest disconnected: " + guest.Failure);
                    while (guest.TryRead(out var item))
                    {
                        var type = Type(item);
                        if (type == "snapshot" && !started)
                        {
                            if ((bool)item["isOwner"] != owner || (string)item["scene"] != Scene) throw new InvalidDataException("Unexpected lab peer.");
                            Publish(new { type = "lab_start", version = VersionInfo.ModVersion, id = (string)item["peerId"], owner,
                                passiveHeights = !native && Environment.GetEnvironmentVariable("FORGELINK_TRIAL_PASSIVE_HEIGHTS") == "1" });
                            started = true;
                        }
                        else if (type.StartsWith("terrain_", StringComparison.Ordinal)) { Trace("To guest " + type); Publish(item); }
                        else if (type == "error") throw new InvalidDataException("Test room error " + (string)item["code"]);
                    }
                    while (events.TryTake(out var reply))
                    {
                        string kind = Type(reply);
                        Trace("From guest " + kind);
                        if (kind == "lab_ready" && started && !ready)
                        {
                            if (!guest.Send(new { type = "peer_ready" })) throw new IOException("Admission failed.");
                            ready = true;
                        }
                        else if (kind == "lab_result" && ready && (int)reply["rounds"] >= 2 &&
                            Regex.IsMatch((string)reply["hash"], @"\A[0-9a-f]{64}\z"))
                        {
                            Console.WriteLine("GUEST hash=" + (string)reply["hash"] + " rounds=" + (int)reply["rounds"] + " elapsed_ms=" + (long)reply["elapsed"]);
                            if (native || File.Exists(Path.Combine(Root, "stroke-0.txt")))
                            {
                                if ((int?)reply["heightRounds"] < 2 || !Regex.IsMatch((string)reply["heightHash"] ?? "", @"\A[0-9a-f]{64}\z"))
                                    throw new InvalidDataException("Missing verified native heights.");
                                Console.WriteLine("GUEST heights=" + (string)reply["heightHash"] + " rounds=" + (int)reply["heightRounds"]);
                            }
                            if (!native) Publish(new { type = "lab_stop" });
                            if (!ssh.WaitForExit(8000) || ssh.ExitCode != 0) throw new IOException("Guest did not exit cleanly.");
                            // Let the last acknowledgment reach the room before closing.
                            Thread.Sleep(900); return;
                        }
                        else if (!ready || !kind.StartsWith("terrain_", StringComparison.Ordinal) || !guest.Send(reply))
                            throw new InvalidDataException("Unexpected guest event.");
                    }
                    Thread.Sleep(3);
                }
                throw new IOException("Guest did not complete the terrain exchange.");
            }
            finally
            {
                sftp.StandardInput.Close(); if (!sftp.WaitForExit(2000)) sftp.Kill();
                ssh.StandardInput.Close(); if (!ssh.WaitForExit(2000)) ssh.Kill();
            }
        }
    }
}
