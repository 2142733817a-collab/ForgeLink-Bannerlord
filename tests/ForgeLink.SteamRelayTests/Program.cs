using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Diagnostics;
using ForgeLink.Editor;
using Steamworks;

var values=new HashSet<string>();
for(int i=0;i<300;i++)
{
    var code=SteamRoomCode.Create(76561198000000001);
    var parsed=SteamRoomCode.Parse(code.Value);
    Assert(parsed.HostId==code.HostId && parsed.Secret==code.Secret,"room code round trip");
    Assert(values.Add(code.Value),"room code randomness");
    string altered=code.Value[..^1]+(code.Value[^1]=='0' ? '1' : '0');
    try { SteamRoomCode.Parse(altered); throw new Exception("corrupt code accepted"); } catch(ArgumentException) { }
}
var badInputs=new[] { "", "FL4-0-xxx-123456", "FL4-123-abc", "FL4-123-abc-abcdef", "xxx" };
foreach(var input in badInputs) { try { SteamRoomCode.Parse(input); throw new Exception("invalid code accepted"); } catch(ArgumentException) { } }

// Guest path: a local editor TCP connection is bridged to a simulated Steam connection.
var guest=SteamRoomCode.Create(76561198000000002);
int port=SteamRelay.StartGuest(guest);
using var tcp=new TcpClient(); tcp.Connect(IPAddress.Loopback,port);
FakeSteam.Signal(88,0,ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected);
var payload=Encoding.UTF8.GetBytes("hello through steam\n"); tcp.GetStream().Write(payload);
Wait(() => !FakeSteam.Outgoing.IsEmpty,"TCP to Steam");
Assert(SteamRelay.NetworkStatus.Contains("86 ms") && SteamRelay.GuestRoom == guest, "live guest latency and reconnect target");
Assert(FakeSteam.Outgoing.TryDequeue(out var outbound) && Encoding.UTF8.GetString(outbound)=="hello through steam\n","outbound bytes");
FakeSteam.Incoming.Enqueue(Encoding.UTF8.GetBytes("reply through steam\n"));
Wait(() => tcp.Available>0,"Steam to TCP");
byte[] buffer=new byte[128]; int length=tcp.GetStream().Read(buffer);
Assert(Encoding.UTF8.GetString(buffer,0,length)=="reply through steam\n","inbound bytes");
SteamRelay.Stop();
Assert(!SteamRelay.Active && FakeSteam.Messages.Count==0,"release resources");

// Host path: an accepted Steam connection is bridged to the host's local room socket.
var localRoom = new TcpListener(IPAddress.Loopback,0); localRoom.Start();
int roomPort=((IPEndPoint)localRoom.LocalEndpoint).Port;
SteamRelay.StartHost(roomPort);
FakeSteam.Signal(99,77,ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connecting);
FakeSteam.Signal(99,77,ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected);
Wait(() => localRoom.Pending(),"host accepts Steam peer");
using var roomSocket=localRoom.AcceptTcpClient();
FakeSteam.Incoming.Enqueue(Encoding.UTF8.GetBytes("guest hello\n"));
Wait(() => roomSocket.Available>0,"guest to room");
length=roomSocket.GetStream().Read(buffer);
Assert(Encoding.UTF8.GetString(buffer,0,length)=="guest hello\n","host inbound bytes");
roomSocket.GetStream().Write(Encoding.UTF8.GetBytes("room reply\n"));
Wait(() => !FakeSteam.Outgoing.IsEmpty,"room to guest");
Assert(FakeSteam.Outgoing.TryDequeue(out var reply) && Encoding.UTF8.GetString(reply)=="room reply\n","host outbound bytes");
SteamRelay.Stop(); localRoom.Stop();

// A room may send a rejection and immediately close its TCP side. The relay
// must deliver those final bytes to the guest before closing the Steam link.
var rejectingRoom = new TcpListener(IPAddress.Loopback, 0); rejectingRoom.Start();
SteamRelay.StartHost(((IPEndPoint)rejectingRoom.LocalEndpoint).Port);
FakeSteam.Signal(101, 77, ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connecting);
FakeSteam.Signal(101, 77, ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected);
Wait(() => rejectingRoom.Pending(), "host connects to rejecting room");
using var rejectingSocket = rejectingRoom.AcceptTcpClient();
rejectingSocket.GetStream().Write(Encoding.UTF8.GetBytes("reject-final-message\n"));
rejectingSocket.Client.Shutdown(SocketShutdown.Send);
Thread.Sleep(100); // Let the TCP reader observe the data and EOF before the next relay tick.
Wait(() => !FakeSteam.Outgoing.IsEmpty, "final room rejection survives TCP close");
Assert(FakeSteam.Outgoing.TryDequeue(out var final) && Encoding.UTF8.GetString(final) == "reject-final-message\n", "final bytes delivered");
Assert(FakeSteam.CloseLingers.Contains(true), "final reliable bytes use linger on close");
SteamRelay.Stop(); rejectingRoom.Stop();

