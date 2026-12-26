using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

namespace ForgeLink.TerrainEditorTrial
{
    internal sealed class AiDockLayoutTrialDriver
    {
        private const BindingFlags Flags = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        [DllImport("Qt5Widgets.dll", EntryPoint = "?height@QWidget@@QEBAHXZ", CallingConvention = CallingConvention.Cdecl)] private static extern int Height(IntPtr widget);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?x@QWidget@@QEBAHXZ", CallingConvention = CallingConvention.Cdecl)] private static extern int X(IntPtr widget);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?raise@QWidget@@QEAAXXZ", CallingConvention = CallingConvention.Cdecl)] private static extern void Raise(IntPtr widget);
        private readonly Action<string> log;
        private readonly Stopwatch timer = Stopwatch.StartNew();
        private Type bridge, dockType;
        private IntPtr window, anchor, dock;
        private int originalHeight, stage;
        public AiDockLayoutTrialDriver(Action<string> log) { this.log = log; }
        public bool Tick()
        {
            if (stage == 0)
            {
                var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
                bridge = assembly.GetType("ForgeLink.Editor.AiEditorBridge", true);
                dockType = assembly.GetType("ForgeLink.Editor.NativeAiDock", true);
                var menu = assembly.GetType("ForgeLink.Editor.NativeMenu", true);
                window = (IntPtr)Call(menu, "EditorWindow");
                anchor = (IntPtr)Call(dockType, "FindRightDock", window);
                if (anchor == IntPtr.Zero) throw new InvalidOperationException("Existing right-side editor tab was not found.");
                originalHeight = Height(anchor);
                Call(bridge, "Open");
                dock = (IntPtr)Call(dockType, "FindChild", window, "dock", "QDockWidget");
                if (dock == IntPtr.Zero) throw new InvalidOperationException("AI dock was not created.");
                timer.Restart(); stage = 1; log("AI tab opened inside the existing right-side editor group"); return false;
            }
            if (stage == 1 && timer.ElapsedMilliseconds >= 2000)
            {
                int actualHeight = Height(dock);
                if (X(anchor) >= 0 || X(dock) < 0 || actualHeight < originalHeight - 60)
                    throw new InvalidOperationException("AI did not fill the existing right tab: sceneX=" + X(anchor) + "; aiX=" + X(dock) + "; height=" + originalHeight + "/" + actualHeight);
                log("AI and scene are in one tab group; original/AI height=" + originalHeight + "/" + actualHeight);
                Raise(anchor); timer.Restart(); stage = 2; return false;
            }
            if (stage == 2 && timer.ElapsedMilliseconds >= 1000)
            {
                if (X(anchor) < 0 || X(dock) >= 0) throw new InvalidOperationException("Scene tab did not become active.");
                Raise(dock); timer.Restart(); stage = 3; return false;
            }
            if (stage == 3 && timer.ElapsedMilliseconds >= 1000)
            {
                if (X(dock) < 0 || X(anchor) >= 0) throw new InvalidOperationException("AI tab did not become active again.");
                log("right-side Scene and AI tabs both became active");
                timer.Restart(); stage = 4; return false;
            }
            if (stage == 4 && timer.ElapsedMilliseconds >= 12000)
            {
                Call(bridge, "Close"); return true;
            }
            return false;
        }
        private static object Call(Type type, string name, params object[] args)
        {
            try { return type.GetMethod(name, Flags).Invoke(null, args); }
            catch (TargetInvocationException ex) { throw new InvalidOperationException(name + " failed", ex.InnerException); }
        }
    }
}
