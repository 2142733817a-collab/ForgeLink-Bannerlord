using System.Reflection;
using System.Runtime.InteropServices;
using ForgeLink.Editor;

if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("This Qt ABI probe requires Windows.");
if (Environment.GetEnvironmentVariable("FORGELINK_QT_ISOLATED") != "1" || !ForgeLinkHiddenDesktopTrial.IsExpectedTestDesktop)
{
    Console.Error.WriteLine("Run this Qt probe only through the isolated test launcher.");
    Environment.ExitCode = 1;
    return;
}
string gameBin = args.Length == 1 ? args[0] : @"F:\steam\steamapps\common\Mount & Blade II Bannerlord\bin\Win64_Shipping_wEditor";
if (!Qt.SetDllDirectory(gameBin)) throw new InvalidOperationException("Could not locate the editor's Qt libraries.");
Console.WriteLine("Starting offscreen Qt probe.");
IntPtr text = Marshal.StringToHGlobalAnsi("ForgeLink Qt test");
IntPtr qtArgs = Marshal.AllocHGlobal(IntPtr.Size * 2); Marshal.WriteIntPtr(qtArgs, 0, text); Marshal.WriteIntPtr(qtArgs, IntPtr.Size, IntPtr.Zero);
int argc = 1;
IntPtr app = Qt.Allocate(); Qt.AppCtor(app, ref argc, qtArgs, 0);
Console.WriteLine("Created offscreen Qt application.");
IntPtr window = Qt.Allocate(); Qt.MainCtor(window, IntPtr.Zero, 0);
Qt.SetStyle(window, "QWidget { background-color: #262626; color: #d0d0d0; }");
IntPtr anchor = Qt.Allocate(); Qt.DockCtor(anchor, window, 0);
Qt.SetName(anchor, "sceneDockWidget"); Qt.AddDock(window, 2, anchor);
Qt.Resize(window, 640, 900); Qt.Show(window); Qt.ProcessEvents(0);
Console.WriteLine("Created offscreen editor shell.");
var model = new FakeModel();
model.Blocks = new[] { "AI：你好，有什么需要？", "你：制作一条通往村庄的小路。", "AI：我会先查看地形，再安排道路、石头和周围植被。" };
typeof(NativeAiDock).GetProperty("SpinnerSpriteOverride", BindingFlags.Static | BindingFlags.NonPublic)
    .SetValue(null, Path.Combine(gameBin, "..", "..", "Modules", "Native", "LauncherGUI", "SpriteParts", "ui_launcher", "MapMenuUnread@2x.png"));
NativeAiDock.Open(window, model); Qt.ProcessEvents(0); NativeAiDock.Tick(window, model); Qt.ProcessEvents(0);
Console.WriteLine("Opened native AI dock.");
var find = typeof(NativeAiDock).GetMethod("FindChild", BindingFlags.Static | BindingFlags.NonPublic);
IntPtr Find(IntPtr parent, string name, string type) => (IntPtr)find.Invoke(null, new object[] { parent, name, type });
void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
IntPtr dock = Find(window, "dock", "QDockWidget"), panel = Find(dock, "panel", "QWidget");
IntPtr scroll = Find(panel, "conversation", "QScrollArea"), content = Qt.ScrollWidget(scroll);
Check(dock != IntPtr.Zero && panel != IntPtr.Zero && content != IntPtr.Zero, "The native dock and chat viewport must exist.");
IntPtr Row(int i) => Find(content, "bubble_row_" + i, "QWidget");
IntPtr Bubble(int i) => Find(Row(i), "bubble_" + i, "QLabel");
string LabelText(IntPtr widget) { IntPtr value; Qt.GetLabel(widget, out value); try { return Qt.ReadText(value); } finally { Qt.DestroyString(ref value); } }
Check(LabelText(Bubble(0)) == model.Blocks[0].Substring(3) && LabelText(Bubble(1)) == model.Blocks[1].Substring(2) && LabelText(Bubble(2)) == model.Blocks[2].Substring(3),
    "Each participant's message must have its own text bubble.");
