using System;
using System.Runtime.InteropServices;

namespace ForgeLink.Editor
{
    internal static class MaterialInput
    {
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?activeModalWidget@QApplication@@SAPEAVQWidget@@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr ActiveModalWidget();

        internal static bool Busy => ActiveModalWidget() != IntPtr.Zero || (GetAsyncKeyState(1) & 0x8000) != 0 ||
            (GetAsyncKeyState(2) & 0x8000) != 0 || (GetAsyncKeyState(4) & 0x8000) != 0;
    }
}
