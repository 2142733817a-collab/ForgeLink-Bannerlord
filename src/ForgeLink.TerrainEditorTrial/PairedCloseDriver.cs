using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using TaleWorlds.Engine;
using Path = System.IO.Path;

namespace ForgeLink.TerrainEditorTrial
{
    // A sentinel swallows only the guard's replayed close, after the product
    // guard has synchronized. It keeps this disposable editor available for
    // verification and never touches a user's editor or desktop.
    internal sealed class PairedCloseDriver : IDisposable
    {
        private readonly string role, pairDirectory;
        private readonly bool isCloser, isDisconnect;
        private readonly Type session;
        private readonly object roomModel;
        private readonly MethodInfo tickRoomModel;
        private readonly Action<string> log;
        private readonly float[] initialLayer;
        private readonly float startX;
        private readonly CloseSentinel sentinel;
        private string targetTag;
        private int phase;
        private long closeRequestedAt;
        [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        public PairedCloseDriver(Scene scene, string root, Action<string> log)
        {
            this.log = log; role = Environment.GetEnvironmentVariable("FORGELINK_TRIAL_PAIR_ROLE");
            if (role != "guest" && role != "owner") throw new InvalidOperationException("Invalid close trial role.");
            bool closeOwner = File.Exists(Path.Combine(root, "close-owner-paired-trial"));
            isDisconnect = File.Exists(Path.Combine(root, "disconnect-paired-trial"));
            isCloser = (role == "owner") == closeOwner;
            pairDirectory = Path.GetFullPath(Environment.GetEnvironmentVariable("FORGELINK_TRIAL_PAIR_DIR") ?? "");
            string baseDirectory = Path.GetDirectoryName(root.TrimEnd('\\', '/'));
            string pairRoot = Path.GetDirectoryName(pairDirectory);
            if (Path.GetFileName(pairDirectory) != "pair-control" || Path.GetDirectoryName(pairRoot) != baseDirectory ||
                !Path.GetFileName(pairRoot).StartsWith("trial-", StringComparison.Ordinal) || !Directory.Exists(pairDirectory) ||
                (File.GetAttributes(pairDirectory) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Invalid isolated close-trial directory.");
            var target = TargetAtStart(scene); startX = target.GetGlobalFrame().origin.x;
            initialLayer = NativeTerrainTrial.CaptureTestLayer(scene, log);
            var assembly = AppDomain.CurrentDomain.GetAssemblies().SingleOrDefault(a => a.GetName().Name == "ForgeLink.Editor");
            session = assembly?.GetType("ForgeLink.Editor.Session", true) ?? throw new InvalidOperationException("Product module not loaded.");
            var menu = assembly.GetType("ForgeLink.Editor.NativeMenu", true);
            var handle = (IntPtr)menu.GetMethod("EditorWindowHandle", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);
            if (handle == IntPtr.Zero) throw new InvalidOperationException("Could not locate isolated editor window for close test.");
            if (isCloser && !isDisconnect) sentinel = new CloseSentinel(handle);
            if (isCloser && isDisconnect)
            {
                var type = assembly.GetType("ForgeLink.Editor.RoomViewModel", true);
                roomModel = Activator.CreateInstance(type, true);
                tickRoomModel = type.GetMethod("Tick", BindingFlags.Instance | BindingFlags.NonPublic);
                if (tickRoomModel == null) throw new InvalidOperationException("Missing disconnect coordinator.");
            }
            int port;
            if (!int.TryParse(Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOM_PORT"), out port) || port < 1 || port > 65535)
                throw new InvalidOperationException("Missing close trial room.");
            string key = Environment.GetEnvironmentVariable("FORGELINK_ROOM_KEY");
            string token = role == "owner" ? Environment.GetEnvironmentVariable("FORGELINK_OWNER_TOKEN") : null;
            session.GetMethod("Connect", BindingFlags.Static | BindingFlags.Public).Invoke(null,
                new object[] { "127.0.0.1", port, key, "forgelink_trial_scene", token });
        }
        public bool Tick(Scene scene)
        {
            if (!Flag("IsActive") && !(isCloser && isDisconnect && phase == 2)) throw new InvalidOperationException("The close test session disconnected.");
            if (phase == 0)
            {
                if (!Flag("IsReady") || !Flag("PaintReady")) return false;
                var target = TargetAtStart(scene);
                targetTag = target.Tags.Single(t => t != null && t.StartsWith("forgelink_", StringComparison.Ordinal));
                File.WriteAllText(Path.Combine(pairDirectory, role + "-close-object-id"), targetTag);
                Ready(role == "guest" ? "guest-product-ready" : "owner-product-ready"); phase = 1; return false;
            }
            if (phase == 1)
            {
                if (!File.Exists(Path.Combine(pairDirectory, "guest-product-ready")) || !File.Exists(Path.Combine(pairDirectory, "owner-product-ready"))) return false;
                string other = File.ReadAllText(Path.Combine(pairDirectory, (role == "guest" ? "owner" : "guest") + "-close-object-id"));
                if (other != targetTag) throw new InvalidOperationException("Close trial object identities differ.");
                if (isCloser)
                {
                    NativeTerrainTrial.PaintOne(scene, log);
                    var entity = Find(scene, targetTag) ?? throw new InvalidOperationException("Close trial object disappeared.");
                    var frame = entity.GetGlobalFrame(); frame.origin.x = startX + 7;
                    entity.SetGlobalFrame(in frame, true); entity.UpdateTriadFrameForEditor();
                    closeRequestedAt = Stopwatch.GetTimestamp();
                    if (isDisconnect) roomModel.GetType().GetMethod("ExecuteDisconnect").Invoke(roomModel, null);
                    else if (!PostMessage(sentinel.Window, 0x0010, IntPtr.Zero, IntPtr.Zero)) throw new InvalidOperationException("Could not request the test editor close.");
                    Ready("closer-requested-close"); log(role + " requested " + (isDisconnect ? "disconnect" : "close") + " immediately after unsaved object and paint edits"); phase = 2;
                }
                else phase = 10;
                return false;
            }
            if (!isCloser && phase == 10 && File.Exists(Path.Combine(pairDirectory, "closer-requested-close")))
            {
                var target = Find(scene, targetTag);
                if (target == null || Math.Abs(target.GetGlobalFrame().origin.x - (startX + 7)) > .001f) return false;
                if (Difference(initialLayer, NativeTerrainTrial.CaptureTestLayer(scene, log)) == 0) return false;
                var seenAt = Stopwatch.GetTimestamp();
                var seenFile = Path.Combine(pairDirectory, "peer-saw-close-sync");
                File.WriteAllText(seenFile + ".tmp", seenAt.ToString(CultureInfo.InvariantCulture));
                File.Move(seenFile + ".tmp", seenFile);
                log(role + " received both final object and paint edits"); phase = 11; return false;
            }
            if (isCloser && isDisconnect && phase == 2)
            {
                tickRoomModel.Invoke(roomModel, null);
                if (Flag("IsActive")) return false;
                long disconnectedAt = Stopwatch.GetTimestamp(), peerSeenAt;
                string seenFile = Path.Combine(pairDirectory, "peer-saw-close-sync");
                if (!File.Exists(seenFile) || !long.TryParse(File.ReadAllText(seenFile), NumberStyles.None, CultureInfo.InvariantCulture, out peerSeenAt) || peerSeenAt > disconnectedAt)
                    throw new InvalidOperationException("Disconnect completed before the peer observed both final edits.");
                Ready("closer-close-replayed"); log("PASS: " + role + " disconnected after the peer received both final edits"); phase = 3; return true;
            }
            if (isCloser && !isDisconnect && phase == 2 && sentinel.SawReplay && File.Exists(Path.Combine(pairDirectory, "peer-saw-close-sync")))
            {
                double seconds = (sentinel.ReplayedAt - closeRequestedAt) / (double)Stopwatch.Frequency;
                if (seconds < 3) throw new InvalidOperationException("Editor close was replayed before the three-second wait.");
                long peerSeenAt;
                if (!long.TryParse(File.ReadAllText(Path.Combine(pairDirectory, "peer-saw-close-sync")), NumberStyles.None, CultureInfo.InvariantCulture, out peerSeenAt) || peerSeenAt > sentinel.ReplayedAt)
                    throw new InvalidOperationException("Editor close replayed before the peer observed both final edits.");
                Ready("closer-close-replayed"); log("PASS: " + role + " close replayed after final synchronization and " + seconds.ToString("F2") + " seconds"); phase = 3; return true;
            }
            if (!isCloser && phase == 11 && File.Exists(Path.Combine(pairDirectory, "closer-close-replayed")))
            { log("PASS: " + role + " confirmed final remote object and paint changes before close"); phase = 12; return true; }
            return phase == 3 || phase == 12;
        }
        private static int Difference(float[] a, float[] b) { if (a.Length != b.Length) throw new InvalidDataException("Terrain sample lengths differ."); int count=0; for (int i=0;i<a.Length;i++) if (a[i]!=b[i]) count++; return count; }
        private static List<GameEntity> All(Scene scene) { var list=new List<GameEntity>(); scene.GetEntities(ref list); return list.Where(e => e != null && e.Pointer != UIntPtr.Zero).ToList(); }
        private static GameEntity Find(Scene scene, string tag) => All(scene).SingleOrDefault(e => e.Tags.Contains(tag));
        private static GameEntity TargetAtStart(Scene scene) => All(scene).Single(e => e.GetPrefabName() == "merchandise_gold" &&
            Math.Abs(e.GetGlobalFrame().origin.x - 243.773f) < .05f && Math.Abs(e.GetGlobalFrame().origin.y - 264.312f) < .05f);
        private bool Flag(string name) => (bool)session.GetProperty(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).GetValue(null);
        private void Ready(string name) => File.WriteAllText(Path.Combine(pairDirectory, name), "ready");
        public void Dispose()
        {
            sentinel?.Dispose();
            try { session.GetMethod("Stop", BindingFlags.Static | BindingFlags.Public).Invoke(null, new object[] { "Isolated close trial finished" }); } catch { }
        }

        private sealed class CloseSentinel : IDisposable
        {
            [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate IntPtr SubclassProc(IntPtr hwnd,uint message,IntPtr wParam,IntPtr lParam,UIntPtr id,UIntPtr data);
            [DllImport("comctl32.dll", SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowSubclass(IntPtr hwnd,SubclassProc proc,UIntPtr id,UIntPtr data);
            [DllImport("comctl32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool RemoveWindowSubclass(IntPtr hwnd,SubclassProc proc,UIntPtr id);
            [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hwnd,uint message,IntPtr wParam,IntPtr lParam);
            private readonly SubclassProc proc; private readonly UIntPtr id=new UIntPtr(0x464c5443);
            public IntPtr Window { get; } public bool SawReplay { get; private set; } public long ReplayedAt { get; private set; }
            public CloseSentinel(IntPtr window)
            {
                Window=window; proc=Handle;
                if (!SetWindowSubclass(Window,proc,id,UIntPtr.Zero)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(),"Install isolated close sentinel");
            }
            private IntPtr Handle(IntPtr hwnd,uint message,IntPtr wParam,IntPtr lParam,UIntPtr subclass,UIntPtr data)
            {
                if (message == 0x0010) { SawReplay=true; ReplayedAt=Stopwatch.GetTimestamp(); return IntPtr.Zero; }
                return DefSubclassProc(hwnd,message,wParam,lParam);
            }
            public void Dispose() { RemoveWindowSubclass(Window,proc,id); }
        }
    }
}
