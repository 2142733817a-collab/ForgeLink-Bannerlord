using System;
using System.Runtime.InteropServices;

namespace ForgeLink.Editor.SoloSave
{
    // MSVC x64 exports from the editor's Qt 5.11.2. Verify both DLLs before use.
    internal static partial class Qt
    {
        private const string Core = "Qt5Core.dll", Widgets = "Qt5Widgets.dll";
        [StructLayout(LayoutKind.Sequential)]
        internal struct Point { public int X, Y; }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal delegate bool Notify(IntPtr arguments);

        // Core types, object ownership and Qt signal connections
        [DllImport(Core, EntryPoint = "?instance@QCoreApplication@@SAPEAV1@XZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr Application();
        [DllImport(Core, EntryPoint = "?currentThread@QThread@@SAPEAV1@XZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr CurrentThread();
        [DllImport(Core, EntryPoint = "?thread@QObject@@QEBAPEAVQThread@@XZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr OwnerThread(IntPtr obj);
        [DllImport(Core, EntryPoint = "?children@QObject@@QEBAAEBV?$QList@PEAVQObject@@@@XZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr ChildrenRef(IntPtr obj);
        [DllImport(Core, EntryPoint = "?inherits@QObject@@QEBA_NPEBD@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.I1)] internal static extern bool Inherits(IntPtr obj, [MarshalAs(UnmanagedType.LPStr)] string type);
        [DllImport(Core, EntryPoint = "?objectName@QObject@@QEBA?AVQString@@XZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr ObjectName(IntPtr obj, out IntPtr text);
        [DllImport(Core, EntryPoint = "?setObjectName@QObject@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void SetName(IntPtr obj, ref IntPtr name);
        [DllImport(Core, EntryPoint = "?deleteLater@QObject@@QEAAXXZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void DeleteLater(IntPtr obj);
        [DllImport(Core, EntryPoint = "?fromUtf16@QString@@SA?AV1@PEBGH@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr FromUtf16(out IntPtr value, [MarshalAs(UnmanagedType.LPWStr)] string text, int length);
        [DllImport(Core, EntryPoint = "??1QString@@QEAA@XZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void DestroyString(ref IntPtr value);
        [DllImport(Core, EntryPoint = "?connect@QObject@@SA?AVConnection@QMetaObject@@PEBV1@PEBD01W4ConnectionType@Qt@@@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr ConnectRaw(out IntPtr result, IntPtr sender, [MarshalAs(UnmanagedType.LPStr)] string signal, IntPtr receiver, [MarshalAs(UnmanagedType.LPStr)] string slot, int type);
        [DllImport(Core, EntryPoint = "??1Connection@QMetaObject@@QEAA@XZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void DestroyConnection(ref IntPtr connection);

        // Existing editor window and menu
        [DllImport(Widgets, EntryPoint = "?find@QWidget@@SAPEAV1@_K@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr FindWidget(UIntPtr handle);
        [DllImport(Widgets, EntryPoint = "?menuWidget@QMainWindow@@QEBAPEAVQWidget@@XZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr MenuWidget(IntPtr window);
        [DllImport(Widgets, EntryPoint = "?width@QWidget@@QEBAHXZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int Width(IntPtr widget);
        [DllImport(Widgets, EntryPoint = "?height@QWidget@@QEBAHXZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int Height(IntPtr widget);
        [DllImport(Widgets, EntryPoint = "?isVisible@QWidget@@QEBA_NXZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.I1)] internal static extern bool Visible(IntPtr widget);
        [DllImport(Widgets, EntryPoint = "?isEnabled@QWidget@@QEBA_NXZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.I1)] internal static extern bool Enabled(IntPtr widget);
        [DllImport(Widgets, EntryPoint = "?actionAt@QMenuBar@@QEBAPEAVQAction@@AEBVQPoint@@@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr ActionAt(IntPtr menu, ref Point point);
        [DllImport(Widgets, EntryPoint = "?addAction@QMenuBar@@QEAAPEAVQAction@@AEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr AddAction(IntPtr menu, ref IntPtr caption);
        [DllImport(Widgets, EntryPoint = "?insertAction@QWidget@@QEAAXPEAVQAction@@0@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void InsertAction(IntPtr menu, IntPtr before, IntPtr action);
        [DllImport(Widgets, EntryPoint = "?removeAction@QWidget@@QEAAXPEAVQAction@@@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void RemoveAction(IntPtr menu, IntPtr action);
        [DllImport(Widgets, EntryPoint = "?text@QAction@@QEBA?AVQString@@XZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr ActionText(IntPtr action, out IntPtr text);
        [DllImport(Widgets, EntryPoint = "?isEnabled@QAction@@QEBA_NXZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.I1)] internal static extern bool CanTrigger(IntPtr action);
        [DllImport(Widgets, EntryPoint = "?setStatusTip@QAction@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void StatusTip(IntPtr action, ref IntPtr text);
        [DllImport(Widgets, EntryPoint = "?showMessage@QStatusBar@@QEAAXAEBVQString@@H@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void Status(IntPtr bar, ref IntPtr message, int milliseconds);

        // Qt-owned dialog and its controls
        [DllImport(Widgets, EntryPoint = "??0QDialog@@QEAA@PEAVQWidget@@V?$QFlags@W4WindowType@Qt@@@@@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr NewDialog(IntPtr memory, IntPtr parent, int flags);
        [DllImport(Widgets, EntryPoint = "??0QVBoxLayout@@QEAA@PEAVQWidget@@@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr NewVBox(IntPtr memory, IntPtr parent);
        [DllImport(Widgets, EntryPoint = "??0QFormLayout@@QEAA@PEAVQWidget@@@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr NewForm(IntPtr memory, IntPtr parent);
        [DllImport(Widgets, EntryPoint = "??0QWidget@@QEAA@PEAV0@V?$QFlags@W4WindowType@Qt@@@@@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr NewWidget(IntPtr memory, IntPtr parent, int flags);
        [DllImport(Widgets, EntryPoint = "??0QLabel@@QEAA@PEAVQWidget@@V?$QFlags@W4WindowType@Qt@@@@@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr NewLabel(IntPtr memory, IntPtr parent, int flags);
        [DllImport(Widgets, EntryPoint = "??0QCheckBox@@QEAA@PEAVQWidget@@@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr NewCheck(IntPtr memory, IntPtr parent);
        [DllImport(Widgets, EntryPoint = "??0QSpinBox@@QEAA@PEAVQWidget@@@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr NewSpin(IntPtr memory, IntPtr parent);
        [DllImport(Widgets, EntryPoint = "??0QDialogButtonBox@@QEAA@V?$QFlags@W4StandardButton@QDialogButtonBox@@@@PEAVQWidget@@@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr NewButtons(IntPtr memory, int buttons, IntPtr parent);
        [DllImport(Widgets, EntryPoint = "?setWindowTitle@QWidget@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void SetTitle(IntPtr widget, ref IntPtr text);
        [DllImport(Widgets, EntryPoint = "?setToolTip@QWidget@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void Tooltip(IntPtr widget, ref IntPtr text);
        [DllImport(Widgets, EntryPoint = "?setMinimumWidth@QWidget@@QEAAXH@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void MinimumWidth(IntPtr widget, int width);
        [DllImport(Widgets, EntryPoint = "?setContentsMargins@QLayout@@QEAAXHHHH@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void Margins(IntPtr layout, int left, int top, int right, int bottom);
        [DllImport(Widgets, EntryPoint = "?setSpacing@QBoxLayout@@QEAAXH@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void Spacing(IntPtr layout, int spacing);
        [DllImport(Widgets, EntryPoint = "?addWidget@QBoxLayout@@QEAAXPEAVQWidget@@HV?$QFlags@W4AlignmentFlag@Qt@@@@@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void Add(IntPtr box, IntPtr widget, int stretch = 0, int alignment = 0);
        [DllImport(Widgets, EntryPoint = "?setHorizontalSpacing@QFormLayout@@QEAAXH@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void HorizontalSpacing(IntPtr form, int spacing);
        [DllImport(Widgets, EntryPoint = "?setVerticalSpacing@QFormLayout@@QEAAXH@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void VerticalSpacing(IntPtr form, int spacing);
        [DllImport(Widgets, EntryPoint = "?setFieldGrowthPolicy@QFormLayout@@QEAAXW4FieldGrowthPolicy@1@@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void FieldGrowth(IntPtr form, int policy);
        [DllImport(Widgets, EntryPoint = "?addRow@QFormLayout@@QEAAXAEBVQString@@PEAVQWidget@@@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void AddRow(IntPtr form, ref IntPtr caption, IntPtr widget);
        [DllImport(Widgets, EntryPoint = "?addRow@QFormLayout@@QEAAXPEAVQWidget@@@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void AddRow(IntPtr form, IntPtr widget);
        [DllImport(Widgets, EntryPoint = "?setText@QLabel@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void LabelText(IntPtr label, ref IntPtr text);
        [DllImport(Widgets, EntryPoint = "?setWordWrap@QLabel@@QEAAX_N@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void WordWrap(IntPtr label, [MarshalAs(UnmanagedType.I1)] bool on);
        [DllImport(Widgets, EntryPoint = "?setTextFormat@QLabel@@QEAAXW4TextFormat@Qt@@@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void TextFormat(IntPtr label, int format);
        [DllImport(Widgets, EntryPoint = "?setText@QAbstractButton@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void ButtonText(IntPtr button, ref IntPtr text);
        [DllImport(Widgets, EntryPoint = "?isChecked@QAbstractButton@@QEBA_NXZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.I1)] internal static extern bool Checked(IntPtr button);
        [DllImport(Widgets, EntryPoint = "?setChecked@QAbstractButton@@QEAAX_N@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void SetChecked(IntPtr button, [MarshalAs(UnmanagedType.I1)] bool on);
        [DllImport(Widgets, EntryPoint = "?button@QDialogButtonBox@@QEBAPEAVQPushButton@@W4StandardButton@1@@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr Button(IntPtr box, int standardButton);
        [DllImport(Widgets, EntryPoint = "?setDefault@QPushButton@@QEAAX_N@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void SetDefault(IntPtr button, [MarshalAs(UnmanagedType.I1)] bool on);
        [DllImport(Widgets, EntryPoint = "?value@QSpinBox@@QEBAHXZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int Value(IntPtr spin);
        [DllImport(Widgets, EntryPoint = "?setValue@QSpinBox@@QEAAXH@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void SetValue(IntPtr spin, int value);
        [DllImport(Widgets, EntryPoint = "?setRange@QSpinBox@@QEAAXHH@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void Range(IntPtr spin, int minimum, int maximum);
        [DllImport(Widgets, EntryPoint = "?setSuffix@QSpinBox@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void Suffix(IntPtr spin, ref IntPtr suffix);
        [DllImport(Widgets, EntryPoint = "?setEnabled@QWidget@@QEAAX_N@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void SetEnabled(IntPtr widget, [MarshalAs(UnmanagedType.I1)] bool on);
        [DllImport(Widgets, EntryPoint = "?setVisible@QWidget@@UEAAX_N@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void SetVisible(IntPtr widget, [MarshalAs(UnmanagedType.I1)] bool on);
        [DllImport(Widgets, EntryPoint = "?result@QDialog@@QEBAHXZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int Result(IntPtr dialog);
        [DllImport(Widgets, EntryPoint = "?setResult@QDialog@@QEAAXH@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void SetResult(IntPtr dialog, int result);
        [DllImport(Widgets, EntryPoint = "?hide@QWidget@@QEAAXXZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void Hide(IntPtr widget);

        // Input and progress observation
        [DllImport(Widgets, EntryPoint = "?activeModalWidget@QApplication@@SAPEAVQWidget@@XZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr ActiveModal();
        [DllImport(Widgets, EntryPoint = "?activePopupWidget@QApplication@@SAPEAVQWidget@@XZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr ActivePopup();
        [DllImport(Widgets, EntryPoint = "?focusWidget@QApplication@@SAPEAVQWidget@@XZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr FocusWidget();
        [DllImport(Widgets, EntryPoint = "?mouseGrabber@QWidget@@SAPEAV1@XZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr MouseGrabber();
        [DllImport(Widgets, EntryPoint = "?isModified@QLineEdit@@QEBA_NXZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.I1)] internal static extern bool LineModified(IntPtr line);
        [DllImport(Widgets, EntryPoint = "?windowTitle@QWidget@@QEBA?AVQString@@XZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr WindowTitle(IntPtr widget, out IntPtr text);
        [DllImport(Widgets, EntryPoint = "?setAttribute@QWidget@@QEAAXW4WidgetAttribute@Qt@@_N@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void SetAttribute(IntPtr widget, int attribute, [MarshalAs(UnmanagedType.I1)] bool on);
        [DllImport(Widgets, EntryPoint = "?testAttribute@QWidget@@QEBA_NW4WidgetAttribute@Qt@@@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.I1)] internal static extern bool TestAttribute(IntPtr widget, int attribute);
        [DllImport(Core, EntryPoint = "?type@QEvent@@QEBA?AW4Type@1@XZ", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int EventType(IntPtr evt);
        [DllImport(Core, EntryPoint = "?registerCallback@QInternal@@SA_NW4Callback@1@P6A_NPEAPEAX@Z@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.I1)] internal static extern bool RegisterCallback(int type, Notify callback);
        [DllImport(Core, EntryPoint = "?unregisterCallback@QInternal@@SA_NW4Callback@1@P6A_NPEAPEAX@Z@Z", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.I1)] internal static extern bool UnregisterCallback(int type, Notify callback);
    }
}
