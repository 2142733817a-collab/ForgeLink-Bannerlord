using System.Net;
using System.Net.Sockets;
using ForgeLink.Editor;
using TaleWorlds.MountAndBlade;

string exe=Path.GetFullPath(args.Length == 1 ? args[0] : "dist/ForgeTools/Server/ForgeTools.Room.exe");
string moduleDir=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..",".."));
string serverDir=Path.Combine(moduleDir,"Server"); Directory.CreateDirectory(serverDir);
File.Copy(exe,Path.Combine(serverDir,"ForgeTools.Room.exe"),true);
var reservation=new TcpListener(IPAddress.Loopback,0); reservation.Start(); int port=((IPEndPoint)reservation.LocalEndpoint).Port; reservation.Stop();
MBEditor._editorScene=new TaleWorlds.Engine.Scene();
try
{
    try { HostedRoom.Start("8.8.8.8",port,"test-secret-long-enough","test_scene"); throw new Exception("public bind accepted"); }
    catch (InvalidOperationException) { }
    HostedRoom.Start("127.0.0.1",port,"test-secret-long-enough","test_scene");
    var end=DateTime.UtcNow.AddSeconds(10);
    while(!Session.IsReady && DateTime.UtcNow<end) { HostedRoom.Poll(); Session.Poll(); Thread.Sleep(20); }
    Assert(Session.IsReady,"host started and connected: "+string.Join(" | ",Log.Messages));
    Assert(Session.IsOwner,"host child process authenticated the launcher-generated owner token");
    Session.Stop("done");
    Assert(!HostedRoom.IsRunning,"child stopped on disconnect");
    var released=false; end=DateTime.UtcNow.AddSeconds(5);
    while(!released && DateTime.UtcNow<end) { try { var listener=new TcpListener(IPAddress.Loopback,port); listener.Start(); listener.Stop(); released=true; } catch(SocketException) { Thread.Sleep(50); } }
    Assert(released,"server released port");
    Console.WriteLine("PASS: host button workflow starts hidden room, connects, and stops child on disconnect");
}
finally { Session.Stop("cleanup"); HostedRoom.Stop(); }
static void Assert(bool condition,string message) { if (!condition) throw new Exception(message); }

namespace TaleWorlds.Engine { public class Scene { public UIntPtr Pointer=(UIntPtr)1; public string GetName()=>"test_scene"; public string GetModulePath()=>""; } }
namespace TaleWorlds.MountAndBlade { public static class MBEditor { public static TaleWorlds.Engine.Scene _editorScene; } }
namespace ForgeLink.Editor
{
    internal static class ManagedScriptCatalog { public static string Encode() => null; }
    internal static class SteamRelay { public static void Stop() { } }
    internal static class Log { public static List<string> Messages=new(); public static void Write(string message)=>Messages.Add(message); public static void FileOnly(string message)=>Messages.Add(message); }
    internal static class AutoBackup { public static bool TryResolve(string name,string path,out string moduleDir,out string module) { moduleDir=null; module=null; return false; } }
    internal static class Session
    {
        private static RoomConnection connection;
        public static bool IsActive => connection!=null;
        public static bool IsReady;
        public static bool IsOwner;
        public static void Connect(string host,int port,string key,string expectedRoomScene=null,string ownerToken=null) { connection=new RoomConnection(); connection.Start(host,port,key,"test_scene",ownerToken); }
        public static void Poll() { if (connection!=null && connection.TryRead(out var msg)) { IsReady=(string)msg["type"]=="snapshot"; if (IsReady) IsOwner=(bool?)msg["isOwner"] == true; } }
        public static void Stop(string reason) { connection?.Dispose(); connection=null; IsReady=false; IsOwner=false; HostedRoom.Stop(); }
    }
}
