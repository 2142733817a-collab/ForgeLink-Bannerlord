using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using static System.IntPtr;
using static ForgeLink.Editor.SoloSave.Qt;
using static ForgeLink.Editor.SoloSave.QtTestApi;
using static ForgeLink.Editor.SoloSave.SettingsWindow;

namespace ForgeLink.Editor.SoloSave
{
    internal static partial class Program
    {
        private static void Assert(bool value, string message)
        {
            if (!value) throw new Exception(message);
            Console.WriteLine("PASS  " + message);
        }

        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                string bin = Path.GetFullPath(args[0]), output = Path.GetFullPath(args[1]);
                Directory.CreateDirectory(output);
                RunCoreTests(output);
                Verify(bin);
                if (!SetDllDirectory(bin)) throw new Exception("SetDllDirectory failed");
                Environment.SetEnvironmentVariable("QT_QPA_PLATFORM_PLUGIN_PATH", Path.Combine(bin, "platforms"));
                if (Environment.GetEnvironmentVariable("FORGELINK_QT_ISOLATED") != "1")
                    Environment.SetEnvironmentVariable("QT_QPA_PLATFORM", "offscreen");
                var app = Marshal.AllocHGlobal(4096);
                var window = Marshal.AllocHGlobal(4096);
                var arg = Marshal.StringToHGlobalAnsi("ForgeLinkSoloSaveTest");
                var argv = Marshal.AllocHGlobal(IntPtr.Size * 2);
                Marshal.WriteIntPtr(argv, arg);
                Marshal.WriteIntPtr(argv, IntPtr.Size, Zero);
                int argc = 1;
                NewApp(app, ref argc, argv, 0);
                try
                {
                    NewWindow(window, Zero, 0);
                    try
                    {
                        TestWindow(window, output);
                        if (args.Length > 2) TestLanguages(window, output, args[2]);
                    }
                    finally { DestroyWindow(window); }
                }
                finally
                {
                    DestroyApp(app);
                    Marshal.FreeHGlobal(arg); Marshal.FreeHGlobal(argv);
                    Marshal.FreeHGlobal(window); Marshal.FreeHGlobal(app);
                }
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }

        static partial void RunCoreTests(string output);

