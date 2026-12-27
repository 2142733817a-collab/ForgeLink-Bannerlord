using System.Reflection;
using System.Runtime.InteropServices;
using ForgeLink.Editor;

// Never let a direct test run open Qt's platform-plugin error on the user's desktop.
if (!ForgeLinkHiddenDesktopTrial.IsExpectedTestDesktop)
{
    Console.Error.WriteLine("Run native Qt tests with the isolated launcher.");
    Environment.ExitCode = 1;
    return;
}

if (args.Length > 0 && args[0] == "--offscreen-record") { RunOffscreenRecordTest(args); return; }

static void RunOffscreenRecordTest(string[] options)
{
    // Qt can show a modal startup error on the user's desktop when platform
    // plugins are missing. Only the isolated-desktop launcher supplies this.
    if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FORGELINK_QT_TEST_RESULT")))
    {
        Console.Error.WriteLine("Run this test through work/run-qt-isolated-test.ps1 on an isolated desktop.");
        Environment.ExitCode = 1;
        return;
    }
    string gameBin = options.Length > 1 ? options[1] : @"F:\steam\steamapps\common\Mount & Blade II Bannerlord\bin\Win64_Shipping_wEditor";
    if (!Native.SetDllDirectory(gameBin)) throw new Exception("Cannot set the Qt library path.");
    Environment.SetEnvironmentVariable("QT_QPA_PLATFORM_PLUGIN_PATH", Path.Combine(gameBin, "platforms"));
    if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("QT_QPA_PLATFORM")))
        Environment.SetEnvironmentVariable("QT_QPA_PLATFORM", "offscreen");
    IntPtr application = Marshal.AllocHGlobal(4096), window = Marshal.AllocHGlobal(4096);
    IntPtr argument = Marshal.StringToHGlobalAnsi("ForgeLinkRecordUiTest"), arguments = Marshal.AllocHGlobal(IntPtr.Size * 2);
    Marshal.WriteIntPtr(arguments, argument); Marshal.WriteIntPtr(arguments, IntPtr.Size, IntPtr.Zero);
    int argc = 1; Native.App(application, ref argc, arguments, 0);
    try
    {
        Native.Window(window, IntPtr.Zero, 0);
        try
        {
            IntPtr nativeRightDock = Native.Malloc((UIntPtr)4096); Native.NewDock(nativeRightDock, window, 0);
            IntPtr name; Native.FromUtf16(out name, "sceneDockWidget", "sceneDockWidget".Length);
            try { Native.SetObjectName(nativeRightDock, ref name); } finally { Native.DestroyString(ref name); }
            Native.AddDock(window, 2, nativeRightDock); Native.Show(nativeRightDock); Native.Show(window); Native.ProcessEvents(0);
            var model = new FakeAi(); NativeAiDock.Open(window, model); Native.ProcessEvents(0);
            var find = typeof(NativeAiDock).GetMethod("FindChild", BindingFlags.NonPublic | BindingFlags.Static);
            IntPtr Child(IntPtr parent, string id, string type) => (IntPtr)find.Invoke(null, new object[] { parent, id, type });
            IntPtr dock = Child(window, "dock", "QDockWidget"), panel = Child(dock, "panel", "QWidget");
            if (Child(panel, "record", "QPushButton") != IntPtr.Zero || Child(panel, "summarize_record", "QPushButton") != IntPtr.Zero)
                throw new Exception("Recording controls must not be inside the AI chat.");
            NativeAiDock.Close(window); Native.SendPostedEvents(IntPtr.Zero, 52);
            string result = "PASS: editor recording controls are separate from the AI dock";
            string output = Environment.GetEnvironmentVariable("FORGELINK_QT_TEST_RESULT");
            if (!string.IsNullOrEmpty(output)) File.WriteAllText(output, result);
            Console.WriteLine(result);
        }
        finally { Native.DestroyWindow(window); }
    }
    finally { Native.DestroyApp(application); Marshal.FreeHGlobal(arguments); Marshal.FreeHGlobal(argument); Marshal.FreeHGlobal(window); Marshal.FreeHGlobal(application); }
}