Check(LabelText(Find(Row(0), "speaker_0", "QLabel")) == "AI" && LabelText(Find(Row(1), "speaker_1", "QLabel")) == "你" &&
    Marshal.ReadInt32(Qt.Geometry(Find(Row(0), "speaker_0", "QLabel")), 0) < Marshal.ReadInt32(Qt.Geometry(Bubble(0)), 0) &&
    Marshal.ReadInt32(Qt.Geometry(Find(Row(1), "speaker_1", "QLabel")), 0) > Marshal.ReadInt32(Qt.Geometry(Bubble(1)), 2 * sizeof(int)),
    "Both speaker labels must be outside their bubbles, with AI on the left and you on the right, without colons.");
IntPtr stable = Bubble(1); model.Blocks[2] += " 我现在开始检查。"; NativeAiDock.Tick(window, model); Qt.ProcessEvents(0);
Check(Bubble(1) == stable && LabelText(Bubble(2)).EndsWith("我现在开始检查。"), "Streaming must update the existing bubble without rebuilding other messages.");
model.Blocks = new[] { "你：新的对话", "AI：收到。" }; NativeAiDock.Tick(window, model); Qt.ProcessEvents(0);
Check(LabelText(Bubble(0)) == "新的对话" && LabelText(Bubble(1)) == "收到。" && Row(2) == IntPtr.Zero,
    "Changing conversations must replace bubbles and remove stale rows.");
model.Blocks = new[] { "AI：你好，有什么需要？", "你：制作一条通往村庄的小路。", "AI：我会先查看地形，再安排道路、石头和周围植被。" };
NativeAiDock.Tick(window, model); Qt.ProcessEvents(0);
IntPtr send = Find(panel, "send", "QPushButton");
IntPtr spinner = Find(panel, "spinner", "QWidget"), dot = Find(spinner, "spinner_dot_0", "QLabel");
Check(spinner != IntPtr.Zero && dot != IntPtr.Zero && Qt.Hidden(spinner), "The native-dot spinner must be hidden when idle.");
Check(Qt.LabelPixmap(dot) != IntPtr.Zero && !Qt.PixmapIsNull(Qt.LabelPixmap(dot)), "The spinner must use the original Native loading-circle sprite.");
string ButtonText(IntPtr widget) { IntPtr value; Qt.GetButton(widget, out value); try { return Qt.ReadText(value); } finally { Qt.DestroyString(ref value); } }
Check(ButtonText(send) == "↑", "The shared button must show the send arrow while the chat is idle.");
model.Running = true; NativeAiDock.Tick(window, model);
Qt.ProcessEvents(0);
int dotX = Marshal.ReadInt32(Qt.Geometry(dot), 0), dotY = Marshal.ReadInt32(Qt.Geometry(dot), sizeof(int));
System.Threading.Thread.Sleep(160); NativeAiDock.Tick(window, model); Qt.ProcessEvents(0);
Check(!Qt.Hidden(spinner) && (dotX != Marshal.ReadInt32(Qt.Geometry(dot), 0) || dotY != Marshal.ReadInt32(Qt.Geometry(dot), sizeof(int))),
    "The native dots must visibly rotate while the selected chat is working.");
Check(ButtonText(send) == "■", "The same button must show the stop square while the task runs.");
Qt.Click(send); NativeAiDock.Tick(window, model);
Check(model.ActionCount == 1 && model.LastAction == "暂停", "The shared button must dispatch pause when the input is empty.");
Qt.SetLine(Find(panel, "message", "QPlainTextEdit"), "补充一点"); NativeAiDock.Tick(window, model);
Check(ButtonText(send) == "↑" && model.Message == "补充一点", "Typing into the real input must switch the shared button to send.");
Qt.Click(send); NativeAiDock.Tick(window, model);
Check(model.ActionCount == 2 && model.LastAction == "发送", "The shared button must send the typed follow-up, not pause the running task.");
Qt.SetLine(Find(panel, "message", "QPlainTextEdit"), ""); NativeAiDock.Tick(window, model);
Check(ButtonText(send) == "■", "Clearing the draft must restore pause while the task runs.");
IntPtr input = Find(panel, "message", "QPlainTextEdit");
Check(Marshal.ReadInt32(Qt.Geometry(input), 3 * sizeof(int)) - Marshal.ReadInt32(Qt.Geometry(input), sizeof(int)) + 1 >= 42 &&
    Marshal.ReadInt32(Qt.Geometry(send), 3 * sizeof(int)) - Marshal.ReadInt32(Qt.Geometry(send), sizeof(int)) + 1 >= 40,
    "The message input and send button must both be taller.");