// A remote close can arrive alongside a final Steam message. Forward those
// bytes to the local client before disposing the bridge.
port = SteamRelay.StartGuest(guest);
using var lastTcp = new TcpClient(); lastTcp.Connect(IPAddress.Loopback, port);
FakeSteam.Signal(88, 0, ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected);
lastTcp.GetStream().Write(Encoding.UTF8.GetBytes("client-ready\n"));
Wait(() => !FakeSteam.Outgoing.IsEmpty, "guest attached before remote close");
FakeSteam.Outgoing.TryDequeue(out _);
FakeSteam.Incoming.Enqueue(Encoding.UTF8.GetBytes("remote-rejection\n"));
FakeSteam.Signal(88, 0, ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer, 4321);
Wait(() => lastTcp.Available > 0, "final Steam message delivered after close callback");
length = lastTcp.GetStream().Read(buffer);
Assert(Encoding.UTF8.GetString(buffer, 0, length) == "remote-rejection\n", "final remote bytes delivered");
Wait(() => SteamRelay.LastDisconnect != null, "remote close recorded");
Assert(SteamRelay.LastDisconnect.Contains("4321"), "numeric Steam close reason retained");
SteamRelay.Stop();
port = SteamRelay.StartGuest(guest);
FakeSteam.Signal(88, 0, ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected);
FakeSteam.Signal(88, 0, ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer, 1000);
SteamRelay.Tick();
Assert(SteamRelay.GuestRoom == null, "normal room closure disables reconnect");
SteamRelay.Stop();

// Preflight failures can occur before a session exists. Stop the listener and
// retain the Steam reason so the downloader reports it instead of hanging.
port = SteamRelay.StartGuest(guest);
FakeSteam.Signal(88, 0, ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ProblemDetectedLocally, 4322);
Wait(() => !SteamRelay.Active, "preflight failure stops relay");
Assert(SteamRelay.LastDisconnect.Contains("4322"), "preflight reason retained");

// A slow Steam connection must apply TCP backpressure instead of disconnecting
// when a large saved map temporarily exceeds the relay's memory bound.
while (FakeSteam.CloseLingers.TryDequeue(out _)) { }
while (FakeSteam.Outgoing.TryDequeue(out _)) { }
var slowRoom = new TcpListener(IPAddress.Loopback, 0); slowRoom.Start();
SteamRelay.StartHost(((IPEndPoint)slowRoom.LocalEndpoint).Port);
FakeSteam.Signal(102, 77, ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connecting);
FakeSteam.Signal(102, 77, ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected);
Wait(() => slowRoom.Pending(), "slow host bridge connected");
using var slowSocket = slowRoom.AcceptTcpClient();
FakeSteam.SendLimited = true;
byte[] largeMap = System.Security.Cryptography.RandomNumberGenerator.GetBytes(24 * 1024 * 1024);
var slowWrite = Task.Run(() => slowSocket.GetStream().Write(largeMap));
var slowDeadline = DateTime.UtcNow.AddSeconds(2);
while (DateTime.UtcNow < slowDeadline) { SteamRelay.Tick(); Thread.Sleep(2); }
Assert(FakeSteam.CloseLingers.IsEmpty, "backpressure must not close connection");
FakeSteam.SendLimited = false;
slowDeadline = DateTime.UtcNow.AddSeconds(20);
int sentBytes = 0;
using var sentHash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
while (DateTime.UtcNow < slowDeadline && (!slowWrite.IsCompleted || sentBytes < largeMap.Length))
{
    SteamRelay.Tick();
    while (FakeSteam.Outgoing.TryDequeue(out var data)) { sentBytes += data.Length; sentHash.AppendData(data); }
    Thread.Sleep(1);
}
slowWrite.GetAwaiter().GetResult();
Assert(sentBytes == largeMap.Length, "all bytes delivered after backpressure");
Assert(sentHash.GetHashAndReset().SequenceEqual(System.Security.Cryptography.SHA256.HashData(largeMap)), "bytes remain ordered and intact");
SteamRelay.Stop(); slowRoom.Stop();

