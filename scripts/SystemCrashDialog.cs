using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

// Only used by the isolated test launcher, never by the installed mod.
public static class ForgeLinkSystemCrashDialog
{
    public sealed class Match
    {
        public IntPtr Window;
        public uint ProcessId;
        public int ButtonId;
    }
    private delegate bool WindowCallback(IntPtr window, IntPtr state);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, IntPtr state);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr window, WindowCallback callback, IntPtr state);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int maxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder text, int maxCount);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetDlgItem(IntPtr window, int id);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, Input[] inputs, int size);

    [StructLayout(LayoutKind.Sequential)] private struct KeyboardInput { public ushort Key, Scan; public uint Flags, Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct MouseInput { public int X, Y; public uint Data, Flags, Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Explicit)] private struct InputData { [FieldOffset(0)] public KeyboardInput Keyboard; [FieldOffset(0)] public MouseInput Mouse; }
    [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Type; public InputData Data; }

    private static string Text(IntPtr window)
    {
        var text = new StringBuilder(2048); GetWindowText(window, text, text.Capacity); return text.ToString();
    }
    private static string Class(IntPtr window)
    {
        var text = new StringBuilder(256); GetClassName(window, text, text.Capacity); return text.ToString();
    }

    // Dialog contents, window owner and available button IDs must all agree.
    public static int Classify(string process, string title, string text, bool yes, bool no, bool ok, bool cancel)
    {
        text = Regex.Replace(text ?? "", "\\s+", " ").Trim();
        if (!string.Equals(process, "csrss", StringComparison.OrdinalIgnoreCase)) return 0;
        if (title == "*_*" && no && text == "The application faced a problem. We need to collect necessary files to fix this problem. Would you like to proceed?") return 7;
        if (title == "Always Ignore?" && text == "Would you like to always ignore this failure?")
        {
            if (yes) return 6;
            if (ok && cancel) return 1;
        }
        return 0;
    }

    public static bool IsOwnedWatchdog(int editorPid, string trialRoot, int parentPid, string name, string executable, string commandLine)
    {
        if (editorPid <= 0 || parentPid != editorPid || string.IsNullOrEmpty(trialRoot) ||
            !string.Equals(name, "Watchdog.exe", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(executable)) return false;
        string expected;
        try { expected = Path.GetFullPath(Path.Combine(trialRoot, "bin", "Win64_Shipping_wEditor", "Watchdog", "Watchdog.exe")); }
        catch { return false; }
        return string.Equals(executable, expected, StringComparison.OrdinalIgnoreCase) &&
            Regex.IsMatch(commandLine ?? "", @"(^|\s)-p\s+" + editorPid + @"(\s|$)", RegexOptions.IgnoreCase);
    }

    public static Match[] Find()
    {
        var result = new List<Match>();
        EnumWindows((window, ignored) =>
        {
            if (!IsWindowVisible(window) || Class(window) != "#32770") return true;
            uint pid; GetWindowThreadProcessId(window, out pid);
            string process;
            try { using (var p = Process.GetProcessById((int)pid)) process = p.ProcessName; }
            catch { return true; }
            if (!string.Equals(process, "csrss", StringComparison.OrdinalIgnoreCase)) return true;
            var children = new List<string>();
            EnumChildWindows(window, (child, _) => { if (Class(child) == "Static") children.Add(Text(child)); return true; }, IntPtr.Zero);
            foreach (string text in children)
            {
                int id = Classify(process, Text(window), text, GetDlgItem(window, 6) != IntPtr.Zero,
                    GetDlgItem(window, 7) != IntPtr.Zero, GetDlgItem(window, 1) != IntPtr.Zero, GetDlgItem(window, 2) != IntPtr.Zero);
                if (id != 0) { result.Add(new Match { Window = window, ProcessId = pid, ButtonId = id }); break; }
            }
            return true;
        }, IntPtr.Zero);
        return result.ToArray();
    }

    // Recheck the entire dialog immediately before sending anything.
    private static bool StillMatches(Match expected)
    {
        foreach (var current in Find())
            if (current.Window == expected.Window && current.ProcessId == expected.ProcessId && current.ButtonId == expected.ButtonId) return true;
        return false;
    }
    private static IntPtr VerifiedButton(Match match)
    {
        if (!StillMatches(match)) return IntPtr.Zero;
        var button = GetDlgItem(match.Window, match.ButtonId);
        if (button == IntPtr.Zero || Class(button) != "Button") return IntPtr.Zero;
        uint owner; GetWindowThreadProcessId(button, out owner);
        return owner == match.ProcessId ? button : IntPtr.Zero;
    }
    public static string Post(Match match)
    {
        var button = VerifiedButton(match);
        if (button == IntPtr.Zero) return "gone";
        return PostMessage(button, 0x00f5, IntPtr.Zero, IntPtr.Zero) ? "posted" : "post-blocked";
    }
    private static Input Key(ushort key, bool up)
    {
        return new Input { Type = 1, Data = new InputData { Keyboard = new KeyboardInput { Key = key, Flags = up ? 2u : 0u } } };
    }
    public static string SendConfirmation(Match match)
    {
        if (VerifiedButton(match) == IntPtr.Zero) return "gone";
        SetForegroundWindow(match.Window);
        if (GetForegroundWindow() != match.Window || VerifiedButton(match) == IntPtr.Zero) return "not-foreground";
        // Standard Windows message box mnemonics: Alt+N for No and Alt+Y for Yes.
        Input[] keys = match.ButtonId == 1
            ? new[] { Key(0x0d, false), Key(0x0d, true) }
            : new[] { Key(0x12, false), Key((ushort)(match.ButtonId == 7 ? 0x4e : 0x59), false),
                      Key((ushort)(match.ButtonId == 7 ? 0x4e : 0x59), true), Key(0x12, true) };
        uint sent = SendInput((uint)keys.Length, keys, Marshal.SizeOf(typeof(Input)));
        return sent == keys.Length ? "input-sent" : "input-blocked";
    }
}