model.Running = false;
Qt.SetLine(input, "第一行\n第二行"); NativeAiDock.Tick(window, model);
Check(model.Message == "第一行\n第二行", "The taller message input must preserve multiple lines.");
Qt.SetLine(input, "前面的文字后面的文字"); NativeAiDock.Tick(window, model);
Check(Qt.Hidden(spinner), "The spinner must disappear when the task is idle.");
string dropped = Path.Combine(Path.GetTempPath(), "drop image.png");
string droppedUri = new Uri(dropped).AbsoluteUri;
Qt.SetLine(input, "前面的文字" + droppedUri + "后面的文字"); NativeAiDock.Tick(window, model);
Check(model.AttachedPath == dropped && model.Message == "前面的文字后面的文字" &&
    LabelText(Find(panel, "attachment", "QLabel")).Contains("drop image.png"),
    "A file URL inserted by a drop must attach the image while preserving surrounding message text.");
Qt.Click(Find(panel, "remove_image", "QPushButton")); NativeAiDock.Tick(window, model);
Check(model.ImagePath == "" && model.Message == "前面的文字后面的文字", "Removing an image must not discard the text draft.");
model.AttachedPath = null;
Qt.SetLine(input, "已有草稿"); NativeAiDock.Tick(window, model);
Qt.DropUri(Qt.Viewport(input), droppedUri);
Console.WriteLine("Native drop text: " + (string)typeof(NativeAiDock).GetMethod("GetMessage", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { input }));
NativeAiDock.Tick(window, model);
Check(model.AttachedPath == dropped && model.Message == "已有草稿", "A native Qt file drop must attach the image and preserve the existing draft.");
Qt.Click(Find(panel, "remove_image", "QPushButton")); NativeAiDock.Tick(window, model);
var pasteShortcut = typeof(NativeAiDock).GetMethod("ProcessPasteShortcut", BindingFlags.NonPublic | BindingFlags.Static);
void PasteGesture(bool focused, bool control, bool v) => pasteShortcut.Invoke(null, new object[] { model, focused, control, v });
PasteGesture(false, true, true); PasteGesture(true, true, true); PasteGesture(true, true, true);
Check(model.PasteCount == 1, "A held paste shortcut must read the clipboard only once and only in the focused input.");
PasteGesture(true, true, false); PasteGesture(true, true, true);
Check(model.PasteCount == 2, "A second paste gesture must be accepted after the keys are released.");
model.Running = true; NativeAiDock.Tick(window, model);
Qt.ProcessEvents(0);
string screenshot = Environment.GetEnvironmentVariable("FORGELINK_QT_TEST_IMAGE");
if (!string.IsNullOrWhiteSpace(screenshot))
{
    var rect = new Qt.Rect { X1 = 0, Y1 = 0, X2 = 639, Y2 = 899 };
    IntPtr pixmap = Qt.Allocate(); Qt.Grab(window, pixmap, ref rect);
    IntPtr filename = IntPtr.Zero;
    try { Qt.FromUtf16(out filename, screenshot, screenshot.Length); if (!Qt.SavePixmap(pixmap, ref filename, "PNG", -1)) throw new InvalidOperationException("Could not save the offscreen Qt preview."); }
    finally { if (filename != IntPtr.Zero) Qt.DestroyString(ref filename); Qt.DestroyPixmap(pixmap); }
    Console.WriteLine("Offscreen Qt preview: " + screenshot);
}
NativeAiDock.Close(window); Qt.ProcessEvents(0);
Console.WriteLine("PASS: native Qt chat bubbles update incrementally, restore history, and dispatch the shared action button");