// Exercise the real map downloader and room server through two simulated Steam
// endpoints, including multi-chunk streaming and final message delivery.
string testParent = Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, "work", "steam-map-tests"));
string testRoot = Path.Combine(testParent, Guid.NewGuid().ToString("N"));
string hostModule = Path.Combine(testRoot, "host"), mapDir = Path.Combine(hostModule, "SceneObj", "test_scene");
Directory.CreateDirectory(mapDir);
File.WriteAllText(Path.Combine(mapDir, "scene.xscene"), "<scene name=\"test_scene\"/>");
byte[] terrain = System.Security.Cryptography.RandomNumberGenerator.GetBytes(24 * 1024 * 1024 + 13);
File.WriteAllBytes(Path.Combine(mapDir, "terrain.bin"), terrain);
var reservation = new TcpListener(IPAddress.Loopback, 0); reservation.Start();
int hostPort = ((IPEndPoint)reservation.LocalEndpoint).Port; reservation.Stop();
string roomDll = Path.GetFullPath(Path.Combine("src", "ForgeLink.Room", "bin", "Release", "net8.0", "ForgeLink.Room.dll"));
var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
info.ArgumentList.Add(roomDll); info.ArgumentList.Add("127.0.0.1"); info.ArgumentList.Add(hostPort.ToString()); info.ArgumentList.Add("test_scene");
info.Environment["FORGELINK_ROOM_KEY"] = "steam-map-test-secret";
info.Environment["FORGELINK_MAP_MODULE_DIR"] = hostModule;
using (var server = Process.Start(info) ?? throw new Exception("Room did not start."))
try
{
    var deadline = DateTime.UtcNow.AddSeconds(5);
    while (true)
    {
        try { using var probe = new TcpClient(); probe.Connect(IPAddress.Loopback, hostPort); break; }
        catch (SocketException) { if (server.HasExited || DateTime.UtcNow >= deadline) throw; Thread.Sleep(20); }
    }
    using var guestListener = new TcpListener(IPAddress.Loopback, 0); guestListener.Start();
    int guestPort = ((IPEndPoint)guestListener.LocalEndpoint).Port;
    var download = Task.Run(() => MapDownloader.Download(guestPort, "steam-map-test-secret", Path.Combine(testRoot, "incoming"), CancellationToken.None));
    using var guestBridge = guestListener.AcceptTcpClient();
    using var hostBridge = new TcpClient(); hostBridge.Connect(IPAddress.Loopback, hostPort);
    FakeSteam.RoutePair = true;
    SteamRelay.AttachProbePair(new HSteamNetConnection { m_HSteamNetConnection = 88 }, guestBridge,
                               new HSteamNetConnection { m_HSteamNetConnection = 99 }, hostBridge);
    deadline = DateTime.UtcNow.AddSeconds(15);
    while (!download.IsCompleted && DateTime.UtcNow < deadline) { SteamRelay.Tick(); Thread.Sleep(2); }
    Assert(download.IsCompleted, "map transfer through Steam pair finished");
    var receivedMap = download.GetAwaiter().GetResult();
    Assert(File.ReadAllBytes(Path.Combine(receivedMap.StagingDirectory, "SceneObj", "test_scene", "terrain.bin")).SequenceEqual(terrain), "map bytes through Steam pair");
}
finally
{
    SteamRelay.Stop(); FakeSteam.RoutePair = false; FakeSteam.RoutedIncoming.Clear();
    if (!server.HasExited) { server.Kill(); server.WaitForExit(); }
    string resolved = Path.GetFullPath(testRoot);
    if (!resolved.StartsWith(testParent.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
        (File.GetAttributes(resolved) & FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException("Unexpected test directory.");
    Directory.Delete(resolved, true);
}
Console.WriteLine("PASS: room-code validation and host/guest byte bridges with simulated Steam callbacks");

static void Wait(Func<bool> condition,string label)
{
    var end=DateTime.UtcNow.AddSeconds(5);
    while(!condition() && DateTime.UtcNow<end) { SteamRelay.Tick(); Thread.Sleep(10); }
    Assert(condition(),label);
}
static void Assert(bool condition,string label) { if(!condition) throw new Exception(label); }
