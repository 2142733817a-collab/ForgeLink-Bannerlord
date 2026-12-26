using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace ForgeLink.Editor
{
    internal interface INativeAiModel
    {
        string Status { get; }
        string Scene { get; }
        string Conversation { get; }
        string[] ConversationMessages { get; }
        string[] ChatTitles { get; }
        int SelectedChat { get; set; }
        string ChatRemark { get; set; }
        string Message { get; set; }
        string ImagePath { get; set; }
        string BoxMin { get; set; }
        string BoxMax { get; set; }
        string[] Providers { get; }
        int SelectedProvider { get; set; }
        string ApiBaseUrl { get; set; }
        string ApiKey { get; set; }
        string ApiModel { get; set; }
        bool IsConnected { get; }
        bool IsRecording { get; }
        bool IsTaskRunning { get; }
        string RecordButtonText { get; }
        string ActionButtonText { get; }
        string[] Models { get; }
        int SelectedModel { get; set; }
        string[] Efforts { get; }
        int SelectedEffort { get; set; }
        string[] Speeds { get; }
        int SelectedSpeed { get; set; }
        void Connect();
        void NewChat();
        void SaveChatRemark();
        void Disconnect();
        void SelectImage();
        void PasteImage();
        void AttachImage(string path);
        void PickBox();
        void SelectBox();
        void ClearBox();
        void SetBox();
        void Pause();
        void Resume();
        void ToggleRecording();
        void SummarizeRecording();
        void Send();
        void ActivateAction();
    }

    // The dock belongs to the editor's Qt main window and is touched only on
    // its GUI thread. Re-find widgets each tick; don't retain native pointers.
    internal static class NativeAiDock
    {
        private const string Prefix = "ForgeLink.NativeAi.";
        private const int ObjectBytes = 4096;
        private static string lastStatus, lastScene, lastMessage, lastImage, lastMin, lastMax, lastProviders, lastModels, lastEfforts, lastSpeeds, lastApiUrl, lastApiKey, lastApiModel, lastChats, lastRemark, lastAction;
        private static string[] lastConversationMessages;
        private static int lastConversationWidth;
        private static bool followConversation, pasteChordHeld;
        private static long lastSpinnerFrame = -1;
        internal static string SpinnerSpriteOverride { get; set; }
        public static bool IsActive { get; private set; }

        [DllImport("ucrtbase.dll", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr malloc(UIntPtr size);
        [DllImport("ucrtbase.dll", CallingConvention = CallingConvention.Cdecl)] private static extern void free(IntPtr value);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();
        [DllImport("Qt5Widgets.dll", EntryPoint = "?focusWidget@QApplication@@SAPEAVQWidget@@XZ", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr FocusWidget();
        [DllImport("Qt5Widgets.dll", EntryPoint = "??0QDockWidget@@QEAA@PEAVQWidget@@V?$QFlags@W4WindowType@Qt@@@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr DockCtor(IntPtr self, IntPtr parent, int flags);
        [DllImport("Qt5Widgets.dll", EntryPoint = "??0QWidget@@QEAA@PEAV0@V?$QFlags@W4WindowType@Qt@@@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr WidgetCtor(IntPtr self, IntPtr parent, int flags);
        [DllImport("Qt5Widgets.dll", EntryPoint = "??0QVBoxLayout@@QEAA@PEAVQWidget@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr VBoxCtor(IntPtr self, IntPtr parent);
        [DllImport("Qt5Widgets.dll", EntryPoint = "??0QHBoxLayout@@QEAA@XZ", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr HBoxCtor(IntPtr self);
        [DllImport("Qt5Widgets.dll", EntryPoint = "??0QLabel@@QEAA@PEAVQWidget@@V?$QFlags@W4WindowType@Qt@@@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr LabelCtor(IntPtr self, IntPtr parent, int flags);
        [DllImport("Qt5Widgets.dll", EntryPoint = "??0QLineEdit@@QEAA@PEAVQWidget@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr LineCtor(IntPtr self, IntPtr parent);
        [DllImport("Qt5Widgets.dll", EntryPoint = "??0QPlainTextEdit@@QEAA@PEAVQWidget@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr MessageCtor(IntPtr self, IntPtr parent);
        [DllImport("Qt5Widgets.dll", EntryPoint = "??0QPushButton@@QEAA@PEAVQWidget@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr ButtonCtor(IntPtr self, IntPtr parent);
        [DllImport("Qt5Widgets.dll", EntryPoint = "??0QScrollArea@@QEAA@PEAVQWidget@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr ScrollAreaCtor(IntPtr self, IntPtr parent);
        [DllImport("Qt5Widgets.dll", EntryPoint = "??0QComboBox@@QEAA@PEAVQWidget@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr ComboCtor(IntPtr self, IntPtr parent);
        [DllImport("Qt5Widgets.dll", EntryPoint = "??0QTabBar@@QEAA@PEAVQWidget@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr TabCtor(IntPtr self, IntPtr parent);
        [DllImport("Qt5Widgets.dll", EntryPoint = "??0QGraphicsOpacityEffect@@QEAA@PEAVQObject@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr OpacityCtor(IntPtr self, IntPtr parent);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setOpacity@QGraphicsOpacityEffect@@QEAAXN@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void SetOpacity(IntPtr effect, double opacity);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setGraphicsEffect@QWidget@@QEAAXPEAVQGraphicsEffect@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void SetGraphicsEffect(IntPtr widget, IntPtr effect);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setPixmap@QLabel@@QEAAXAEBVQPixmap@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void SetPixmap(IntPtr widget, IntPtr pixmap);
        [DllImport("Qt5Gui.dll", EntryPoint = "??0QPixmap@@QEAA@AEBVQString@@PEBDV?$QFlags@W4ImageConversionFlag@Qt@@@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr PixmapCtor(IntPtr self, ref IntPtr fileName, IntPtr format, int flags);
        [DllImport("Qt5Gui.dll", EntryPoint = "?scaled@QPixmap@@QEBA?AV1@HHW4AspectRatioMode@Qt@@W4TransformationMode@3@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr PixmapScaled(IntPtr self, IntPtr result, int width, int height, int aspect, int mode);
        [DllImport("Qt5Gui.dll", EntryPoint = "?isNull@QPixmap@@QEBA_NXZ", CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool PixmapIsNull(IntPtr pixmap);
        [DllImport("Qt5Gui.dll", EntryPoint = "??1QPixmap@@UEAA@XZ", CallingConvention = CallingConvention.Cdecl)] private static extern void PixmapDtor(IntPtr pixmap);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?move@QWidget@@QEAAXHH@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void Move(IntPtr widget, int x, int y);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?addTab@QTabBar@@QEAAHAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern int TabAdd(IntPtr tab, ref IntPtr text);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?removeTab@QTabBar@@QEAAXH@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void TabRemove(IntPtr tab, int index);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?count@QTabBar@@QEBAHXZ", CallingConvention = CallingConvention.Cdecl)] private static extern int TabCount(IntPtr tab);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?currentIndex@QTabBar@@QEBAHXZ", CallingConvention = CallingConvention.Cdecl)] private static extern int TabCurrent(IntPtr tab);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setCurrentIndex@QTabBar@@QEAAXH@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void TabSelect(IntPtr tab, int index);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setExpanding@QTabBar@@QEAAX_N@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void TabExpanding(IntPtr tab, [MarshalAs(UnmanagedType.I1)] bool value);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setUsesScrollButtons@QTabBar@@QEAAX_N@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void TabScroll(IntPtr tab, [MarshalAs(UnmanagedType.I1)] bool value);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setTitleBarWidget@QDockWidget@@QEAAXPEAVQWidget@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void DockTitleWidget(IntPtr dock, IntPtr widget);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setFixedHeight@QWidget@@QEAAXH@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void FixedHeight(IntPtr widget, int height);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setWidget@QDockWidget@@QEAAXPEAVQWidget@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void DockSetWidget(IntPtr dock, IntPtr widget);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setLayout@QWidget@@QEAAXPEAVQLayout@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void WidgetSetLayout(IntPtr widget, IntPtr layout);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?addDockWidget@QMainWindow@@QEAAXW4DockWidgetArea@Qt@@PEAVQDockWidget@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void AddDock(IntPtr window, int area, IntPtr dock);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?tabifyDockWidget@QMainWindow@@QEAAXPEAVQDockWidget@@0@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void TabifyDock(IntPtr window, IntPtr first, IntPtr second);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?dockWidgetArea@QMainWindow@@QEBA?AW4DockWidgetArea@Qt@@PEAVQDockWidget@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern int DockArea(IntPtr window, IntPtr dock);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?addWidget@QBoxLayout@@QEAAXPEAVQWidget@@HV?$QFlags@W4AlignmentFlag@Qt@@@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void AddWidget(IntPtr layout, IntPtr widget, int stretch, int alignment);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?addLayout@QBoxLayout@@QEAAXPEAVQLayout@@H@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void AddLayout(IntPtr layout, IntPtr child, int stretch);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?addStretch@QBoxLayout@@QEAAXH@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void AddStretch(IntPtr layout, int stretch);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?insertWidget@QBoxLayout@@QEAAXHPEAVQWidget@@HV?$QFlags@W4AlignmentFlag@Qt@@@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void InsertWidget(IntPtr layout, int index, IntPtr widget, int stretch, int alignment);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?removeWidget@QLayout@@QEAAXPEAVQWidget@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void RemoveWidget(IntPtr layout, IntPtr widget);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setContentsMargins@QLayout@@QEAAXHHHH@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void Margins(IntPtr layout, int left, int top, int right, int bottom);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setSpacing@QBoxLayout@@QEAAXH@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void Spacing(IntPtr layout, int spacing);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setWindowTitle@QWidget@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void SetTitle(IntPtr widget, ref IntPtr text);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setText@QLabel@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void LabelText(IntPtr widget, ref IntPtr text);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setWordWrap@QLabel@@QEAAX_N@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void WordWrap(IntPtr widget, [MarshalAs(UnmanagedType.I1)] bool value);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setAlignment@QLabel@@QEAAXV?$QFlags@W4AlignmentFlag@Qt@@@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void LabelAlignment(IntPtr widget, int alignment);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setTextFormat@QLabel@@QEAAXW4TextFormat@Qt@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void TextFormat(IntPtr widget, int format);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setTextInteractionFlags@QLabel@@QEAAXV?$QFlags@W4TextInteractionFlag@Qt@@@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void TextInteraction(IntPtr widget, int flags);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setStyleSheet@QWidget@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void StyleSheet(IntPtr widget, ref IntPtr text);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setToolTip@QWidget@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void ToolTip(IntPtr widget, ref IntPtr text);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setText@QLineEdit@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void LineText(IntPtr widget, ref IntPtr text);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?text@QLineEdit@@QEBA?AVQString@@XZ", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr GetLineText(IntPtr widget, out IntPtr text);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setPlaceholderText@QLineEdit@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void Placeholder(IntPtr widget, ref IntPtr text);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setPlainText@QPlainTextEdit@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void MessageText(IntPtr widget, ref IntPtr text);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?toPlainText@QPlainTextEdit@@QEBA?AVQString@@XZ", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr GetPlainText(IntPtr widget, out IntPtr text);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setPlaceholderText@QPlainTextEdit@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void MessagePlaceholder(IntPtr widget, ref IntPtr text);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setEchoMode@QLineEdit@@QEAAXW4EchoMode@1@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void SetEchoMode(IntPtr widget, int mode);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setText@QAbstractButton@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void ButtonText(IntPtr widget, ref IntPtr text);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setCheckable@QAbstractButton@@QEAAX_N@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void SetCheckable(IntPtr button, [MarshalAs(UnmanagedType.I1)] bool value);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?isChecked@QAbstractButton@@QEBA_NXZ", CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool Checked(IntPtr button);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setChecked@QAbstractButton@@QEAAX_N@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void SetChecked(IntPtr button, [MarshalAs(UnmanagedType.I1)] bool value);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setWidget@QScrollArea@@QEAAXPEAVQWidget@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void ScrollSetWidget(IntPtr scroll, IntPtr widget);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?widget@QScrollArea@@QEBAPEAVQWidget@@XZ", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr ScrollWidget(IntPtr scroll);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?viewport@QAbstractScrollArea@@QEBAPEAVQWidget@@XZ", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr Viewport(IntPtr scroll);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setWidgetResizable@QScrollArea@@QEAAX_N@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void ScrollResizable(IntPtr scroll, [MarshalAs(UnmanagedType.I1)] bool value);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setHorizontalScrollBarPolicy@QAbstractScrollArea@@QEAAXW4ScrollBarPolicy@Qt@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void HorizontalScrollPolicy(IntPtr scroll, int policy);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?verticalScrollBar@QAbstractScrollArea@@QEBAPEAVQScrollBar@@XZ", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr VerticalScrollBar(IntPtr widget);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?maximum@QAbstractSlider@@QEBAHXZ", CallingConvention = CallingConvention.Cdecl)] private static extern int ScrollMaximum(IntPtr slider);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?value@QAbstractSlider@@QEBAHXZ", CallingConvention = CallingConvention.Cdecl)] private static extern int ScrollValue(IntPtr slider);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setValue@QAbstractSlider@@QEAAXH@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void SetScrollValue(IntPtr slider, int value);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?addItem@QComboBox@@QEAAXAEBVQString@@AEBVQVariant@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void AddItem(IntPtr combo, ref IntPtr text, IntPtr variant);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?clear@QComboBox@@QEAAXXZ", CallingConvention = CallingConvention.Cdecl)] private static extern void ClearCombo(IntPtr combo);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?currentIndex@QComboBox@@QEBAHXZ", CallingConvention = CallingConvention.Cdecl)] private static extern int CurrentIndex(IntPtr combo);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setCurrentIndex@QComboBox@@QEAAXH@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void SetCurrentIndex(IntPtr combo, int index);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setMinimumWidth@QWidget@@QEAAXH@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void MinimumWidth(IntPtr widget, int width);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setMaximumWidth@QWidget@@QEAAXH@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void MaximumWidth(IntPtr widget, int width);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?geometry@QWidget@@QEBAAEBVQRect@@XZ", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr Geometry(IntPtr widget);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setEnabled@QWidget@@QEAAX_N@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void SetEnabled(IntPtr widget, [MarshalAs(UnmanagedType.I1)] bool value);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setAcceptDrops@QWidget@@QEAAX_N@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void AcceptDrops(IntPtr widget, [MarshalAs(UnmanagedType.I1)] bool value);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?show@QWidget@@QEAAXXZ", CallingConvention = CallingConvention.Cdecl)] private static extern void Show(IntPtr widget);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?hide@QWidget@@QEAAXXZ", CallingConvention = CallingConvention.Cdecl)] private static extern void Hide(IntPtr widget);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?isHidden@QWidget@@QEBA_NXZ", CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool Hidden(IntPtr widget);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?raise@QWidget@@QEAAXXZ", CallingConvention = CallingConvention.Cdecl)] private static extern void Raise(IntPtr widget);
        [DllImport("Qt5Core.dll", EntryPoint = "?children@QObject@@QEBAAEBV?$QList@PEAVQObject@@@@XZ", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr Children(IntPtr obj);
        [DllImport("Qt5Core.dll", EntryPoint = "?inherits@QObject@@QEBA_NPEBD@Z", CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool Inherits(IntPtr obj, [MarshalAs(UnmanagedType.LPStr)] string type);
        [DllImport("Qt5Core.dll", EntryPoint = "?objectName@QObject@@QEBA?AVQString@@XZ", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr ObjectName(IntPtr obj, out IntPtr result);
        [DllImport("Qt5Core.dll", EntryPoint = "?setObjectName@QObject@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void SetObjectName(IntPtr obj, ref IntPtr name);
        [DllImport("Qt5Core.dll", EntryPoint = "?deleteLater@QObject@@QEAAXXZ", CallingConvention = CallingConvention.Cdecl)] private static extern void DeleteLater(IntPtr obj);
        [DllImport("Qt5Core.dll", EntryPoint = "?fromUtf16@QString@@SA?AV1@PEBGH@Z", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)] private static extern IntPtr FromUtf16(out IntPtr result, [MarshalAs(UnmanagedType.LPWStr)] string text, int length);
        [DllImport("Qt5Core.dll", EntryPoint = "??1QString@@QEAA@XZ", CallingConvention = CallingConvention.Cdecl)] private static extern void DestroyString(ref IntPtr value);
        [DllImport("Qt5Core.dll", EntryPoint = "??0QVariant@@QEAA@XZ", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr VariantCtor(IntPtr value);
        [DllImport("Qt5Core.dll", EntryPoint = "??1QVariant@@QEAA@XZ", CallingConvention = CallingConvention.Cdecl)] private static extern void DestroyVariant(IntPtr value);

        private delegate void SetString(IntPtr widget, ref IntPtr text);
        private static void Set(IntPtr widget, string value, SetString setter)
        {
            value = value ?? ""; IntPtr text = IntPtr.Zero;
            try { FromUtf16(out text, value, value.Length); setter(widget, ref text); }
            finally { if (text != IntPtr.Zero) DestroyString(ref text); }
        }
        private static IntPtr Allocate(Func<IntPtr, IntPtr> ctor)
        {
            IntPtr memory = malloc((UIntPtr)ObjectBytes);
            if (memory == IntPtr.Zero) throw new OutOfMemoryException();
            try { IntPtr value = ctor(memory); if (value == IntPtr.Zero) throw new InvalidOperationException("无法创建 AI 面板控件。"); return value; }
            catch { free(memory); throw; }
        }
        private static IntPtr Label(IntPtr parent, IntPtr layout, string name, string value)
        {
            var widget = Allocate(p => LabelCtor(p, parent, 0)); Set(widget, Prefix + name, SetObjectName); Set(widget, QtCaption.Wrap(widget, UiLanguage.T(value), 232), LabelText);
            WordWrap(widget, true); AddWidget(layout, widget, 0, 0); return widget;
        }
        private static IntPtr Line(IntPtr parent, IntPtr layout, string name, string value, string hint)
        {
            var widget = Allocate(p => LineCtor(p, parent)); Set(widget, Prefix + name, SetObjectName); Set(widget, value, LineText);
            var full = UiLanguage.T(hint);
            Set(widget, QtCaption.Fit(widget, full, name == "remark" ? 130 : 235), Placeholder);
            Set(widget, full, ToolTip); AddWidget(layout, widget, 0, 0); return widget;
        }
        private static IntPtr MessageInput(IntPtr parent, IntPtr layout, string value)
        {
            var widget = Allocate(p => MessageCtor(p, parent)); Set(widget, Prefix + "message", SetObjectName); Set(widget, value, MessageText);
            Set(widget, UiLanguage.T("输入消息，拖入或粘贴图片"), MessagePlaceholder); AddWidget(layout, widget, 1, 0); return widget;
        }
        private static IntPtr Button(IntPtr parent, IntPtr layout, string name, string value)
        {
            var widget = Allocate(p => ButtonCtor(p, parent)); Set(widget, Prefix + name, SetObjectName); var full = UiLanguage.T(value);
            var caption = QtCaption.Fit(widget, UiLanguage.Compact(value), name == "save_remark" ? 88 : 70);
            Set(widget, caption, ButtonText);
            if (name == "select_box") Set(widget, UiLanguage.T("选择区域，按 Y 缩放"), ToolTip);
            else if (caption != full) Set(widget, full, ToolTip);
            SetCheckable(widget, true); AddWidget(layout, widget, 0, 0);
            return widget;
        }
        private static string ActionGlyph(string action) => action == "暂停" ? "■" : "↑";
        private static string ActionHint(string action) => action == "暂停" ? "暂停当前任务" : "发送消息";
        private static IntPtr Row(IntPtr layout)
        { var row = Allocate(HBoxCtor); AddLayout(layout, row, 0); return row; }

        public static void Open(IntPtr window, INativeAiModel model)
        {
            if (window == IntPtr.Zero || model == null) return;
            var dock = FindChild(window, "dock", "QDockWidget");
            if (dock != IntPtr.Zero) { Show(dock); Raise(dock); IsActive = true; return; }
            var anchor = FindRightDock(window);
            if (anchor == IntPtr.Zero) throw new InvalidOperationException("无法找到编辑器右侧场景或属性标签，AI 面板未打开。");
            dock = Allocate(p => DockCtor(p, window, 0));
            try
            {
                Set(dock, Prefix + "dock", SetObjectName); Set(dock, UiLanguage.T("AI 助手"), SetTitle); MinimumWidth(dock, 300);
                QtCaption.UseUiFont(dock);
                var titleBar = Allocate(p => WidgetCtor(p, dock, 0)); FixedHeight(titleBar, 0); DockTitleWidget(dock, titleBar);
                var panel = Allocate(p => WidgetCtor(p, dock, 0)); Set(panel, Prefix + "panel", SetObjectName);
                var layout = Allocate(p => VBoxCtor(p, panel));
                var chatRow = Row(layout);
                var chats = Allocate(p => TabCtor(p, panel)); Set(chats, Prefix + "chats", SetObjectName);
                TabExpanding(chats, false); TabScroll(chats, true); AddWidget(chatRow, chats, 1, 0);
                Button(panel, chatRow, "new_chat", "+");
                Label(panel, layout, "heading", "AI 助手");
                var remarkRow = Row(layout); Line(panel, remarkRow, "remark", model.ChatRemark, "对话备注");
                Button(panel, remarkRow, "save_remark", "保存备注");
                Label(panel, layout, "scene", model.Scene); Label(panel, layout, "status", model.Status);
                var connectRow = Row(layout);
                var provider = Allocate(p => ComboCtor(p, panel)); Set(provider, Prefix + "provider", SetObjectName); AddWidget(connectRow, provider, 1, 0);
                Button(panel, connectRow, "connect", "连接"); Button(panel, connectRow, "disconnect", "断开");
                var apiUrl = Line(panel, layout, "api_url", model.ApiBaseUrl, "API 基础地址，例如 https://服务地址/v1");
                var apiKey = Line(panel, layout, "api_key", model.ApiKey, "API 密钥（加密保存在本机）"); SetEchoMode(apiKey, 2);
                var apiModel = Line(panel, layout, "api_model", model.ApiModel, "模型 ID（可选，用于无法列出模型的服务）");
                var combo = Allocate(p => ComboCtor(p, panel)); Set(combo, Prefix + "model", SetObjectName); AddWidget(layout, combo, 0, 0);
                var options = Row(layout);
                var effort = Allocate(p => ComboCtor(p, panel)); Set(effort, Prefix + "effort", SetObjectName); AddWidget(options, effort, 1, 0);
                var speed = Allocate(p => ComboCtor(p, panel)); Set(speed, Prefix + "speed", SetObjectName); AddWidget(options, speed, 1, 0);
                var boxRow = Row(layout);
                Button(panel, boxRow, "pick_box", "生成 Box"); Button(panel, boxRow, "select_box", "选择 Box（Y 缩放）"); Button(panel, boxRow, "clear_box", "清除 Box");
                var conversation = Allocate(p => ScrollAreaCtor(p, panel)); Set(conversation, Prefix + "conversation", SetObjectName);
                var content = Allocate(p => WidgetCtor(p, conversation, 0)); Set(content, Prefix + "conversation_content", SetObjectName);
                var contentLayout = Allocate(p => VBoxCtor(p, content)); Set(contentLayout, Prefix + "conversation_layout", SetObjectName);
                Margins(contentLayout, 6, 6, 6, 6); Spacing(contentLayout, 8); AddStretch(contentLayout, 1);
                ScrollResizable(conversation, true); HorizontalScrollPolicy(conversation, 1); ScrollSetWidget(conversation, content);
                AddWidget(layout, conversation, 1, 0);
                CreateSpinner(panel, layout);
                var imageRow = Row(layout);
                var imageLabel = Label(panel, imageRow, "attachment", ""); Hide(imageLabel);
                var removeImage = Button(panel, imageRow, "remove_image", "×"); Hide(removeImage);
                var messageRow = Row(layout); var messageInput = MessageInput(panel, messageRow, model.Message);
                FixedHeight(messageInput, 42); AcceptDrops(messageInput, true); AcceptDrops(Viewport(messageInput), true);
                var send = Button(panel, messageRow, "send", ActionGlyph(model.ActionButtonText));
                Set(send, "QPushButton { background-color: #e4e4e4; color: #202020; border: none; border-radius: 20px; min-width: 40px; max-width: 40px; min-height: 40px; max-height: 40px; font-size: 20px; font-weight: bold; } QPushButton:pressed, QPushButton:checked { background-color: #bdbdbd; }", StyleSheet);
                Set(send, UiLanguage.T(ActionHint(model.ActionButtonText)), ToolTip);
                DockSetWidget(dock, panel); AddDock(window, 2, dock);
                // Join the existing Scene/Inspector tab group so the AI chat
                // uses the full right-hand pane instead of splitting it.
                TabifyDock(window, anchor, dock); Show(dock); Raise(dock);
                lastScene = model.Scene; lastStatus = model.Status; lastConversationMessages = null; lastConversationWidth = 0; followConversation = false;
                lastMessage = model.Message ?? ""; lastImage = null; lastMin = model.BoxMin ?? ""; lastMax = model.BoxMax ?? "";
                lastProviders = lastModels = lastEfforts = lastSpeeds = lastChats = null;
                lastRemark = model.ChatRemark ?? "";
                lastAction = model.ActionButtonText;
                UpdateConversation(conversation, model.ConversationMessages);
                UpdateAttachment(panel, model.ImagePath);
                UpdateSpinner(panel, model.IsTaskRunning);
                UpdateTabs(chats, model.ChatTitles, model.SelectedChat);
                lastApiUrl = model.ApiBaseUrl ?? ""; lastApiKey = model.ApiKey ?? ""; lastApiModel = model.ApiModel ?? "";
                UpdateChoices(provider, model.Providers, model.SelectedProvider, ref lastProviders);
                UpdateChoices(combo, model.Models, model.SelectedModel, ref lastModels);
                UpdateChoices(effort, model.Efforts, model.SelectedEffort, ref lastEfforts);
                UpdateChoices(speed, model.Speeds, model.SelectedSpeed, ref lastSpeeds);
                ShowApiFields(model.SelectedProvider == 1, apiUrl, apiKey, apiModel);
                ShowChoices(effort, model.Efforts); ShowChoices(speed, model.Speeds); IsActive = true;
            }
            catch { Set(dock, "", SetObjectName); Hide(dock); DeleteLater(dock); IsActive = false; throw; }
        }

        public static void Tick(IntPtr window, INativeAiModel model)
        {
            if (window == IntPtr.Zero || model == null) return;
            var dock = FindChild(window, "dock", "QDockWidget");
            if (dock == IntPtr.Zero || Hidden(dock)) { pasteChordHeld = false; IsActive = false; return; }
            var panel = Required(dock, "panel", "QWidget");
            var conversation = Required(panel, "conversation", "QScrollArea");
            if (followConversation)
            {
                var scroll = VerticalScrollBar(conversation);
                if (scroll != IntPtr.Zero) SetScrollValue(scroll, ScrollMaximum(scroll));
                followConversation = false;
            }
            string oldMessage = lastMessage ?? "";
            bool readingUserInput = string.Equals(model.Message ?? "", oldMessage, StringComparison.Ordinal);
            string message = SyncMessage(panel, model.Message, ref lastMessage);
            if (readingUserInput && AiDroppedImage.TryExtract(oldMessage, message, out string remaining, out string droppedPath))
            {
                message = remaining; lastMessage = remaining;
                Set(Required(panel, "message", "QPlainTextEdit"), remaining, MessageText);
                model.AttachImage(droppedPath);
            }
            model.Message = message;
            var input = Required(panel, "message", "QPlainTextEdit");
            IntPtr foreground = GetForegroundWindow(); uint process = 0;
            if (foreground != IntPtr.Zero) GetWindowThreadProcessId(foreground, out process);
            IntPtr focus = process == GetCurrentProcessId() ? FocusWidget() : IntPtr.Zero;
            bool focused = focus == input || focus == Viewport(input);
            ProcessPasteShortcut(model, focused, (GetAsyncKeyState(0x11) & 0x8000) != 0, (GetAsyncKeyState(0x56) & 0x8001) != 0);
            // Save the old tab's in-progress fields before changing the model.
            model.ChatRemark = SyncLine(panel, "remark", model.ChatRemark, ref lastRemark);
            model.ApiBaseUrl = SyncLine(panel, "api_url", model.ApiBaseUrl, ref lastApiUrl);
            model.ApiKey = SyncLine(panel, "api_key", model.ApiKey, ref lastApiKey);
            model.ApiModel = SyncLine(panel, "api_model", model.ApiModel, ref lastApiModel);
            var chats = Required(panel, "chats", "QTabBar");
            UpdateTabs(chats, model.ChatTitles, model.SelectedChat);
            int previousChat = model.SelectedChat, chatIndex = TabCurrent(chats);
            if (chatIndex >= 0 && chatIndex < model.ChatTitles.Length) model.SelectedChat = chatIndex;
            if (TabCurrent(chats) != model.SelectedChat) TabSelect(chats, model.SelectedChat);
            if (previousChat != model.SelectedChat)
            {
                lastProviders = lastModels = lastEfforts = lastSpeeds = null;
                LoadChatFields(panel, model);
            }
            model.ChatRemark = SyncLine(panel, "remark", model.ChatRemark, ref lastRemark);
            var provider = Required(panel, "provider", "QComboBox");
            UpdateChoices(provider, model.Providers, model.SelectedProvider, ref lastProviders);
            int providerIndex = CurrentIndex(provider);
            if (providerIndex >= 0 && providerIndex < (model.Providers?.Length ?? 0)) model.SelectedProvider = providerIndex;
            if (CurrentIndex(provider) != model.SelectedProvider) SetCurrentIndex(provider, model.SelectedProvider);
            var apiUrl = Required(panel, "api_url", "QLineEdit");
            var apiKey = Required(panel, "api_key", "QLineEdit");
            var apiModel = Required(panel, "api_model", "QLineEdit");
            ShowApiFields(model.SelectedProvider == 1, apiUrl, apiKey, apiModel);
            SetEnabled(apiUrl, !model.IsConnected); SetEnabled(apiKey, !model.IsConnected); SetEnabled(apiModel, !model.IsConnected);
            model.ApiBaseUrl = SyncLine(panel, "api_url", model.ApiBaseUrl, ref lastApiUrl);
            model.ApiKey = SyncLine(panel, "api_key", model.ApiKey, ref lastApiKey);
            model.ApiModel = SyncLine(panel, "api_model", model.ApiModel, ref lastApiModel);
            var combo = Required(panel, "model", "QComboBox");
            UpdateChoices(combo, model.Models, model.SelectedModel, ref lastModels);
            int index = CurrentIndex(combo); int previousModel = model.SelectedModel;
            if (index >= 0 && index < (model.Models?.Length ?? 0)) model.SelectedModel = index;
            bool modelChanged = previousModel != model.SelectedModel;
            var effort = Required(panel, "effort", "QComboBox");
            var speed = Required(panel, "speed", "QComboBox");
            if (modelChanged) lastEfforts = lastSpeeds = null;
            UpdateChoices(effort, model.Efforts, model.SelectedEffort, ref lastEfforts);
            UpdateChoices(speed, model.Speeds, model.SelectedSpeed, ref lastSpeeds);
            ShowChoices(effort, model.Efforts); ShowChoices(speed, model.Speeds);
            index = CurrentIndex(effort); if (index >= 0 && index < (model.Efforts?.Length ?? 0)) model.SelectedEffort = index;
            index = CurrentIndex(speed); if (index >= 0 && index < (model.Speeds?.Length ?? 0)) model.SelectedSpeed = index;
            Run(panel, "connect", model.Connect); Run(panel, "disconnect", model.Disconnect);
            previousChat = model.SelectedChat;
            Run(panel, "new_chat", model.NewChat);
            if (previousChat != model.SelectedChat)
            {
                lastProviders = lastModels = lastEfforts = lastSpeeds = null;
                LoadChatFields(panel, model);
            }
            Run(panel, "save_remark", model.SaveChatRemark);
            Run(panel, "pick_box", model.PickBox); Run(panel, "select_box", model.SelectBox); Run(panel, "clear_box", model.ClearBox);
            Run(panel, "remove_image", () => model.ImagePath = ""); Run(panel, "send", model.ActivateAction);
            if (model.ActionButtonText != lastAction)
            {
                var send = Required(panel, "send", "QPushButton");
                Set(send, ActionGlyph(model.ActionButtonText), ButtonText); Set(send, UiLanguage.T(ActionHint(model.ActionButtonText)), ToolTip);
                lastAction = model.ActionButtonText;
            }
            if (model.Message != lastMessage) { Set(Required(panel, "message", "QPlainTextEdit"), model.Message, MessageText); lastMessage = model.Message ?? ""; }
            UpdateAttachment(panel, model.ImagePath);
            UpdateSpinner(panel, model.IsTaskRunning);
            if (model.Scene != lastScene)
            {
                var scene = Required(panel, "scene", "QLabel");
                Set(scene, QtCaption.Wrap(scene, UiLanguage.T(model.Scene), 232), LabelText);
                lastScene = model.Scene;
            }
            if (model.Status != lastStatus)
            {
                var status = Required(panel, "status", "QLabel");
                Set(status, QtCaption.Wrap(status, UiLanguage.T(model.Status), 232), LabelText);
                lastStatus = model.Status;
            }
            UpdateConversation(conversation, model.ConversationMessages);
            IsActive = true;
        }

        public static void Close(IntPtr window)
        {
            var dock = window == IntPtr.Zero ? IntPtr.Zero : FindChild(window, "dock", "QDockWidget");
            if (dock != IntPtr.Zero) { Set(dock, "", SetObjectName); Hide(dock); DeleteLater(dock); }
            lastStatus = lastScene = lastMessage = lastImage = lastMin = lastMax = lastProviders = lastModels = lastEfforts = lastSpeeds = lastApiUrl = lastApiKey = lastApiModel = lastChats = lastRemark = lastAction = null;
            lastConversationMessages = null; lastConversationWidth = 0; followConversation = false; pasteChordHeld = false; lastSpinnerFrame = -1; IsActive = false;
        }

        private static void CreateSpinner(IntPtr panel, IntPtr layout)
        {
            var spinner = Allocate(p => WidgetCtor(p, panel, 0)); Set(spinner, Prefix + "spinner", SetObjectName);
            MinimumWidth(spinner, 30); MaximumWidth(spinner, 30); FixedHeight(spinner, 30);
            AddWidget(layout, spinner, 0, 4); Hide(spinner);
            string sprite = SpinnerSpriteOverride ?? Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "Modules", "Native", "LauncherGUI", "SpriteParts", "ui_launcher", "MapMenuUnread@2x.png"));
            IntPtr source = IntPtr.Zero, scaled = IntPtr.Zero, file = IntPtr.Zero;
            bool sourceReady = false, scaledReady = false;
            try
            {
                if (File.Exists(sprite))
                {
                    source = malloc((UIntPtr)ObjectBytes); scaled = malloc((UIntPtr)ObjectBytes);
                    if (source == IntPtr.Zero || scaled == IntPtr.Zero) throw new OutOfMemoryException();
                    FromUtf16(out file, sprite, sprite.Length); PixmapCtor(source, ref file, IntPtr.Zero, 0); sourceReady = true;
                    if (!PixmapIsNull(source)) { PixmapScaled(source, scaled, 6, 6, 1, 1); scaledReady = true; }
                }
                for (int i = 0; i < 7; i++)
                {
                    int index = i;
                    var dot = Allocate(p => LabelCtor(p, spinner, 0)); Set(dot, Prefix + "spinner_dot_" + index, SetObjectName);
                    MinimumWidth(dot, 6); MaximumWidth(dot, 6); FixedHeight(dot, 6);
                    if (scaledReady) { Set(dot, "QLabel { background: transparent; border: none; }", StyleSheet); SetPixmap(dot, scaled); }
                    else Set(dot, "QLabel { background-color: #eee8da; border: none; border-radius: 3px; }", StyleSheet);
                    var opacity = Allocate(p => OpacityCtor(p, dot)); SetOpacity(opacity, 0.95 - index * 0.08); SetGraphicsEffect(dot, opacity);
                    Show(dot);
                }
            }
            finally
            {
                if (scaledReady) PixmapDtor(scaled); if (sourceReady) PixmapDtor(source);
                if (file != IntPtr.Zero) DestroyString(ref file);
                if (scaled != IntPtr.Zero) free(scaled); if (source != IntPtr.Zero) free(source);
            }
        }

        private static void UpdateSpinner(IntPtr panel, bool running)
        {
            var spinner = Required(panel, "spinner", "QWidget");
            if (!running) { if (!Hidden(spinner)) Hide(spinner); lastSpinnerFrame = -1; return; }
            if (Hidden(spinner)) Show(spinner);
            long frame = Stopwatch.GetTimestamp() / Math.Max(1, Stopwatch.Frequency / 24);
            if (frame == lastSpinnerFrame) return;
            lastSpinnerFrame = frame;
            double phase = (frame % 32) * Math.PI * 2 / 32;
            for (int i = 0; i < 7; i++)
            {
                double angle = phase + i * Math.PI * 2 / 7;
                Move(Required(spinner, "spinner_dot_" + i, "QLabel"), (int)Math.Round(12 + 9 * Math.Cos(angle)), (int)Math.Round(12 + 9 * Math.Sin(angle)));
            }
        }

        private static void ProcessPasteShortcut(INativeAiModel model, bool focused, bool control, bool v)
        {
            bool down = focused && control && v;
            if (down && !pasteChordHeld) model.PasteImage();
            pasteChordHeld = down;
        }

        private static void UpdateAttachment(IntPtr panel, string imagePath)
        {
            string path = imagePath ?? "";
            if (string.Equals(path, lastImage, StringComparison.Ordinal)) return;
            var label = Required(panel, "attachment", "QLabel"); var remove = Required(panel, "remove_image", "QPushButton");
            if (path.Length == 0) { Hide(label); Hide(remove); }
            else
            {
                string name; try { name = Path.GetFileName(path); } catch (Exception) { name = path; }
                Set(label, QtCaption.Fit(label, UiLanguage.T("图片：") + name, 156), LabelText); Set(label, name, ToolTip); Set(remove, UiLanguage.T("移除图片"), ToolTip); Show(label); Show(remove);
            }
            lastImage = path;
        }

        private static void UpdateConversation(IntPtr conversation, string[] incoming)
        {
            var values = incoming ?? Array.Empty<string>();
            var old = lastConversationMessages ?? Array.Empty<string>();
            var content = ScrollWidget(conversation);
            if (content == IntPtr.Zero) throw new InvalidOperationException("缺少对话内容区域。");
            IntPtr rect = Geometry(content);
            int width = rect == IntPtr.Zero ? 300 : Math.Max(100, Marshal.ReadInt32(rect, 8) - Marshal.ReadInt32(rect, 0) + 1);
            bool changed = old.Length != values.Length || width != lastConversationWidth;
            for (int i = 0; !changed && i < values.Length; i++) changed = old[i] != values[i];
            if (!changed) return;
            var layout = Required(content, "conversation_layout", "QVBoxLayout");
            var scroll = VerticalScrollBar(conversation);
            int previous = scroll == IntPtr.Zero ? 0 : ScrollValue(scroll);
            bool follow = scroll == IntPtr.Zero || ScrollMaximum(scroll) - previous <= 3;
            for (int i = old.Length - 1; i >= values.Length; i--) RemoveBubble(content, layout, i);
            for (int i = 0; i < values.Length; i++)
            {
                string value = values[i] ?? "";
                bool user = value.StartsWith("你：", StringComparison.Ordinal);
                bool replace = i < old.Length && user != (old[i] ?? "").StartsWith("你：", StringComparison.Ordinal);
                if (replace) RemoveBubble(content, layout, i);
                if (i >= old.Length || replace) AddBubble(content, layout, i, value, user, width);
                else
                {
                    var row = Required(content, "bubble_row_" + i, "QWidget");
                    var bubble = Required(row, "bubble_" + i, "QLabel");
                    string text = BubbleText(value, user);
                    if (old[i] != value) Set(bubble, text, LabelText);
                    FitBubble(bubble, text, width - 38);
                }
            }
            lastConversationMessages = (string[])values.Clone();
            lastConversationWidth = width;
            if (scroll != IntPtr.Zero) SetScrollValue(scroll, follow ? ScrollMaximum(scroll) : previous);
            followConversation = follow;
        }

        private static void AddBubble(IntPtr content, IntPtr layout, int index, string value, bool user, int width)
        {
            var row = Allocate(p => WidgetCtor(p, content, 0)); Set(row, Prefix + "bubble_row_" + index, SetObjectName);
            var rowLayout = Allocate(p => HBoxCtor(p)); Margins(rowLayout, 0, 0, 0, 0); Spacing(rowLayout, 4);
            // Install the layout on the row through the standard QWidget API.
            WidgetSetLayout(row, rowLayout);
            var bubble = Allocate(p => LabelCtor(p, row, 0)); Set(bubble, Prefix + "bubble_" + index, SetObjectName);
            string text = BubbleText(value, user);
            TextFormat(bubble, 0); TextInteraction(bubble, 3); WordWrap(bubble, true); LabelAlignment(bubble, user ? 0x82 : 0x81); FitBubble(bubble, text, width - 38);
            Set(bubble, "QLabel { background-color: #303030; color: #f0f0f0; border: 1px solid #555555; border-radius: 8px; padding: 7px 9px; }", StyleSheet);
            Set(bubble, text, LabelText);
            if (user) AddStretch(rowLayout, 1);
            var speaker = Allocate(p => LabelCtor(p, row, 0)); Set(speaker, Prefix + "speaker_" + index, SetObjectName);
            Set(speaker, user ? UiLanguage.T("你") : "AI", LabelText); Set(speaker, "QLabel { color: #d0d0d0; background: transparent; border: none; }", StyleSheet);
            if (!user) AddWidget(rowLayout, speaker, 0, 0);
            AddWidget(rowLayout, bubble, 0, 0);
            if (user) AddWidget(rowLayout, speaker, 0, 0);
            else AddStretch(rowLayout, 1);
            InsertWidget(layout, index, row, 0, 0);
        }

        private static string BubbleText(string value, bool user)
        {
            value = value ?? "";
            if (user) return value.Substring(2);
            return value.StartsWith("AI：", StringComparison.Ordinal) ? value.Substring(3) : value;
        }

        private static void FitBubble(IntPtr bubble, string value, int contentWidth)
        {
            int available = Math.Max(80, Math.Min(400, contentWidth - 24));
            int longest = QtCaption.Measure(bubble, width =>
            {
                int maximum = 0;
                foreach (var line in (value ?? "").Split('\n'))
                {
                    if (line.Length > 512) return available;
                    maximum = Math.Max(maximum, width(line));
                    if (maximum >= available) break;
                }
                return maximum;
            });
            int desired = Math.Min(available, Math.Max(90, longest + 24));
            MinimumWidth(bubble, desired); MaximumWidth(bubble, desired);
        }

        private static void RemoveBubble(IntPtr content, IntPtr layout, int index)
        {
            var row = Required(content, "bubble_row_" + index, "QWidget");
            Set(row, "", SetObjectName); RemoveWidget(layout, row); Hide(row); DeleteLater(row);
        }

        private static void UpdateTabs(IntPtr tabs, string[] choices, int selected)
        {
            string[] names = choices ?? Array.Empty<string>();
            string signature = string.Join("\u001f", names);
            if (signature == lastChats) return;
            for (int i = TabCount(tabs) - 1; i >= 0; i--) TabRemove(tabs, i);
            foreach (var name in names)
            {
                IntPtr text = IntPtr.Zero;
                try { string value = name ?? ""; FromUtf16(out text, value, value.Length); TabAdd(tabs, ref text); }
                finally { if (text != IntPtr.Zero) DestroyString(ref text); }
            }
            if (selected >= 0 && selected < names.Length) TabSelect(tabs, selected);
            lastChats = signature;
        }

        private static void UpdateChoices(IntPtr combo, string[] choices, int selected, ref string previous)
        {
            string[] names = choices ?? Array.Empty<string>();
            string signature = string.Join("\u001f", names);
            if (signature == previous) return;
            ClearCombo(combo);
            foreach (string name in names)
            {
                IntPtr text = IntPtr.Zero, variant = malloc((UIntPtr)64);
                if (variant == IntPtr.Zero) throw new OutOfMemoryException();
                bool initialized = false;
                try
                {
                    VariantCtor(variant);
                    initialized = true;
                    var option = UiLanguage.T(name ?? "");
                    FromUtf16(out text, option, option.Length);
                    AddItem(combo, ref text, variant);
                }
                finally { if (text != IntPtr.Zero) DestroyString(ref text); if (initialized) DestroyVariant(variant); free(variant); }
            }
            if (selected >= 0 && selected < names.Length) SetCurrentIndex(combo, selected);
            previous = signature;
        }
        private static void ShowChoices(IntPtr combo, string[] choices)
        {
            if (choices != null && choices.Length != 0) { if (Hidden(combo)) Show(combo); }
            else if (!Hidden(combo)) Hide(combo);
        }
        private static void ShowApiFields(bool enabled, params IntPtr[] fields)
        {
            foreach (var field in fields)
            {
                if (enabled) { if (Hidden(field)) Show(field); }
                else if (!Hidden(field)) Hide(field);
            }
        }
        private static string SyncLine(IntPtr panel, string name, string modelValue, ref string previous)
        {
            var line = Required(panel, name, "QLineEdit"); string value = GetText(line);
            if ((modelValue ?? "") != (previous ?? "")) { value = modelValue ?? ""; Set(line, value, LineText); }
            previous = value; return value;
        }
        private static string GetMessage(IntPtr widget)
        {
            IntPtr text; GetPlainText(widget, out text);
            try { return ReadText(text); } finally { if (text != IntPtr.Zero) DestroyString(ref text); }
        }
        private static string SyncMessage(IntPtr panel, string modelValue, ref string previous)
        {
            var widget = Required(panel, "message", "QPlainTextEdit"); string value = GetMessage(widget);
            if ((modelValue ?? "") != (previous ?? "")) { value = modelValue ?? ""; Set(widget, value, MessageText); }
            previous = value; return value;
        }
        private static void LoadChatFields(IntPtr panel, INativeAiModel model)
        {
            void Load(string name, string value, ref string previous)
            {
                previous = value ?? "";
                Set(Required(panel, name, "QLineEdit"), previous, LineText);
            }
            lastMessage = model.Message ?? ""; Set(Required(panel, "message", "QPlainTextEdit"), lastMessage, MessageText);
            lastImage = null;
            Load("remark", model.ChatRemark, ref lastRemark);
            Load("api_url", model.ApiBaseUrl, ref lastApiUrl);
            Load("api_key", model.ApiKey, ref lastApiKey);
            Load("api_model", model.ApiModel, ref lastApiModel);
        }
        private static void Run(IntPtr panel, string name, Action action)
        {
            var button = Required(panel, name, "QPushButton");
            if (Checked(button)) { SetChecked(button, false); action(); }
        }
        private static IntPtr Required(IntPtr parent, string name, string type)
        { var value = FindChild(parent, name, type); if (value == IntPtr.Zero) throw new InvalidOperationException("缺少 AI 面板控件：" + name); return value; }
        private static IntPtr FindChild(IntPtr parent, string name, string type)
        {
            IntPtr list = Children(parent); if (list == IntPtr.Zero) return IntPtr.Zero;
            foreach (var child in ReadList(Marshal.ReadIntPtr(list)))
            {
                if (child == IntPtr.Zero || !Inherits(child, type)) continue;
                IntPtr text; ObjectName(child, out text);
                try { if (ReadText(text) == Prefix + name) return child; }
                finally { if (text != IntPtr.Zero) DestroyString(ref text); }
            }
            return IntPtr.Zero;
        }
        private static IntPtr FindRightDock(IntPtr window)
        {
            string[] preferred = { "sceneDockWidget", "inspectorDockWidget", "prefabsDockWidget", "visibilityDockWidget" };
            IntPtr[] matches = new IntPtr[preferred.Length];
            IntPtr list = Children(window); if (list == IntPtr.Zero) return IntPtr.Zero;
            foreach (var child in ReadList(Marshal.ReadIntPtr(list)))
            {
                if (child == IntPtr.Zero || !Inherits(child, "QDockWidget") || DockArea(window, child) != 2) continue;
                IntPtr text; ObjectName(child, out text);
                try
                {
                    string name = ReadText(text);
                    for (int i = 0; i < preferred.Length; i++)
                        if (name == preferred[i])
                        {
                            if (matches[i] != IntPtr.Zero) throw new InvalidOperationException("发现重复的编辑器右侧标签。");
                            matches[i] = child;
                        }
                }
                finally { if (text != IntPtr.Zero) DestroyString(ref text); }
            }
            foreach (var match in matches) if (match != IntPtr.Zero) return match;
            return IntPtr.Zero;
        }
        private static IEnumerable<IntPtr> ReadList(IntPtr data)
        {
            if (data == IntPtr.Zero) yield break;
            int first = Marshal.ReadInt32(data, 8), end = Marshal.ReadInt32(data, 12);
            if (first < 0 || end < first || end - first > 4096) throw new InvalidOperationException("不支持的 Qt 控件列表。");
            for (int i = first; i < end; i++) yield return Marshal.ReadIntPtr(data, 16 + i * IntPtr.Size);
        }
        private static string GetText(IntPtr line)
        { IntPtr text; GetLineText(line, out text); try { return ReadText(text); } finally { if (text != IntPtr.Zero) DestroyString(ref text); } }
        private static string ReadText(IntPtr text)
        {
            if (text == IntPtr.Zero) return "";
            int length = Marshal.ReadInt32(text, 4);
            if (length < 0 || length > 4096) throw new InvalidOperationException("不支持的 Qt 字符串。");
            return Marshal.PtrToStringUni(new IntPtr(text.ToInt64() + Marshal.ReadInt64(text, 16)), length);
        }
    }
}