internal sealed class FakeModel : INativeAiModel
{
    public string[] Blocks = Array.Empty<string>(); public bool Running; public int ActionCount, PasteCount; public string LastAction, AttachedPath;
    public string Status => "已连接"; public string Scene => "场景：测试"; public string Conversation => string.Join("\n", Blocks);
    public string[] ConversationMessages => Blocks; public string[] ChatTitles => new[] { "测试对话" }; public int SelectedChat { get; set; }
    public string ChatRemark { get; set; } = "测试对话"; public string Message { get; set; } = ""; public string ImagePath { get; set; } = "";
    public string BoxMin { get; set; } = "0,0,0"; public string BoxMax { get; set; } = "20,20,20";
    public string[] Providers => new[] { "Codex 直连", "第三方 API" }; public int SelectedProvider { get; set; }
    public string ApiBaseUrl { get; set; } = ""; public string ApiKey { get; set; } = ""; public string ApiModel { get; set; } = "";
    public bool IsConnected => true; public bool IsRecording => false; public bool IsTaskRunning => Running; public string RecordButtonText => "开始记录";
    public string ActionButtonText => Running && string.IsNullOrWhiteSpace(Message) && string.IsNullOrWhiteSpace(ImagePath) ? "暂停" : "发送";
    public string[] Models => new[] { "默认模型" }; public int SelectedModel { get; set; } public string[] Efforts => Array.Empty<string>();
    public int SelectedEffort { get; set; } public string[] Speeds => Array.Empty<string>(); public int SelectedSpeed { get; set; }
    public void ActivateAction() { ActionCount++; LastAction = ActionButtonText; } public void Connect() { } public void NewChat() { } public void SaveChatRemark() { }
    public void Disconnect() { } public void SelectImage() { } public void PickBox() { } public void SelectBox() { } public void SetBox() { }
    public void PasteImage() { PasteCount++; } public void AttachImage(string path) { AttachedPath = path; ImagePath = path; }
    public void ClearBox() { } public void Pause() { } public void Resume() { } public void ToggleRecording() { } public void SummarizeRecording() { } public void Send() { }
}

