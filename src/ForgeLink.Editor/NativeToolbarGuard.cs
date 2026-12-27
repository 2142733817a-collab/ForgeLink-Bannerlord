using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Xml;

namespace ForgeLink.Editor
{
    // Toolbar widgets share an objectName, so identify them by the editor's own
    // ordered layout file, and verify the live toolbar matches before changing it.
    internal static partial class NativeToolbarGuard
    {
        private const string SaveButton = "save_scene_button";
        private const string NavigationButton = "navigation_mesh_mode_button";
        private const string SelectButton = "select_mode_button";
        private static readonly string[] AlwaysBlocked = { "start_mission_button", "start_mission_button_as", "precomputed_radiance_transfer" };
        private static readonly string[] TargetNames = { "start_mission_button", "start_mission_button_as", "precomputed_radiance_transfer", SaveButton };
        private static readonly Dictionary<string, IntPtr> DisabledByUs = new Dictionary<string, IntPtr>(StringComparer.Ordinal);
        private static IntPtr disabledNavigationAction, guestNavigationWidget;
        private static long nextCheck, nextReleaseAttempt;
        private static bool lastRestrictSave, releaseFailureReported;

        [DllImport("Qt5Core.dll", EntryPoint = "?children@QObject@@QEBAAEBV?$QList@PEAVQObject@@@@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr Children(IntPtr obj);
        [DllImport("Qt5Core.dll", EntryPoint = "?inherits@QObject@@QEBA_NPEBD@Z", CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)] private static extern bool Inherits(IntPtr obj, [MarshalAs(UnmanagedType.LPStr)] string type);
        [DllImport("Qt5Core.dll", EntryPoint = "?objectName@QObject@@QEBA?AVQString@@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr ObjectName(IntPtr obj, out IntPtr value);
        [DllImport("Qt5Core.dll", EntryPoint = "??1QString@@QEAA@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern void DestroyString(ref IntPtr value);
        [DllImport("Qt5Core.dll", EntryPoint = "?dispose@QListData@@SAXPEAUData@1@@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern void DisposeList(IntPtr data);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?actions@QWidget@@QEBA?AV?$QList@PEAVQAction@@@@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr Actions(IntPtr widget, out IntPtr result);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?widgetForAction@QToolBar@@QEBAPEAVQWidget@@PEAVQAction@@@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr WidgetForAction(IntPtr toolbar, IntPtr action);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?isEnabled@QWidget@@QEBA_NXZ", CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)] private static extern bool IsEnabled(IntPtr widget);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setEnabled@QWidget@@QEAAX_N@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern void SetEnabled(IntPtr widget, [MarshalAs(UnmanagedType.I1)] bool enabled);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?click@QAbstractButton@@QEAAXXZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern void Click(IntPtr button);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?isChecked@QAbstractButton@@QEBA_NXZ", CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)] private static extern bool IsChecked(IntPtr button);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?defaultAction@QToolButton@@QEBAPEAVQAction@@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr DefaultAction(IntPtr button);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?isEnabled@QAction@@QEBA_NXZ", CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)] private static extern bool IsActionEnabled(IntPtr action);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setEnabled@QAction@@QEAAX_N@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern void SetActionEnabled(IntPtr action, [MarshalAs(UnmanagedType.I1)] bool enabled);

        private static string LayoutPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "Mount and Blade II Bannerlord", "Editor Files", "Layouts", "EditorToolbarLayout.xml");

        public static bool TryLock(bool restrictSave, out string error)
        {
            try
            {
                Update(NativeMenu.EditorWindow(), LayoutPath, true, restrictSave);
                lastRestrictSave = restrictSave;
                nextCheck = Stopwatch.GetTimestamp() + Stopwatch.Frequency / (navigationMode == NavigationMode.Default ? 1 : 10);
                error = null;
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        public static bool Tick(bool required, bool restrictSave, out string error)
        {
            error = null;
            if (!required) { Release(); return true; }
            return (restrictSave == lastRestrictSave && Stopwatch.GetTimestamp() < nextCheck) || TryLock(restrictSave, out error);
        }

        public static void Release()
        {
            ConfigureNavigation(NavigationMode.Default, null, null);
            if (DisabledByUs.Count == 0 && disabledNavigationAction == IntPtr.Zero && !requestVisible) { guestNavigationWidget = IntPtr.Zero; return; }
            if (Stopwatch.GetTimestamp() < nextReleaseAttempt) return;
            IntPtr root = IntPtr.Zero;
            try
            {
                root = NativeMenu.EditorWindow();
                if (root == IntPtr.Zero) throw new InvalidOperationException("未能找到编辑器窗口");
                Update(root, LayoutPath, false, false);
                nextReleaseAttempt = 0;
                if (releaseFailureReported) Log.FileOnly("编辑器按钮已恢复。");
                releaseFailureReported = false;
            }
            catch (Exception ex)
            {
                if (!releaseFailureReported)
                {
                    releaseFailureReported = true;
                    Log.FileOnly("恢复编辑器按钮暂不可用，将继续重试：" + ex.Message);
                }
                if (root != IntPtr.Zero)
                {
                    try
                    {
                        RestorePresent(root);
                        DisabledByUs.Clear();
                        disabledNavigationAction = guestNavigationWidget = IntPtr.Zero;
                        requestVisible = false;
                        nextReleaseAttempt = 0;
                        releaseFailureReported = false;
                        return;
                    }
                    catch (Exception fallback) { Log.FileOnly("恢复现存编辑器按钮失败：" + fallback.Message); }
                }
                // Do not forget buttons we disabled while the window cannot be
                // resolved. A later tick can safely find and restore them.
                nextReleaseAttempt = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
            }
        }

        private static void RestorePresent(IntPtr root)
        {
            if (root == IntPtr.Zero) return;
            var pending = new Queue<IntPtr>(); var seen = new HashSet<IntPtr>();
            var targets = new HashSet<IntPtr>(DisabledByUs.Values);
            pending.Enqueue(root);
            bool actionRemaining = disabledNavigationAction != IntPtr.Zero;
            while (pending.Count != 0 && (targets.Count != 0 || actionRemaining || requestVisible))
            {
                IntPtr obj = pending.Dequeue();
                if (obj == IntPtr.Zero || !seen.Add(obj)) continue;
                if (seen.Count > 20000) throw new InvalidOperationException("Qt 控件树超出支持范围");
                if (targets.Remove(obj) && Inherits(obj, "QToolButton") && !IsEnabled(obj)) SetEnabled(obj, true);
                if (requestVisible && Inherits(obj, "QToolButton") && Name(obj) == RequestName)
                { HideRequest(obj); requestVisible = false; }
                if (obj == disabledNavigationAction && Inherits(obj, "QAction"))
                {
                    if (!IsActionEnabled(obj)) SetActionEnabled(obj, true);
                    actionRemaining = false;
                }
                IntPtr children = Children(obj);
                if (children != IntPtr.Zero) foreach (var child in List(Marshal.ReadIntPtr(children))) pending.Enqueue(child);
            }
        }

        // Exposed internally so the exact native transition can be tested on a
        // disposable Qt window without starting the user's editor.
        internal static void Update(IntPtr root, string layoutPath, bool locked, bool restrictSave)
        {
            if (root == IntPtr.Zero)
            {
                if (!locked) { DisabledByUs.Clear(); disabledNavigationAction = guestNavigationWidget = IntPtr.Zero; return; }
                throw new InvalidOperationException("无法定位编辑器窗口");
            }
            bool blockNavigation = navigationMode == NavigationMode.Default ? restrictSave : navigationMode != NavigationMode.Editing;
            bool includeNavigation = (locked && (restrictSave || navigationMode != NavigationMode.Default)) || requestVisible ||
                DisabledByUs.ContainsKey(NavigationButton) || disabledNavigationAction != IntPtr.Zero;
            var targets = Resolve(root, layoutPath, includeNavigation);
            if (!locked)
            {
                if (includeNavigation) HideRequest(FindRequest(targets[NavigationButton]));
                requestVisible = false;
                RestoreNavigationAction(targets);
                foreach (var entry in DisabledByUs)
                    if (targets.TryGetValue(entry.Key, out var widget) && widget == entry.Value && !IsEnabled(widget)) SetEnabled(widget, true);
                DisabledByUs.Clear();
                guestNavigationWidget = IntPtr.Zero;
                return;
            }
            var newlyDisabled = new List<KeyValuePair<string, IntPtr>>();
            try
            {
                if (!restrictSave && DisabledByUs.TryGetValue(SaveButton, out var previousSave))
                {
                    if (targets[SaveButton] == previousSave && !IsEnabled(previousSave)) SetEnabled(previousSave, true);
                    DisabledByUs.Remove(SaveButton);
                }
                if (!blockNavigation)
                {
                    RestoreNavigationAction(targets);
                    if (DisabledByUs.TryGetValue(NavigationButton, out var previousNavigation))
                    {
                        if (targets.TryGetValue(NavigationButton, out var currentNavigation) && currentNavigation == previousNavigation && !IsEnabled(currentNavigation)) SetEnabled(currentNavigation, true);
                        DisabledByUs.Remove(NavigationButton);
                    }
                    guestNavigationWidget = IntPtr.Zero;
                }
                else if (NavigationActive(targets[NavigationButton]) ||
                         (navigationMode == NavigationMode.Default && guestNavigationWidget != targets[NavigationButton]))
                {
                    // Joining while already editing a navmesh must leave that mode.
                    // Click only on transition, then re-resolve the native widgets.
                    if (!IsEnabled(targets[SelectButton])) throw new InvalidOperationException("无法切换到物件选择模式");
                    Click(targets[SelectButton]);
                    targets = Resolve(root, layoutPath, true);
                    guestNavigationWidget = targets[NavigationButton];
                }
                foreach (string name in restrictSave ? TargetNames : AlwaysBlocked)
                {
                    IntPtr widget = targets[name];
                    if (!IsEnabled(widget)) continue;
                    SetEnabled(widget, false);
                    if (IsEnabled(widget)) throw new InvalidOperationException("无法禁用编辑器按钮：" + name);
                    DisabledByUs[name] = widget;
                    newlyDisabled.Add(new KeyValuePair<string, IntPtr>(name, widget));
                }
                if (blockNavigation)
                {
                    IntPtr navigation = targets[NavigationButton];
                    IntPtr action = DefaultAction(navigation);
                    if (disabledNavigationAction != IntPtr.Zero && disabledNavigationAction != action) disabledNavigationAction = IntPtr.Zero;
                    if (action != IntPtr.Zero && IsActionEnabled(action))
                    {
                        SetActionEnabled(action, false);
                        if (IsActionEnabled(action)) throw new InvalidOperationException("无法禁用导航网格操作");
                        disabledNavigationAction = action;
                    }
                    if (IsEnabled(navigation))
                    {
                        SetEnabled(navigation, false);
                        if (IsEnabled(navigation)) throw new InvalidOperationException("无法禁用导航网格按钮");
                        DisabledByUs[NavigationButton] = navigation;
                        newlyDisabled.Add(new KeyValuePair<string, IntPtr>(NavigationButton, navigation));
                    }
                }
                if (includeNavigation) PollNavigation(targets[NavigationButton]);
            }
            catch
            {
                foreach (var entry in newlyDisabled)
                {
                    try { SetEnabled(entry.Value, true); } catch { }
                    DisabledByUs.Remove(entry.Key);
                }
                try { RestoreNavigationAction(targets); } catch { }
                guestNavigationWidget = IntPtr.Zero;
                throw;
            }
        }

        private static void RestoreNavigationAction(Dictionary<string, IntPtr> targets)
        {
            if (disabledNavigationAction == IntPtr.Zero) return;
            if (targets.TryGetValue(NavigationButton, out var widget))
            {
                IntPtr action = DefaultAction(widget);
                if (action == disabledNavigationAction && !IsActionEnabled(action)) SetActionEnabled(action, true);
            }
            disabledNavigationAction = IntPtr.Zero;
        }

        internal static void RefreshPrtInspector()
        {
            // The inspector only queries ProgramData when entering the tool.
            // Never force a disabled tool on, or reuse a button across a rebuild.
            var controls = Resolve(NativeMenu.EditorWindow(), LayoutPath, true);
            const string prt = "precomputed_radiance_transfer";
            if (!IsEnabled(controls[SelectButton]) || !IsEnabled(controls[prt]))
                throw new InvalidOperationException("请在离线编辑时重新打开 PRT 工具。");
            Click(controls[SelectButton]);
            var next = Resolve(NativeMenu.EditorWindow(), LayoutPath, false)[prt];
            if (!IsEnabled(next)) throw new InvalidOperationException("请重新打开 PRT 工具。");
            Click(next);
        }

        private static Dictionary<string, IntPtr> Resolve(IntPtr root, string layoutPath, bool includeNavigation)
        {
            var groups = ReadLayout(layoutPath, includeNavigation);
            var result = new Dictionary<string, IntPtr>(StringComparer.Ordinal);
            foreach (string group in includeNavigation ? new[] { "File", "Editors", "Terrain", "Entity" } : new[] { "File", "Editors" })
            {
                IntPtr toolbar = FindToolbar(root, group);
                if (toolbar == IntPtr.Zero) throw new InvalidOperationException("没有找到编辑器工具栏：" + group);
                var buttons = ToolbarButtons(toolbar);
                var names = groups[group];
                if (buttons.Count != names.Count) throw new InvalidOperationException("工具栏布局与运行中的编辑器不一致：" + group);
                for (int i = 0; i < names.Count; i++)
                    if (TargetNames.Contains(names[i]) || (includeNavigation && (names[i] == NavigationButton || names[i] == SelectButton))) result.Add(names[i], buttons[i]);
            }
            if (TargetNames.Any(name => !result.ContainsKey(name)) || (includeNavigation && (!result.ContainsKey(NavigationButton) || !result.ContainsKey(SelectButton))))
                throw new InvalidOperationException("未能安全识别保存、运行及 GI 按钮");
            return result;
        }

        internal static Dictionary<string, List<string>> ReadLayout(string path, bool includeNavigation = false)
        {
            var result = new Dictionary<string, List<string>>(StringComparer.Ordinal) { ["File"] = new List<string>(), ["Editors"] = new List<string>() };
            if (includeNavigation) { result["Terrain"] = new List<string>(); result["Entity"] = new List<string>(); }
            string group = "File";
            var settings = new XmlReaderSettings { ConformanceLevel = ConformanceLevel.Fragment, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1024 * 1024 };
            using (var reader = XmlReader.Create(path, settings))
                while (reader.Read())
                {
                    if (reader.NodeType != XmlNodeType.Element || reader.Name != "button") continue;
                    string name = reader.GetAttribute("name"), title = reader.GetAttribute("tooltip");
                    if (name == "seperator") { group = title; continue; }
                    if (name != null && result.TryGetValue(group ?? "", out var list)) list.Add(name);
                }
            foreach (var name in TargetNames)
                if (result.Values.Sum(list => list.Count(item => item == name)) != 1)
                    throw new InvalidOperationException("编辑器布局缺少或重复目标按钮：" + name);
            if (includeNavigation)
                foreach (var name in new[] { NavigationButton, SelectButton })
                    if (result.Values.Sum(list => list.Count(item => item == name)) != 1)
                        throw new InvalidOperationException("编辑器布局缺少或重复目标按钮：" + name);
            return result;
        }

        internal static bool HasEditorToolbars(IntPtr root) => root != IntPtr.Zero && FindToolbar(root, "File") != IntPtr.Zero && FindToolbar(root, "Editors") != IntPtr.Zero;

        private static IntPtr FindToolbar(IntPtr root, string name)
        {
            IntPtr list = Children(root);
            if (list == IntPtr.Zero) return IntPtr.Zero;
            IntPtr found = IntPtr.Zero;
            foreach (var child in List(Marshal.ReadIntPtr(list)))
            {
                if (child == IntPtr.Zero || !Inherits(child, "QToolBar") || Name(child) != name) continue;
                if (found != IntPtr.Zero) throw new InvalidOperationException("发现多个同名工具栏：" + name);
                found = child;
            }
            return found;
        }

        private static List<IntPtr> ToolbarButtons(IntPtr toolbar)
        {
            IntPtr actions;
            Actions(toolbar, out actions);
            try
            {
                var buttons = new List<IntPtr>();
                foreach (IntPtr action in List(actions))
                {
                    if (action == IntPtr.Zero) continue;
                    IntPtr widget = WidgetForAction(toolbar, action);
                    if (widget != IntPtr.Zero && Inherits(widget, "QToolButton") && Name(widget) == "main_toolbar_button") buttons.Add(widget);
                }
                if (buttons.Count != buttons.Distinct().Count()) throw new InvalidOperationException("工具栏按钮重复");
                return buttons;
            }
            finally { if (actions != IntPtr.Zero && Marshal.ReadInt32(actions) == 1) DisposeList(actions); }
        }

        private static IEnumerable<IntPtr> List(IntPtr data)
        {
            if (data == IntPtr.Zero) yield break;
            int first = Marshal.ReadInt32(data, 8), end = Marshal.ReadInt32(data, 12);
            if (first < 0 || end < first || end - first > 4096) throw new InvalidOperationException("不支持的 Qt 工具栏列表");
            for (int i = first; i < end; i++) yield return Marshal.ReadIntPtr(data, 16 + i * IntPtr.Size);
        }
        private static string Name(IntPtr obj)
        {
            IntPtr value;
            ObjectName(obj, out value);
            try
            {
                if (value == IntPtr.Zero) return "";
                int length = Marshal.ReadInt32(value, 4);
                if (length < 0 || length > 4096) throw new InvalidOperationException("不支持的 Qt 工具栏名称");
                return Marshal.PtrToStringUni(new IntPtr(value.ToInt64() + Marshal.ReadInt64(value, 16)), length);
            }
            finally { if (value != IntPtr.Zero) DestroyString(ref value); }
        }
    }
}
