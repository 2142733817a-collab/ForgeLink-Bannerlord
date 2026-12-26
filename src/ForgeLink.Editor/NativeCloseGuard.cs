using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ForgeLink.Editor
{
    // Installed only on this process's editor window and only while connected.
    // The editor's own close/save confirmation is preserved; a timeout offers
    // a choice instead of silently discarding unsynchronized changes.
    internal sealed class NativeCloseGuard : IDisposable
    {
        private const uint CloseMessage = 0x0010, DestroyMessage = 0x0082;
        private static long nextId;
        private readonly Func<bool> active, complete, saveInProgress, mayCompleteWhenInactive;
        private readonly Action request, cancel;
        private readonly Action<string> status;
        private readonly Func<long> clock;
        private readonly long frequency;
        private readonly UIntPtr subclassId;
        private readonly SubclassProcedure procedure;
        private IntPtr window;
        private bool pending, replaying, decisionPending;
        private long nextCompletionCheck;
        internal bool IsPending => pending;
        internal bool NeedsDecision => pending && decisionPending && !replaying;
        internal string ProgressText
        {
            get
            {
                if (!pending) return "";
                if (replaying) return "正在关闭编辑器；如果出现保存提示，请选择保存。";
                if (saveInProgress()) return "地图正在保存，完成后将继续关闭编辑器。";
                if (decisionPending) return "最后同步尚未完成。可以继续等待，或进入编辑器的保存提示后关闭；未同步的远端修改可能不会到达。";
                return "正在处理最后的修改；完成后关闭编辑器，请按编辑器提示保存。";
            }
        }

        internal void ContinueWaiting()
        {
            if (!NeedsDecision) return;
            decisionPending = false; nextCompletionCheck = 0;
            status("继续等待最后一次同步。");
        }
        internal void CloseWithSavePrompt()
        {
            if (!NeedsDecision) return;
            if (saveInProgress()) { status("保存正在进行，请等待完成后再关闭编辑器。"); return; }
            try
            {
                cancel();
                status("同步未完成；将进入编辑器保存提示，请保存本地工作。");
                ReplayClose();
            }
            catch (Exception ex) { replaying = false; status("无法继续关闭编辑器：" + ex.Message); }
        }
        internal void CancelClose()
        {
            if (pending && !replaying) CancelPending("已取消关闭，编辑器保持打开。");
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate IntPtr SubclassProcedure(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data);
        [DllImport("comctl32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProcedure callback, UIntPtr id, UIntPtr data);
        [DllImport("comctl32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProcedure callback, UIntPtr id);
        [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();

        public NativeCloseGuard(Func<bool> active, Action request, Func<bool> complete, Action cancel, Action<string> status,
            Func<long> clock = null, long frequency = 0, Func<bool> saveInProgress = null,
            Func<bool> mayCompleteWhenInactive = null)
        {
            this.active = active ?? throw new ArgumentNullException(nameof(active));
            this.request = request ?? throw new ArgumentNullException(nameof(request));
            this.complete = complete ?? throw new ArgumentNullException(nameof(complete));
            this.cancel = cancel ?? throw new ArgumentNullException(nameof(cancel));
            this.status = status ?? throw new ArgumentNullException(nameof(status));
            this.saveInProgress = saveInProgress ?? (() => false);
            this.mayCompleteWhenInactive = mayCompleteWhenInactive ?? (() => false);
            this.clock = clock ?? Stopwatch.GetTimestamp;
            this.frequency = frequency > 0 ? frequency : Stopwatch.Frequency;
            subclassId = new UIntPtr(unchecked((ulong)System.Threading.Interlocked.Increment(ref nextId)));
            procedure = HandleWindow;
        }

        public bool Tick(IntPtr target, bool required, out string error)
        {
            error = null;
            try
            {
                if (!required) { Release(); return true; }
                if (target == IntPtr.Zero) throw new InvalidOperationException("未能找到编辑器窗口。");
                uint process; uint thread = GetWindowThreadProcessId(target, out process);
                if (process != GetCurrentProcessId() || thread != GetCurrentThreadId())
                    throw new InvalidOperationException("编辑器窗口不属于当前线程。");
                if (window != target)
                {
                    Release();
                    if (!SetWindowSubclass(target, procedure, subclassId, UIntPtr.Zero))
                        throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "无法安装关闭前同步保护");
                    window = target;
                }
                if (!pending) return true;
                if (replaying) return true;
                if (!active())
                {
                    if (mayCompleteWhenInactive() && complete())
                    { status("后台保存已结束；正在关闭编辑器，请按提示保存。"); ReplayClose(); }
                    else CancelPending("房间已断开，编辑器保持打开；请检查未同步的修改。");
                    return true;
                }
                long now = clock();
                if (now >= nextCompletionCheck)
                {
                    nextCompletionCheck = now + Math.Max(1, frequency / 4);
                    if (saveInProgress()) decisionPending = false;
                    if (complete())
                    {
                        status("可同步的修改已处理；正在关闭，请按编辑器提示保存。");
                        ReplayClose();
                    }
                    else if (!decisionPending && !saveInProgress())
                    {
                        decisionPending = true;
                        status("同步尚未完成，请选择继续等待或保存后关闭。");
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                if (pending) try { CancelPending("关闭前同步未完成，编辑器保持打开：" + ex.Message); } catch { }
                error = ex.Message; return false;
            }
        }

        private IntPtr HandleWindow(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data)
        {
            try
            {
                if (message == DestroyMessage && hwnd == window)
                { window = IntPtr.Zero; if (pending) CancelPending(null); }
                if (message == CloseMessage && hwnd == window)
                {
                    if (replaying)
                    {
                        replaying = false; pending = false; decisionPending = false; cancel();
                        return DefSubclassProc(hwnd, message, wParam, lParam);
                    }
                    if (active())
                    {
                        if (!pending)
                        {
                            request(); nextCompletionCheck = 0; pending = true; decisionPending = false;
                            status("正在处理最后的修改，准备关闭编辑器。");
                        }
                        return IntPtr.Zero;
                    }
                }
            }
            catch (Exception ex)
            {
                try { CancelPending("关闭前同步无法启动，编辑器保持打开：" + ex.Message); } catch { }
                if (message == CloseMessage) return IntPtr.Zero;
            }
            return DefSubclassProc(hwnd, message, wParam, lParam);
        }
        private void CancelPending(string message)
        {
            pending = false; replaying = false; decisionPending = false; cancel();
            if (!string.IsNullOrEmpty(message)) status(message);
        }
        private void ReplayClose()
        {
            replaying = true;
            if (!PostMessage(window, CloseMessage, IntPtr.Zero, IntPtr.Zero))
            { replaying = false; throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "无法继续关闭编辑器"); }
        }
        private void Release()
        {
            if (pending) CancelPending(null);
            if (window != IntPtr.Zero)
            {
                if (IsWindow(window) && !RemoveWindowSubclass(window, procedure, subclassId))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "无法移除关闭前同步保护");
                window = IntPtr.Zero;
            }
        }
        public void Dispose() { Release(); }
    }
}
