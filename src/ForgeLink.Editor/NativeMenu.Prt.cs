using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace ForgeLink.Editor
{
    internal enum BakeChoice { Quick, Quality, Incremental }
    internal enum BakeCommand { Single, All, Cancel, Restore, Folder, ShadowsOn, ShadowsOff, Reload, ConfirmReload,
        CancelReload, ExtractProbes, LoadProbes, ShowProbes, ProbeMode, SaveLighting }

    internal static partial class NativeMenu
    {
        // The inspector rebuilds its rows when the tool or map changes.
        // Resolve from the main window each time and keep only managed state.
        internal static partial class PrtPanel
        {
            internal const string Prefix = "ForgeLink_Prt_";
            private static readonly string[] Modes = { "quick", "quality", "incremental" };
            private static readonly string[] Help =
            {
                "每方向 128 条射线，最多 2 次反射，适合调整场景时预览。",
                "每方向 512 条射线，最多 4 次反射，适合定稿。",
                "沿用上次质量。物件改动只重算受影响的层级。仅调整灯光亮度或颜色时，只重算相关探针。无缓存时完整计算。"
            };
            private static long next, nextNote;
            private static bool folded, priorProbeMode;
            private static string lastWarning;
            internal static BakeChoice Choice { get; private set; }
            internal static bool ForceProbeBounds { get; set; }
            private static string lastStatus, lastReload, lastShow, showCaption, reloadCaption, statusCaption;
            private const string Widgets = "Qt5Widgets.dll";
            [DllImport(Widgets, EntryPoint="?isVisible@QWidget@@QEBA_NXZ")]
            [return:MarshalAs(UnmanagedType.I1)] private static extern bool Visible(IntPtr item);
            [DllImport(Widgets, EntryPoint="?layout@QWidget@@QEBAPEAVQLayout@@XZ")] private static extern IntPtr Layout(IntPtr item);
            [DllImport(Widgets, EntryPoint="?indexOf@QLayout@@UEBAHPEAVQWidget@@@Z")] private static extern int IndexOf(IntPtr item, IntPtr widget);
            [DllImport(Widgets, EntryPoint="?text@QLabel@@QEBA?AVQString@@XZ")] private static extern IntPtr GetCaption(IntPtr item, out IntPtr text);
            [DllImport(Widgets, EntryPoint="?setMinimumHeight@QWidget@@QEAAXH@Z")] private static extern void MinHeight(IntPtr item, int height);
            [DllImport("ucrtbase.dll", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr malloc(UIntPtr size);
            [DllImport("ucrtbase.dll", CallingConvention = CallingConvention.Cdecl)] private static extern void free(IntPtr value);
            [DllImport("Qt5Widgets.dll", EntryPoint = "??0QWidget@@QEAA@PEAV0@V?$QFlags@W4WindowType@Qt@@@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr WidgetCtor(IntPtr self, IntPtr parent, int flags);
            [DllImport("Qt5Widgets.dll", EntryPoint = "??0QVBoxLayout@@QEAA@PEAVQWidget@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr VBoxCtor(IntPtr self, IntPtr parent);
            [DllImport("Qt5Widgets.dll", EntryPoint = "??0QHBoxLayout@@QEAA@XZ", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr HBoxCtor(IntPtr self);
            [DllImport("Qt5Widgets.dll", EntryPoint = "??0QLabel@@QEAA@PEAVQWidget@@V?$QFlags@W4WindowType@Qt@@@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr LabelCtor(IntPtr self, IntPtr parent, int flags);
            [DllImport("Qt5Widgets.dll", EntryPoint = "??0QPushButton@@QEAA@PEAVQWidget@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr ButtonCtor(IntPtr self, IntPtr parent);
            [DllImport("Qt5Widgets.dll", EntryPoint = "?addWidget@QBoxLayout@@QEAAXPEAVQWidget@@HV?$QFlags@W4AlignmentFlag@Qt@@@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void AddWidget(IntPtr layout, IntPtr widget, int stretch, int alignment);
            [DllImport("Qt5Widgets.dll", EntryPoint = "?insertWidget@QBoxLayout@@QEAAXHPEAVQWidget@@HV?$QFlags@W4AlignmentFlag@Qt@@@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void InsertWidget(IntPtr layout, int index, IntPtr widget, int stretch, int alignment);
            [DllImport("Qt5Widgets.dll", EntryPoint = "?setContentsMargins@QLayout@@QEAAXHHHH@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void Margins(IntPtr layout, int left, int top, int right, int bottom);
            [DllImport("Qt5Widgets.dll", EntryPoint = "?setSpacing@QBoxLayout@@QEAAXH@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void Spacing(IntPtr layout, int spacing);
            [DllImport("Qt5Widgets.dll", EntryPoint = "?setText@QLabel@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void LabelText(IntPtr widget, ref IntPtr text);
            [DllImport("Qt5Widgets.dll", EntryPoint = "?setWordWrap@QLabel@@QEAAX_N@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void WordWrap(IntPtr widget, [MarshalAs(UnmanagedType.I1)] bool value);
            [DllImport("Qt5Widgets.dll", EntryPoint = "?setTextFormat@QLabel@@QEAAXW4TextFormat@Qt@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void TextFormat(IntPtr widget, int format);
            [DllImport("Qt5Widgets.dll", EntryPoint = "?setStyleSheet@QWidget@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void StyleSheet(IntPtr widget, ref IntPtr text);
            [DllImport("Qt5Widgets.dll", EntryPoint = "?setToolTip@QWidget@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void ToolTip(IntPtr widget, ref IntPtr text);
            [DllImport("Qt5Widgets.dll", EntryPoint = "?setText@QAbstractButton@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void ButtonText(IntPtr widget, ref IntPtr text);
            [DllImport("Qt5Widgets.dll", EntryPoint = "?setCheckable@QAbstractButton@@QEAAX_N@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void SetCheckable(IntPtr button, [MarshalAs(UnmanagedType.I1)] bool value);
            [DllImport("Qt5Widgets.dll", EntryPoint = "?isChecked@QAbstractButton@@QEBA_NXZ", CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool Checked(IntPtr button);
            [DllImport("Qt5Widgets.dll", EntryPoint = "?setChecked@QAbstractButton@@QEAAX_N@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void SetChecked(IntPtr button, [MarshalAs(UnmanagedType.I1)] bool value);
            [DllImport("Qt5Widgets.dll", EntryPoint = "?setEnabled@QWidget@@QEAAX_N@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void SetEnabled(IntPtr widget, [MarshalAs(UnmanagedType.I1)] bool value);
            [DllImport("Qt5Widgets.dll", EntryPoint = "?show@QWidget@@QEAAXXZ", CallingConvention = CallingConvention.Cdecl)] private static extern void Show(IntPtr widget);
            [DllImport("Qt5Widgets.dll", EntryPoint = "?hide@QWidget@@QEAAXXZ", CallingConvention = CallingConvention.Cdecl)] private static extern void Hide(IntPtr widget);
            [DllImport("Qt5Widgets.dll", EntryPoint = "?isHidden@QWidget@@QEBA_NXZ", CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool Hidden(IntPtr widget);

            [DllImport(Widgets, EntryPoint="?addLayout@QBoxLayout@@QEAAXPEAVQLayout@@H@Z")] private static extern void AddRow(IntPtr parent, IntPtr row, int stretch);
            private delegate void Write(IntPtr item, ref IntPtr value);

            private static void Set(IntPtr item, string value, Write setter)
            {
                FromUtf16(out var text, value, value.Length);
                try { setter(item, ref text); }
                finally { if (text != IntPtr.Zero) DestroyString(ref text); }
            }

            private static string Read(IntPtr item, bool label = false)
            {
                IntPtr s;
                if (label) GetCaption(item, out s); else ObjectName(item, out s);
                try { return QtText(s); }
                finally { if (s != IntPtr.Zero) DestroyString(ref s); }
            }

            private static IntPtr New(Func<IntPtr, IntPtr> init)
            {
                var ptr = malloc((UIntPtr)4096);
                if (ptr == IntPtr.Zero) throw new OutOfMemoryException();
                try { return init(ptr); }
                catch { free(ptr); throw; }
            }

            private static IEnumerable<IntPtr> ChildrenOf(IntPtr parent, string type = "QWidget")
            {
                if (parent == IntPtr.Zero) yield break;
                var list = Children(parent);
                if (list == IntPtr.Zero) yield break;
                foreach (var child in ReadList(Marshal.ReadIntPtr(list)))
                    if (child != IntPtr.Zero && ObjectThread(child) == CurrentThread() && Inherits(child, type))
                        yield return child;
            }

            private static IntPtr Find(IntPtr parent, string name, string type = "QWidget") =>
                ChildrenOf(parent, type).FirstOrDefault(x => Read(x) == name);

            private static IntPtr FindInspector(IntPtr root)
            {
                var dock = Find(root, "inspectorDockWidget", "QDockWidget");
                if (dock == IntPtr.Zero || !Visible(dock)) return IntPtr.Zero;
                foreach (var frame in ChildrenOf(dock))
                {
                    var content = Find(frame, "inspectorDockWidgetContents");
                    foreach (var panel in ChildrenOf(content))
                    {
                        if (!Visible(panel)) continue;
                        var header = Find(Find(panel, "header-container"), "header", "QLabel");
                        if (header == IntPtr.Zero || Read(header, true).IndexOf("PRT", StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                        var scroll = ChildrenOf(panel, "QScrollArea").FirstOrDefault();
                        var viewport = Find(scroll, "qt_scrollarea_viewport");
                        foreach (var page in ChildrenOf(viewport))
                            foreach (var groups in ChildrenOf(page))
                            {
                                var layout = Layout(groups);
                                if (layout != IntPtr.Zero && Inherits(layout, "QVBoxLayout")) return groups;
                            }
                    }
                }
                return IntPtr.Zero;
            }

            private static string GroupTitle(IntPtr group, bool expandedOnly)
            {
                var header = Find(group, "title_widget_open");
                if (!expandedOnly && header == IntPtr.Zero) header = Find(group, "title_widget");
                var label = Find(header, "title_label", "QLabel");
                return label == IntPtr.Zero ? "" : Read(label, true).Replace("<b>", "").Replace("</b>", "").Trim();
            }

            // The two native buttons refer to the *editable* probe data. Give
            // the runtime file its own status without touching those buttons.
            private static void UpdateFileNote(IntPtr groups, bool canReload, bool pending, bool local, bool loaded)
            {
                var note = Find(groups, Prefix + "fileNote", "QLabel");
                var expanded = ChildrenOf(groups).FirstOrDefault(x =>
                {
                    var title = GroupTitle(x, true);
                    return UiLanguage.Matches(title, "Save-Load", "保存与加载");
                });
                if (expanded == IntPtr.Zero)
                {
                    if (note != IntPtr.Zero) SetShown(note, false);
                    return;
                }
                if (note == IntPtr.Zero)
                {
                    var layout = Layout(groups);
                    int index = IndexOf(layout, expanded);
                    if (index < 0) return;
                    note = New(p => LabelCtor(p, groups, 0));
                    Set(note, Prefix + "fileNote", SetObjectName);
                    TextFormat(note, 0);
                    WordWrap(note, true);
                    Set(note, "QLabel#ForgeLink_Prt_fileNote { background:#2e3636; color:#c5dcd6; padding:6px 9px; border-radius:3px; }", StyleSheet);
                    InsertWidget(layout, index + 1, note, 0, 0);
                }
                string text = UiLanguage.T(loaded && pending ? "当前显示的探针可能是旧版。请先应用光照，再载入本地探针，避免保存旧数据。" :
                    loaded ? "原版探针已载入。调整后先「保存到本地」，再选「沿用本地探针」烘焙。" :
                    local ? "已有本地探针。下方「载入原版探针」可刷新此面板并加载。" :
                    canReload ? "可从已有光照提取原版探针，无需重新烘焙。" : "烘焙后可在这里加载和保存原版探针。");
                if (pending && !loaded) text += " " + UiLanguage.T("光照待应用。");
                if (canReload) text += " " + UiLanguage.T("原版保存的是探针。游戏读取地图里的光照文件，可在下方另存。");
                if (Read(note, true) != text) Set(note, text, LabelText);
                SetShown(note, true);
            }

            private static int InsertionIndex(IntPtr groups)
            {
                int bake = -1, probe = -1;
                IntPtr parent = Layout(groups);
                foreach (var group in ChildrenOf(groups))
                {
                    string title = GroupTitle(group, false);
                    if (UiLanguage.Matches(title, "Scene Bake", "场景烘焙")) bake = IndexOf(parent, group);
                    if (UiLanguage.Matches(title, "Probe Operations", "探针操作")) probe = IndexOf(parent, group);
                }
                if (bake < 0 || probe != bake + 1) throw new InvalidOperationException("无法确认 PRT 检查器中场景烘焙和探针操作的位置。");
                return probe;
            }

            private static IntPtr Button(IntPtr owner, IntPtr layout, string id, string label, string tip)
            {
                var btn = New(p => ButtonCtor(p, owner));
                Set(btn, Prefix + id, SetObjectName);
                var full = UiLanguage.T(label);
                int limit = Modes.Contains(id) ? 68 : id == "single" || id == "all" ? 228 :
                    id == "cancel" || id == "restore" || id == "folder" ? 62 : 112;
                var visible = QtCaption.Fit(btn, UiLanguage.Compact(label), limit);
                Set(btn, visible, ButtonText);
                Set(btn, (visible == full ? "" : full + "\n") + UiLanguage.T(tip), ToolTip);
                SetCheckable(btn, true);
                MinHeight(btn, id == "header" ? 22 : 25);
                AddWidget(layout, btn, 0, 0);
                return btn;
            }

            private static IntPtr Row(IntPtr layout)
            {
                var row = New(HBoxCtor);
                Margins(row, 0, 0, 0, 0);
                Spacing(row, 4);
                AddRow(layout, row, 0);
                return row;
            }

            private static void Fold(IntPtr header, IntPtr content)
            {
                Set(header, (folded ? "▶  " : "▼  ") + "ForgeTools  ·  " + UiLanguage.T("GPU 烘焙"), ButtonText);
                if (folded) Hide(content); else Show(content);
            }

            private static IntPtr Build(IntPtr groups)
            {
                int index = InsertionIndex(groups);
                var panel = New(p => WidgetCtor(p, groups, 0));
                try
                {
                    Set(panel, Prefix + "panel", SetObjectName);
                    QtCaption.UseUiFont(panel);
                    var outer = New(p => VBoxCtor(p, panel));
                    Margins(outer, 0, 0, 0, 0);
                    Spacing(outer, 0);
                    var header = Button(panel, outer, "header", "", "展开或收起 GPU 烘焙");
                    var body = New(p => WidgetCtor(p, panel, 0));
                    Set(body, Prefix + "body", SetObjectName);
                    AddWidget(outer, body, 0, 0);
                    var layout = New(p => VBoxCtor(p, body));
                    Margins(layout, 9, 6, 9, 6); Spacing(layout, 4);
                    var modes = Row(layout);
                    var names = new[] { "快速烘焙", "高质量烘焙", "增量烘焙" };
                    for (int i = 0; i < Modes.Length; i++)
                        SetChecked(Button(body, modes, Modes[i], names[i], Help[i]), (int)Choice == i);
                    var extent = Row(layout);
                    SetChecked(Button(body, extent, "autoBounds", "自动 · 边界石多边形", "同类边界石至少 3 块时，只烘焙围线内的探针。优先软边界石，其次硬边界石。只有 2 块对角石时使用矩形，缺少边界石时使用 PRT 双点或导航范围。"), !ForceProbeBounds);
                    SetChecked(Button(body, extent, "twoBounds", "PRT 双点", "只用两个 prt_border_probe 确定三维范围。可保留边界石，随时切换。"), ForceProbeBounds);
                    Button(body, layout, "single", "GPU 烘焙 — 单层级", "先保存地图。覆盖当前层级的光照和本地探针，保留其他层级。可撤销一次。");
                    Button(body, layout, "all", "GPU 烘焙 — 全部层级", "先保存地图。覆盖所有层级的光照和本地探针，包括平民和攻城状态。可撤销一次。");
                    var reload = Row(layout);
                    Hide(Button(body, reload, "reload", "应用光照…", "烘焙后点一次即可保存并重开当前地图，加载最新光照。重开会清空编辑器操作撤销历史。上一次烘焙仍可单独撤销。"));
                    Hide(Button(body, reload, "saveLighting", "另存原版光照…", "烘焙已写入地图。另存一份游戏可直接读取的 prt_data.bin，不需要启用 ForgeTools。仅供相同版本的地图使用。"));
                    Hide(Button(body, reload, "confirmReload", "确认保存并重开", "保存地图中的所有修改，再重新打开当前地图。重开会清空编辑器撤销历史。"));
                    Hide(Button(body, reload, "cancelReload", "取消", "保持当前地图打开，稍后再加载光照。"));
                    var probes = Row(layout);
                    Hide(Button(body, probes, "extractProbes", "从光照提取原版探针", "从地图已有的 PRT4 提取可编辑副本。不会重算光照或改动场景文件。"));
                    Hide(Button(body, probes, "loadProbes", "载入原版探针", "刷新 PRT 检查器并调用原版「从本地加载」。只读本机的探针工作文件。"));
                    Hide(Button(body, probes, "showProbes", "显示启用探针", "切换原版可见性工具中的启用探针显示。用原版选择工具和探针操作编辑。"));
                    Hide(Button(body, probes, "probeMode", "沿用本地探针", "保留上次「保存到本地」的探针范围、位置和标记。要按边界石裁剪探针，请先关闭此项。"));
                    var shadows = Row(layout);
                    Button(body, shadows, "shadowOn", "显示实时阴影", "在当前视口开启原版投影。树木和城墙的日影随太阳方向变化，无需等待 PRT 烘焙。");
                    Button(body, shadows, "shadowOff", "隐藏阴影对比", "临时隐藏视口的实时投影，便于检查环境光和漏光。不会删除烘焙文件。");
                    var statusRow = Row(layout);
                    var status = New(p => LabelCtor(p, body, 0));
                    Set(status, Prefix + "status", SetObjectName);
                    TextFormat(status, 0);
                    WordWrap(status, true);
                    AddWidget(statusRow, status, 1, 0);
                    Hide(Button(body, statusRow, "cancel", "取消", "取消当前任务，保留上一次烘焙。"));
                    Hide(Button(body, statusRow, "restore", "撤销", "仅恢复上一次的光照和本地探针。保留之后手动保存的探针、地图物件和地形。"));
                    Hide(Button(body, statusRow, "folder", "目录", "打开当前地图的最近一次日志、撤销备份和增量缓存目录。"));
                    Set(panel, @"QWidget#ForgeLink_Prt_panel { background:#2e3031; border:1px solid #494c4d; border-radius:4px; }
QPushButton#ForgeLink_Prt_header { text-align:left; padding-left:5px; font-weight:bold; background:#3c4041; color:#ededed; border:0; }
QWidget#ForgeLink_Prt_body QPushButton { background:#353637; color:#e9e9e9; border:1px solid #545657; border-radius:4px; padding:0 6px; }
QWidget#ForgeLink_Prt_body QPushButton:hover, QPushButton#ForgeLink_Prt_header:hover { background:#4a5052; }
QWidget#ForgeLink_Prt_body QPushButton:checked { background:#254e48; border-color:#559d86; color:#d5fff2; }
QWidget#ForgeLink_Prt_body QPushButton#ForgeLink_Prt_reload, QWidget#ForgeLink_Prt_body QPushButton#ForgeLink_Prt_confirmReload { background:#24443e; border-color:#4a8678; color:#e0f5ed; }
QWidget#ForgeLink_Prt_body QPushButton#ForgeLink_Prt_reload:hover, QWidget#ForgeLink_Prt_body QPushButton#ForgeLink_Prt_confirmReload:hover { background:#315d54; }
QWidget#ForgeLink_Prt_body QPushButton:disabled { color:#818587; }
QLabel#ForgeLink_Prt_status { color:#b8c9c4; padding-top:2px; }", StyleSheet);
                    InsertWidget(Layout(groups), index, panel, 0, 0);
                    Show(panel); Fold(header, body);
                    lastStatus = lastReload = null;
                    return panel;
                }
                catch
                {
                    Hide(panel); Set(panel, "", SetObjectName); DeleteLater(panel);
                    throw;
                }
            }

            private static void SetShown(IntPtr widget, bool show)
            {
                if (Hidden(widget) == show) { if (show) Show(widget); else Hide(widget); }
            }

            internal static void Tick(string status, bool busy, bool canRestore, bool logAvailable,
                                      bool canReload, bool pendingReload, bool confirming, bool hasData, bool local, bool useSaved,
                                      Action<BakeCommand, BakeChoice> dispatch)
            {
                long now = Stopwatch.GetTimestamp();
                if (now < next) return;
                next = now + Stopwatch.Frequency / 4;
                try
                {
                    VerifyQt();
                    var root = EditorWindow();
                    if (root == IntPtr.Zero) return;
                    var groups = FindInspector(root);
                    if (groups == IntPtr.Zero) return;
                    next = now + Stopwatch.Frequency / 16;
                    var panel = Find(groups, Prefix + "panel");
                    if (panel == IntPtr.Zero)
                    {
                        panel = Build(groups);
                        lastShow = lastReload = lastStatus = null;
                        priorProbeMode = !useSaved;
                        nextNote = 0;
                    }
                    if (ContinueLoading(groups, now)) return;
                    if (now >= nextNote)
                    {
                        nextNote = now + Stopwatch.Frequency / 4;
                        CheckProbePanel(groups);
                        UpdateFileNote(groups, hasData, pendingReload, local, probesLoaded);
                    }
                    var header = Find(panel, Prefix + "header", "QPushButton");
                    var body = Find(panel, Prefix + "body");
                    if (header == IntPtr.Zero || body == IntPtr.Zero) return;
                    if (Checked(header)) { SetChecked(header, false); folded = !folded; Fold(header, body); }
                    if (folded) { if (confirming) dispatch(BakeCommand.CancelReload, Choice); return; }
                    var controls = ChildrenOf(body).Where(x => Inherits(x, "QPushButton") || Inherits(x, "QLabel"))
                        .Where(x => Read(x).StartsWith(Prefix, StringComparison.Ordinal))
                        .ToDictionary(x => Read(x).Substring(Prefix.Length), x => x, StringComparer.Ordinal);
                    if (controls.Count != 21) return;
                    bool unlocked = !busy && !confirming;
                    var autoBounds = controls["autoBounds"];
                    var twoBounds = controls["twoBounds"];
                    if (unlocked && !useSaved)
                    {
                        if (Checked(twoBounds) && !ForceProbeBounds) ForceProbeBounds = true;
                        else if (Checked(autoBounds) && ForceProbeBounds) ForceProbeBounds = false;
                    }
                    SetChecked(autoBounds, !ForceProbeBounds && !useSaved);
                    SetChecked(twoBounds, ForceProbeBounds && !useSaved);
                    SetEnabled(autoBounds, unlocked && !useSaved);
                    SetEnabled(twoBounds, unlocked && !useSaved);
                    for (int i = 0; i < Modes.Length; i++)
                        if (unlocked && i != (int)Choice && Checked(controls[Modes[i]])) { Choice = (BakeChoice)i; break; }
                    for (int i = 0; i < Modes.Length; i++)
                    {
                        var b = controls[Modes[i]];
                        if (Checked(b) != (i == (int)Choice)) SetChecked(b, i == (int)Choice);
                        SetEnabled(b, unlocked);
                    }
                    SetShown(controls["cancel"], busy);
                    SetShown(controls["restore"], unlocked && canRestore);
                    SetShown(controls["folder"], unlocked && logAvailable);
                    SetShown(controls["reload"], unlocked && canReload);
                    SetShown(controls["saveLighting"], unlocked && hasData);
                    SetShown(controls["confirmReload"], confirming);
                    SetShown(controls["cancelReload"], confirming);
                    SetShown(controls["extractProbes"], unlocked && hasData && !local && !probesLoaded);
                    SetShown(controls["loadProbes"], unlocked && local && !probesLoaded);
                    SetShown(controls["showProbes"], unlocked && probesLoaded);
                    SetShown(controls["probeMode"], unlocked && local);
                    if (priorProbeMode != useSaved)
                    {
                        priorProbeMode = useSaved;
                        SetChecked(controls["probeMode"], useSaved);
                    }
                    string show = UiLanguage.T(probesShown ? "隐藏启用探针" : "显示启用探针");
                    if (lastShow != show)
                    {
                        showCaption = QtCaption.Fit(controls["showProbes"], show, 112);
                        lastShow = show;
                    }
                    if (Caption(controls["showProbes"]) != showCaption) Set(controls["showProbes"], showCaption, ButtonText);
                    string reload = UiLanguage.Compact(pendingReload ? "应用光照 · 保存并重开地图" : "重新加载地图光照…");
                    if (reload != lastReload)
                    {
                        reloadCaption = QtCaption.Fit(controls["reload"], reload, 112);
                        lastReload = reload;
                    }
                    if (Caption(controls["reload"]) != reloadCaption) Set(controls["reload"], reloadCaption, ButtonText);
                    SetEnabled(controls["single"], unlocked);
                    SetEnabled(controls["all"], unlocked);
                    SetEnabled(controls["shadowOn"], unlocked);
                    SetEnabled(controls["shadowOff"], unlocked);
                    string prompt = Choice == BakeChoice.Incremental ? "物件按层级更新 · 灯光调色或调亮度按探针更新" :
                        Choice == BakeChoice.Quality ? "环境遮光与反弹光 · 每方向 512 条射线 · 4 次反射" : "环境遮光与反弹光 · 每方向 128 条射线 · 2 次反射";
                    if (useSaved) prompt = "沿用已保存探针的范围、间距和位置。关闭后可切换烘焙范围。";
                    var caption = confirming ? "保存并重开会清空编辑器撤销历史。重开后可重新载入探针。" :
                        string.IsNullOrEmpty(status) ? prompt : status;
                    caption = UiLanguage.T(caption);
                    if (caption != lastStatus)
                    {
                        statusCaption = QtCaption.Wrap(controls["status"], caption, 110);
                        Set(controls["status"], caption, ToolTip);
                        lastStatus = caption;
                    }
                    if (Read(controls["status"], true) != statusCaption)
                        Set(controls["status"], statusCaption, LabelText);
                    BakeCommand? pending = null;
                    foreach (var cmd in Commands)
                    {
                        var b = controls[cmd.Key];
                        bool selected = useSaved && cmd.Value == BakeCommand.ProbeMode;
                        if (Checked(b) == selected) continue;
                        SetChecked(b, selected);
                        if (!pending.HasValue && !Hidden(b) && (busy == (cmd.Value == BakeCommand.Cancel))) pending = cmd.Value;
                    }
                    lastWarning = null;
                    if (pending.HasValue) dispatch(pending.Value, Choice);
                }
                catch (Exception ex)
                {
                    next = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 3;
                    if (lastWarning != ex.Message) Log.FileOnly("GPU 烘焙面板暂不可用。 " + ex.Message);
                    lastWarning = ex.Message;
                }
            }
            private static readonly Dictionary<string, BakeCommand> Commands = new Dictionary<string, BakeCommand>
            {
                ["cancel"] = BakeCommand.Cancel, ["single"] = BakeCommand.Single, ["all"] = BakeCommand.All,
                ["restore"] = BakeCommand.Restore, ["folder"] = BakeCommand.Folder, ["saveLighting"] = BakeCommand.SaveLighting,
                ["shadowOn"] = BakeCommand.ShadowsOn, ["shadowOff"] = BakeCommand.ShadowsOff,
                ["extractProbes"] = BakeCommand.ExtractProbes, ["loadProbes"] = BakeCommand.LoadProbes,
                ["showProbes"] = BakeCommand.ShowProbes, ["probeMode"] = BakeCommand.ProbeMode,
                ["reload"] = BakeCommand.Reload, ["confirmReload"] = BakeCommand.ConfirmReload, ["cancelReload"] = BakeCommand.CancelReload
            };
        }
    }
}