        private static void TestWindow(IntPtr window, string output)
        {
            Assert(GuiThread(), "Qt application thread");
            var bar = GetMenu(window);
            foreach (var title in new[] { "文件", "编辑", "视图", "窗口", "组件", "测试", "添加", "调试", "帮助", "ForgeTools 连接" })
                Set(bar, title, (IntPtr b, ref IntPtr text) => AddAction(b, ref text));
            Resize(window, 840, 500);
            Show(window); Events();
            var ui = new SettingsWindow();
            var settings = new Settings();
            int saved = 0;
            SaveMode mode = SaveMode.Solo;
            bool Tick() => ui.Tick(window, bar, settings, "上次自动保存  14:52:10", next => { saved++; settings = next; }, mode);
            Tick(); Events(); Tick(); Events();
            var actions = Actions(bar);
            Assert(actions.Count == 11 && Get(actions[9], ActionText) == "保存设置"
                && Get(actions[10], ActionText) == "ForgeTools 连接", "only one button, immediately after Help");
            var action = Part(bar, "QAction", "Action");
            var dialog = Part(window, "QDialog", "Dialog");
            var enable = Part(dialog, "QCheckBox", "Enabled");
            var options = Part(dialog, "QWidget", "Options");
            var minutes = Part(options, "QSpinBox", "Minutes");
            var delay = Part(options, "QSpinBox", "Idle");
            var quiet = Part(options, "QCheckBox", "Quiet");
            var backup = Part(options, "QCheckBox", "Backup");
            var buttons = Part(dialog, "QDialogButtonBox", "Buttons");
            Trigger(action); Events();
            Assert(Visible(dialog) && Tick() && ActiveModal() == dialog, "native modal opens");
            Screenshot(bar, Path.Combine(output, "menu.png"));
            Screenshot(dialog, Path.Combine(output, "dialog.png"));
            Assert(Checked(enable) && Value(minutes) == 10 && Value(delay) == 3 && Checked(quiet) && Checked(backup), "control defaults");
            Click(enable); Events();
            Assert(!Enabled(minutes) && !Enabled(quiet) && !Enabled(backup), "dependent fields disabled");
            Click(Button(buttons, Cancel)); Events(); Tick();
            Assert(!Visible(dialog) && saved == 0 && Checked(enable), "Cancel restores original values");
            Trigger(action); Click(enable); Reject(dialog); Tick();
            Assert(Checked(enable) && saved == 0, "very fast cancel does not leave hidden edits");
            Trigger(action); Events(); Tick();
            SetValue(minutes, 11); SetValue(delay, 8);
            Click(quiet); Click(backup);
            Click(Button(buttons, Ok)); Events(); Tick(); Tick();
            Assert(saved == 1 && settings.Enabled && settings.Minutes == 11 && settings.IdleSeconds == 8
                && !settings.Quiet && !settings.Backup, "OK commits once");
            Trigger(action); Events(); Tick();
            SetValue(minutes, 3); Reject(dialog); Events(); Tick();
            Assert(saved == 1 && Value(minutes) == 11, "Esc / X discards edits");
            Trigger(action); Events(); Tick();
            Click(enable); Click(Button(buttons, Ok)); Events(); Tick();
            Assert(!settings.Enabled && saved == 2, "confirmed disable");
            foreach (var state in new[] { SaveMode.RoomWaiting, SaveMode.RoomHost, SaveMode.Guest, SaveMode.Transfer, SaveMode.Recovery })
            {
                mode = state;
                Tick(); Trigger(action); Events(); Tick();
                Assert(Checked(enable) && !Enabled(enable) && !Visible(options) && !Enabled(minutes)
                    && !Visible(Button(buttons, Cancel)), "forced room mode " + state);
                if (state == SaveMode.RoomHost) Screenshot(dialog, Path.Combine(output, "room.png"));
                Click(enable); Click(Button(buttons, Ok)); Events(); Tick();
                Assert(!settings.Enabled && saved == 2 && settings.Minutes == 11, "room OK cannot persist " + state);
            }
            mode = SaveMode.Solo;
            Tick(); Trigger(action); Events(); Tick();
            Assert(!Checked(enable) && Enabled(enable) && Visible(options) && Value(minutes) == 11
                && !Checked(quiet) && !Checked(backup), "personal plan restored after disconnect");
            Click(enable); SetValue(minutes, 17); Click(Button(buttons, Ok));
            mode = SaveMode.RoomHost; Events(); Tick();
            Assert(Checked(enable) && !Enabled(enable) && saved == 2, "joining wins over stale personal confirmation");
            Trigger(action); Events(); Tick();
            mode = SaveMode.Solo; Tick(); Events();
            Assert(!Checked(enable) && Enabled(enable) && Value(minutes) == 11 && Visible(options),
                "connection lost with dialog open restores options");
            Reject(dialog); Events(); Tick();
            ui.Close(window, bar); Posted(Zero, 52); Events();
            Assert(Child(window, "QDialog", Id+"Dialog") == Zero && Actions(bar).Count == 10, "clean removal");
            Tick(); Events();
            Assert(Actions(bar).Count == 11, "can reinstall");
            ui.Close(window, bar); Posted(Zero, 52); Events();

            bool Simulate(string title, bool progress, bool expectHidden)
            {
                var w = Create(m => NewDialog(m, window, 0));
                Set(w, title, SetTitle);
                if (progress) Create(m => NewBar(m, w));
                Show(w); Events();
                bool hidden = TestAttribute(w, QuietProgress.DontShowOnScreen);
                Hide(w); DeleteLater(w); Posted(Zero, 52);
                return hidden == expectHidden;
            }

            bool ok = QuietProgress.Save(true, () => Simulate("Scene Saving", false, false)
                && Simulate("Loading", true, false) && Simulate("Scene Saving", true, true), out var filtered);
            Assert(ok && filtered, "only Scene Saving + QProgressBar is hidden");
            Assert(Simulate("Scene Saving", true, false), "manual save unchanged after automatic save");
            Assert(QuietProgress.Save(true, () => Simulate("正在保存场景", true, true), out filtered)
                && filtered, "translated save progress");
            Assert(QuietProgress.Save(false, () => Simulate("Scene Saving", true, false), out filtered)
                && !filtered, "optional normal progress");
            try { QuietProgress.Save(true, () => throw new IOException(), out _); } catch (IOException) { }
            Assert(Simulate("Scene Saving", true, false), "observer removed after exception");
        }
    }
}
