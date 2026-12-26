using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using TaleWorlds.MountAndBlade;

namespace ForgeLink.Editor
{
    // A private child process is used because the room server targets .NET 8 while the editor
    // runs on .NET Framework. The player starts and stops it from the editor panel.
    internal static class HostedRoom
    {
        private static Process process;
        private static volatile bool ready;
        private static string address, secret, sceneName, ownerToken;
        private static int port;
        private static Stopwatch startup;
        public static Action OnReady { get; set; }
        public static bool IsRunning => process != null;
        public static void Start(string host, int roomPort, string key, string scene)
        {
            if (process != null || Session.IsActive) throw new InvalidOperationException("请先断开当前房间");
            if (!IPAddress.TryParse(host, out var ip) || !IsPrivate(ip))
                throw new InvalidOperationException("请输入本机局域网或虚拟局域网 IPv4 地址");
            if (roomPort < 1 || roomPort > 65535 || key == null || Encoding.UTF8.GetByteCount(key) < 12 || Encoding.UTF8.GetByteCount(key) > 256)
                throw new InvalidOperationException("端口或密码无效：密码需 12–256 字节");
            if (string.IsNullOrWhiteSpace(scene) || scene.Length > 128) throw new InvalidOperationException("请先打开已保存的场景");
            var assemblyDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            var moduleDir = Directory.GetParent(Directory.GetParent(assemblyDir).FullName).FullName;
            var executable = Path.Combine(moduleDir, "Server", "ForgeTools.Room.exe");
            if (!File.Exists(executable)) throw new FileNotFoundException("缺少房间服务程序，请重新安装完整的 ForgeTools 模组");
            var info = new ProcessStartInfo(executable, "\"" + host + "\" " + roomPort + " \"" + scene.Replace("\"", "") + "\"")
            {
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Path.GetDirectoryName(executable)
            };
            info.EnvironmentVariables["FORGELINK_ROOM_KEY"] = key;
            ownerToken = Guid.NewGuid().ToString("N");
            info.EnvironmentVariables["FORGELINK_OWNER_TOKEN"] = ownerToken;
            info.EnvironmentVariables["FORGELINK_PARENT_PID"] = Process.GetCurrentProcess().Id.ToString();
            info.EnvironmentVariables.Remove("FORGELINK_MANAGED_SCRIPT_CATALOG");
            try { var catalog = ManagedScriptCatalog.Encode(); if (catalog != null) info.EnvironmentVariables["FORGELINK_MANAGED_SCRIPT_CATALOG"] = catalog; }
            catch (Exception ex) { Log.Write("无法检查地图脚本依赖；请确保双方安装相同资源：" + ex.Message); }
            var current = MBEditor._editorScene;
            if (current != null && current.Pointer != UIntPtr.Zero && current.GetName() == scene &&
                AutoBackup.TryResolve(scene, current.GetModulePath(), out var mapModule, out _))
                info.EnvironmentVariables["FORGELINK_MAP_MODULE_DIR"] = mapModule;
            address = host; port = roomPort; secret = key; sceneName = scene; ready = false;
            var child = new Process { StartInfo = info, EnableRaisingEvents = true };
            child.OutputDataReceived += (_, e) =>
            {
                if (e.Data == null) return;
                if (e.Data.StartsWith("ForgeLink experimental room listening", StringComparison.Ordinal)) ready = true;
                // Allow only fixed diagnostics without addresses, room codes, or map paths.
                else if (e.Data == "Map transfer: started" || e.Data == "Map transfer: all messages queued" || e.Data == "Map transfer: receipt confirmed" ||
                         e.Data == "Map transfer: windowed" || e.Data == "Map transfer: resumed" || e.Data == "Map transfer: checkpoint timeout" || e.Data == "Map transfer: receipt timeout" ||
                         e.Data == "Map transfer: received 25%" || e.Data == "Map transfer: received 50%" || e.Data == "Map transfer: received 75%" ||
                         e.Data == "Map transfer: failed IOException" || e.Data == "Map transfer: failed UnauthorizedAccessException" ||
                         e.Data == "Map transfer: failed InvalidDataException" || e.Data == "Map transfer: failed ArgumentException")
                    Log.FileOnly("Room server: " + e.Data);
            };
            // Drain stderr without storing credentials or blocking the child on a full pipe.
            child.ErrorDataReceived += (_, e) => { };
            try
            {
                if (!child.Start()) throw new InvalidOperationException("房间服务启动失败");
                process = child;
                child.BeginOutputReadLine(); child.BeginErrorReadLine(); startup = Stopwatch.StartNew();
            }
            catch { try { if (!child.HasExited) child.Kill(); } catch { } child.Dispose(); process = null; secret = null; ownerToken = null; throw; }
        }
        public static void Poll()
        {
            if (process == null) return;
            if (process.HasExited) { Stop(); if (Session.IsActive) Session.Stop("房间服务已退出"); Log.Write("房间服务已退出，可能是地址或端口不可用。"); return; }
            if (ready && secret != null)
            {
                var current = MBEditor._editorScene;
                if (current == null || current.GetName() != sceneName) { Stop(); Log.Write("场景已切换，房间未启动。"); return; }
                string key = secret, token = ownerToken; secret = null; ownerToken = null;
                try { var action = OnReady; OnReady = null; action?.Invoke(); Session.Connect(address, port, key, ownerToken: token); }
                catch (Exception ex) { Stop(); SteamRelay.Stop(); Log.Write("连接房主房间失败：" + ex.Message); }
            }
            else if (!ready && startup.Elapsed > TimeSpan.FromSeconds(15))
            { Stop(); Log.Write("房间服务启动超时。"); }
        }
        public static void Stop()
        {
            var child = Interlocked.Exchange(ref process, null);
            secret = null; ownerToken = null; ready = false; startup = null;
            OnReady = null;
            if (child == null) return;
            try { if (!child.HasExited) child.Kill(); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
            child.Dispose();
        }
        private static bool IsPrivate(IPAddress ip)
        {
            if (ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) return false;
            var b = ip.GetAddressBytes();
            return b[0] == 127 || b[0] == 10 || b[0] == 192 && b[1] == 168 ||
                   b[0] == 172 && b[1] >= 16 && b[1] <= 31 || b[0] == 100 && b[1] >= 64 && b[1] <= 127;
        }
    }
}
