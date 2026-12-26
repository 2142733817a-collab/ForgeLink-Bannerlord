using System;
using System.Reflection;
using System.Runtime.InteropServices;

namespace ForgeLink.TerrainEditorTrial
{
    internal static class TrialQtInspector
    {
        [DllImport("Qt5Core.dll", EntryPoint = "?children@QObject@@QEBAAEBV?$QList@PEAVQObject@@@@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr Children(IntPtr obj);
        [DllImport("Qt5Core.dll", EntryPoint = "?inherits@QObject@@QEBA_NPEBD@Z", CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)] private static extern bool Inherits(IntPtr obj, [MarshalAs(UnmanagedType.LPStr)] string type);
        [DllImport("Qt5Core.dll", EntryPoint = "?objectName@QObject@@QEBA?AVQString@@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr ObjectName(IntPtr obj, out IntPtr result);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?windowTitle@QWidget@@QEBA?AVQString@@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr WindowTitle(IntPtr obj, out IntPtr result);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?dockWidgetArea@QMainWindow@@QEBA?AW4DockWidgetArea@Qt@@PEAVQDockWidget@@@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern int DockArea(IntPtr window, IntPtr dock);
        [DllImport("Qt5Core.dll", EntryPoint = "??1QString@@QEAA@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern void DestroyString(ref IntPtr text);
        public static void Dump(Assembly assembly, Action<string> log)
        {
            var menu = assembly.GetType("ForgeLink.Editor.NativeMenu", true);
            var main = (IntPtr)menu.GetMethod("EditorWindow", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);
            if (main == IntPtr.Zero) throw new InvalidOperationException("Editor Qt main window is unavailable.");
            IntPtr children = Children(main); if (children == IntPtr.Zero) return;
            IntPtr data = Marshal.ReadIntPtr(children);
            int first = Marshal.ReadInt32(data, 8), end = Marshal.ReadInt32(data, 12);
            if (first < 0 || end < first || end - first > 4096) throw new InvalidOperationException("Unexpected Qt children list.");
            for (int i = first; i < end; i++)
            {
                IntPtr child = Marshal.ReadIntPtr(data, 16 + i * IntPtr.Size);
                if (child == IntPtr.Zero || !Inherits(child, "QDockWidget")) continue;
                IntPtr name, title; ObjectName(child, out name); WindowTitle(child, out title);
                try { log("Qt dock: area=" + DockArea(main, child) + "; name=" + Text(name) + "; title=" + Text(title)); }
                finally { if (name != IntPtr.Zero) DestroyString(ref name); if (title != IntPtr.Zero) DestroyString(ref title); }
            }
        }
        private static string Text(IntPtr data)
        {
            if (data == IntPtr.Zero) return "";
            int length = Marshal.ReadInt32(data, 4);
            if (length < 0 || length > 4096) throw new InvalidOperationException("Unexpected Qt string.");
            return Marshal.PtrToStringUni(new IntPtr(data.ToInt64() + Marshal.ReadInt64(data, 16)), length);
        }
    }
}
