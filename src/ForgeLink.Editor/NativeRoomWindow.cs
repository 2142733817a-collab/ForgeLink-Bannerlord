using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace ForgeLink.Editor
{
    internal interface INavigationRoomModel
    {
        bool ShowNavigation { get; }
        bool CanToggleNavigation { get; }
        string NavigationLabel { get; }
        void ToggleNavigation();
    }

    internal interface INativeRoomModel
    {
        string RoomCode { get; set; }
        string Status { get; }
        string Scene { get; }
        string Members { get; }
        string Capability { get; }
        string CloseProgress { get; }
        string CloseWaitLabel { get; }
        string CloseSaveLabel { get; }
        string CloseCancelLabel { get; }
        bool ClosePending { get; }
        bool CloseNeedsDecision { get; }
        bool CanOpenDownloaded { get; }
        void ExecuteHost();
        void ExecuteJoin();
        void ExecuteDisconnect();
        void ExecuteCopyCode();
        void ExecutePasteCode();
        void ExecuteOpenDownloaded();
        void ExecuteContinueClose();
        void ExecuteCloseWithSavePrompt();
        void ExecuteCancelClose();
    }

    // Qt widgets are created and used only on the owning editor GUI thread.
    // Objects are parented to the editor and located again every tick; no native
    // pointer is retained across a Qt event-loop iteration.
    internal static class NativeRoomWindow
    {
        private const string Prefix = "ForgeLink.NativeRoom.";
        private static string lastNavigation;
        private const int ObjectBytes = 4096;
        private static string lastScene, lastStatus, lastMembers, lastCapability, lastRoomCode, lastCloseProgress, lastCloseWaitLabel, lastCloseSaveLabel, lastCloseCancelLabel;
        public static bool IsActive { get; private set; }

        [DllImport("ucrtbase.dll", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr malloc(UIntPtr size);
        [DllImport("ucrtbase.dll", CallingConvention = CallingConvention.Cdecl)] private static extern void free(IntPtr pointer);
        [DllImport("Qt5Widgets.dll", EntryPoint = "??0QDialog@@QEAA@PEAVQWidget@@V?$QFlags@W4WindowType@Qt@@@@@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr DialogCtor(IntPtr memory, IntPtr parent, int flags);
        [DllImport("Qt5Widgets.dll", EntryPoint = "??0QVBoxLayout@@QEAA@PEAVQWidget@@@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr VBoxCtor(IntPtr memory, IntPtr parent);
        [DllImport("Qt5Widgets.dll", EntryPoint = "??0QLabel@@QEAA@PEAVQWidget@@V?$QFlags@W4WindowType@Qt@@@@@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr LabelCtor(IntPtr memory, IntPtr parent, int flags);
        [DllImport("Qt5Widgets.dll", EntryPoint = "??0QLineEdit@@QEAA@PEAVQWidget@@@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr LineCtor(IntPtr memory, IntPtr parent);
        [DllImport("Qt5Widgets.dll", EntryPoint = "??0QPushButton@@QEAA@PEAVQWidget@@@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr ButtonCtor(IntPtr memory, IntPtr parent);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?addWidget@QBoxLayout@@QEAAXPEAVQWidget@@HV?$QFlags@W4AlignmentFlag@Qt@@@@@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern void AddWidget(IntPtr layout, IntPtr widget, int stretch, int alignment);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setWindowTitle@QWidget@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern void WindowTitle(IntPtr widget, ref IntPtr text);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setText@QLabel@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern void LabelText(IntPtr widget, ref IntPtr text);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setWordWrap@QLabel@@QEAAX_N@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern void SetWordWrap(IntPtr widget, [MarshalAs(UnmanagedType.I1)] bool value);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setText@QLineEdit@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern void LineText(IntPtr widget, ref IntPtr text);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?text@QLineEdit@@QEBA?AVQString@@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr GetLineText(IntPtr widget, out IntPtr text);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setText@QAbstractButton@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern void ButtonText(IntPtr widget, ref IntPtr text);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setCheckable@QAbstractButton@@QEAAX_N@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern void SetCheckable(IntPtr button, [MarshalAs(UnmanagedType.I1)] bool value);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?isChecked@QAbstractButton@@QEBA_NXZ", CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)] private static extern bool Checked(IntPtr button);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setChecked@QAbstractButton@@QEAAX_N@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern void SetChecked(IntPtr button, [MarshalAs(UnmanagedType.I1)] bool value);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setMinimumWidth@QWidget@@QEAAXH@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern void MinimumWidth(IntPtr widget, int width);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setMinimumHeight@QWidget@@QEAAXH@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern void MinimumHeight(IntPtr widget, int height);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setEnabled@QWidget@@QEAAX_N@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern void SetEnabled(IntPtr widget, [MarshalAs(UnmanagedType.I1)] bool enabled);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?show@QWidget@@QEAAXXZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern void Show(IntPtr widget);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?hide@QWidget@@QEAAXXZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern void Hide(IntPtr widget);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?isHidden@QWidget@@QEBA_NXZ", CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)] private static extern bool Hidden(IntPtr widget);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?raise@QWidget@@QEAAXXZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern void Raise(IntPtr widget);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?activateWindow@QWidget@@QEAAXXZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern void Activate(IntPtr widget);
        [DllImport("Qt5Core.dll", EntryPoint = "?children@QObject@@QEBAAEBV?$QList@PEAVQObject@@@@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr Children(IntPtr obj);
        [DllImport("Qt5Core.dll", EntryPoint = "?inherits@QObject@@QEBA_NPEBD@Z", CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)] private static extern bool Inherits(IntPtr obj, [MarshalAs(UnmanagedType.LPStr)] string type);
        [DllImport("Qt5Core.dll", EntryPoint = "?objectName@QObject@@QEBA?AVQString@@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr ObjectName(IntPtr obj, out IntPtr result);
        [DllImport("Qt5Core.dll", EntryPoint = "?setObjectName@QObject@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern void SetObjectName(IntPtr obj, ref IntPtr name);
        [DllImport("Qt5Core.dll", EntryPoint = "?deleteLater@QObject@@QEAAXXZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern void DeleteLater(IntPtr obj);
        [DllImport("Qt5Core.dll", EntryPoint = "?fromUtf16@QString@@SA?AV1@PEBGH@Z", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
        private static extern IntPtr FromUtf16(out IntPtr result, [MarshalAs(UnmanagedType.LPWStr)] string text, int length);
        [DllImport("Qt5Core.dll", EntryPoint = "??1QString@@QEAA@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern void DestroyString(ref IntPtr value);

        private delegate void SetString(IntPtr widget, ref IntPtr value);
        private static void Set(IntPtr widget, string value, SetString setter, bool roster = false)
        {
            value = value ?? "";
            if (setter == LabelText) value = QtCaption.Wrap(widget, roster ? Members(value) : UiLanguage.T(value), 366);
            if (setter == ButtonText || setter == WindowTitle) value = UiLanguage.T(value);
            IntPtr text = IntPtr.Zero;
            try { FromUtf16(out text, value, value.Length); setter(widget, ref text); }
            finally { if (text != IntPtr.Zero) DestroyString(ref text); }
        }

        private static IntPtr Allocate(Func<IntPtr, IntPtr> construct)
        {
            IntPtr memory = malloc((UIntPtr)ObjectBytes);
            if (memory == IntPtr.Zero) throw new OutOfMemoryException("无法创建原生窗口控件");
            try
            {
                IntPtr obj = construct(memory);
                if (obj == IntPtr.Zero) throw new InvalidOperationException("原生窗口控件创建失败");
                return obj;
            }
            catch { free(memory); throw; }
        }

        internal static string Members(string value)
        {
            if (string.IsNullOrEmpty(value) || UiLanguage.Active == "zh-CN") return value;
            var lines = value.Split('\n');
            lines[0] = UiLanguage.T(lines[0]);
            for (int i = 1; i < lines.Length; i++)
            {
                string name = lines[i];
                // Only the header, role suffixes and connection footer are UI.
                // A player may have a name identical to a button caption.
                if (name.StartsWith("本次有 ", StringComparison.Ordinal) ||
                    name.StartsWith("Steam ", StringComparison.Ordinal))
                {
                    lines[i] = UiLanguage.T(name);
                    continue;
                }
                string roles = "";
                foreach (string suffix in RoleSuffixes)
                    if (name.EndsWith(suffix, StringComparison.Ordinal))
                    {
                        name = name.Substring(0, name.Length - suffix.Length);
                        roles = " " + UiLanguage.T(suffix) + roles;
                    }
                lines[i] = name + roles;
            }
            return string.Join("\n", lines);
        }
        private static readonly string[] RoleSuffixes = { "（我）", "（房主）" };

        private static IntPtr AddLabel(IntPtr dialog, IntPtr layout, string name, string text)
        {
            IntPtr obj = Allocate(memory => LabelCtor(memory, dialog, 0));
            Set(obj, Prefix + name, SetObjectName);
            SetWordWrap(obj, true);
            Set(obj, text, LabelText, name == "members");
            AddWidget(layout, obj, 0, 0);
            return obj;
        }
        private static IntPtr AddButton(IntPtr dialog, IntPtr layout, string name, string text)
        {
            IntPtr obj = Allocate(memory => ButtonCtor(memory, dialog));
            Set(obj, Prefix + name, SetObjectName);
            Set(obj, text, ButtonText);
            SetCheckable(obj, true);
            AddWidget(layout, obj, 0, 0);
            return obj;
        }

        public static void Open(IntPtr parent, INativeRoomModel model)
        {
            if (parent == IntPtr.Zero || model == null) return;
            IntPtr dialog = FindChild(parent, "dialog", "QDialog");
            if (dialog != IntPtr.Zero && !Hidden(dialog)) { Raise(dialog); Activate(dialog); return; }
            if (dialog != IntPtr.Zero) Retire(dialog);
            dialog = Allocate(memory => DialogCtor(memory, parent, 0));
            try
            {
                Set(dialog, Prefix + "dialog", SetObjectName);
                Set(dialog, "ForgeTools 连接房间", WindowTitle);
                MinimumWidth(dialog, 420);
                QtCaption.UseUiFont(dialog);
                IntPtr layout = Allocate(memory => VBoxCtor(memory, dialog));
                AddLabel(dialog, layout, "scene", model.Scene);
                IntPtr members = AddLabel(dialog, layout, "members", model.Members);
                SetWordWrap(members, true);
                IntPtr capability = AddLabel(dialog, layout, "capability", model.Capability);
                SetWordWrap(capability, true);
                AddLabel(dialog, layout, "hint", "Steam 房间码（请只分享给可信的人）");
                IntPtr input = Allocate(memory => LineCtor(memory, dialog));
                Set(input, Prefix + "code", SetObjectName);
                Set(input, model.RoomCode, LineText);
                AddWidget(layout, input, 0, 0);
                AddButton(dialog, layout, "copy", "复制房间码");
                AddButton(dialog, layout, "paste", "粘贴房间码");
                AddButton(dialog, layout, "host", "创建房间");
                AddButton(dialog, layout, "join", "加入房间");
                IntPtr openDownloaded = AddButton(dialog, layout, "open_downloaded", "打开已下载地图并加入");
                SetEnabled(openDownloaded, model.CanOpenDownloaded);
                if (model is INavigationRoomModel nav)
                {
                    var button = AddButton(dialog, layout, "navigation", nav.NavigationLabel);
                    lastNavigation = nav.NavigationLabel;
                    SetShown(button, nav.ShowNavigation && !model.ClosePending);
                    SetEnabled(button, nav.CanToggleNavigation);
                }
                AddButton(dialog, layout, "disconnect", "断开连接");
                IntPtr status = AddLabel(dialog, layout, "status", model.Status);
                SetWordWrap(status, true);
                MinimumHeight(status, 56);
                IntPtr closing = AddLabel(dialog, layout, "close_progress", model.CloseProgress);
                SetWordWrap(closing, true);
                SetShown(closing, model.ClosePending);
                IntPtr closeWait = AddButton(dialog, layout, "close_wait", model.CloseWaitLabel);
                IntPtr closeSave = AddButton(dialog, layout, "close_save", model.CloseSaveLabel);
                IntPtr closeCancel = AddButton(dialog, layout, "close_cancel", model.CloseCancelLabel);
                SetShown(closeWait, model.CloseNeedsDecision);
                SetShown(closeSave, model.CloseNeedsDecision);
                SetShown(closeCancel, model.ClosePending);
                AddButton(dialog, layout, "close", "关闭面板");
                lastScene = model.Scene; lastStatus = model.Status; lastMembers = model.Members; lastCapability = model.Capability; lastCloseProgress = model.CloseProgress;
                lastRoomCode = model.RoomCode ?? "";
                lastCloseWaitLabel = model.CloseWaitLabel; lastCloseSaveLabel = model.CloseSaveLabel; lastCloseCancelLabel = model.CloseCancelLabel;
                Show(dialog);
                IsActive = true;
            }
            catch { Retire(dialog); throw; }
        }

        public static void Tick(IntPtr parent, INativeRoomModel model)
        {
            if (parent == IntPtr.Zero || model == null) return;
            IntPtr dialog = FindChild(parent, "dialog", "QDialog");
            if (dialog == IntPtr.Zero) { IsActive = false; return; }
            if (Hidden(dialog)) { Retire(dialog); return; }
            IntPtr input = Required(dialog, "code", "QLineEdit");
            string entered = GetText(input);
            // Room creation or automatic shutdown can change the code outside
            // this dialog's button callbacks. Do not let stale visible text
            // overwrite that new model value on the next editor tick.
            if ((model.RoomCode ?? "") != (lastRoomCode ?? ""))
            {
                entered = model.RoomCode ?? "";
                Set(input, entered, LineText);
            }
            else if (entered != (lastRoomCode ?? "")) model.RoomCode = entered;
            Run(dialog, "copy", model.ExecuteCopyCode);
            Run(dialog, "paste", model.ExecutePasteCode);
            Run(dialog, "host", model.ExecuteHost);
            Run(dialog, "join", model.ExecuteJoin);
            IntPtr open = Required(dialog, "open_downloaded", "QPushButton");
            SetEnabled(open, model.CanOpenDownloaded);
            Run(dialog, "open_downloaded", model.ExecuteOpenDownloaded);
            if (model is INavigationRoomModel nav)
            {
                var button = Required(dialog, "navigation", "QPushButton");
                bool shown = nav.ShowNavigation && !model.ClosePending;
                bool allowed = shown && nav.CanToggleNavigation;
                bool clicked = Take(dialog, "navigation");
                if (clicked && allowed && nav.NavigationLabel == lastNavigation) nav.ToggleNavigation();
                SetShown(button, shown);
                SetEnabled(button, shown && nav.CanToggleNavigation);
                if (lastNavigation != nav.NavigationLabel)
                {
                    lastNavigation = nav.NavigationLabel;
                    Set(button, lastNavigation, ButtonText);
                }
            }
            Run(dialog, "disconnect", model.ExecuteDisconnect);
            if (model.RoomCode != entered) Set(input, model.RoomCode, LineText);
            lastRoomCode = model.RoomCode ?? "";
            if (model.Scene != lastScene) { Set(Required(dialog, "scene", "QLabel"), model.Scene, LabelText); lastScene = model.Scene; }
            if (model.Members != lastMembers) { Set(Required(dialog, "members", "QLabel"), model.Members, LabelText, true); lastMembers = model.Members; }
            if (model.Capability != lastCapability) { Set(Required(dialog, "capability", "QLabel"), model.Capability, LabelText); lastCapability = model.Capability; }
            if (model.Status != lastStatus) { Set(Required(dialog, "status", "QLabel"), model.Status, LabelText); lastStatus = model.Status; }
            if (model.CloseWaitLabel != lastCloseWaitLabel) { Set(Required(dialog, "close_wait", "QPushButton"), model.CloseWaitLabel, ButtonText); lastCloseWaitLabel = model.CloseWaitLabel; }
            if (model.CloseSaveLabel != lastCloseSaveLabel) { Set(Required(dialog, "close_save", "QPushButton"), model.CloseSaveLabel, ButtonText); lastCloseSaveLabel = model.CloseSaveLabel; }
            if (model.CloseCancelLabel != lastCloseCancelLabel) { Set(Required(dialog, "close_cancel", "QPushButton"), model.CloseCancelLabel, ButtonText); lastCloseCancelLabel = model.CloseCancelLabel; }
            if (model.CloseNeedsDecision)
            {
                Run(dialog, "close_wait", model.ExecuteContinueClose);
                if (model.CloseNeedsDecision) Run(dialog, "close_save", model.ExecuteCloseWithSavePrompt);
            }
            if (model.ClosePending) Run(dialog, "close_cancel", model.ExecuteCancelClose);
            IntPtr progress = Required(dialog, "close_progress", "QLabel");
            if (model.CloseProgress != lastCloseProgress) { Set(progress, model.CloseProgress, LabelText); lastCloseProgress = model.CloseProgress; }
            SetShown(progress, model.ClosePending);
            SetShown(Required(dialog, "close_wait", "QPushButton"), model.CloseNeedsDecision);
            SetShown(Required(dialog, "close_save", "QPushButton"), model.CloseNeedsDecision);
            SetShown(Required(dialog, "close_cancel", "QPushButton"), model.ClosePending);
            SetEnabled(Required(dialog, "close", "QPushButton"), !model.ClosePending);
            if (Take(dialog, "close")) Retire(dialog);
        }

        public static void Close(IntPtr parent)
        {
            if (parent == IntPtr.Zero) { IsActive = false; return; }
            IntPtr dialog = FindChild(parent, "dialog", "QDialog");
            if (dialog != IntPtr.Zero) Retire(dialog);
            else IsActive = false;
        }

        private static void Retire(IntPtr dialog)
        {
            Set(dialog, "", SetObjectName);
            Hide(dialog);
            DeleteLater(dialog);
            lastScene = lastStatus = lastMembers = lastCapability = lastRoomCode = lastCloseProgress = lastCloseWaitLabel = lastCloseSaveLabel = lastCloseCancelLabel = null;
            IsActive = false;
        }
        private static void Run(IntPtr dialog, string name, Action action) { if (Take(dialog, name)) action(); }
        private static void SetShown(IntPtr widget, bool shown)
        {
            if (shown && Hidden(widget)) Show(widget);
            else if (!shown && !Hidden(widget)) Hide(widget);
        }
        private static bool Take(IntPtr dialog, string name)
        {
            IntPtr button = Required(dialog, name, "QPushButton");
            if (!Checked(button)) return false;
            SetChecked(button, false);
            return true;
        }
        private static IntPtr Required(IntPtr parent, string name, string type)
        {
            IntPtr value = FindChild(parent, name, type);
            if (value == IntPtr.Zero) throw new InvalidOperationException("缺少原生控件：" + name);
            return value;
        }
        private static IntPtr FindChild(IntPtr parent, string name, string type)
        {
            IntPtr list = Children(parent);
            if (list == IntPtr.Zero) return IntPtr.Zero;
            foreach (IntPtr child in ReadList(Marshal.ReadIntPtr(list)))
            {
                if (child == IntPtr.Zero || !Inherits(child, type)) continue;
                IntPtr text;
                ObjectName(child, out text);
                try { if (ReadText(text) == Prefix + name) return child; }
                finally { if (text != IntPtr.Zero) DestroyString(ref text); }
            }
            return IntPtr.Zero;
        }
        private static IEnumerable<IntPtr> ReadList(IntPtr data)
        {
            if (data == IntPtr.Zero) yield break;
            int first = Marshal.ReadInt32(data, 8), end = Marshal.ReadInt32(data, 12);
            if (first < 0 || end < first || end - first > 4096) throw new InvalidOperationException("不支持的 Qt 控件列表");
            for (int i = first; i < end; i++) yield return Marshal.ReadIntPtr(data, 16 + i * IntPtr.Size);
        }
        private static string GetText(IntPtr line)
        {
            IntPtr text;
            GetLineText(line, out text);
            try { return ReadText(text); }
            finally { if (text != IntPtr.Zero) DestroyString(ref text); }
        }
        private static string ReadText(IntPtr text)
        {
            if (text == IntPtr.Zero) return "";
            int length = Marshal.ReadInt32(text, 4);
            if (length < 0 || length > 4096) throw new InvalidOperationException("不支持的 Qt 字符串");
            return Marshal.PtrToStringUni(new IntPtr(text.ToInt64() + Marshal.ReadInt64(text, 16)), length);
        }
    }
}