string gameBin = args.Length == 1 ? args[0] : @"F:\steam\steamapps\common\Mount & Blade II Bannerlord\bin\Win64_Shipping_wEditor";
if (!Native.SetDllDirectory(gameBin)) throw new Exception("Cannot set the Qt library path.");
Environment.SetEnvironmentVariable("QT_QPA_PLATFORM_PLUGIN_PATH", Path.Combine(gameBin, "platforms"));
IntPtr application = Marshal.AllocHGlobal(4096), window = Marshal.AllocHGlobal(4096);
IntPtr argument = Marshal.StringToHGlobalAnsi("ForgeLinkNativeMenuTest");
IntPtr arguments = Marshal.AllocHGlobal(IntPtr.Size * 2);
Marshal.WriteIntPtr(arguments, argument);
Marshal.WriteIntPtr(arguments, IntPtr.Size, IntPtr.Zero);
int argc = 1;
Native.App(application, ref argc, arguments, 0);
try
{
    Native.Window(window, IntPtr.Zero, 0);
    try
    {
        IntPtr handle = (IntPtr)Native.WinId(window).ToUInt64();
        int openings = 0;
        // Missing menu: the production code must not create or replace it.
        NativeMenu.Update(handle, () => openings++);
        if (Native.MenuWidget(window) != IntPtr.Zero) throw new Exception("An absent menu was unexpectedly created.");
        var menu = Native.MenuBar(window);
        Log.LastNotice = "Room setup instructions";
        NativeMenu.Update(handle, () => openings++);
        if (Log.LastNotice != "Room setup instructions")
            throw new Exception("Menu startup replaced the room instructions.");
        var find = typeof(NativeMenu).GetMethod("FindAction", BindingFlags.NonPublic | BindingFlags.Static);
        IntPtr action = (IntPtr)find.Invoke(null, new object[] { menu });
        if (action == IntPtr.Zero) throw new Exception("Native action was not found.");
        NativeMenu.Update(handle, () => openings++);
        if ((IntPtr)find.Invoke(null, new object[] { menu }) != action) throw new Exception("Action duplicated.");
        for (int i = 1; i <= 2; i++)
        {
            Native.Trigger(action);
            NativeMenu.Update(handle, () => openings++);
            if (openings != i) throw new Exception("Native click did not open exactly once.");
            NativeMenu.Update(handle, () => openings++);
            if (openings != i) throw new Exception("Native click was not reset.");
        }
        NativeMenu.Remove(handle);
        if ((IntPtr)find.Invoke(null, new object[] { menu }) != IntPtr.Zero) throw new Exception("Native action not removed.");
        NativeMenu.Update(handle, () => openings++);
        if ((IntPtr)find.Invoke(null, new object[] { menu }) == IntPtr.Zero) throw new Exception("Native action not restored.");
        NativeMenu.Remove(handle);
        // MainWindowHandle can be unavailable while an editor save dialog is
        // visible. The current Qt top-level list must still resolve the last
        // validated editor window, without retaining a stale Qt pointer.
        NativeMenu.Update(IntPtr.Zero, () => openings++);
        IntPtr modalAction = (IntPtr)find.Invoke(null, new object[] { menu });
        if (modalAction == IntPtr.Zero) throw new Exception("Editor root was lost when MainWindowHandle was unavailable.");
        Native.Trigger(modalAction);
        NativeMenu.Update(IntPtr.Zero, () => openings++);
        if (openings != 3) throw new Exception("Cached editor window did not handle the menu action.");
        NativeMenu.Remove(IntPtr.Zero);
        // The editor uses a custom menu container rather than a direct QMenuBar.
        IntPtr secondWindow = Marshal.AllocHGlobal(4096);
        IntPtr container = Marshal.AllocHGlobal(4096), nested = Marshal.AllocHGlobal(4096);
        Native.Window(secondWindow, IntPtr.Zero, 0);
        Native.Widget(container, IntPtr.Zero, 0);
        Native.SetMenuWidget(secondWindow, container);
        Native.NewMenuBar(nested, container);
        try
        {
            var findMenu = typeof(NativeMenu).GetMethod("FindExistingMenuBar", BindingFlags.NonPublic | BindingFlags.Static);
            if ((IntPtr)findMenu.Invoke(null, new object[] { container }) != nested)
                throw new Exception("Did not find the QMenuBar inside the custom container.");
            IntPtr secondHandle = (IntPtr)Native.WinId(secondWindow).ToUInt64();
            NativeMenu.Update(secondHandle, () => openings++);
            IntPtr nestedAction = (IntPtr)find.Invoke(null, new object[] { nested });
            if (nestedAction == IntPtr.Zero) throw new Exception("Action missing from custom menu container.");
            Native.Trigger(nestedAction);
            NativeMenu.Update(secondHandle, () => openings++);
            if (openings != 4) throw new Exception("Custom-container action did not open.");
            NativeMenu.Remove(secondHandle);
        }
        finally
        {
            Native.SetParent(nested, IntPtr.Zero);
            Native.DestroyMenuBar(nested);
            Native.SetParent(container, IntPtr.Zero);
            Native.DestroyWidget(container); Native.DestroyWindow(secondWindow);
            Marshal.FreeHGlobal(nested); Marshal.FreeHGlobal(container);
            Marshal.FreeHGlobal(secondWindow);
        }
        // A non-interactive station can have no visible OS main window.
        // Build the real editor toolbar markers up front so that the product
        // must resolve the editor through its normal Qt-thread fallback.
        IntPtr AddBar(string name)
        {
            Native.FromUtf16(out IntPtr text, name, name.Length);
            try
            {
                IntPtr bar = Native.AddToolbar(window, ref text);
                Native.SetObjectName(bar, ref text);
                return bar;
            }
            finally { Native.DestroyString(ref text); }
        }
        IntPtr fileBar = AddBar("File"), editorsBar = AddBar("Editors");
        Native.Show(window);
        Native.ProcessEvents(0);
        if (NativeMenu.EditorWindow() != window)
        {
            using var self = System.Diagnostics.Process.GetCurrentProcess();
            throw new Exception($"Native editor root was not found. Expected HWND {handle}, visible={Native.IsWindowVisible(handle)}, main={self.MainWindowHandle}.");
        }
        int aiOpenings = 0;
        NativeMenu.Update(handle, () => openings++, () => aiOpenings++);
        var findNamed = typeof(NativeMenu).GetMethod("FindActionNamed", BindingFlags.NonPublic | BindingFlags.Static);
        IntPtr aiAction = (IntPtr)findNamed.Invoke(null, new object[] { menu, "ForgeLink.NativeMenu.OpenAi.v1" });
        if (aiAction == IntPtr.Zero) throw new Exception("AI menu action was not created.");
        Native.Trigger(aiAction);
        NativeMenu.Update(handle, () => openings++, () => aiOpenings++);
        if (aiOpenings != 1) throw new Exception("AI menu did not open exactly once.");
        NativeMenu.Remove(handle);
        if ((IntPtr)findNamed.Invoke(null, new object[] { menu, "ForgeLink.NativeMenu.OpenAi.v1" }) != IntPtr.Zero)
            throw new Exception("AI menu was not removed.");
        bool recording = false; int recordClicks = 0, folderClicks = 0;
        void ToggleRecord() { recording = !recording; recordClicks++; }
        string timer = "00:00";
        void UpdateRecordMenu() => NativeMenu.Update(handle, () => openings++, () => aiOpenings++, ToggleRecord, () => recording ? "结束记录 " + timer : "开始记录", () => folderClicks++);
        Native.Resize(window, 850, 540);
        Native.ProcessEvents(0);
        UpdateRecordMenu();
        IntPtr topRecord = (IntPtr)findNamed.Invoke(null, new object[] { menu, "ForgeLink.NativeMenu.RecordEditor.v1" });
        IntPtr topFolder = (IntPtr)findNamed.Invoke(null, new object[] { menu, "ForgeLink.NativeMenu.RecordFolder.v1" });
        IntPtr topPauseAll = (IntPtr)findNamed.Invoke(null, new object[] { menu, "ForgeLink.NativeMenu.PauseAllAi.v1" });
        if (topRecord == IntPtr.Zero || topFolder == IntPtr.Zero || topPauseAll != IntPtr.Zero) throw new Exception("Recording controls must be present and the top-level pause action absent.");
        typeof(NativeMenu).GetMethod("CreateAction", BindingFlags.NonPublic | BindingFlags.Static)
            .Invoke(null, new object[] { menu, "ForgeLink.NativeMenu.PauseAllAi.v1", "暂停全部 AI" });
        UpdateRecordMenu();
        if ((IntPtr)findNamed.Invoke(null, new object[] { menu, "ForgeLink.NativeMenu.PauseAllAi.v1" }) != IntPtr.Zero)
            throw new Exception("An old top-level pause action must be removed when the menu is updated.");
        string ActionLabel(IntPtr value)
        {
            IntPtr text; Native.ActionText(value, out text);
            try { return (string)typeof(NativeMenu).GetMethod("QtText", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { text }); }
            finally { if (text != IntPtr.Zero) Native.DestroyString(ref text); }
        }
        if (ActionLabel(topRecord) != "开始记录") throw new Exception("The recording menu starts with the wrong label.");
        Native.Trigger(topRecord); UpdateRecordMenu();
        if (!recording || recordClicks != 1 || ActionLabel(topRecord) != "结束记录 00:00")
            throw new Exception($"Top recording start: active={recording}, clicks={recordClicks}, caption={ActionLabel(topRecord)}, menu={Native.WidgetWidth(menu)}, window={Native.WidgetWidth(window)}");
        timer = "00:12"; UpdateRecordMenu();
        if (ActionLabel(topRecord) != "结束记录 00:12") throw new Exception("The top recording timer did not update.");
        // A constrained menu keeps the timer in its status tip. Growing the
        // window restores the full text without requiring a new clock tick.
        Native.Resize(window, 180, 400);
        Native.ProcessEvents(0);
        timer = "01:02:03"; UpdateRecordMenu();
        var compact = ActionLabel(topRecord);
        if (compact != "结束记录" && compact != "■ 01:02:03") throw new Exception("Narrow timer was not compacted: " + compact);
        Native.ActionStatusTip(topRecord, out var tip);
        try
        {
            var text = (string)typeof(NativeMenu).GetMethod("QtText", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { tip });
            if (text != "结束记录 01:02:03") throw new Exception("Missing recording time in status tip.");
        }
        finally { if (tip != IntPtr.Zero) Native.DestroyString(ref tip); }
        Native.Resize(window, 850, 540);
        Native.ProcessEvents(0); UpdateRecordMenu();
        if (ActionLabel(topRecord) != "结束记录 01:02:03" || recordClicks != 1)
            throw new Exception("Resizing interrupted the timer.");
        Console.WriteLine("PASS: compact timer, full status tip and resize recovery");
        Native.Trigger(topRecord); UpdateRecordMenu();
        if (recording || recordClicks != 2 || ActionLabel(topRecord) != "开始记录") throw new Exception("Top recording did not stop exactly once.");
        Native.Trigger(topFolder); UpdateRecordMenu();
        if (folderClicks != 1) throw new Exception("The separate recording folder action was not delivered.");
        NativeMenu.Remove(handle);
        if ((IntPtr)findNamed.Invoke(null, new object[] { menu, "ForgeLink.NativeMenu.RecordEditor.v1" }) != IntPtr.Zero ||
            (IntPtr)findNamed.Invoke(null, new object[] { menu, "ForgeLink.NativeMenu.RecordFolder.v1" }) != IntPtr.Zero ||
            (IntPtr)findNamed.Invoke(null, new object[] { menu, "ForgeLink.NativeMenu.PauseAllAi.v1" }) != IntPtr.Zero)
            throw new Exception("The recording menu actions were not removed.");
        IntPtr nativeRightDock = Native.Malloc((UIntPtr)4096);
        Native.NewDock(nativeRightDock, window, 0);
        IntPtr rightName;
        Native.FromUtf16(out rightName, "sceneDockWidget", "sceneDockWidget".Length);
        try { Native.SetObjectName(nativeRightDock, ref rightName); }
        finally { Native.DestroyString(ref rightName); }
        Native.AddDock(window, 2, nativeRightDock); Native.Show(nativeRightDock); Native.ProcessEvents(0);
        var ai = new FakeAi();
        NativeAiDock.Open(window, ai); Native.ProcessEvents(0);
        if (!NativeAiDock.IsActive) throw new Exception("AI dock did not open.");
        var findAi = typeof(NativeAiDock).GetMethod("FindChild", BindingFlags.NonPublic | BindingFlags.Static);
        IntPtr AiChild(IntPtr parent, string name, string type) => (IntPtr)findAi.Invoke(null, new object[] { parent, name, type });
        IntPtr dock = AiChild(window, "dock", "QDockWidget"), aiPanel = AiChild(dock, "panel", "QWidget");
        if (dock == IntPtr.Zero || aiPanel == IntPtr.Zero) throw new Exception("AI dock widgets are missing.");
        var chatTabs = AiChild(aiPanel, "chats", "QTabBar");
        if (chatTabs == IntPtr.Zero || Native.TabCount(chatTabs) != 2) throw new Exception("Conversation tabs are missing.");
        void SetInput(string name, string value)
        {
            IntPtr text; Native.FromUtf16(out text, value, value.Length);
            try { if (name == "message") Native.SetPlainText(AiChild(aiPanel, name, "QPlainTextEdit"), ref text); else Native.SetLineText(AiChild(aiPanel, name, "QLineEdit"), ref text); }
            finally { Native.DestroyString(ref text); }
        }
        string InputText(string name) => (string)typeof(NativeAiDock).GetMethod(name == "message" ? "GetMessage" : "GetText", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { AiChild(aiPanel, name, name == "message" ? "QPlainTextEdit" : "QLineEdit") });
        SetInput("message", "一号草稿"); SetInput("remark", "一号备注"); SetInput("api_key", "一号密钥");
        Native.SelectTab(chatTabs, 1); NativeAiDock.Tick(window, ai);
        if (ai.SelectedChat != 1) throw new Exception("Selecting a chat tab did not change the conversation.");
        if (InputText("message") != "" || InputText("api_key") != "") throw new Exception("The previous chat leaked its draft or API key into the new tab.");
        SetInput("message", "二号草稿"); Native.SelectTab(chatTabs, 0); NativeAiDock.Tick(window, ai);
        if (InputText("message") != "一号草稿" || InputText("remark") != "一号备注" || InputText("api_key") != "一号密钥")
            throw new Exception("Switching tabs lost the original chat's unsent fields.");
        SetInput("message", ""); Native.SelectTab(chatTabs, 1); NativeAiDock.Tick(window, ai);
        if (InputText("message") != "二号草稿") throw new Exception("The second chat lost its draft.");
        SetInput("message", ""); NativeAiDock.Tick(window, ai);
        Native.Click(AiChild(aiPanel, "new_chat", "QPushButton")); NativeAiDock.Tick(window, ai);
        if (ai.NewChats != 1) throw new Exception("The new-chat button did not reach the model.");
        Native.Click(AiChild(aiPanel, "pick_box", "QPushButton")); NativeAiDock.Tick(window, ai);
        if (ai.Picks != 1 || ai.LastPickChat != ai.SelectedChat) throw new Exception("Generate Box must target the currently selected chat.");
        Native.Click(AiChild(aiPanel, "clear_box", "QPushButton")); NativeAiDock.Tick(window, ai);
        if (ai.Clears != 1) throw new Exception("The clear Box button did not reach the model.");
        if (AiChild(aiPanel, "record", "QPushButton") != IntPtr.Zero || AiChild(aiPanel, "summarize_record", "QPushButton") != IntPtr.Zero)
            throw new Exception("Recording controls must not be inside the AI chat.");
        if (!Native.Visible(dock) || Native.X(nativeRightDock) >= 0 || Native.Height(dock) < Native.Height(nativeRightDock) - 4)
            throw new Exception("The AI dock did not share the full right-hand tab group: AI visible=" + Native.Visible(dock) + ", scene x=" + Native.X(nativeRightDock) + ", heights=" + Native.Height(dock) + "/" + Native.Height(nativeRightDock));
        Native.Raise(nativeRightDock); Native.ProcessEvents(0); NativeAiDock.Tick(window, ai);
        if (Native.X(nativeRightDock) < 0 || Native.X(dock) >= 0) throw new Exception("The original scene tab could not be selected.");
        Native.Raise(dock); Native.ProcessEvents(0); NativeAiDock.Tick(window, ai);
        if (Native.X(dock) < 0 || !NativeAiDock.IsActive) throw new Exception("The AI tab could not be reselected.");
        var combo = AiChild(aiPanel, "model", "QComboBox");
        Native.SelectCombo(combo, 2);
        NativeAiDock.Tick(window, ai);
        if (ai.SelectedModel != 2) throw new Exception("Model selection was not updated.");
        Native.SelectCombo(AiChild(aiPanel, "effort", "QComboBox"), 1);
        Native.SelectCombo(AiChild(aiPanel, "speed", "QComboBox"), 1);
        NativeAiDock.Tick(window, ai);
        if (ai.SelectedEffort != 1 || ai.SelectedSpeed != 1) throw new Exception("Reasoning effort or fast speed selection was not updated.");
        Native.SelectCombo(AiChild(aiPanel, "provider", "QComboBox"), 1); NativeAiDock.Tick(window, ai);
        if (ai.SelectedProvider != 1 || Native.EchoMode(AiChild(aiPanel, "api_key", "QLineEdit")) != 2)
            throw new Exception("API settings or password masking was not enabled.");
        IntPtr aiText;
        Native.FromUtf16(out aiText, "请摆放栅栏", "请摆放栅栏".Length);
        try { Native.SetPlainText(AiChild(aiPanel, "message", "QPlainTextEdit"), ref aiText); }
        finally { Native.DestroyString(ref aiText); }
        Native.Click(AiChild(aiPanel, "send", "QPushButton"));
        NativeAiDock.Tick(window, ai);
        Native.Click(AiChild(aiPanel, "send", "QPushButton"));
        NativeAiDock.Tick(window, ai);
        if (ai.LastSent != "请摆放栅栏" || ai.Pauses != 1 || ai.Message != "")
            throw new Exception("AI input, send or pause did not reach the model.");
        NativeAiDock.Close(window); Native.SendPostedEvents(IntPtr.Zero, 52);
        NativeAiDock.Open(window, ai); Native.ProcessEvents(0);
        if (!NativeAiDock.IsActive) throw new Exception("AI dock did not reopen.");
        NativeAiDock.Close(window); Native.SendPostedEvents(IntPtr.Zero, 52);
        var room = new FakeRoom();
        NativeRoomWindow.Open(window, room);
        Native.ProcessEvents(0);
        if (NativeMenu.EditorWindow() != window) throw new Exception("Dialog changed the detected editor root.");
        if (!NativeRoomWindow.IsActive) throw new Exception("Native room did not open.");
        var findChild = typeof(NativeRoomWindow).GetMethod("FindChild", BindingFlags.NonPublic | BindingFlags.Static);
        IntPtr Child(IntPtr parent, string name, string type) => (IntPtr)findChild.Invoke(null, new object[] { parent, name, type });
        IntPtr dialog = Child(window, "dialog", "QDialog");
        IntPtr input = Child(dialog, "code", "QLineEdit");
        if (dialog == IntPtr.Zero || input == IntPtr.Zero) throw new Exception("Native dialog controls missing.");
        if (!Native.WordWrap(Child(dialog, "status", "QLabel"))) throw new Exception("Long status messages do not wrap.");
        IntPtr downloadedButton = Child(dialog, "open_downloaded", "QPushButton");
        if (Native.Enabled(downloadedButton)) throw new Exception("Open-downloaded button enabled before download.");
        room.CanOpenDownloaded = true;
        NativeRoomWindow.Tick(window, room);
        if (!Native.Enabled(downloadedButton)) throw new Exception("Downloaded map button did not become enabled.");
        Native.Click(downloadedButton);
        NativeRoomWindow.Tick(window, room);
        if (room.OpenDownloaded != 1) throw new Exception("Downloaded map button did not call its handler.");
        var navToggle = Child(dialog, "navigation", "QPushButton");
        if (navToggle == IntPtr.Zero || !Native.NavHidden(navToggle))
            throw new Exception("Navigation control should be hidden offline.");
        room.ShowNavigation = true;
        room.CanToggleNavigation = false;
        NativeRoomWindow.Tick(window, room);
        if (Native.NavHidden(navToggle) || Native.Enabled(navToggle))
            throw new Exception("Navigation control must be visible and disabled while occupied.");
        Native.Click(navToggle);
        NativeRoomWindow.Tick(window, room);
        if (room.NavToggles != 0) throw new Exception("Disabled navigation control sent a request.");
        room.CanToggleNavigation = true;
        NativeRoomWindow.Tick(window, room);
        Native.Click(navToggle);
        NativeRoomWindow.Tick(window, room);
        Native.Click(navToggle);
        NativeRoomWindow.Tick(window, room);
        if (room.NavToggles != 2) throw new Exception("Navigation acquire/release buttons did not call the model.");
        room.ShowNavigation = false;
        NativeRoomWindow.Tick(window, room);
        if (!Native.NavHidden(navToggle)) throw new Exception("Navigation control remained after disconnect.");
        IntPtr qtText;
        Native.FromUtf16(out qtText, "测试-room-123", "测试-room-123".Length);
        try { Native.SetLineText(input, ref qtText); }
        finally { Native.DestroyString(ref qtText); }
        NativeRoomWindow.Tick(window, room);
        if (room.RoomCode != "测试-room-123") throw new Exception("Room code was not read from the native input.");
        foreach (string button in new[] { "copy", "paste", "host", "join", "disconnect" })
        {
            Native.Click(Child(dialog, button, "QPushButton"));
            NativeRoomWindow.Tick(window, room);
        }
        if (room.Copy != 1 || room.Paste != 1 || room.Host != 1 || room.Join != 1 || room.Disconnect != 1 || room.RoomCode != "hosted-code")
            throw new Exception("Room buttons did not call their matching actions.");
        Native.Click(Child(dialog, "close", "QPushButton"));
        NativeRoomWindow.Tick(window, room);
        if (NativeRoomWindow.IsActive) throw new Exception("Close did not retire native dialog.");
        Native.SendPostedEvents(IntPtr.Zero, 52);
        NativeRoomWindow.Open(window, room);
        if (!NativeRoomWindow.IsActive) throw new Exception("Native room could not reopen.");
        dialog = Child(window, "dialog", "QDialog");
        Native.CloseWidget(dialog);
        NativeRoomWindow.Tick(window, room);
        if (NativeRoomWindow.IsActive) throw new Exception("Closing the native title bar did not retire the dialog.");
        Native.SendPostedEvents(IntPtr.Zero, 52);
        NativeRoomWindow.Open(window, room);
        if (!NativeRoomWindow.IsActive) throw new Exception("Native room could not reopen after title-bar close.");
        NativeRoomWindow.Close(window);
        Native.SendPostedEvents(IntPtr.Zero, 52);
        string layoutPath = Path.GetTempFileName();
        try
        {
            string[] fileNames = { "new_scene_button", "save_scene_button", "open_scene_button", "start_mission_button", "start_mission_button_as", "scene_options" };
            string[] terrainNames = { "terrain_select_mode_button", "navigation_mesh_mode_button" };
            string[] entityNames = { "select_mode_button", "add_mode_button" };
            string[] editorNames = { "resource_browser", "atmosphere_editor", "cloth_editor", "visibility", "precomputed_radiance_transfer" };
            string Button(string name) => "<button name=\"" + name + "\" tooltip=\"\"/>";
            File.WriteAllText(layoutPath, "<version value=\"21\"/><toolbar_buttons>" + string.Concat(fileNames.Select(Button)) +
                "<button name=\"seperator\" tooltip=\"Terrain\"/>" + string.Concat(terrainNames.Select(Button)) +
                "<button name=\"seperator\" tooltip=\"Entity\"/>" + string.Concat(entityNames.Select(Button)) +
                "<button name=\"seperator\" tooltip=\"Editors\"/>" + string.Concat(editorNames.Select(Button)) + "</toolbar_buttons>");
            IntPtr AddToolbarButton(IntPtr bar, string name, bool custom)
            {
                IntPtr action, widget, text;
                if (custom)
                {
                    IntPtr memory = Native.Malloc((UIntPtr)4096);
                    if (memory == IntPtr.Zero) throw new OutOfMemoryException();
                    widget = Native.NewToolButton(memory, IntPtr.Zero);
                    action = Native.AddToolbarWidget(bar, widget);
                }
                else
                {
                    Native.FromUtf16(out text, name, name.Length);
                    try { action = Native.AddToolbarAction(bar, ref text); }
                    finally { Native.DestroyString(ref text); }
                    widget = Native.WidgetForAction(bar, action);
                }
                if (Native.WidgetForAction(bar, action) != widget) throw new Exception("Toolbar action has the wrong widget.");
                if (widget == IntPtr.Zero) throw new Exception("Test toolbar widget missing.");
                const string widgetName = "main_toolbar_button";
                Native.FromUtf16(out text, widgetName, widgetName.Length);
                try { Native.SetObjectName(widget, ref text); }
                finally { Native.DestroyString(ref text); }
                return widget;
            }
            IntPtr terrainBar = AddBar("Terrain"), entityBar = AddBar("Entity");
            IntPtr[] fileButtons = fileNames.Select(name => AddToolbarButton(fileBar, name, false)).ToArray();
            IntPtr[] terrainButtons = terrainNames.Select(name => AddToolbarButton(terrainBar, name, false)).ToArray();
            IntPtr[] entityButtons = entityNames.Select(name => AddToolbarButton(entityBar, name, false)).ToArray();
            IntPtr[] editorButtons = editorNames.Select(name => AddToolbarButton(editorsBar, name, true)).ToArray();
            var findEditor = typeof(NativeMenu).GetMethod("FindEditorWindow", BindingFlags.NonPublic | BindingFlags.Static);
            var cachedHandle = typeof(NativeMenu).GetField("knownEditorHandle", BindingFlags.NonPublic | BindingFlags.Static);
            cachedHandle.SetValue(null, IntPtr.Zero);
            if ((IntPtr)findEditor.Invoke(null, new object[] { IntPtr.Zero }) != window)
                throw new Exception("Qt-thread fallback could not identify the editor toolbars without a process main window.");
            IntPtr duringDialog = (IntPtr)findEditor.Invoke(null, new object[] { IntPtr.Zero });
            if (duringDialog != window) throw new Exception("Guard could not re-resolve editor during modal dialog.");
            Native.SetEnabled(fileButtons[4], false);
            NativeToolbarGuard.Update(duringDialog, layoutPath, true, false);
            if (Native.Enabled(fileButtons[3]) || Native.Enabled(fileButtons[4]) || Native.Enabled(editorButtons[4]))
                throw new Exception("A target toolbar button remained enabled.");
            if (!Native.Enabled(fileButtons[1]) || !Native.Enabled(fileButtons[2]) || !Native.Enabled(fileButtons[5]) || !Native.Enabled(editorButtons[3]))
                throw new Exception("An unrelated toolbar button was disabled.");
            Native.SetEnabled(fileButtons[3], true); // Editor refresh re-enabled a target.
            NativeToolbarGuard.Update(window, layoutPath, true, false);
            if (Native.Enabled(fileButtons[3])) throw new Exception("Guard did not re-disable a target.");
            NativeToolbarGuard.Update(window, layoutPath, true, true);
            if (Native.Enabled(fileButtons[1])) throw new Exception("Guest save button was not disabled.");
            NativeToolbarGuard.Update(window, layoutPath, true, false);
            if (!Native.Enabled(fileButtons[1])) throw new Exception("Host save button was not restored after a role change.");
            NativeToolbarGuard.Update(window, layoutPath, true, true);
            NativeToolbarGuard.Update(window, layoutPath, false, false);
            if (!Native.Enabled(fileButtons[3]) || Native.Enabled(fileButtons[4]) || !Native.Enabled(editorButtons[4]))
                throw new Exception("Original button states were not preserved on disconnect.");
            if (!Native.Enabled(fileButtons[1])) throw new Exception("Guest save button was not restored after disconnect.");
            Native.SetEnabled(fileButtons[1], false);
            NativeToolbarGuard.Update(window, layoutPath, true, true);
            NativeToolbarGuard.Update(window, layoutPath, false, false);
            if (Native.Enabled(fileButtons[1])) throw new Exception("Previously disabled save button was enabled on disconnect.");
            Native.SetEnabled(fileButtons[1], true);
            int claims = 0, leaves = 0;
            var nav = terrainButtons[1];
            var navAction = Native.DefaultNavAction(nav);
            Native.MakeNavCheckable(navAction, true);
            Native.Resize(window, 2500, 820);
            Native.Show(terrainBar); Native.Show(nav); Native.ProcessEvents(0);
            void Nav(NavigationMode mode, bool guest)
            {
                NativeToolbarGuard.ConfigureNavigation(mode, () => claims++, () => leaves++);
                NativeToolbarGuard.Update(window, layoutPath, true, guest);
            }
            Nav(NavigationMode.Available, true);
            var request = (IntPtr)typeof(NativeToolbarGuard).GetMethod("FindRequest", BindingFlags.NonPublic | BindingFlags.Static)
                .Invoke(null, new object[]{ nav });
            if (request == IntPtr.Zero || !Native.Enabled(request) || Native.NavHidden(request) ||
                Native.Enabled(nav) || Native.NavActionEnabled(navAction))
                throw new Exception("Idle navigation must request ownership before entering the tool. originalHidden=" +
                    Native.NavHidden(nav) + ", originalEnabled=" + Native.Enabled(nav) + ", actionEnabled=" + Native.NavActionEnabled(navAction) +
                    ", request=" + (request == IntPtr.Zero ? "missing" : ("hidden:" + Native.NavHidden(request) + ", enabled:" + Native.Enabled(request))));
            Native.Resize(window, 180, 400); Native.ProcessEvents(0);
            Nav(NavigationMode.Available, true);
            if (Native.NavHidden(nav) && !Native.NavHidden(request)) throw new Exception("Navigation request outlived a collapsed button.");
            Native.Resize(window, 2500, 820); Native.ProcessEvents(0);
            Nav(NavigationMode.Available, true);
            if (Native.NavHidden(nav) || Native.NavHidden(request)) throw new Exception("Navigation failed to recover from resize.");
            Native.Click(request);
            Nav(NavigationMode.Available, true);
            if (claims != 1 || !Native.NavHidden(request) || Native.NavChecked(nav)) throw new Exception("Request entered native mode before permission.");
            Nav(NavigationMode.Locked, false);
            Native.Click(nav);
            if (Native.Enabled(nav) || Native.NavActionEnabled(navAction) || !Native.NavHidden(request) ||
                Native.NavChecked(nav) || !Native.Enabled(fileButtons[1])) throw new Exception("Host was not locked while a guest edits.");
            Nav(NavigationMode.Editing, true);
            Nav(NavigationMode.Editing, true);
            if (!Native.Enabled(nav) || !Native.NavActionEnabled(navAction) || !Native.NavChecked(nav) || Native.Enabled(fileButtons[1]))
                throw new Exception("Guest grant failed to select the navigation tool or enabled Save.");
            Native.Click(nav); Nav(NavigationMode.Editing, true);
            if (leaves != 1) throw new Exception("Leaving the navigation tool did not start handoff.");
            Nav(NavigationMode.Locked, true);
            if (Native.Enabled(nav) || Native.NavActionEnabled(navAction) || !Native.NavHidden(request))
                throw new Exception("Guest tool should be disabled while another person edits.");
            // Build 26566104 sends a toolbar command without ever checking
            // its QAction. The engine mode, not the check state, owns the lease.
            Native.MakeNavCheckable(navAction, false);
            bool engineMode = false;
            void CommandNav()
            {
                NativeToolbarGuard.ConfigureNavigation(NavigationMode.Editing, () => claims++, () => leaves++, () => engineMode);
                NativeToolbarGuard.Update(window, layoutPath, true, false);
            }
            CommandNav();
            engineMode = true;
            CommandNav();
            Thread.Sleep(1050);
            CommandNav();
            if (Native.NavChecked(nav) || !Native.Enabled(nav) || leaves != 1)
                throw new Exception("A non-checkable navigation command lost its active lease.");
            engineMode = false;
            CommandNav();
            if (leaves != 2) throw new Exception("A non-checkable navigation command did not release on mode change.");
            Nav(NavigationMode.Available, false);
            if (Native.NavHidden(request)) throw new Exception("Host could not request a free tool.");
            NativeToolbarGuard.ConfigureNavigation(NavigationMode.Default, null, null);
            NativeToolbarGuard.Update(window, layoutPath, false, false);
            if (!Native.Enabled(nav) || !Native.NavActionEnabled(navAction) || !Native.NavHidden(request))
                throw new Exception("Native navigation button was not restored after leaving.");
            Console.WriteLine("PASS navigation request, exclusive owner and guest modes, release and restore");
            File.WriteAllText(layoutPath, "<toolbar_buttons><button name=\"start_mission_button\"/></toolbar_buttons>");
            bool rejected = false;
            try { NativeToolbarGuard.Update(window, layoutPath, true, true); } catch (InvalidOperationException) { rejected = true; }
            if (!rejected || !Native.Enabled(fileButtons[3])) throw new Exception("Invalid layout was not rejected safely.");
        }
        finally { File.Delete(layoutPath); }
        // Check the widget's own show/close state. Its window station is always hidden.
        IntPtr closeWindow = Marshal.AllocHGlobal(4096);
        Native.Window(closeWindow, IntPtr.Zero, 0); Native.Show(closeWindow); Native.ProcessEvents(0);
        try
        {
            IntPtr closeHandle=(IntPtr)Native.WinId(closeWindow).ToUInt64();
            bool connected=true, synchronized=false; int requests=0, cancellations=0; long now=0;
            var statuses=new List<string>();
            using var guard=new NativeCloseGuard(() => connected, () => requests++, () => synchronized, () => cancellations++, statuses.Add, () => now, 1000);
            if (!guard.Tick(closeHandle,true,out var closeError)) throw new Exception("Could not install close guard: "+closeError);
            Native.SendMessage(closeHandle,0x0010,IntPtr.Zero,IntPtr.Zero);
            if (requests!=1 || !Native.Visible(closeWindow)) throw new Exception("Initial close was not held for sync.");
            Native.SendMessage(closeHandle,0x0010,IntPtr.Zero,IntPtr.Zero);
            if (requests!=1) throw new Exception("Repeated close started multiple sync requests.");
            synchronized=true; now=1;
            if (!guard.Tick(closeHandle,true,out closeError)) throw new Exception(closeError);
            for (int i=0;i<20 && Native.Visible(closeWindow);i++) { Native.ProcessEvents(0); Thread.Sleep(5); }
            if (Native.Visible(closeWindow) || cancellations!=1) throw new Exception("A completed sync did not release the close.");
            IntPtr timeoutWindow=Marshal.AllocHGlobal(4096); Native.Window(timeoutWindow,IntPtr.Zero,0); Native.Show(timeoutWindow); Native.ProcessEvents(0);
            try
            {
                IntPtr timeoutHandle=(IntPtr)Native.WinId(timeoutWindow).ToUInt64(); synchronized=false; now=4000;
                if (!guard.Tick(timeoutHandle,true,out closeError)) throw new Exception(closeError);
                Native.SendMessage(timeoutHandle,0x0010,IntPtr.Zero,IntPtr.Zero);
                now=34000;
                if (!guard.Tick(timeoutHandle,true,out closeError)) throw new Exception(closeError);
                if (!Native.Visible(timeoutWindow) || cancellations!=1 || !guard.NeedsDecision || !statuses.Any(s => s.Contains("未完成")))
                    throw new Exception("An incomplete sync did not keep the window open for a decision.");
                guard.CancelClose();
                if (guard.IsPending || cancellations!=2) throw new Exception("Cancel close did not preserve the editor.");
                connected=false;
                if (!guard.Tick(timeoutHandle,false,out closeError)) throw new Exception(closeError);
                Native.SendMessage(timeoutHandle,0x0010,IntPtr.Zero,IntPtr.Zero); Native.ProcessEvents(0);
                if (Native.Visible(timeoutWindow)) throw new Exception("Disconnected editor could not close normally.");
            }
            finally { Native.DestroyWindow(timeoutWindow); Marshal.FreeHGlobal(timeoutWindow); }
        }
        finally { Native.DestroyWindow(closeWindow); Marshal.FreeHGlobal(closeWindow); }
        Console.WriteLine("PASS: native close waits for synchronization and offers a decision when incomplete");
        Console.WriteLine("PASS: Qt menu, native room, and connection toolbar guard");
        Console.WriteLine("PASS: Qt menu and native room: input, actions, close and reopen");
    }
    finally { Native.DestroyWindow(window); }
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex);
    Environment.ExitCode = 1;
}
finally
{
    Native.DestroyApp(application);
    Marshal.FreeHGlobal(arguments); Marshal.FreeHGlobal(argument);
    Marshal.FreeHGlobal(window); Marshal.FreeHGlobal(application);
}

