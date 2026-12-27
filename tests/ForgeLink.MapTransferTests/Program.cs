using System.Security.Cryptography;
using System.Text;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using ForgeLink.Protocol;
using ForgeLink.Editor;

string root = Path.Combine(Path.GetTempPath(), "ForgeLinkMapTests_" + Guid.NewGuid().ToString("N"));
string source = Path.Combine(root, "host-module"), staging = Path.Combine(root, "incoming");
Directory.CreateDirectory(Path.Combine(source, "SceneObj", "test_scene", "nested"));
Directory.CreateDirectory(Path.Combine(source, "SceneEditData", "test_scene"));
Directory.CreateDirectory(Path.Combine(source, "Prefabs"));
File.WriteAllText(Path.Combine(source, "SceneObj", "test_scene", "scene.xscene"), "<scene name=\"test_scene\"><entities><game_entity prefab=\"custom_item\"/></entities></scene>");
File.WriteAllText(Path.Combine(source, "Prefabs", "custom.xml"), "<prefabs><game_entity name=\"custom_item\"><components><meta_mesh_component name=\"custom_mesh\"/></components><scripts><script name=\"ExampleManagedScript\"/><script name=\"native_script\"/></scripts></game_entity></prefabs>");
File.WriteAllBytes(Path.Combine(source, "SceneObj", "test_scene", "nested", "terrain.bin"), RandomNumberGenerator.GetBytes(45000));
File.WriteAllBytes(Path.Combine(source, "SceneEditData", "test_scene", "empty.bin"), Array.Empty<byte>());
try
{
    using (var output = new MemoryStream())
    {
        var block = new byte[MapTransfer.MaxChunkBytes];
        using (var encoder = new System.IO.Compression.DeflateStream(output, System.IO.Compression.CompressionLevel.Fastest, true))
            encoder.Write(block);
        byte[] packed = output.ToArray();
        Assert(MapDownloader.InflateChunk(packed, block.Length).SequenceEqual(block), "deflate block round trip");
        Reject(() => MapDownloader.InflateChunk(packed, block.Length - 1), "oversize expansion");
        Reject(() => MapDownloader.InflateChunk(packed, block.Length + 1), "invalid declared length");
        Reject(() => MapDownloader.InflateChunk(Array.Empty<byte>(), 1), "empty compressed block");
    }
    var scriptNames = new[] { "AvailableScript", "OtherScript" };
    Assert(ManagedScriptCatalogWire.Decode(ManagedScriptCatalogWire.Encode(scriptNames)).SequenceEqual(scriptNames), "script catalogue round trip");
    Reject(() => ManagedScriptCatalogWire.Validate(new[] { "Duplicate", "Duplicate" }), "duplicate scripts");
    Reject(() => ManagedScriptCatalogWire.Decode("not base64"), "invalid script catalogue");
    string sceneDirectory = Path.Combine(source, "SceneObj", "test_scene");
    string flora = Path.Combine(sceneDirectory, "flora.bin");
    byte[] incomplete = { 70, 76, 82, 50, 0, 0, 0, 0 };
    byte[] empty = { 70, 76, 82, 50, 4, 0, 0, 0, 0, 0, 0, 0 };
    foreach (var invalid in new[] { incomplete, empty.Take(11).ToArray(), incomplete.Concat(new byte[4]).ToArray() })
    {
        File.WriteAllBytes(flora, invalid);
        try { MapTransfer.BuildManifest(source, "test_scene"); throw new Exception("Accepted incomplete FLR2"); }
        catch (IncompleteFloraException) { }
        Assert(File.ReadAllBytes(flora).SequenceEqual(invalid), "host's original malformed file must not be modified");
    }
    File.WriteAllBytes(flora, new byte[] { 70, 76, 82, 49, 0, 0, 0, 0 });
    MapTransfer.CheckFloraFile(sceneDirectory);
    File.Delete(flora);
    var manifest = MapTransfer.BuildManifest(source, "test_scene");
    Assert(manifest.Files.Count == 3, "scene, terrain and editor data included");
    using (var incoming = new MapStaging(staging, manifest))
    {
        for (int i = 0; i < manifest.Files.Count; i++)
        {
            var file = manifest.Files[i];
            byte[] bytes = File.ReadAllBytes(MapTransfer.SourcePath(source, file, manifest.Scene));
            for (int offset = 0; offset < bytes.Length; offset += MapTransfer.MaxChunkBytes)
                incoming.Write(i, offset, bytes.Skip(offset).Take(MapTransfer.MaxChunkBytes).ToArray());
            incoming.FinishFile(i);
            Assert(File.ReadAllBytes(MapTransfer.SourcePath(incoming.Root, file, manifest.Scene)).SequenceEqual(bytes), "downloaded bytes match");
        }
        Assert(Directory.Exists(incoming.Finish()), "complete staging directory");
    }
    string hash = MapTransfer.Hash(new MemoryStream(Encoding.UTF8.GetBytes("x")));
    foreach (string path in new[] { "SceneObj/test_scene/../escape", "SceneObj/test_scene/CON.txt", "SceneObj/test_scene/x:bad", "SceneObj/other/scene.xscene", "SceneObj\\test_scene\\x" })
        Reject(() => MapTransfer.ValidateManifest(new MapManifest { Version = 1, Scene = "test_scene", TotalBytes = 1, Files = new() { new() { Path = path, Size = 1, Sha256 = hash } } }), "unsafe path");
    Reject(() => MapTransfer.ValidateManifest(new MapManifest { Version = 1, Scene = "test_scene", TotalBytes = 2, Files = new() {
        new() { Path = "SceneObj/test_scene/scene.xscene", Size = 1, Sha256 = hash },
        new() { Path = "sceneObj/test_scene/SCENE.xscene", Size = 1, Sha256 = hash } } }), "duplicate or malformed path");
    using (var incoming = new MapStaging(staging, manifest))
    {
        Reject(() => incoming.Write(1, 0, new byte[] { 1 }), "out-of-order file");
        Reject(() => incoming.Write(0, 1, new byte[] { 1 }), "out-of-order offset");
        Reject(() => incoming.Write(0, 0, new byte[MapTransfer.MaxChunkBytes + 1]), "oversized chunk");
        Reject(() => incoming.Finish(), "incomplete download");
    }
    var tiny = new MapManifest { Version = 1, Scene = "test_scene", TotalBytes = 1, Files = new() { new() { Path = "SceneObj/test_scene/scene.xscene", Size = 1, Sha256 = hash } } };
    using (var incoming = new MapStaging(staging, tiny))
    {
        incoming.Write(0, 0, new byte[] { (byte)'y' });
        Reject(() => incoming.FinishFile(0), "corrupted file");
    }
    // Exercise the actual client and room protocol against the same source files.
    string serverDll = Path.GetFullPath(Path.Combine("src", "ForgeLink.Room", "bin", "Release", "net8.0", "ForgeLink.Room.dll"));
    if (!File.Exists(serverDll)) throw new Exception("Build the room project first.");
    var reservation = new TcpListener(IPAddress.Loopback, 0); reservation.Start();
    int port = ((IPEndPoint)reservation.LocalEndpoint).Port; reservation.Stop();
    var processInfo = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    processInfo.ArgumentList.Add(serverDll); processInfo.ArgumentList.Add("127.0.0.1"); processInfo.ArgumentList.Add(port.ToString()); processInfo.ArgumentList.Add("test_scene");
    processInfo.Environment["FORGELINK_ROOM_KEY"] = "map-test-secret-long-enough";
    processInfo.Environment["FORGELINK_MAP_MODULE_DIR"] = source;
    processInfo.Environment["FORGELINK_MANAGED_SCRIPT_CATALOG"] = ManagedScriptCatalogWire.Encode(new[] { "ExampleManagedScript" });
    using (var server = Process.Start(processInfo) ?? throw new Exception("Room did not start."))
    {
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (true)
            {
                try { using var probe = new TcpClient(); probe.Connect(IPAddress.Loopback, port); break; }
                catch (SocketException) { if (server.HasExited || DateTime.UtcNow >= deadline) throw; Thread.Sleep(25); }
            }
            File.WriteAllBytes(flora, incomplete);
            bool rejectedFlora = false;
            try { MapDownloader.Download(port, "map-test-secret-long-enough", staging, CancellationToken.None,
                reconnect: _ => throw new Exception("broken map must not trigger network retries")); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("flora.bin")) { rejectedFlora = true; }
            Assert(rejectedFlora && File.ReadAllBytes(flora).SequenceEqual(incomplete), "room reported a truncated FLR2 without overwriting it");
            File.WriteAllBytes(flora, empty);
            using (var saving = SceneWriteGate.TryEnter(source, "test_scene"))
            {
                Assert(saving != null, "host acquired the scene-write gate");
                using var cancelWait = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                var waiting = Task.Run(() => MapDownloader.Download(port, "map-test-secret-long-enough", staging, cancelWait.Token));
                Assert(!waiting.Wait(500), "an active save defers the snapshot without failing the request");
                saving.Dispose();
                Assert(waiting.GetAwaiter().GetResult().Manifest.Scene == "test_scene", "same connection succeeds after saving");
            }
            long progressBytes = 0;
            var download = MapDownloader.Download(port, "map-test-secret-long-enough", staging, CancellationToken.None, (done, total) => { Assert(done <= total, "bounded progress"); progressBytes = done; });
            Assert(download.Manifest.Scene == "test_scene" && progressBytes == download.Manifest.TotalBytes &&
                download.Manifest.ManagedScripts.SequenceEqual(new[] { "ExampleManagedScript" }), "actual client downloaded the host scene and script availability catalogue");
            var resource = download.Manifest.PrefabResources.Single();
            Assert(resource.Prefab == "custom_item" && resource.Meshes.SequenceEqual(new[] { "custom_mesh" }) &&
                resource.ManagedScripts.SequenceEqual(new[] { "ExampleManagedScript" }), "used custom prefab dependencies are reported without shipping its assets");
            foreach (var file in download.Manifest.Files)
                Assert(File.ReadAllBytes(MapTransfer.SourcePath(download.StagingDirectory, file, download.Manifest.Scene)).SequenceEqual(File.ReadAllBytes(MapTransfer.SourcePath(source, file, "test_scene"))), "actual client bytes match");
            Assert(!File.ReadAllText(Path.Combine(download.StagingDirectory, ".forgelink-incoming")).Contains("map-test-secret"), "staging manifest contains no room secret");
            string receiverModule = Path.Combine(root, "ForgeTools");
            Directory.CreateDirectory(Path.Combine(receiverModule, "SceneObj", "test_scene"));
            File.WriteAllText(Path.Combine(receiverModule, "SubModule.xml"), "<Module><Id value=\"ForgeTools\"/></Module>");
            string existingScene = Path.Combine(receiverModule, "SceneObj", "test_scene", "scene.xscene");
            File.WriteAllText(existingScene, "existing user map");
            var published = MapPublisher.Publish(download, receiverModule);
            Assert(published.RoomScene == "test_scene" && published.LocalScene.StartsWith("forgelink_") && published.LocalScene != "test_scene", "unique local scene identity");
            Assert(File.Exists(published.OriginalSceneFile) && published.ManagedScripts.SequenceEqual(new[] { "ExampleManagedScript" }),
                "unfiltered original and host script catalogue preserved for restart");
            var sceneDoc = new System.Xml.XmlDocument(); sceneDoc.Load(published.SceneFile);
            Assert(sceneDoc.DocumentElement.GetAttribute("name") == published.LocalScene, "local scene XML identity updated");
            Assert(File.ReadAllText(existingScene) == "existing user map", "existing local map unchanged");
            Assert(File.Exists(Path.Combine(receiverModule, "SceneObj", published.LocalScene, "nested", "terrain.bin")), "terrain published");
            Assert(File.Exists(Path.Combine(receiverModule, "SceneEditData", published.LocalScene, "empty.bin")), "editor data published");
            bool denied = false;
            try { MapDownloader.Download(port, "wrong-secret-long-enough", staging, CancellationToken.None,
                reconnect: _ => throw new Exception("rejected credentials must not trigger retries")); } catch (InvalidOperationException) { denied = true; }
            Assert(denied, "map download requires the room secret");
            using var stopped = new CancellationTokenSource(); stopped.Cancel();
            bool canceled = false;
            try { MapDownloader.Download(port, "map-test-secret-long-enough", staging, stopped.Token); } catch (OperationCanceledException) { canceled = true; }
            Assert(canceled, "canceled download does not start");
        }
        finally { if (!server.HasExited) { server.Kill(); server.WaitForExit(); } }
    }
    Console.WriteLine("PASS: map manifest, bounded transfer, source preservation, path and checksum checks");
}
finally
{
    string allowed = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar + "ForgeLinkMapTests_";
    string resolved = Path.GetFullPath(root);
    if (!resolved.StartsWith(allowed, StringComparison.OrdinalIgnoreCase) || (File.GetAttributes(resolved) & FileAttributes.ReparsePoint) != 0)
        throw new InvalidOperationException("Refusing to clean an unexpected test directory.");
    Directory.Delete(resolved, true);
}

static void Assert(bool condition, string description) { if (!condition) throw new Exception(description); }
static void Reject(Action action, string description) { try { action(); } catch (InvalidDataException) { return; } throw new Exception("Did not reject " + description); }
