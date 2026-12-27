using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Linq;
using System.Text;
using System.Threading;
using ForgeLink.Editor;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;

internal static class Program
{
    // Only the test process uses this error mode. Never leave an unattended
    // regression run waiting on a Windows crash dialog on the user's desktop.
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint SetErrorMode(uint flags);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint GetErrorMode();

    private static int Main(string[] args)
    {
        try
        {
            SetErrorMode(GetErrorMode() | 0x0001u | 0x0002u);
            Console.OutputEncoding = new UTF8Encoding(false);
            Run(args);
            return 0;
        }
        catch (Exception e)
        {
            // Some framework exceptions cannot format their stack in a
            // restricted test account. Keep the exit code and type usable.
            try
            {
                for (var cause = e; cause != null; cause = cause.InnerException)
                {
                    Console.Error.WriteLine("FAIL {0} (0x{1:X8})", cause.GetType().FullName, cause.HResult);
                    try { Console.Error.WriteLine(cause.Message); } catch { }
                    try { Console.Error.WriteLine(cause.StackTrace); } catch { }
                }
            }
            catch { }
            return 1;
        }
    }

    private static void Run(string[] args)
    {
        var gbk = Encoding.GetEncoding(936);
        var aliases = new PrefabNames(gbk);
        string crate = "crate_a_2阶";
        aliases.Add(crate);
        string damaged = gbk.GetString(Encoding.UTF8.GetBytes(crate));
        Assert(aliases.Resolve(damaged, n => n == crate) == crate, "restore incomplete trailing Chinese byte");
        Assert(aliases.Resolve(crate, n => n == crate) == crate, "preserve a valid name");
        Assert(aliases.Resolve("not_found_\uFFFD", n => false) == null, "do not invent a resource");
        var ambiguous = new PrefabNames(gbk);
        ambiguous.Add("box_阶"); ambiguous.Add("box_防");
        Assert(ambiguous.Resolve(gbk.GetString(Encoding.UTF8.GetBytes("box_阶")), n => n == "box_阶" || n == "box_防") == null,
            "lossy aliases shared by two loaded resources must not be guessed");
        if (args.Length == 2)
        {
            CheckLocalScene(args[0], args[1]);
            return;
        }
        string workspace = Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, "work", "map-bootstrap-tests"));
        string root = Path.Combine(workspace, Guid.NewGuid().ToString("N"));
        string host = Path.Combine(root, "host"), guest = Path.Combine(root, "ForgeTools");
        Directory.CreateDirectory(Path.Combine(host, "SceneObj", "host_scene"));
        Directory.CreateDirectory(guest);
        string hostScene = Path.Combine(host, "SceneObj", "host_scene", "scene.xscene");
        string hostContent = "<scene name=\"host_scene\" unique_token=\"old\"><entities>" +
            "<game_entity prefab=\"native_ok\"><transform position=\"1,2,3\"/></game_entity>" +
            "<game_entity prefab=\"missing_prefab\"><transform position=\"4,5,6\"/></game_entity>" +
            "<game_entity prefab=\"scripted_available\"><transform position=\"7,8,9\"/><scripts><script name=\"MissingScript\"/></scripts></game_entity>" +
            "</entities></scene>";
        File.WriteAllText(hostScene, hostContent);
        // Exercise negotiated compression and multiple progress checkpoints
        // between the .NET 8 room and the editor's .NET Framework runtime.
        var terrain = new byte[2 * 1024 * 1024 + 321];
        for (int i = 0; i < terrain.Length; i++) terrain[i] = (byte)(i % 127);
        File.WriteAllBytes(Path.Combine(host, "SceneObj", "host_scene", "terrain.bin"), terrain);
        File.WriteAllText(Path.Combine(guest, "SubModule.xml"), "<Module><Id value=\"ForgeTools\"/></Module>");
        var code = SteamRoomCode.Create(76561198000000001);
        var reservation = new TcpListener(IPAddress.Loopback, 0); reservation.Start();
        int port = ((IPEndPoint)reservation.LocalEndpoint).Port; reservation.Stop();
        string roomDll = Path.GetFullPath(Path.Combine("src", "ForgeLink.Room", "bin", "Release", "net8.0", "ForgeLink.Room.dll"));
        var info = new ProcessStartInfo("dotnet", "\"" + roomDll + "\" 127.0.0.1 " + port + " host_scene") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        info.EnvironmentVariables["FORGELINK_ROOM_KEY"] = code.Secret;
        info.EnvironmentVariables["FORGELINK_MAP_MODULE_DIR"] = host;
        info.EnvironmentVariables["FORGELINK_MANAGED_SCRIPT_CATALOG"] = ForgeLink.Protocol.ManagedScriptCatalogWire.Encode(new[] { "MissingScript" });
        using (var server = Process.Start(info))
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (true)
            {
                try { using (var probe = new TcpClient()) probe.Connect(IPAddress.Loopback, port); break; }
                catch (SocketException) { if (server.HasExited || DateTime.UtcNow > deadline) throw; Thread.Sleep(20); }
            }
            MapBootstrap.ModuleDirectoryOverride = guest;
            long cut = InterruptDownload(code, port);
            deadline = DateTime.UtcNow.AddSeconds(10);
            while (!MapBootstrap.CanOpenDownloaded && DateTime.UtcNow < deadline) { MapBootstrap.Tick(); Thread.Sleep(10); }
            Assert(MapBootstrap.CanOpenDownloaded, "map downloaded and published: " + RoomUI.Last);
            Assert(Log.Resumed == cut && cut >= 512 * 1024 && cut < terrain.Length, "resumed inside a terrain file");
            string pending = Path.Combine(guest, "ModuleData", "ForgeLinkDownloaded", "pending-map.json");
            Assert(File.Exists(pending) && !File.ReadAllText(pending).Contains(code.Value) && !File.ReadAllText(pending).Contains(code.Secret), "restart record protects bearer code");
            MapBootstrap.OpenDownloaded();
            Assert(RoomUI.Last.Contains("重启"), "unindexed scene requests restart without replacing current work");
            MapBootstrap.Cancel(true);
            MapBootstrap.RestorePending();
            Assert(MapBootstrap.CanOpenDownloaded, "pending download survives restart");
            Utilities.Registered = true;
            string floraFile = Path.Combine(Directory.GetDirectories(Path.Combine(guest, "SceneObj"), "forgelink_*").Single(), "flora.bin");
            File.WriteAllBytes(floraFile, new byte[] { 70, 76, 82, 50, 0, 0, 0, 0 });
            try { MapBootstrap.OpenDownloaded(); throw new Exception("Resumed broken map reached the native loader"); }
            catch (ForgeLink.Protocol.IncompleteFloraException) { }
            Assert(!Session.IsActive && MapBootstrap.CanOpenDownloaded && new FileInfo(floraFile).Length == 8,
                "a bad FLR2 retained across a restart must be left untouched and not opened");
            File.WriteAllBytes(floraFile, new byte[] { 70, 76, 82, 50, 4, 0, 0, 0, 0, 0, 0, 0 });
            MapBootstrap.OpenDownloaded();
            MapBootstrap.Tick();
            Assert(Session.IsActive && Session.ExpectedScene == "host_scene" && Session.FreshDownload, "freshly opened download connects using its host scene identity");
            Assert(MBEditor._editorScene.GetName().StartsWith("forgelink_"), "guest edits the downloaded scene");
            string localName = MBEditor._editorScene.GetName();
            Assert(File.ReadAllBytes(Path.Combine(guest, "SceneObj", localName, "terrain.bin")).SequenceEqual(terrain), "resumed terrain matches");
            var scene = new System.Xml.XmlDocument(); scene.Load(Path.Combine(guest,"SceneObj",localName,"scene.xscene"));
            Assert(scene.SelectSingleNode("//game_entity[@prefab='native_ok']") != null && scene.SelectNodes("//game_entity").Count == 1 &&
                Session.Skipped.Length == 2 && File.ReadAllText(hostScene) == hostContent,
                "missing prefab and managed script are filtered from the guest copy only");
            string original = Path.Combine(guest,"ModuleData","ForgeLinkDownloaded",localName+".original.xscene");
            var originalDoc = new System.Xml.XmlDocument(); originalDoc.Load(original);
            Assert(originalDoc.SelectNodes("//game_entity").Count == 3, "downloaded original copy retains every host object");
            Session.IsReady = true;
            MapBootstrap.Tick();
            Assert(!File.Exists(pending), "pending credential removed after successful connection");
            // A previously opened scene may contain local work. The bootstrap
            // must not classify it as a fresh download on a subsequent attempt.
            Session.IsActive = false; Session.IsReady = false; SteamRelay.Active = false;
            Log.Resumed = 0;
            long secondCut = InterruptDownload(code, port);
            var beforeSave = (byte[])terrain.Clone();
            terrain[0] ^= 1;
            terrain[terrain.Length - 1] ^= 1;
            using (var saving = ForgeLink.Protocol.SceneWriteGate.TryEnter(host, "host_scene"))
            {
                Assert(saving != null, "the download releases the scene gate after snapshot capture");
                File.WriteAllBytes(Path.Combine(host, "SceneObj", "host_scene", "terrain.bin"), terrain);
                deadline = DateTime.UtcNow.AddSeconds(10);
                while (!MapBootstrap.CanOpenDownloaded && DateTime.UtcNow < deadline) { MapBootstrap.Tick(); Thread.Sleep(10); }
            }
            Assert(MapBootstrap.CanOpenDownloaded, "second download published");
            var pendingRecord = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(pending));
            string secondName = (string)pendingRecord["LocalScene"];
            Assert(Log.Resumed == secondCut && File.ReadAllBytes(Path.Combine(guest, "SceneObj", secondName, "terrain.bin")).SequenceEqual(beforeSave),
                "retry during a host save stays on the original snapshot");
            var fresh = MapDownloader.Download(port, code.Secret, Path.Combine(guest, "new-request"), CancellationToken.None);
            Assert(File.ReadAllBytes(Path.Combine(fresh.StagingDirectory, "SceneObj", "host_scene", "terrain.bin")).SequenceEqual(terrain),
                "a new join receives the newly saved version");
            string metaDir = Path.Combine(guest,"ModuleData","ForgeLinkDownloaded");
            var metadata = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(Path.Combine(metaDir,secondName+".json")));
            var secondMap = new PublishedMap { LocalScene=secondName, SceneFile=Path.Combine(guest,"SceneObj",secondName,"scene.xscene"),
                OriginalSceneFile=Path.Combine(metaDir,secondName+".original.xscene"), OriginalSceneSha256=(string)metadata["originalSceneSha256"],
                ManagedScripts=metadata["managedScripts"].ToObject<string[]>(), PrefabResources=metadata["prefabResources"].ToObject<ForgeLink.Protocol.PrefabResourceInfo[]>() };
            var localScripts = ManagedScriptCatalog.Capture();
            DownloadedSceneFilter.Prepare(secondMap, GameEntity.PrefabExists, true, localScripts.Contains, PrefabMeshCatalog.Exists);
            MBTestRun.OpenScene(secondName);
            MapBootstrap.OpenDownloaded(); MapBootstrap.Tick();
            Assert(Session.IsActive && !Session.FreshDownload, "already open map uses conflict-preserving reconnect behavior");
            Console.WriteLine("PASS: interrupted transfer, resume during save, fresh join after save, isolated publish, safe restart and host-scene connection");
        }
        finally
        {
            MapBootstrap.Cancel();
            if (server != null && !server.HasExited) { server.Kill(); server.WaitForExit(); }
            string resolved = Path.GetFullPath(root);
            if (!resolved.StartsWith(workspace.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                (File.GetAttributes(resolved) & FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException("Unexpected test directory");
            Directory.Delete(resolved, true);
        }
    }
    private static void CheckLocalScene(string modules, string scene)
    {
        var index = PrefabNames.Read(modules, Encoding.Default);
        var doc = new System.Xml.XmlDocument { XmlResolver = null };
        doc.Load(scene);
        var names = doc.SelectNodes("/scene/entities/game_entity[@prefab]").Cast<System.Xml.XmlElement>()
            .Select(e => e.GetAttribute("prefab")).Where(n => n.Any(c => c > 127)).ToArray();
        var available = new System.Collections.Generic.HashSet<string>(names);
        int restored = 0, tiers = 0;
        foreach (var name in names)
        {
            var bytes = Encoding.UTF8.GetBytes(name + "\0");
            var pin = System.Runtime.InteropServices.GCHandle.Alloc(bytes, System.Runtime.InteropServices.GCHandleType.Pinned);
            string raw;
            try { raw = System.Runtime.InteropServices.Marshal.PtrToStringAnsi(pin.AddrOfPinnedObject()); }
            finally { pin.Free(); }
            string actual = index.Resolve(raw, available.Contains);
            if (actual == name) restored++;
            if (name.Contains("阶")) { Assert(actual == name, "tiered placement " + name); tiers++; }
        }
        Console.WriteLine("Scene check ANSI " + Encoding.Default.CodePage + " restored " + restored + "/" + names.Length + ", tiered " + tiers);
    }

    // Forward the real download through the first checkpoint, then drop both
    // sockets. Subsequent StartGuest calls connect directly to the same server.
    private static long InterruptDownload(SteamRoomCode code, int port)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            SteamRelay.Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            MapBootstrap.Start(code);
            SteamRelay.Port = port;
            using (var guest = listener.AcceptTcpClient())
            using (var host = new TcpClient("127.0.0.1", port))
            using (var fromGuest = new StreamReader(guest.GetStream()))
            using (var fromHost = new StreamReader(host.GetStream()))
            using (var toGuest = new StreamWriter(guest.GetStream(), new UTF8Encoding(false)) { AutoFlush = true })
            using (var toHost = new StreamWriter(host.GetStream(), new UTF8Encoding(false)) { AutoFlush = true })
            {
                guest.ReceiveTimeout = host.ReceiveTimeout = 5000;
                toHost.WriteLine(fromGuest.ReadLine());
                toGuest.WriteLine(fromHost.ReadLine());
                toHost.WriteLine(fromGuest.ReadLine());
                while (true)
                {
                    string line = fromHost.ReadLine();
                    var message = Newtonsoft.Json.Linq.JObject.Parse(line);
                    if ((string)message["type"] == "map_checkpoint") return (long)message["offset"];
                    toGuest.WriteLine(line);
                }
            }
        }
        finally { listener.Stop(); }
    }
    private static void Assert(bool value, string name) { if (!value) throw new Exception(name + "; status: " + RoomUI.Last); }
}