internal static class Qt
{
    [StructLayout(LayoutKind.Sequential)] internal struct Rect { public int X1, Y1, X2, Y2; }
    [StructLayout(LayoutKind.Sequential)] internal struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] internal struct PointF { public double X, Y; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool SetDllDirectory(string path);
    [DllImport("ucrtbase.dll", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr malloc(UIntPtr size);
    [DllImport("ucrtbase.dll", CallingConvention = CallingConvention.Cdecl)] private static extern void free(IntPtr value);
    [DllImport("Qt5Widgets.dll", EntryPoint = "??0QApplication@@QEAA@AEAHPEAPEADH@Z", CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr AppCtor(IntPtr self, ref int argc, IntPtr argv, int flags);
    [DllImport("Qt5Widgets.dll", EntryPoint = "??0QMainWindow@@QEAA@PEAVQWidget@@V?$QFlags@W4WindowType@Qt@@@@@Z", CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr MainCtor(IntPtr self, IntPtr parent, int flags);
    [DllImport("Qt5Widgets.dll", EntryPoint = "??0QDockWidget@@QEAA@PEAVQWidget@@V?$QFlags@W4WindowType@Qt@@@@@Z", CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr DockCtor(IntPtr self, IntPtr parent, int flags);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?addDockWidget@QMainWindow@@QEAAXW4DockWidgetArea@Qt@@PEAVQDockWidget@@@Z", CallingConvention = CallingConvention.Cdecl)] internal static extern void AddDock(IntPtr window, int area, IntPtr dock);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?resize@QWidget@@QEAAXHH@Z", CallingConvention = CallingConvention.Cdecl)] internal static extern void Resize(IntPtr widget, int width, int height);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?show@QWidget@@QEAAXXZ", CallingConvention = CallingConvention.Cdecl)] internal static extern void Show(IntPtr widget);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?isHidden@QWidget@@QEBA_NXZ", CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool Hidden(IntPtr widget);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?click@QAbstractButton@@QEAAXXZ", CallingConvention = CallingConvention.Cdecl)] internal static extern void Click(IntPtr button);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?text@QAbstractButton@@QEBA?AVQString@@XZ", CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr GetButton(IntPtr button, out IntPtr text);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?setStyleSheet@QWidget@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void SetStyleSheet(IntPtr widget, ref IntPtr text);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?setPlainText@QPlainTextEdit@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void SetLineText(IntPtr widget, ref IntPtr text);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?viewport@QAbstractScrollArea@@QEBAPEAVQWidget@@XZ", CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr Viewport(IntPtr widget);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?widget@QScrollArea@@QEBAPEAVQWidget@@XZ", CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr ScrollWidget(IntPtr scroll);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?geometry@QWidget@@QEBAAEBVQRect@@XZ", CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr Geometry(IntPtr widget);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?text@QLabel@@QEBA?AVQString@@XZ", CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr GetLabel(IntPtr widget, out IntPtr text);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?pixmap@QLabel@@QEBAPEBVQPixmap@@XZ", CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr LabelPixmap(IntPtr widget);
    [DllImport("Qt5Gui.dll", EntryPoint = "?isNull@QPixmap@@QEBA_NXZ", CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool PixmapIsNull(IntPtr pixmap);
    [DllImport("Qt5Core.dll", EntryPoint = "?setObjectName@QObject@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void SetObjectName(IntPtr obj, ref IntPtr text);
    [DllImport("Qt5Core.dll", EntryPoint = "?fromUtf16@QString@@SA?AV1@PEBGH@Z", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)] internal static extern IntPtr FromUtf16(out IntPtr result, [MarshalAs(UnmanagedType.LPWStr)] string text, int length);
    [DllImport("Qt5Core.dll", EntryPoint = "??1QString@@QEAA@XZ", CallingConvention = CallingConvention.Cdecl)] internal static extern void DestroyString(ref IntPtr value);
    [DllImport("Qt5Core.dll", EntryPoint = "?processEvents@QCoreApplication@@SAXV?$QFlags@W4ProcessEventsFlag@QEventLoop@@@@@Z", CallingConvention = CallingConvention.Cdecl)] internal static extern void ProcessEvents(int flags);
    [DllImport("Qt5Core.dll", EntryPoint = "??0QMimeData@@QEAA@XZ", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr MimeCtor(IntPtr self);
    [DllImport("Qt5Core.dll", EntryPoint = "??1QMimeData@@UEAA@XZ", CallingConvention = CallingConvention.Cdecl)] private static extern void MimeDtor(IntPtr self);
    [DllImport("Qt5Core.dll", EntryPoint = "??0QByteArray@@QEAA@PEBDH@Z", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr BytesCtor(IntPtr self, [MarshalAs(UnmanagedType.LPStr)] string value, int length);
    [DllImport("Qt5Core.dll", EntryPoint = "??1QByteArray@@QEAA@XZ", CallingConvention = CallingConvention.Cdecl)] private static extern void BytesDtor(IntPtr self);
    [DllImport("Qt5Core.dll", EntryPoint = "?setData@QMimeData@@QEAAXAEBVQString@@AEBVQByteArray@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern void SetMimeData(IntPtr mime, ref IntPtr format, IntPtr bytes);
    [DllImport("Qt5Core.dll", EntryPoint = "?hasText@QMimeData@@QEBA_NXZ", CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool MimeHasText(IntPtr mime);
    [DllImport("Qt5Core.dll", EntryPoint = "?hasUrls@QMimeData@@QEBA_NXZ", CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool MimeHasUrls(IntPtr mime);
    [DllImport("Qt5Core.dll", EntryPoint = "?sendEvent@QCoreApplication@@SA_NPEAVQObject@@PEAVQEvent@@@Z", CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SendEvent(IntPtr target, IntPtr value);
    [DllImport("Qt5Gui.dll", EntryPoint = "??0QDragEnterEvent@@QEAA@AEBVQPoint@@V?$QFlags@W4DropAction@Qt@@@@PEBVQMimeData@@V?$QFlags@W4MouseButton@Qt@@@@V?$QFlags@W4KeyboardModifier@Qt@@@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr DragEnterCtor(IntPtr self, ref Point point, int actions, IntPtr mime, int buttons, int modifiers);
    [DllImport("Qt5Gui.dll", EntryPoint = "??1QDragEnterEvent@@UEAA@XZ", CallingConvention = CallingConvention.Cdecl)] private static extern void DragEnterDtor(IntPtr self);
    [DllImport("Qt5Gui.dll", EntryPoint = "??0QDropEvent@@QEAA@AEBVQPointF@@V?$QFlags@W4DropAction@Qt@@@@PEBVQMimeData@@V?$QFlags@W4MouseButton@Qt@@@@V?$QFlags@W4KeyboardModifier@Qt@@@@W4Type@QEvent@@@Z", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr DropCtor(IntPtr self, ref PointF point, int actions, IntPtr mime, int buttons, int modifiers, int type);
    [DllImport("Qt5Gui.dll", EntryPoint = "??1QDropEvent@@UEAA@XZ", CallingConvention = CallingConvention.Cdecl)] private static extern void DropDtor(IntPtr self);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?grab@QWidget@@QEAA?AVQPixmap@@AEBVQRect@@@Z", CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr Grab(IntPtr widget, IntPtr result, ref Rect rect);
    [DllImport("Qt5Gui.dll", EntryPoint = "?save@QPixmap@@QEBA_NAEBVQString@@PEBDH@Z", CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool SavePixmap(IntPtr pixmap, ref IntPtr filename, [MarshalAs(UnmanagedType.LPStr)] string format, int quality);
    [DllImport("Qt5Gui.dll", EntryPoint = "??1QPixmap@@UEAA@XZ", CallingConvention = CallingConvention.Cdecl)] internal static extern void DestroyPixmap(IntPtr pixmap);
    internal static IntPtr Allocate() { var result = malloc((UIntPtr)4096); if (result == IntPtr.Zero) throw new OutOfMemoryException(); return result; }
    internal static void SetName(IntPtr obj, string name) { IntPtr text = IntPtr.Zero; try { FromUtf16(out text, name, name.Length); SetObjectName(obj, ref text); } finally { if (text != IntPtr.Zero) DestroyString(ref text); } }
    internal static void SetStyle(IntPtr widget, string style) { IntPtr text = IntPtr.Zero; try { FromUtf16(out text, style, style.Length); SetStyleSheet(widget, ref text); } finally { if (text != IntPtr.Zero) DestroyString(ref text); } }
    internal static void SetLine(IntPtr widget, string value) { IntPtr text = IntPtr.Zero; try { FromUtf16(out text, value, value.Length); SetLineText(widget, ref text); } finally { if (text != IntPtr.Zero) DestroyString(ref text); } }
    internal static void DropUri(IntPtr input, string uri)
    {
        IntPtr mime = Allocate(), bytes = Allocate(), enter = Allocate(), drop = Allocate(), format = IntPtr.Zero;
        try
        {
            MimeCtor(mime); BytesCtor(bytes, uri + "\r\n", uri.Length + 2);
            FromUtf16(out format, "text/uri-list", "text/uri-list".Length); SetMimeData(mime, ref format, bytes);
            Console.WriteLine("Drop MIME: text=" + MimeHasText(mime) + ", urls=" + MimeHasUrls(mime));
            var point = new Point { X = 8, Y = 20 }; DragEnterCtor(enter, ref point, 1, mime, 1, 0);
            var pointF = new PointF { X = 8, Y = 20 }; DropCtor(drop, ref pointF, 1, mime, 1, 0, 63);
            SendEvent(input, enter); SendEvent(input, drop); ProcessEvents(0);
            DropDtor(drop); DragEnterDtor(enter); BytesDtor(bytes); MimeDtor(mime);
        }
        finally { if (format != IntPtr.Zero) DestroyString(ref format); free(drop); free(enter); free(bytes); free(mime); }
    }
    internal static string ReadText(IntPtr text) { if (text == IntPtr.Zero) return ""; int length = Marshal.ReadInt32(text, 4); return Marshal.PtrToStringUni(new IntPtr(text.ToInt64() + Marshal.ReadInt64(text, 16)), length); }
}
