using System.Runtime.InteropServices;
using System.Text;

internal static class Program
{
    private const string SafeMode = "Game shut down unexpectedly on previous session. Would you like to enable safe mode?";
    private const string Problem = "The application faced a problem. We need to collect necessary files to fix this problem. Would you like to upload these files now ?";
    private const string Ignore = "Would you like to always ignore this failure?";

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(IntPtr owner, string text, string caption, uint type);
    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindow callback, IntPtr state);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, StringBuilder text, int maxCount);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll")]
    private static extern IntPtr GetDlgItem(IntPtr window, int id);
    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    private delegate bool EnumWindow(IntPtr window, IntPtr state);

    private static void Expect(string name, int actual, int expected)
    {
        if (actual != expected) throw new InvalidOperationException($"{name}: expected {expected}, got {actual}");
        Console.WriteLine($"PASS {name}: {actual}");
    }

    private static void Main()
    {
        if (!ForgeLinkHiddenDesktopTrial.IsExpectedTestDesktop)
        {
            Console.Error.WriteLine("Run dialog tests only through the isolated test launcher.");
            Environment.ExitCode = 1;
            return;
        }
        // A lookalike title with different content must never be clicked by the inspector.
        // The test's own thread selects Yes after a short delay so the dialog can close.
        var decoyCloser = new Thread(() =>
        {
            Thread.Sleep(1800);
            EnumWindows((window, _) =>
            {
                GetWindowThreadProcessId(window, out var process);
                var title = new StringBuilder(256);
                GetWindowText(window, title, title.Capacity);
                if (process == Environment.ProcessId && title.ToString() == "Safe Mode")
                {
                    var yes = GetDlgItem(window, 6);
                    if (yes != IntPtr.Zero) PostMessage(yes, 0x00f5, IntPtr.Zero, IntPtr.Zero);
                }
                return true;
            }, IntPtr.Zero);
        }) { IsBackground = true };
        decoyCloser.Start();
        Expect("different message left alone", MessageBox(IntPtr.Zero, "Different message", "Safe Mode", 4), 6);
        decoyCloser.Join();
        Expect("safe mode: No", MessageBox(IntPtr.Zero, SafeMode, "Safe Mode", 4), 7);
        Expect("crash report: No", MessageBox(IntPtr.Zero, Problem, "Bannerlord", 4), 7);
        Expect("always ignore: Yes", MessageBox(IntPtr.Zero, Ignore, "Always Ignore?", 4), 6);
        Expect("always ignore: OK", MessageBox(IntPtr.Zero, Ignore, "Always Ignore?", 1), 1);
    }
}
