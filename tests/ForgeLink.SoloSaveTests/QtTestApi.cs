using System;
using System.Runtime.InteropServices;
using static System.IntPtr;
using static ForgeLink.Editor.SoloSave.Qt;

namespace ForgeLink.Editor.SoloSave
{
    internal static class QtTestApi
    {
        private const string Core = "Qt5Core.dll", Widgets = "Qt5Widgets.dll", Gui = "Qt5Gui.dll";
        [StructLayout(LayoutKind.Sequential)]
        internal struct Rect { internal int X1, Y1, X2, Y2; }

        [DllImport("kernel32.dll", CharSet=CharSet.Unicode)]
        internal static extern bool SetDllDirectory(string directory);
        [DllImport(Widgets, EntryPoint = "??0QApplication@@QEAA@AEAHPEAPEADH@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr NewApp(IntPtr memory, ref int argc, IntPtr argv, int flags);
        [DllImport(Widgets, EntryPoint = "??1QApplication@@UEAA@XZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void DestroyApp(IntPtr app);
        [DllImport(Widgets, EntryPoint = "??0QMainWindow@@QEAA@PEAVQWidget@@V?$QFlags@W4WindowType@Qt@@@@@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr NewWindow(IntPtr memory, IntPtr parent, int flags);
        [DllImport(Widgets, EntryPoint = "??1QMainWindow@@UEAA@XZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void DestroyWindow(IntPtr window);
        [DllImport(Widgets, EntryPoint = "?menuBar@QMainWindow@@QEBAPEAVQMenuBar@@XZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr GetMenu(IntPtr window);
        [DllImport(Widgets, EntryPoint = "?trigger@QAction@@QEAAXXZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void Trigger(IntPtr action);
        [DllImport(Widgets, EntryPoint = "?click@QAbstractButton@@QEAAXXZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void Click(IntPtr button);
        [DllImport(Widgets, EntryPoint = "?reject@QDialog@@UEAAXXZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void Reject(IntPtr dialog);
        [DllImport(Widgets, EntryPoint = "??0QProgressBar@@QEAA@PEAVQWidget@@@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr NewBar(IntPtr memory, IntPtr parent);
        [DllImport(Widgets, EntryPoint = "?show@QWidget@@QEAAXXZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void Show(IntPtr widget);
        [DllImport(Widgets, EntryPoint = "?resize@QWidget@@QEAAXHH@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void Resize(IntPtr widget, int width, int height);
        [DllImport(Core, EntryPoint = "?processEvents@QCoreApplication@@SAXV?$QFlags@W4ProcessEventsFlag@QEventLoop@@@@@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void Events(int flags = 0);
        [DllImport(Core, EntryPoint = "?sendPostedEvents@QCoreApplication@@SAXPEAVQObject@@H@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void Posted(IntPtr receiver, int type);
        [DllImport(Widgets, EntryPoint = "?grab@QWidget@@QEAA?AVQPixmap@@AEBVQRect@@@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr Grab(IntPtr widget, IntPtr pixmap, ref Rect area);
        [DllImport(Gui, EntryPoint = "?save@QPixmap@@QEBA_NAEBVQString@@PEBDH@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.I1)] internal static extern bool SavePixmap(IntPtr image, ref IntPtr path, [MarshalAs(UnmanagedType.LPStr)] string format, int quality);
        [DllImport(Gui, EntryPoint = "??1QPixmap@@UEAA@XZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void DestroyPixmap(IntPtr pixmap);
        [DllImport(Widgets, EntryPoint = "?isWindowModified@QWidget@@QEBA_NXZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.I1)] internal static extern bool IsModified(IntPtr widget);
        [DllImport(Widgets, EntryPoint = "?isEnabled@QAction@@QEBA_NXZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.I1)] internal static extern bool ActionEnabled(IntPtr obj);

        internal static void Screenshot(IntPtr widget, string path)
        {
            var rect = new Rect { X2 = Width(widget) - 1, Y2 = Height(widget) - 1 };
            var buffer = Marshal.AllocHGlobal(256);
            try
            {
                Grab(widget, buffer, ref rect);
                try
                {
                    Set(buffer, path, (IntPtr obj, ref IntPtr text) =>
                    {
                        if (!SavePixmap(obj, ref text, "PNG", -1)) throw new InvalidOperationException("Cannot save Qt screenshot");
                    });
                }
                finally { DestroyPixmap(buffer); }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }
}