namespace TaleWorlds.Engine
{
    public sealed class Scene { public string Name; public UIntPtr Pointer = (UIntPtr)1; public string GetName() => Name; public string GetModulePath() => null; }
    public class GameEntity { public static bool PrefabExists(string name) => name != "missing_prefab"; public string GetPrefabName() => ""; }
    public static class Utilities
    {
        public static bool Registered;
        public static bool TryGetFullFilePathOfScene(string name, out string path)
        {
            path = Path.Combine(ForgeLink.Editor.MapBootstrap.ModuleDirectoryOverride, "SceneObj", name, "scene.xscene");
            return Registered && File.Exists(path);
        }
    }
}
namespace TaleWorlds.MountAndBlade
{
    public static class MBEditor { public static Scene _editorScene = new Scene { Name = "__default_new_editor_scene_" }; }
    public static class MBTestRun { public static bool OpenScene(string name) { MBEditor._editorScene = new Scene { Name = name }; return true; } }
}
namespace ForgeLink.Editor
{
    internal static class TemporaryMaps
    {
        public const string Marker = ".forgelink-temporary";
        public static void MarkFinished(string module, string name) { }
        public static void CleanupIncoming(string module, string staging) { }
    }
    internal static class AutoBackup
    {
        public static bool TryResolve(string name, string path, out string moduleDirectory, out string module)
        { moduleDirectory = null; module = null; return false; }
    }
    internal static class HostedRoom { public static bool IsRunning => false; }
    internal static class GuestRecovery { internal static bool IsPending => false; }
    internal static class SteamRelay
    {
        public static int Port; public static bool Active; public static string LastDisconnect => null;
        public static int StartGuest(SteamRoomCode code) { Active = true; return Port; }
        public static void Stop() { Active = false; }
    }
    internal static class Session
    {
        public static bool IsActive, IsReady, FreshDownload; public static string ExpectedScene; public static SkippedSceneEntity[] Skipped;
        public static void Connect(string address, int port, string key, string scene) { IsActive = true; ExpectedScene = scene; FreshDownload = false; }
        public static void ConnectDownloaded(string address, int port, string key, string scene) { Connect(address, port, key, scene); FreshDownload = true; }
        public static void SetDownloadedSkips(SkippedSceneEntity[] skipped) { Skipped = skipped; }
        public static void Stop(string message) { IsActive = false; }
    }
    internal static class ManagedScriptCatalog { public static System.Collections.Generic.HashSet<string> Capture() => new System.Collections.Generic.HashSet<string>(); }
    internal static class PrefabMeshCatalog { public static bool Exists(string name) => true; }
    internal static class NativeToolbarGuard
    {
        public static bool TryLock(bool restrictSave, out string error) { error = null; return true; }
        public static void Release() { }
    }
    internal static class RoomUI { public static string Last = ""; public static void Status(string value) { Last = value; } }
    internal static class Log
    {
        public static long Resumed;
        public static void FileOnly(string value)
        {
            if (value.StartsWith("地图续传起点 ")) Resumed = long.Parse(value.Split(' ')[1]);
        }
    }
}
