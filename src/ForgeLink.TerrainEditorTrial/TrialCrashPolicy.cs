using System;
using System.Runtime.InteropServices;

namespace ForgeLink.TerrainEditorTrial
{
    // This type is compiled into the isolated test module only. It does not
    // change registry, Steam settings, or any other process's crash handling.
    internal static class TrialCrashPolicy
    {
        [DllImport("kernel32.dll")] private static extern uint GetErrorMode();
        [DllImport("kernel32.dll")] private static extern uint SetErrorMode(uint mode);
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] private static extern int WerGetFlags(IntPtr process, out uint flags);
        [DllImport("kernel32.dll")] private static extern int WerSetFlags(uint flags);

        internal static void Ensure()
        {
            uint mode = GetErrorMode();
            if ((mode & 0x0003u) != 0x0003u) SetErrorMode(mode | 0x0003u);
            int result = WerGetFlags(GetCurrentProcess(), out uint flags);
            if (result < 0) throw new InvalidOperationException("Cannot inspect isolated test error reporting: " + result);
            uint desired = (flags | 0x0020u) & ~0x0010u; // NO_UI, not ALWAYS_SHOW_UI
            if (desired != flags && WerSetFlags(desired) < 0) throw new InvalidOperationException("Cannot disable isolated test error-reporting UI.");
        }

        internal static void Verify()
        {
            if ((GetErrorMode() & 0x0003u) != 0x0003u || WerGetFlags(GetCurrentProcess(), out uint flags) < 0 ||
                (flags & 0x0020u) == 0 || (flags & 0x0010u) != 0)
                throw new InvalidOperationException("The isolated editor's no-dialog crash policy is not active.");
        }
    }
}
