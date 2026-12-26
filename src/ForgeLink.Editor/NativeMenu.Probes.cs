using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace ForgeLink.Editor
{
    internal static partial class NativeMenu
    {
        internal static partial class PrtPanel
        {
            [DllImport(Widgets, EntryPoint = "?isEnabled@QWidget@@QEBA_NXZ")]
            [return: MarshalAs(UnmanagedType.I1)] private static extern bool Enabled(IntPtr widget);
            [DllImport(Widgets, EntryPoint = "?click@QAbstractButton@@QEAAXXZ")] private static extern void Click(IntPtr button);
            [DllImport(Widgets, EntryPoint = "?text@QAbstractButton@@QEBA?AVQString@@XZ")] private static extern IntPtr ButtonCaption(IntPtr item, out IntPtr text);
            private static long refreshUntil;
            private static bool probesLoaded, probesShown;
            internal static bool NativeProbesReady => probesLoaded;
            internal static bool LoadPending => refreshUntil != 0;

            private static string Caption(IntPtr button)
            {
                ButtonCaption(button, out var text);
                try { return QtText(text).Trim(); }
                finally { if (text != IntPtr.Zero) DestroyString(ref text); }
            }

            private static IntPtr PropertyList(IntPtr groups, string english, string chinese)
            {
                var group = ChildrenOf(groups).FirstOrDefault(g =>
                {
                    string title = GroupTitle(g, false);
                    return UiLanguage.Matches(title, english, chinese);
                });
                return Find(group, "simple_property_widget");
            }

            private static IntPtr LocalButton(IntPtr groups, bool load)
            {
                var rows = PropertyList(groups, "Save-Load", "保存与加载");
                return ChildrenOf(rows).SelectMany(x => ChildrenOf(x, "QPushButton")).SingleOrDefault(button =>
                {
                    string text = Caption(button);
                    return load ? UiLanguage.Matches(text, "Load From Local", "从本地加载") :
                        UiLanguage.Matches(text, "Save To Local", "保存到本地");
                });
            }

            private static IntPtr ActiveBox(IntPtr groups)
            {
                var rows = PropertyList(groups, "Visibility Tools", "可见性工具");
                foreach (var row in ChildrenOf(rows))
                {
                    var label = ChildrenOf(row, "QLabel").FirstOrDefault();
                    if (label == IntPtr.Zero) continue;
                    string title = Read(label, true);
                    if (UiLanguage.Matches(title, "Show Active Probes", "显示已激活探针") || title.StartsWith("Show Active", StringComparison.Ordinal) ||
                        (title.StartsWith("显示", StringComparison.Ordinal) &&
                         (title.Contains("启用") || title.Contains("激活")) && !title.Contains("未") && !title.Contains("非")))
                        return ChildrenOf(row, "QCheckBox").SingleOrDefault();
                }
                return IntPtr.Zero;
            }

            private static void CheckProbePanel(IntPtr groups)
            {
                IntPtr save = LocalButton(groups, false);
                probesLoaded = save != IntPtr.Zero && Enabled(save);
                var active = probesLoaded ? ActiveBox(groups) : IntPtr.Zero;
                probesShown = active != IntPtr.Zero && Checked(active);
                // In the stock inspector Select All can still run with no GI grid
                // and crash. Only release our own lock, not any native button.
                var list = PropertyList(groups, "Selection Tools", "选择工具");
                if (save == IntPtr.Zero || list == IntPtr.Zero) return;
                const string mark = Prefix + "selectionGuard";
                var guard = Find(list, mark, "QLabel");
                if (!probesLoaded && Enabled(list))
                {
                    if (guard == IntPtr.Zero)
                    {
                        guard = New(p => LabelCtor(p, list, 0));
                        Set(guard, mark, SetObjectName);
                        Hide(guard);
                    }
                    SetEnabled(list, false);
                }
                else if (probesLoaded && guard != IntPtr.Zero)
                {
                    SetEnabled(list, true);
                    Set(guard, "", SetObjectName);
                    DeleteLater(guard);
                }
            }

            internal static void StopLoading() { refreshUntil = 0; }

            private static void ClickNativeLoad(IntPtr button)
            {
                // A large grid can block in the native loader for several seconds.
                // Resolve the rebuilt controls after it returns, never by timeout.
                Click(button);
                var current = FindInspector(EditorWindow());
                if (current != IntPtr.Zero) CheckProbePanel(current);
                nextNote = 0;
                next = 0;
            }

            private static bool ContinueLoading(IntPtr groups, long now)
            {
                if (refreshUntil == 0) return false;
                if (now > refreshUntil)
                {
                    StopLoading();
                    return false;
                }
                var save = LocalButton(groups, false);
                if (save != IntPtr.Zero && Enabled(save)) { StopLoading(); return false; }
                var button = LocalButton(groups, true);
                if (button == IntPtr.Zero || !Enabled(button)) return true;
                StopLoading();
                ClickNativeLoad(button);
                return true;
            }

            internal static void LoadProbes()
            {
                var groups = FindInspector(EditorWindow());
                if (groups == IntPtr.Zero) throw new InvalidOperationException("请打开 PRT 面板。");
                var save = LocalButton(groups, false);
                var button = LocalButton(groups, true);
                if (save == IntPtr.Zero || button == IntPtr.Zero)
                    throw new InvalidOperationException("请展开原版「保存与加载」后从本地加载。");
                if (Enabled(save)) throw new InvalidOperationException("已有探针载入，请先保存修改。");
                if (Enabled(button)) { ClickNativeLoad(button); return; }
                NativeToolbarGuard.RefreshPrtInspector();
                refreshUntil = Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency;
            }

            internal static bool ShowProbes()
            {
                var groups = FindInspector(EditorWindow());
                var box = ActiveBox(groups);
                var save = LocalButton(groups, false);
                if (save == IntPtr.Zero || !Enabled(save) || box == IntPtr.Zero || !Enabled(box))
                    throw new InvalidOperationException("请先载入探针，再在原版「可见性工具」中显示启用探针。");
                bool requested = !Checked(box);
                Click(box);
                nextNote = 0;
                return requested;
            }
        }
    }
}
