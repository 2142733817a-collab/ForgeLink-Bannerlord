using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace ForgeLink.Editor
{
    // The editor's menu bar belongs to Qt, not the Gauntlet scene viewport.
    // All Qt calls are restricted to the thread that owns the editor window.
    internal static partial class NativeMenu
    {
        private const string WidgetsHash = "400263BC067522C37BF01694277846BC747FA50C01849B2EE5B4E2B37CEACA97";
        private const string CoreHash = "35F7E20E8E0A58A9C6C7D4D9821E1511D82BEB5C3D5D0B4931E3B4A009F7A5EF";
        private const string ActionName = "ForgeLink.NativeMenu.OpenRoom.v1";
        private const string AiActionName = "ForgeLink.NativeMenu.OpenAi.v1";
        private const string RecordActionName = "ForgeLink.NativeMenu.RecordEditor.v1";
        private const string RecordFolderActionName = "ForgeLink.NativeMenu.RecordFolder.v1";
        private const string PauseAllActionName = "ForgeLink.NativeMenu.PauseAllAi.v1";
        private static bool verified, disabled, installed, transientFailureReported;
        private static string lastRecordLabel;
        private static int lastRecordingWidth;
        private static long retryAt;
        private static long nextHandleWarning;
        // Keep only the native window handle, never a Qt object pointer. The
        // editor can temporarily lose MainWindowHandle while a save dialog is
        // open; re-resolve the widget from Qt's current top-level list.
        private static IntPtr knownEditorHandle;

        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int max);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(IntPtr window);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] [return: MarshalAs(UnmanagedType.Bool)]
        private delegate bool EnumWindowProc(IntPtr window, IntPtr parameter);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumThreadWindows(uint threadId, EnumWindowProc callback, IntPtr parameter);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();
        [DllImport("Qt5Widgets.dll", EntryPoint = "?find@QWidget@@SAPEAV1@_K@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr FindWidget(UIntPtr windowId);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?effectiveWinId@QWidget@@QEBA_KXZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern UIntPtr EffectiveWindowId(IntPtr widget);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?menuWidget@QMainWindow@@QEBAPEAVQWidget@@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr MenuWidget(IntPtr window);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?width@QWidget@@QEBAHXZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern int MenuWidth(IntPtr menu);
        [StructLayout(LayoutKind.Sequential)]
        private struct MenuRect { internal int Left, Top, Right, Bottom; }
        [DllImport("Qt5Widgets.dll", EntryPoint = "?actionGeometry@QMenuBar@@QEBA?AVQRect@@PEAVQAction@@@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr MenuGeometry(IntPtr menu, out MenuRect rectangle, IntPtr action);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setStatusTip@QAction@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern void RecordTip(IntPtr action, ref IntPtr text);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?addAction@QMenuBar@@QEAAPEAVQAction@@AEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr AddAction(IntPtr menu, ref IntPtr text);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?removeAction@QWidget@@QEAAXPEAVQAction@@@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern void RemoveAction(IntPtr widget, IntPtr action);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setCheckable@QAction@@QEAAX_N@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern void SetCheckable(IntPtr action, [MarshalAs(UnmanagedType.I1)] bool value);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?isChecked@QAction@@QEBA_NXZ", CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)] private static extern bool IsChecked(IntPtr action);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setChecked@QAction@@QEAAX_N@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern void SetChecked(IntPtr action, [MarshalAs(UnmanagedType.I1)] bool value);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setText@QAction@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern void SetActionText(IntPtr action, ref IntPtr value);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?showMessage@QStatusBar@@QEAAXAEBVQString@@H@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern void ShowStatusMessage(IntPtr status, ref IntPtr value, int timeout);
        [DllImport("Qt5Core.dll", EntryPoint = "?children@QObject@@QEBAAEBV?$QList@PEAVQObject@@@@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr Children(IntPtr obj);
        [DllImport("Qt5Core.dll", EntryPoint = "?inherits@QObject@@QEBA_NPEBD@Z", CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)] private static extern bool Inherits(IntPtr obj, [MarshalAs(UnmanagedType.LPStr)] string type);
        [DllImport("Qt5Core.dll", EntryPoint = "?thread@QObject@@QEBAPEAVQThread@@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr ObjectThread(IntPtr obj);
        [DllImport("Qt5Core.dll", EntryPoint = "?currentThread@QThread@@SAPEAV1@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr CurrentThread();
        [DllImport("Qt5Core.dll", EntryPoint = "?instance@QCoreApplication@@SAPEAV1@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr ApplicationInstance();
        [DllImport("Qt5Core.dll", EntryPoint = "?objectName@QObject@@QEBA?AVQString@@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr ObjectName(IntPtr obj, out IntPtr result);
        [DllImport("Qt5Core.dll", EntryPoint = "?setObjectName@QObject@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern void SetObjectName(IntPtr obj, ref IntPtr name);
        [DllImport("Qt5Core.dll", EntryPoint = "?deleteLater@QObject@@QEAAXXZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern void DeleteLater(IntPtr obj);
        [DllImport("Qt5Core.dll", EntryPoint = "?fromUtf16@QString@@SA?AV1@PEBGH@Z", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
        private static extern IntPtr FromUtf16(out IntPtr result, [MarshalAs(UnmanagedType.LPWStr)] string text, int length);
        [DllImport("Qt5Core.dll", EntryPoint = "??1QString@@QEAA@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern void DestroyString(ref IntPtr text);
        public static void Tick(Action open, Action openAi = null, Action toggleRecord = null, Func<string> recordLabel = null, Action chooseRecordFolder = null)
        {
            if (disabled || Stopwatch.GetTimestamp() < retryAt) return;
            try { VerifyQt(); }
            catch (Exception ex)
            {
                disabled = true;
                Log.Write("原生菜单入口不可用：" + ex.Message);
                return;
            }
            try
            {
                using (var process = Process.GetCurrentProcess())
                {
                    process.Refresh();
                    if (Update(process.MainWindowHandle, open, openAi, toggleRecord, recordLabel, chooseRecordFolder) && transientFailureReported)
                    {
                        transientFailureReported = false;
                        Log.FileOnly("ForgeTools 原生菜单入口已恢复。");
                    }
                }
            }
            catch (Exception ex)
            {
                retryAt = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
                if (!transientFailureReported)
                {
                    transientFailureReported = true;
                    Log.Write("原生菜单入口暂不可用，正在重试：" + ex.Message);
                }
            }
        }

        internal static bool Update(IntPtr window, Action open, Action openAi = null, Action toggleRecord = null, Func<string> recordLabel = null, Action chooseRecordFolder = null)
        {
                    var menu = FindMenu(window);
                    if (menu == IntPtr.Zero) { retryAt = Stopwatch.GetTimestamp() + Stopwatch.Frequency; return false; }
                    var action = FindAction(menu);
                    if (action == IntPtr.Zero)
                    {
                        IntPtr text = IntPtr.Zero, name = IntPtr.Zero;
                        try
                        {
                            var title = UiLanguage.T("ForgeTools 连接");
                            FromUtf16(out text, title, title.Length);
                            action = AddAction(menu, ref text);
                            if (action == IntPtr.Zero) throw new InvalidOperationException("Qt 菜单项创建失败");
                            FromUtf16(out name, ActionName, ActionName.Length);
                            SetObjectName(action, ref name);
                            SetCheckable(action, true);
                        }
                        finally
                        {
                            if (name != IntPtr.Zero) DestroyString(ref name);
                            if (text != IntPtr.Zero) DestroyString(ref text);
                        }
                        installed = true;
                        // Keep the room panel's localized getting-started hint.
                        Log.FileOnly("ForgeTools 原生菜单项已创建。");
                    }
                    installed = true;
                    if (IsChecked(action)) { SetChecked(action, false); open(); }
                    if (openAi != null)
                    {
                        var ai = FindActionNamed(menu, AiActionName);
                        if (ai == IntPtr.Zero)
                        {
                            IntPtr text = IntPtr.Zero, name = IntPtr.Zero;
                            try
                            {
                                var title = UiLanguage.T("AI 助手");
                                FromUtf16(out text, title, title.Length);
                                ai = AddAction(menu, ref text);
                                if (ai == IntPtr.Zero) throw new InvalidOperationException("AI 菜单项创建失败");
                                FromUtf16(out name, AiActionName, AiActionName.Length);
                                SetObjectName(ai, ref name);
                                SetCheckable(ai, true);
                            }
                            finally
                            {
                                if (name != IntPtr.Zero) DestroyString(ref name);
                                if (text != IntPtr.Zero) DestroyString(ref text);
                            }
                        }
                        if (IsChecked(ai)) { SetChecked(ai, false); openAi(); }
                    }
                    IntPtr record = IntPtr.Zero;
                    string label = null;
                    if (toggleRecord != null && recordLabel != null)
                    {
                        label = recordLabel() ?? "开始记录";
                        record = FindActionNamed(menu, RecordActionName);
                        if (record == IntPtr.Zero) { record = CreateAction(menu, RecordActionName, label); lastRecordLabel = null; }
                        if (IsChecked(record)) { SetChecked(record, false); toggleRecord(); label = recordLabel() ?? "开始记录"; }
                    }
                    if (chooseRecordFolder != null)
                    {
                        var folder = FindActionNamed(menu, RecordFolderActionName);
                        if (folder == IntPtr.Zero) folder = CreateAction(menu, RecordFolderActionName, "记录保存位置");
                        if (IsChecked(folder)) { SetChecked(folder, false); chooseRecordFolder(); }
                    }
                    // Remove the old global pause action if a previous dock
                    // left it in an existing menu. Each chat now uses its own
                    // shared send/pause button.
                    RemoveMenuAction(menu, FindActionNamed(menu, PauseAllActionName));
                    if (record != IntPtr.Zero) FitRecordingAction(menu, record, label);
                    return true;
        }

        private static void FitRecordingAction(IntPtr menu, IntPtr action, string label)
        {
            const string stop = "结束记录 ";
            bool running = label.StartsWith(stop, StringComparison.Ordinal);
            int width = running ? MenuWidth(menu) : 0;
            if (lastRecordLabel == label && lastRecordingWidth == width) return;
            SetText(action, label);
            var full = UiLanguage.T(label);
            FromUtf16(out var tip, full, full.Length);
            try { RecordTip(action, ref tip); }
            finally { DestroyString(ref tip); }
            // The last action must fit as the timer grows. Query the action
            // rectangle directly so Qt accounts for all native menu items.
            if (running && width > 0)
            {
                var last = FindActionNamed(menu, RecordFolderActionName);
                if (last == IntPtr.Zero) last = action;
                if (MenuOverflows(menu, last, width))
                {
                    SetText(action, "■ " + label.Substring(stop.Length));
                    if (MenuOverflows(menu, last, width)) SetText(action, "结束记录");
                }
            }
            lastRecordLabel = label;
            lastRecordingWidth = width;
        }

        private static bool MenuOverflows(IntPtr menu, IntPtr last, int width)
        {
            MenuGeometry(menu, out var rect, last);
            return rect.Right <= rect.Left || rect.Right >= width;
        }

        private static IntPtr CreateAction(IntPtr menu, string actionName, string label)
        {
            IntPtr text = IntPtr.Zero, name = IntPtr.Zero;
            label = UiLanguage.T(label);
            try
            {
                FromUtf16(out text, label, label.Length);
                IntPtr action = AddAction(menu, ref text);
                if (action == IntPtr.Zero) throw new InvalidOperationException("Qt 菜单项创建失败");
                FromUtf16(out name, actionName, actionName.Length);
                SetObjectName(action, ref name); SetCheckable(action, true); return action;
            }
            finally { if (name != IntPtr.Zero) DestroyString(ref name); if (text != IntPtr.Zero) DestroyString(ref text); }
        }

        private static void SetText(IntPtr action, string label)
        {
            IntPtr text = IntPtr.Zero;
            label = UiLanguage.T(label);
            try { FromUtf16(out text, label, label.Length); SetActionText(action, ref text); }
            finally { if (text != IntPtr.Zero) DestroyString(ref text); }
        }

        internal static void ShowStatus(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            try
            {
                IntPtr root = EditorWindow(); if (root == IntPtr.Zero) return;
                var queue = new Queue<IntPtr>(); var seen = new HashSet<IntPtr>(); IntPtr status = IntPtr.Zero;
                queue.Enqueue(root);
                while (queue.Count != 0)
                {
                    IntPtr obj = queue.Dequeue(); if (obj == IntPtr.Zero || !seen.Add(obj)) continue;
                    if (seen.Count > 4096 || ObjectThread(obj) != CurrentThread()) return;
                    if (Inherits(obj, "QStatusBar")) { if (status != IntPtr.Zero) return; status = obj; }
                    IntPtr children = Children(obj);
                    if (children != IntPtr.Zero) foreach (IntPtr child in ReadList(Marshal.ReadIntPtr(children))) queue.Enqueue(child);
                }
                if (status == IntPtr.Zero) return;
                IntPtr text = IntPtr.Zero;
                try { message = UiLanguage.T(message); FromUtf16(out text, message, message.Length); ShowStatusMessage(status, ref text, 10000); }
                finally { if (text != IntPtr.Zero) DestroyString(ref text); }
            }
            catch (Exception ex) { Log.FileOnly("无法显示记录状态：" + ex.Message); }
        }

        public static void Close()
        {
            if (!installed || disabled) return;
            try
            {
                using (var process = Process.GetCurrentProcess())
                {
                    process.Refresh();
                    Remove(process.MainWindowHandle);
                }
            }
            catch (Exception ex) { Log.FileOnly("原生菜单清理暂不可用：" + ex.Message); }
        }

        internal static void Remove(IntPtr window)
        {
            var menu = FindMenu(window);
            if (menu == IntPtr.Zero) return;
            foreach (var action in new[] { FindAction(menu), FindActionNamed(menu, AiActionName), FindActionNamed(menu, RecordActionName), FindActionNamed(menu, RecordFolderActionName), FindActionNamed(menu, PauseAllActionName) })
            {
                RemoveMenuAction(menu, action);
            }
            installed = false;
            lastRecordLabel = null;
        }

        private static void RemoveMenuAction(IntPtr menu, IntPtr action)
        {
            if (action == IntPtr.Zero) return;
            IntPtr empty = IntPtr.Zero;
            try
            {
                FromUtf16(out empty, "", 0);
                SetObjectName(action, ref empty);
                RemoveAction(menu, action);
                DeleteLater(action);
            }
            finally { if (empty != IntPtr.Zero) DestroyString(ref empty); }
        }

        private static IntPtr FindMenu(IntPtr window)
        {
            IntPtr root = FindEditorWindow(window);
            // menuBar() can create/replace the editor's custom menu widget.
            // Read the existing menu widget and locate its QMenuBar instead.
            return root == IntPtr.Zero ? IntPtr.Zero : FindExistingMenuBar(MenuWidget(root));
        }

        internal static IntPtr EditorWindow()
        {
            using (var process = Process.GetCurrentProcess())
            {
                process.Refresh();
                return FindEditorWindow(process.MainWindowHandle);
            }
        }

        internal static IntPtr EditorWindowHandle()
        {
            try
            {
                IntPtr editor = EditorWindow();
                if (editor != IntPtr.Zero)
                {
                    var handle = new IntPtr(unchecked((long)EffectiveWindowId(editor).ToUInt64()));
                    if (IsEditorWindowHandle(handle)) return handle;
                }
            }
            catch (Exception ex)
            {
                if (!IsEditorWindowHandle(knownEditorHandle)) throw;
                if (Stopwatch.GetTimestamp() >= nextHandleWarning)
                {
                    nextHandleWarning = Stopwatch.GetTimestamp() + 10 * Stopwatch.Frequency;
                    Log.FileOnly("暂时无法重新定位编辑器控件，继续使用已验证的窗口句柄：" + ex.Message);
                }
            }
            return IsEditorWindowHandle(knownEditorHandle) ? knownEditorHandle : IntPtr.Zero;
        }

        private static IntPtr FindEditorWindow(IntPtr window)
        {
            var result = FindEditorWindowByHandle(window);
            if (result != IntPtr.Zero) { knownEditorHandle = window; return result; }
            if (knownEditorHandle != IntPtr.Zero)
            {
                var known = FindEditorWindowByHandle(knownEditorHandle);
                if (known != IntPtr.Zero) return known;
                knownEditorHandle = IntPtr.Zero;
            }
            return FindEditorWindowOnQtThread();
        }

        private static IntPtr FindEditorWindowByHandle(IntPtr window)
        {
            if (!IsEditorWindowHandle(window)) return IntPtr.Zero;
            IntPtr application = ApplicationInstance();
            if (application == IntPtr.Zero || ObjectThread(application) != CurrentThread()) return IntPtr.Zero;
            // Resolve the HWND through Qt's public widget lookup rather than
            // interpreting QApplication's temporary top-level QList layout.
            IntPtr widget = FindWidget(new UIntPtr(unchecked((ulong)window.ToInt64())));
            if (widget == IntPtr.Zero || ObjectThread(widget) != CurrentThread() || !Inherits(widget, "QMainWindow"))
                return IntPtr.Zero;
            return EffectiveWindowId(widget).ToUInt64() == unchecked((ulong)window.ToInt64()) ? widget : IntPtr.Zero;
        }

        private static bool IsEditorWindowHandle(IntPtr window)
        {
            if (window == IntPtr.Zero || !IsWindow(window)) return false;
            uint pid;
            uint ownerThread = GetWindowThreadProcessId(window, out pid);
            if (pid != GetCurrentProcessId() || ownerThread != GetCurrentThreadId()) return false;
            var cls = new StringBuilder(128);
            return GetClassName(window, cls, cls.Capacity) != 0 && cls.ToString().StartsWith("Qt5QWindow", StringComparison.Ordinal);
        }

        // MainWindowHandle can point at the game's rendering window, whose
        // thread differs from the editor's Qt thread. Resolve the editor from
        // its own verified Qt widget tree without retaining widget pointers.
        private static IntPtr FindEditorWindowOnQtThread()
        {
            IntPtr application = ApplicationInstance();
            if (application == IntPtr.Zero || ObjectThread(application) != CurrentThread()) return IntPtr.Zero;
            IntPtr found = IntPtr.Zero, foundHandle = IntPtr.Zero;
            Exception failure = null;
            EnumWindowProc callback = (handle, parameter) =>
            {
                try
                {
                    IntPtr root = FindEditorWindowByHandle(handle);
                    if (root == IntPtr.Zero || !NativeToolbarGuard.HasEditorToolbars(root)) return true;
                    if (found != IntPtr.Zero) throw new InvalidOperationException("发现多个匹配的编辑器窗口。");
                    found = root; foundHandle = handle;
                    return true;
                }
                catch (Exception ex) { failure = ex; return false; }
            };
            EnumThreadWindows(GetCurrentThreadId(), callback, IntPtr.Zero);
            GC.KeepAlive(callback);
            if (failure != null) throw failure;
            if (found != IntPtr.Zero) knownEditorHandle = foundHandle;
            return found;
        }

        private static IntPtr FindExistingMenuBar(IntPtr root)
        {
            if (root == IntPtr.Zero) return IntPtr.Zero;
            var queue = new Queue<IntPtr>();
            var seen = new HashSet<IntPtr>();
            IntPtr found = IntPtr.Zero;
            queue.Enqueue(root);
            while (queue.Count != 0)
            {
                IntPtr obj = queue.Dequeue();
                if (obj == IntPtr.Zero || !seen.Add(obj)) continue;
                if (seen.Count > 512) throw new InvalidOperationException("原生菜单控件结构超出支持范围");
                if (ObjectThread(obj) != CurrentThread()) throw new InvalidOperationException("原生菜单不在当前 Qt 线程");
                if (Inherits(obj, "QMenuBar"))
                {
                    if (found != IntPtr.Zero) throw new InvalidOperationException("发现多个原生菜单栏，无法安全选择");
                    found = obj;
                }
                IntPtr children = Children(obj);
                if (children != IntPtr.Zero)
                    foreach (IntPtr child in ReadList(Marshal.ReadIntPtr(children))) queue.Enqueue(child);
            }
            return found;
        }

        private static IntPtr FindAction(IntPtr menu) => FindActionNamed(menu, ActionName);

        private static IntPtr FindActionNamed(IntPtr menu, string actionName)
        {
            IntPtr children = Children(menu);
            if (children == IntPtr.Zero) return IntPtr.Zero;
            foreach (var child in ReadList(Marshal.ReadIntPtr(children)))
            {
                if (child == IntPtr.Zero || !Inherits(child, "QAction")) continue;
                IntPtr name;
                ObjectName(child, out name);
                try { if (QtText(name) == actionName) return child; }
                finally { if (name != IntPtr.Zero) DestroyString(ref name); }
            }
            return IntPtr.Zero;
        }

        private static IEnumerable<IntPtr> ReadList(IntPtr data)
        {
            if (data == IntPtr.Zero) yield break;
            int first = Marshal.ReadInt32(data, 8), last = Marshal.ReadInt32(data, 12);
            if (first < 0 || last < first || last - first > 4096) throw new InvalidOperationException("不支持的 Qt 列表格式");
            for (int i = first; i < last; i++) yield return Marshal.ReadIntPtr(data, 16 + i * IntPtr.Size);
        }

        private static string QtText(IntPtr data)
        {
            if (data == IntPtr.Zero) return "";
            int length = Marshal.ReadInt32(data, 4);
            if (length < 0 || length > 4096) throw new InvalidOperationException("不支持的 Qt 字符串格式");
            return Marshal.PtrToStringUni(new IntPtr(data.ToInt64() + Marshal.ReadInt64(data, 16)), length);
        }

        private static void VerifyQt()
        {
            if (verified) return;
            var directory = AppDomain.CurrentDomain.BaseDirectory;
            foreach (var pair in new[] { Tuple.Create("Qt5Widgets.dll", WidgetsHash), Tuple.Create("Qt5Core.dll", CoreHash) })
            {
                using (var sha = SHA256.Create())
                using (var file = File.OpenRead(Path.Combine(directory, pair.Item1)))
                    if (!string.Equals(BitConverter.ToString(sha.ComputeHash(file)).Replace("-", ""), pair.Item2, StringComparison.Ordinal))
                        throw new InvalidOperationException("Qt 文件与已验证版本不一致：" + pair.Item1);
            }
            verified = true;
        }
    }
}
