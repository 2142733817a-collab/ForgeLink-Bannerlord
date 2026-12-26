using System;
using System.Runtime.InteropServices;
using static System.IntPtr;

namespace ForgeLink.Editor.SoloSave
{
    internal sealed class EditorInput
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct LastInputInfo { internal uint Size, Time; }

        [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInputInfo info);
        [DllImport("user32.dll")] private static extern bool GetKeyboardState([Out] byte[] state);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();

        private readonly byte[] down = new byte[256];
        private uint last;
        private bool sampled;

        // Treat activity as a hint, not proof of a dirty scene. This editor
        // leaves isWindowModified false even after real scene edits. Never
        // capture keystrokes or let input in a different application mark edits.
        internal bool Sample(out bool busy)
        {
            busy = Qt.ActiveModal() != Zero || Qt.ActivePopup() != Zero || Qt.MouseGrabber() != Zero;
            var focus = Qt.FocusWidget();
            if (focus != Zero && Qt.Inherits(focus, "QLineEdit") && Qt.LineModified(focus)) busy = true;
            var input = new LastInputInfo { Size = 8 };
            if (!GetLastInputInfo(ref input)) { busy = true; return false; }
            bool changed = sampled && input.Time != last;
            last = input.Time;
            sampled = true;
            var hwnd = GetForegroundWindow();
            if (hwnd == Zero || GetWindowThreadProcessId(hwnd, out var pid) == 0 || pid != GetCurrentProcessId())
                return false;
            // A held pointer can be perfectly still during a drag, brush stroke
            // or selection. Never count this as an idle pause.
            bool held = GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0 || GetAsyncKeyState(4) < 0;
            if (GetKeyboardState(down))
            {
                for (int i = 1; i < down.Length; ++i)
                    if ((down[i] & 128) != 0) { held = true; break; }
                Array.Clear(down, 0, down.Length);
            }
            busy |= held;
            return changed || held;
        }
    }
}
