using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace ForgeLink.Editor
{
    // EditorChinese 0.2.15 exposes a process-wide Qt translator. Only the
    // component which initialized it may suspend it or shut it down.
    internal sealed class EditorChineseBridge : IDisposable
    {
        internal const string FileName = "EditorChinese.Native.dll";
        private const string KnownBridge = "62B58DAAA1434A99CD9329A3FE968FDF44599912068A58A15927F6F64FEF91A3";
        private readonly string native, dictionary;
        private int attempts;
        private float delay;
        private bool finished, initialized, disposed;
        private bool? suspended;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
        private delegate int Initialize([MarshalAs(UnmanagedType.LPWStr)] string path);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
        private delegate int GetStatus([Out] StringBuilder text, int capacity);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Suspend(int value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Shutdown();
        private GetStatus status;
        private Suspend suspend;
        private Shutdown shutdown;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryEx(string name, IntPtr reserved, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string name);
        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Ansi)]
        private static extern IntPtr GetProcAddress(IntPtr module, string name);

        internal EditorChineseBridge(string root)
        {
            native = Path.Combine(root, "bin", "Win64_Shipping_wEditor", FileName);
            dictionary = Path.Combine(root, "ModuleData", "zh-CN.tsv");
        }

        private static T Entry<T>(IntPtr handle, string name) where T : Delegate
        {
            var p = GetProcAddress(handle, name);
            if (p == IntPtr.Zero) throw new EntryPointNotFoundException(name);
            return (T)Marshal.GetDelegateForFunctionPointer(p, typeof(T));
        }

        internal void Tick(float dt)
        {
            if (disposed || finished) return;
            delay -= dt;
            if (delay > 0) return;
            if (GetModuleHandle("Qt5Core.dll") == IntPtr.Zero || GetModuleHandle("TaleWorlds.Native.dll") == IntPtr.Zero)
            {
                delay = 1;
                if (++attempts == 60)
                {
                    finished = true;
                    Log.FileOnly("编辑器汉化未启动，等待原生界面超时。");
                }
                return;
            }
            finished = true;
            try
            {
                if (GetModuleHandle(FileName) != IntPtr.Zero)
                {
                    Log.FileOnly("已加载独立汉化组件，跳过内置汉化。");
                    return;
                }
                if (!File.Exists(dictionary) || new FileInfo(dictionary).Length == 0)
                    throw new FileNotFoundException("未找到汉化词表", dictionary);
                using (var file = File.OpenRead(native))
                using (var sha = SHA256.Create())
                {
                    if (BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "") != KnownBridge)
                        throw new InvalidDataException("汉化原生组件与发布包不一致");
                    // Search only the absolute DLL directory and default safe locations.
                    var handle = LoadLibraryEx(native, IntPtr.Zero, 0x00000100 | 0x00001000);
                    if (handle == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
                    var start = Entry<Initialize>(handle, "EC_Initialize");
                    status = Entry<GetStatus>(handle, "EC_GetStatus");
                    suspend = Entry<Suspend>(handle, "EC_SetEditorSuspended");
                    shutdown = Entry<Shutdown>(handle, "EC_Shutdown");
                    initialized = start(dictionary) == 1;
                }
                if (initialized && suspended == true) suspend(1);
                Report(initialized ? "编辑器汉化已加载" : "编辑器汉化未启用");
            }
            catch (Exception e) { Log.FileOnly("汉化组件初始化异常 " + e.Message); }
        }

        private void Report(string state)
        {
            var text = new StringBuilder(2048);
            status(text, text.Capacity);
            Log.FileOnly(state + " " + text);
        }

        internal void SetEditorActive(bool active)
        {
            if (disposed || suspended == !active) return;
            suspended = !active;
            if (!initialized) return;
            try
            {
                int accepted = suspend(active ? 0 : 1);
                Report((active ? "恢复编辑器汉化" : "任务期间暂停汉化") + " " + accepted);
            }
            catch (Exception e) { Log.FileOnly("切换编辑器汉化异常 " + e.Message); }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (!initialized) return;
            try { shutdown(); }
            catch (Exception e) { Log.FileOnly("结束编辑器汉化异常 " + e.Message); }
            // Leave the bridge mapped until process exit, as its Qt event
            // callbacks may still be on the native stack while unloading.
        }
    }
}