static class Native
{
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hwnd,uint message,IntPtr wParam,IntPtr lParam);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] public static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern bool SetDllDirectory(string path);
    [DllImport("Qt5Widgets.dll", EntryPoint = "??0QApplication@@QEAA@AEAHPEAPEADH@Z", CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr App(IntPtr self, ref int argc, IntPtr argv, int flags);
    [DllImport("Qt5Widgets.dll", EntryPoint = "??1QApplication@@UEAA@XZ", CallingConvention = CallingConvention.Cdecl)] public static extern void DestroyApp(IntPtr self);
    [DllImport("Qt5Widgets.dll", EntryPoint = "??0QMainWindow@@QEAA@PEAVQWidget@@V?$QFlags@W4WindowType@Qt@@@@@Z", CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr Window(IntPtr self, IntPtr parent, int flags);
    [DllImport("Qt5Widgets.dll", EntryPoint = "??1QMainWindow@@UEAA@XZ", CallingConvention = CallingConvention.Cdecl)] public static extern void DestroyWindow(IntPtr self);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?winId@QWidget@@QEBA_KXZ", CallingConvention = CallingConvention.Cdecl)] public static extern UIntPtr WinId(IntPtr self);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?menuBar@QMainWindow@@QEBAPEAVQMenuBar@@XZ", CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr MenuBar(IntPtr self);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?menuWidget@QMainWindow@@QEBAPEAVQWidget@@XZ", CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr MenuWidget(IntPtr self);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?setMenuWidget@QMainWindow@@QEAAXPEAVQWidget@@@Z", CallingConvention = CallingConvention.Cdecl)] public static extern void SetMenuWidget(IntPtr self, IntPtr widget);
    [DllImport("Qt5Widgets.dll", EntryPoint = "??0QWidget@@QEAA@PEAV0@V?$QFlags@W4WindowType@Qt@@@@@Z", CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr Widget(IntPtr self, IntPtr parent, int flags);
    [DllImport("Qt5Widgets.dll", EntryPoint = "??1QWidget@@UEAA@XZ", CallingConvention = CallingConvention.Cdecl)] public static extern void DestroyWidget(IntPtr self);
    [DllImport("Qt5Widgets.dll", EntryPoint = "??0QMenuBar@@QEAA@PEAVQWidget@@@Z", CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr NewMenuBar(IntPtr self, IntPtr parent);
    [DllImport("Qt5Widgets.dll", EntryPoint = "??1QMenuBar@@UEAA@XZ", CallingConvention = CallingConvention.Cdecl)] public static extern void DestroyMenuBar(IntPtr self);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?setParent@QWidget@@QEAAXPEAV1@@Z", CallingConvention = CallingConvention.Cdecl)] public static extern void SetParent(IntPtr self, IntPtr parent);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?trigger@QAction@@QEAAXXZ", CallingConvention = CallingConvention.Cdecl)] public static extern void Trigger(IntPtr action);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?text@QAction@@QEBA?AVQString@@XZ", CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr ActionText(IntPtr action, out IntPtr value);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?statusTip@QAction@@QEBA?AVQString@@XZ", CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr ActionStatusTip(IntPtr action, out IntPtr value);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?resize@QWidget@@QEAAXHH@Z", CallingConvention = CallingConvention.Cdecl)] public static extern void Resize(IntPtr widget, int width, int height);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?width@QWidget@@QEBAHXZ", CallingConvention = CallingConvention.Cdecl)] public static extern int WidgetWidth(IntPtr widget);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?click@QAbstractButton@@QEAAXXZ", CallingConvention = CallingConvention.Cdecl)] public static extern void Click(IntPtr button);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?defaultAction@QToolButton@@QEBAPEAVQAction@@XZ")] public static extern IntPtr DefaultNavAction(IntPtr button);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?setCheckable@QAction@@QEAAX_N@Z")] public static extern void MakeNavCheckable(IntPtr action, [MarshalAs(UnmanagedType.I1)] bool value);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?isChecked@QAbstractButton@@QEBA_NXZ")] [return:MarshalAs(UnmanagedType.I1)] public static extern bool NavChecked(IntPtr button);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?isHidden@QWidget@@QEBA_NXZ")] [return:MarshalAs(UnmanagedType.I1)] public static extern bool NavHidden(IntPtr button);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?isEnabled@QAction@@QEBA_NXZ")] [return:MarshalAs(UnmanagedType.I1)] public static extern bool NavActionEnabled(IntPtr action);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?show@QWidget@@QEAAXXZ", CallingConvention = CallingConvention.Cdecl)] public static extern void Show(IntPtr widget);
    [DllImport("Qt5Widgets.dll", EntryPoint = "??0QDockWidget@@QEAA@PEAVQWidget@@V?$QFlags@W4WindowType@Qt@@@@@Z", CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr NewDock(IntPtr dock, IntPtr parent, int flags);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?addDockWidget@QMainWindow@@QEAAXW4DockWidgetArea@Qt@@PEAVQDockWidget@@@Z", CallingConvention = CallingConvention.Cdecl)] public static extern void AddDock(IntPtr window, int area, IntPtr dock);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?raise@QWidget@@QEAAXXZ", CallingConvention = CallingConvention.Cdecl)] public static extern void Raise(IntPtr widget);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?isVisible@QWidget@@QEBA_NXZ", CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] public static extern bool Visible(IntPtr widget);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?height@QWidget@@QEBAHXZ", CallingConvention = CallingConvention.Cdecl)] public static extern int Height(IntPtr widget);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?x@QWidget@@QEBAHXZ", CallingConvention = CallingConvention.Cdecl)] public static extern int X(IntPtr widget);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?close@QWidget@@QEAA_NXZ", CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] public static extern bool CloseWidget(IntPtr widget);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?setText@QLineEdit@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)] public static extern void SetLineText(IntPtr line, ref IntPtr text);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?setPlainText@QPlainTextEdit@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)] public static extern void SetPlainText(IntPtr widget, ref IntPtr text);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?echoMode@QLineEdit@@QEBA?AW4EchoMode@1@XZ", CallingConvention = CallingConvention.Cdecl)] public static extern int EchoMode(IntPtr line);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?setCurrentIndex@QComboBox@@QEAAXH@Z", CallingConvention = CallingConvention.Cdecl)] public static extern void SelectCombo(IntPtr combo, int index);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?setCurrentIndex@QTabBar@@QEAAXH@Z", CallingConvention = CallingConvention.Cdecl)] public static extern void SelectTab(IntPtr tab, int index);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?count@QTabBar@@QEBAHXZ", CallingConvention = CallingConvention.Cdecl)] public static extern int TabCount(IntPtr tab);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?wordWrap@QLabel@@QEBA_NXZ", CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] public static extern bool WordWrap(IntPtr label);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?addToolBar@QMainWindow@@QEAAPEAVQToolBar@@AEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr AddToolbar(IntPtr window, ref IntPtr title);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?addAction@QToolBar@@QEAAPEAVQAction@@AEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr AddToolbarAction(IntPtr toolbar, ref IntPtr title);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?addWidget@QToolBar@@QEAAPEAVQAction@@PEAVQWidget@@@Z", CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr AddToolbarWidget(IntPtr toolbar, IntPtr widget);
    [DllImport("Qt5Widgets.dll", EntryPoint = "??0QToolButton@@QEAA@PEAVQWidget@@@Z", CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr NewToolButton(IntPtr memory, IntPtr parent);
    [DllImport("ucrtbase.dll", EntryPoint = "malloc", CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr Malloc(UIntPtr size);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?widgetForAction@QToolBar@@QEBAPEAVQWidget@@PEAVQAction@@@Z", CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr WidgetForAction(IntPtr toolbar, IntPtr action);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?isEnabled@QWidget@@QEBA_NXZ", CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] public static extern bool Enabled(IntPtr widget);
    [DllImport("Qt5Widgets.dll", EntryPoint = "?setEnabled@QWidget@@QEAAX_N@Z", CallingConvention = CallingConvention.Cdecl)] public static extern void SetEnabled(IntPtr widget, [MarshalAs(UnmanagedType.I1)] bool value);
    [DllImport("Qt5Core.dll", EntryPoint = "?setObjectName@QObject@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)] public static extern void SetObjectName(IntPtr obj, ref IntPtr value);
    [DllImport("Qt5Core.dll", EntryPoint = "?fromUtf16@QString@@SA?AV1@PEBGH@Z", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)] public static extern IntPtr FromUtf16(out IntPtr text, [MarshalAs(UnmanagedType.LPWStr)] string value, int length);
    [DllImport("Qt5Core.dll", EntryPoint = "??1QString@@QEAA@XZ", CallingConvention = CallingConvention.Cdecl)] public static extern void DestroyString(ref IntPtr value);
    [DllImport("Qt5Core.dll", EntryPoint = "?sendPostedEvents@QCoreApplication@@SAXPEAVQObject@@H@Z", CallingConvention = CallingConvention.Cdecl)] public static extern void SendPostedEvents(IntPtr receiver, int eventType);
    [DllImport("Qt5Core.dll", EntryPoint = "?processEvents@QCoreApplication@@SAXV?$QFlags@W4ProcessEventsFlag@QEventLoop@@@@@Z", CallingConvention = CallingConvention.Cdecl)] public static extern void ProcessEvents(int flags);
}

namespace ForgeLink.Editor
{
    internal static class Log
    {
        public static string LastNotice;
        public static void Write(string message) { LastNotice = message; FileOnly(message); }
        public static void FileOnly(string message) => Console.WriteLine(message);
    }
}

sealed class FakeAi : INativeAiModel
{
    private readonly string[] remarks = { "对话备注", "对话备注" }, messages = { "", "" }, images = { "", "" },
        urls = { "", "" }, keys = { "", "" }, apiModels = { "", "" };
    public string Status => "已连接";
    public string Scene => "测试场景";
    public string Conversation => "你好";
    public string[] ConversationMessages => new[] { "AI：你好" };
    public string[] ChatTitles => new[] { "对话一", "对话二" };
    public int SelectedChat { get; set; }
    public string ChatRemark { get => remarks[SelectedChat]; set => remarks[SelectedChat] = value; }
    public int NewChats;
    public int Clears, Picks, LastPickChat = -1;
    public string Message { get => messages[SelectedChat]; set => messages[SelectedChat] = value; }
    public string ImagePath { get => images[SelectedChat]; set => images[SelectedChat] = value; }
    public string BoxMin { get; set; } = "0,0,0";
    public string BoxMax { get; set; } = "10,10,10";
    public string[] Providers => new[] { "Codex 直连", "第三方 API" };
    public int SelectedProvider { get; set; }
    public string ApiBaseUrl { get => urls[SelectedChat]; set => urls[SelectedChat] = value; }
    public string ApiKey { get => keys[SelectedChat]; set => keys[SelectedChat] = value; }
    public string ApiModel { get => apiModels[SelectedChat]; set => apiModels[SelectedChat] = value; }
    public bool IsConnected => false;
    public bool IsRecording { get; private set; }
    public bool IsTaskRunning => Running;
    public string RecordButtonText => IsRecording ? "结束记录" : "开始记录";
    public string ActionButtonText => Running && string.IsNullOrWhiteSpace(Message) ? "暂停" : "发送";
    public bool Running;
    public string[] Models => new[] { "默认模型", "模型 A", "模型 B" };
    public int SelectedModel { get; set; }
    public string[] Efforts => new[] { "推理：中", "推理：高" };
    public int SelectedEffort { get; set; }
    public string[] Speeds => new[] { "速度：标准", "⚡ 快速" };
    public int SelectedSpeed { get; set; }
    public string LastSent;
    public int Pauses;
    public int Summaries;
    public void Connect() { }
    public void NewChat() { NewChats++; }
    public void SaveChatRemark() { }
    public void Disconnect() { }
    public void SelectImage() { }
    public void PasteImage() { }
    public void AttachImage(string path) { ImagePath = path; }
    public void PickBox() { Picks++; LastPickChat = SelectedChat; }
    public void SelectBox() { }
    public void ClearBox() { Clears++; }
    public void SetBox() { }
    public void Pause() { Pauses++; Running = false; }
    public void Resume() { }
    public void ToggleRecording() { IsRecording = !IsRecording; }
    public void SummarizeRecording() { Summaries++; }
    public void Send() { LastSent = Message; Message = ""; Running = true; }
    public void ActivateAction() { if (ActionButtonText == "暂停") Pause(); else Send(); }
}

sealed class FakeRoom : INativeRoomModel, INavigationRoomModel
{
    public bool ShowNavigation { get; set; }
    public bool CanToggleNavigation { get; set; }
    public int NavToggles;
    public string NavigationLabel => NavToggles == 1 ? "结束编辑并同步导航网格" : "申请编辑导航网格";
    public void ToggleNavigation() => NavToggles++;
    public string CloseWaitLabel => "继续等待同步";
    public string CloseSaveLabel => "保存后关闭";
    public string CloseCancelLabel => "取消关闭";
    public string RoomCode { get; set; } = "";
    public string Scene { get; set; } = "场景：test";
    public string Status { get; set; } = "准备就绪";
    public string Members { get; set; } = "房间成员：0 / 6（未连接）";
    public string Capability { get; set; } = "物件材质：未连接";
    public string CloseProgress { get; set; } = "";
    public bool ClosePending { get; set; }
    public bool CloseNeedsDecision { get; set; }
    public bool CanOpenDownloaded { get; set; }
    public int Copy, Paste, Host, Join, Disconnect, OpenDownloaded;
    public void ExecuteCopyCode() => Copy++;
    public void ExecutePasteCode() { Paste++; RoomCode = "pasted-code"; }
    public void ExecuteHost() { Host++; RoomCode = "hosted-code"; }
    public void ExecuteJoin() => Join++;
    public void ExecuteDisconnect() => Disconnect++;
    public void ExecuteOpenDownloaded() => OpenDownloaded++;
    public void ExecuteContinueClose() { }
    public void ExecuteCloseWithSavePrompt() { }
    public void ExecuteCancelClose() { }
}
