#nullable disable
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

// A desktop on WinSta0 still shares the physical pointer with the user.
// All engine trials use a unique desktop on a non-interactive window station. Never
// repair a failed launch by moving the game onto the user's desktop.
public sealed class ForgeLinkHiddenDesktopTrial : IDisposable {
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)] struct Startup {
        public int cb; public string reserved, desktop, title;
        public int x,y,xsize,ysize,xchars,ychars,fill,flags;
        public short show, reserved2size; public IntPtr reserved2, input, output, error;
    }
    [StructLayout(LayoutKind.Sequential)] struct ProcessInfo { public IntPtr process, thread; public int pid, tid; }
    [StructLayout(LayoutKind.Sequential)] struct BasicLimits {
        public long processTime, jobTime; public uint flags; public UIntPtr minWork, maxWork;
        public uint processCount; public UIntPtr affinity; public uint priority, scheduling;
    }
    [StructLayout(LayoutKind.Sequential)] struct IoCounters { public ulong readOps, writeOps, otherOps, readBytes, writeBytes, otherBytes; }
    [StructLayout(LayoutKind.Sequential)] struct ExtendedLimits {
        public BasicLimits basic; public IoCounters io; public UIntPtr processMemory, jobMemory, peakProcessMemory, peakJobMemory;
    }
    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern IntPtr CreateWindowStation(string name, uint flags, uint access, IntPtr security);
    [DllImport("user32.dll", SetLastError=true)] static extern IntPtr GetProcessWindowStation();
    [DllImport("user32.dll", SetLastError=true)] static extern bool SetProcessWindowStation(IntPtr handle);
    [DllImport("user32.dll", SetLastError=true)] static extern bool CloseWindowStation(IntPtr handle);
    [DllImport("user32.dll", SetLastError=true)] static extern IntPtr GetThreadDesktop(uint threadId);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [StructLayout(LayoutKind.Sequential)] struct UserObjectFlags { public int inherit, reserved; public uint flags; }
    [DllImport("user32.dll", EntryPoint="GetUserObjectInformationW", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern bool UserName(IntPtr handle, int index, StringBuilder value, int length, out int needed);
    [DllImport("user32.dll", EntryPoint="GetUserObjectInformationW", SetLastError=true)]
    static extern bool UserFlags(IntPtr handle, int index, out UserObjectFlags value, int length, out int needed);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern IntPtr CreateDesktop(string name, IntPtr dev, IntPtr devmode, uint flags, uint access, IntPtr security);
    [DllImport("user32.dll", SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern IntPtr CreateJobObject(IntPtr attributes, string name);
    [DllImport("kernel32.dll", SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] static extern bool SetInformationJobObject(IntPtr job, int info, IntPtr value, uint length);
    [DllImport("kernel32.dll", SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] static extern bool CreateProcess(string exe, StringBuilder command, IntPtr processAttributes, IntPtr threadAttributes, bool inherit, uint flags, IntPtr environment, string currentDirectory, ref Startup startup, out ProcessInfo processInfo);
    [DllImport("kernel32.dll")] static extern uint GetErrorMode();
    [DllImport("kernel32.dll")] static extern uint SetErrorMode(uint mode);
    [DllImport("kernel32.dll", SetLastError=true)] static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll", SetLastError=true)] static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] static extern bool GetExitCodeProcess(IntPtr process, out uint code);
    [DllImport("kernel32.dll", SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] static extern bool TerminateProcess(IntPtr process, uint code);
    [DllImport("kernel32.dll", SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] static extern bool CloseHandle(IntPtr handle);
    IntPtr station, desktop, job, process;
    public int ProcessId { get; private set; }
    public string DesktopPath { get; private set; }
    static readonly object StationGate = new object();
    const uint GenericAll = 0x10000000, CreateOnly = 1, VisibleStation = 1;
    static void Check(bool ok, string action) {
        if (ok) return;
        int error = Marshal.GetLastWin32Error();
        throw new Win32Exception(error, action + " (Win32 " + error + "): " + new Win32Exception(error).Message);
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct ScreenRange {
        public int Left, Top, Right, Bottom;
        public bool Covers(ScreenRange area) {
            // Mixed-DPI monitors can round the virtual screen edges differently.
            const int tolerance = 4;
            return area.Left < area.Right && area.Top < area.Bottom &&
                Left <= area.Left + tolerance && Top <= area.Top + tolerance &&
                Right >= area.Right - tolerance && Bottom >= area.Bottom - tolerance;
        }
        public override string ToString() { return Left + "," + Top + " .. " + Right + "," + Bottom; }
    }
    [DllImport("user32.dll", SetLastError=true)] static extern bool GetClipCursor(out ScreenRange range);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    public static ScreenRange CursorRange {
        get {
            ScreenRange range;
            Check(GetClipCursor(out range), "Read current pointer bounds");
            return range;
        }
    }
    public static ScreenRange VirtualScreen {
        get {
            int x = GetSystemMetrics(76), y = GetSystemMetrics(77);
            return new ScreenRange { Left=x, Top=y, Right=x+GetSystemMetrics(78), Bottom=y+GetSystemMetrics(79) };
        }
    }
    // Only observe the interactive session. Never move or release its cursor,
    // even on failure: any concurrent restriction could belong to another app.
    static void RequireFreePointer() {
        var bounds = CursorRange;
        var screen = VirtualScreen;
        if (!bounds.Covers(screen))
            throw new InvalidOperationException("Background trial cancelled. Pointer range " + bounds + " does not cover " + screen + ".");
    }
    static string ObjectName(IntPtr handle) {
        var value = new StringBuilder(512);
        int needed;
        Check(UserName(handle, 2, value, value.Capacity * 2, out needed), "Read trial object name");
        return value.ToString();
    }
    static bool Interactive(IntPtr handle) {
        UserObjectFlags value;
        int needed;
        Check(UserFlags(handle, 1, out value, Marshal.SizeOf(typeof(UserObjectFlags)), out needed), "Read window station flags");
        return (value.flags & VisibleStation) != 0;
    }
    public static string CurrentDesktop {
        get { return ObjectName(GetProcessWindowStation()) + "\\" + ObjectName(GetThreadDesktop(GetCurrentThreadId())); }
    }
    public static bool IsInteractive { get { return Interactive(GetProcessWindowStation()); } }
    public static bool IsTrialDesktop {
        get {
            return !IsInteractive && System.Text.RegularExpressions.Regex.IsMatch(CurrentDesktop,
                @"\A[^\\]+\\ForgeLinkTrial_[a-f0-9]{32}\z");
        }
    }
    public static bool IsExpectedTestDesktop {
        get { return IsTrialDesktop && CurrentDesktop == Environment.GetEnvironmentVariable("FORGELINK_QT_DESKTOP"); }
    }

    void CreateIsolatedDesktop() {
        lock (StationGate) {
            // CreateDesktop can associate its calling thread with the new
            // desktop. Confine that association to this short-lived thread.
            Exception failure = null;
            var creator = new Thread(() => {
                try {
                    var original = GetProcessWindowStation();
                    Check(original != IntPtr.Zero, "GetProcessWindowStation");
                    var id = Guid.NewGuid().ToString("N");
                    station = CreateWindowStation("ForgeLinkLab_" + id, CreateOnly, GenericAll, IntPtr.Zero);
                    // Standard users cannot name stations. Windows may already
                    // have created this logon's non-interactive station. Check its
                    // identity and flags below before creating our own desktop.
                    if (station == IntPtr.Zero && Marshal.GetLastWin32Error() == 5)
                        station = CreateWindowStation(null, 0, 0x000b, IntPtr.Zero);
                    Check(station != IntPtr.Zero, "Open non-interactive trial window station");
                    try {
                        string name = ObjectName(station);
                        if (string.IsNullOrEmpty(name) || name.Equals("WinSta0", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals(ObjectName(original), StringComparison.OrdinalIgnoreCase) || Interactive(station))
                            throw new InvalidOperationException("Interactive window station refused. Trial was not started.");
                        Check(SetProcessWindowStation(station), "Use private station for desktop creation");
                        if (IsInteractive || ObjectName(GetProcessWindowStation()) != name)
                            throw new InvalidOperationException("Could not isolate the background trial.");
                        var desktopName = "ForgeLinkTrial_" + id;
                        desktop = CreateDesktop(desktopName, IntPtr.Zero, IntPtr.Zero, 0, GenericAll, IntPtr.Zero);
                        Check(desktop != IntPtr.Zero, "Create desktop in private station");
                        if (ObjectName(desktop) != desktopName) throw new InvalidOperationException("Unexpected trial desktop.");
                        DesktopPath = name + "\\" + desktopName;
                    } finally {
                        Check(SetProcessWindowStation(original), "Restore launcher station");
                    }
                } catch (Exception ex) { failure = ex; }
            });
            creator.Start();
            creator.Join();
            if (failure != null) throw new InvalidOperationException("Input isolation unavailable. Trial was not started. " + failure.Message, failure);
        }
    }

    public static ForgeLinkHiddenDesktopTrial StartGame(string executable, string directory, string modules) {
        if (!System.Text.RegularExpressions.Regex.IsMatch(modules, @"\ANative(\*[A-Za-z0-9_]+)+\z"))
            throw new ArgumentException("Invalid trial module list.");
        return new ForgeLinkHiddenDesktopTrial(executable, directory, "/singleplayer /no_watchdog _MODULES_*" + modules + "*_MODULES_", 1);
    }
    public ForgeLinkHiddenDesktopTrial(string executable, string directory, string arguments, short show) {
        try {
            RequireFreePointer();
            CreateIsolatedDesktop();
            job=CreateJobObject(IntPtr.Zero,null); if(job==IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(),"CreateJobObject");
            var limits=new ExtendedLimits(); limits.basic.flags=0x00002000; // terminate only this job's processes when closed
            int size=Marshal.SizeOf(typeof(ExtendedLimits)); IntPtr memory=Marshal.AllocHGlobal(size);
            try { Marshal.StructureToPtr(limits,memory,false); Check(SetInformationJobObject(job,9,memory,(uint)size),"SetInformationJobObject"); }
            finally { Marshal.FreeHGlobal(memory); }
            var startup=new Startup(); startup.cb=Marshal.SizeOf(typeof(Startup)); startup.desktop=DesktopPath; startup.flags=1; startup.show=show;
            var command=new StringBuilder("\""+executable+"\" " + arguments);
            ProcessInfo pi;
            uint priorErrorMode=GetErrorMode();
            try {
                // The suspended child inherits this process-local mode.
                SetErrorMode(priorErrorMode | 0x0001u | 0x0002u);
                Check(CreateProcess(executable,command,IntPtr.Zero,IntPtr.Zero,false,0x00000004|0x08000000,IntPtr.Zero,directory,ref startup,out pi),"CreateProcess");
            } finally { SetErrorMode(priorErrorMode); }
            process=pi.process; ProcessId=pi.pid;
            try {
                Check(AssignProcessToJobObject(job,process),"AssignProcessToJobObject");
                RequireFreePointer();
                Check(ResumeThread(pi.thread)!=0xffffffff,"ResumeThread");
            }
            catch { TerminateProcess(process,1); throw; }
            finally { CloseHandle(pi.thread); }
        } catch { Dispose(); throw; }
    }
    public void LimitTrialCpu(int percent) {
        if (percent < 1 || percent > 100) throw new ArgumentOutOfRangeException("percent");
        if (job == IntPtr.Zero) throw new ObjectDisposedException(GetType().Name);
        IntPtr memory = Marshal.AllocHGlobal(8);
        try {
            Marshal.WriteInt32(memory, 0, 0x1 | 0x4); // ENABLE | HARD_CAP, whole job
            Marshal.WriteInt32(memory, 4, percent * 100);
            Check(SetInformationJobObject(job, 15, memory, 8), "Limit background CPU usage");
        } finally { Marshal.FreeHGlobal(memory); }
    }
    public bool Wait(int milliseconds) {
        if (milliseconds < -1) throw new ArgumentOutOfRangeException("milliseconds");
        if (process == IntPtr.Zero) throw new ObjectDisposedException(GetType().Name);
        var clock = Stopwatch.StartNew();
        try {
            do {
                int remaining = milliseconds == -1 ? 100 : (int)Math.Max(0L, milliseconds - clock.ElapsedMilliseconds);
                uint result = WaitForSingleObject(process, (uint)Math.Min(remaining, 100));
                Check(result != 0xffffffff, "WaitForSingleObject");
                RequireFreePointer();
                if (result == 0) return true;
            } while (milliseconds == -1 || clock.ElapsedMilliseconds < milliseconds);
            return false;
        } catch { Dispose(); throw; }
    }
    public uint ExitCode() { uint code; Check(GetExitCodeProcess(process,out code),"GetExitCodeProcess"); return code; }
    public void Dispose() {
        if(job!=IntPtr.Zero){CloseHandle(job);job=IntPtr.Zero;}
        if(process!=IntPtr.Zero){CloseHandle(process);process=IntPtr.Zero;}
        if(desktop!=IntPtr.Zero){CloseDesktop(desktop);desktop=IntPtr.Zero;}
        if(station!=IntPtr.Zero){CloseWindowStation(station);station=IntPtr.Zero;}
    }
}
