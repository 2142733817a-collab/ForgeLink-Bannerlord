using System;
using System.IO;
using System.Linq;
using static System.IntPtr;
using static ForgeLink.Editor.SoloSave.Qt;
using static ForgeLink.Editor.SoloSave.QtTestApi;
using static ForgeLink.Editor.SoloSave.SettingsWindow;

namespace ForgeLink.Editor.SoloSave
{
    internal static partial class Program
    {
        private sealed class Room : INativeRoomModel
        {
            public string RoomCode { get; set; } = "创建房间";
            public string Status => "创建房间前请先保存当前地图；加入者将下载临时地图。";
            public string Scene => "场景：castle_01";
            public string Members => "房间成员：0 / 6（未连接）";
            public string Capability { get; set; } = "物件及地表材质：未连接，不同步。\n地形高度：未连接，不同步。";
            public string CloseProgress => "";
            public string CloseWaitLabel => "继续等待同步";
            public string CloseSaveLabel => "保存后关闭";
            public string CloseCancelLabel => "取消关闭";
            public bool ClosePending => false;
            public bool CloseNeedsDecision => false;
            public bool CanOpenDownloaded => true;
            public void ExecuteHost() { }
            public void ExecuteJoin() { }
            public void ExecuteDisconnect() { }
            public void ExecuteCopyCode() { }
            public void ExecutePasteCode() { }
            public void ExecuteOpenDownloaded() { }
            public void ExecuteContinueClose() { }
            public void ExecuteCloseWithSavePrompt() { }
            public void ExecuteCancelClose() { }
        }

        // Use an isolated copy. Never persist test choices into an installed module.
        private static void TestLanguages(IntPtr window, string output, string module)
        {
            var root = Path.Combine(output, "locale-" + Guid.NewGuid().ToString("N"));
            var data = Directory.CreateDirectory(Path.Combine(root, "ModuleData")).FullName;
            foreach (var file in Directory.GetFiles(Path.Combine(module, "ModuleData"), "*.tsv"))
                File.Copy(file, Path.Combine(data, Path.GetFileName(file)));
            var entries = File.ReadAllLines(Path.Combine(data, "ForgeTools.tsv")).Where(l => !l.StartsWith("#")).Select(l => l.Split('\t')).ToArray();
            Assert(entries.Length >= 200 && entries.All(f => f.Length == 8 && f.All(t => !string.IsNullOrWhiteSpace(t))) &&
                entries.Select(f => f[0]).Distinct().Count() == entries.Length, "complete and unique UI catalog");
            foreach (var caption in new[] { "申请编辑导航网格", "结束编辑并同步导航网格", "导航网格：正在交接", "导航网格：其他成员正在编辑",
                "导航网格：可编辑", "导航网格：暂停同步，请保留本地地图" })
                Assert(entries.Any(e => e[0] == caption), "missing navigation caption " + caption);
            var counts = entries.Where(e => e[0].Contains("{0}")).ToArray();
            Assert(counts.Length >= 7, "room counters and download templates present");
            foreach (var row in counts)
                foreach (var item in row)
                    for (int i = 0; i < 4; i++)
                        if (row[0].Contains("{" + i + "}") != item.Contains("{" + i + "}"))
                            throw new Exception("Missing counter in " + item);
            var settings = new Settings();
            var bar = GetMenu(window);
            var langFile = Path.Combine(root, "AutoSave", "Language.txt");
            Assert(UiLanguage.Index("fr-CA") == 6 && UiLanguage.Index("KO_kr") == 5 &&
                UiLanguage.Index("../ru") == 0, "regional language codes and invalid paths");
            UiLanguage.Load(root, "xx", Console.WriteLine);
            Assert(UiLanguage.Active == "en" && UiLanguage.DictionaryPath == null, "unknown culture uses English");
            Assert(QtCaption.Shorten("a\u0301bcdef", 3, x => x.Length) == "a\u0301…" &&
                QtCaption.Shorten("😀bcdef", 3, x => x.Length) == "😀…", "grapheme-safe fitting");
            var narrow = new[] { "快速烘焙", "高质量烘焙", "增量烘焙", "连接", "断开", "生成 Box", "选择 Box（Y 缩放）", "清除 Box" };
            var pairs = new[] { "自动 · 边界石多边形", "PRT 双点", "载入原版探针", "显示启用探针", "隐藏启用探针", "沿用本地探针", "显示实时阴影", "隐藏阴影对比", "另存原版光照…", "应用光照 · 保存并重开地图", "重新加载地图光照…" };
            foreach (string code in UiLanguage.Codes.Skip(1))
            {
                UiLanguage.Save(0);
                UiLanguage.Load(root, code, Console.WriteLine);
                Assert(UiLanguage.Active == code && (UiLanguage.DictionaryPath == null) == (code == "en"), code + " auto selection");
                foreach (var row in counts)
                {
                    string Expand(string message) => message.Replace("{0}", "5").Replace("{1}", "102")
                        .Replace("{2}", "2040").Replace("{3}", "93");
                    string source = Expand(row[0]);
                    if (UiLanguage.T(source) != Expand(row[UiLanguage.Index(code) - 1]))
                        throw new Exception(code + " counter mismatch " + source);
                }
                var retry = UiLanguage.T("网络中断，8 秒后重连 2/5，点击断开连接可取消。");
                Assert(retry.Contains("8") && retry.Contains("2/5") && (code == "zh-CN" || !retry.Contains("网络中断")),
                    code + " reordered status values");
                var names = NativeRoomWindow.Members("已连接协作者：1 / 5（不含房主）\n创建房间（房主）（我）\n保存设置\nSteam 延迟 87 ms");
                Assert(names.Contains("\n创建房间") && names.Contains("\n保存设置\n") && names.Contains("87 ms")
                    && names.Contains(UiLanguage.T("（房主）")), code + " player names and role markers");
                Assert(UiLanguage.T("场景：保存设置").EndsWith("保存设置") &&
                    UiLanguage.T("加入房间失败：房间码无效").EndsWith(UiLanguage.T("房间码无效")), code + " scene and join details");
                var help = UiLanguage.Native("Help");
                if (UiLanguage.DictionaryPath != null && code != "zh-CN")
                {
                    var lines = File.ReadAllLines(UiLanguage.DictionaryPath).Where(l => !l.StartsWith("#")).Select(l => l.Split('\t')).ToArray();
                    Assert(lines.Length >= 200 && lines.All(f => f.Length == 3 && f.All(t => !string.IsNullOrWhiteSpace(t)) &&
                        f[1].Contains("%1") == f[2].Contains("%1")), code + " native dictionary");
                    var audit = QtCaption.Measure(window, width => lines.Select(f =>
                        string.Join("\t", f[0], f[1], f[2], width(f[1]), width(f[2]))).ToArray());
                    File.WriteAllLines(Path.Combine(output, code + "-widths.tsv"), audit);
                }
                Set(Actions(bar)[8], help, SetActionTextForTest);
                Assert(HelpIndex(Actions(bar)) == 8, code + " translated Help anchor");
                foreach (var name in new[] { "Scene Bake", "Probe Operations", "Save-Load", "Load From Local", "Save To Local",
                    "Show Active Probes", "Selection Tools", "Visibility Tools", "Scene Saving" })
                    if (!UiLanguage.Matches(UiLanguage.Native(name), name, null) ||
                        (code != "en" && UiLanguage.Native(name) == name)) throw new Exception(code + " anchor: " + name);
                var ui = new SettingsWindow();
                void Tick() => ui.Tick(window, bar, settings, "上次自动保存  14:52:10", _ => { });
                Tick(); Events();
                var action = Part(bar, "QAction", "Action");
                Assert(Get(action, ActionText) == UiLanguage.T("保存设置"), code + " menu item");
                Trigger(action); Events(); Tick();
                var dialog = Part(window, "QDialog", "Dialog");
                var list = Part(dialog, "QComboBox", "Language");
                var buttons = Part(dialog, "QDialogButtonBox", "Buttons");
                var ok = Button(buttons, Ok);
                Assert(Visible(dialog) && Width(dialog) <= 420, code + " dialog width " + Width(dialog));
                Screenshot(dialog, Path.Combine(output, code + ".png"));
                foreach (var name in narrow.Concat(pairs))
                {
                    int limit = pairs.Contains(name) ? 112 : name.EndsWith("烘焙") ? 68 : 70;
                    var text = UiLanguage.Compact(name);
                    var fitted = QtCaption.Fit(ok, text, limit);
                    if (fitted != text) throw new Exception(code + " unexpectedly shortened " + name + " -> " + fitted);
                    if (fitted.Length == 0 || QtCaption.Fit(ok, fitted, limit) != fitted) throw new Exception(code + " overflow " + name);
                }
                var token = new string('W', 100);
                var wrapped = QtCaption.Wrap(ok, token, 90);
                Assert(wrapped.Contains("\u200B") && wrapped.Replace("\u200B", "") == token &&
                    wrapped.Split('\u200B').All(part => QtCaption.Fit(ok, part, 90) == part), code + " unbroken label width");
                var shortWord = QtCaption.Wrap(ok, "WWWWWWWW", 40);
                Assert(shortWord.Contains("\u200B") && shortWord.Replace("\u200B", "") == "WWWWWWWW" &&
                    shortWord.Split('\u200B').All(part => QtCaption.Fit(ok, part, 40) == part), code + " wide short word");
                Assert(QtCaption.Fit(ok, new string('W', 200), 68).EndsWith("…"), code + " long words elided");
                int choice = UiLanguage.Index(code);
                SetCurrentIndex(list, choice);
                Click(Button(buttons, Cancel)); Events(); Tick();
                Assert(CurrentIndex(list) == 0 && UiLanguage.Selection == 0, code + " cancel restores language");
                Trigger(action); Events(); Tick();
                SetCurrentIndex(list, choice);
                Click(ok); Events(); Tick();
                Assert(File.ReadAllText(langFile).Trim() == code, code + " persists on OK");
                ui.Close(window, bar); Posted(Zero, 52); Events();
                UiLanguage.Load(root, "xx", Console.WriteLine);
                Assert(UiLanguage.Active == code, code + " override survives restart");
                var room = new Room();
                NativeRoomWindow.Open(window, room);
                Events();
                NativeRoomWindow.Tick(window, room);
                var panel = Child(window, "QDialog", "ForgeLink.NativeRoom.dialog");
                Assert(Visible(panel) && Width(panel) == 420 && room.RoomCode == "创建房间", code + " room width and raw input");
                room.RoomCode = "";
                NativeRoomWindow.Tick(window, room);
                Events();
                Screenshot(panel, Path.Combine(output, code + "-room.png"));
                room.Capability = "物件材质：已就绪\n地表材质：约每秒同步一次\n地形高度：约每秒同步一次";
                NativeRoomWindow.Tick(window, room); Events();
                var translated = UiLanguage.T(room.Capability);
                Assert(Width(panel) == 420 && translated.Split('\n').Length == 3 &&
                    (code == "zh-CN" || (!translated.Contains("地表材质") && !translated.Contains("地形高度"))),
                    code + " height and material progress lines");
                Screenshot(panel, Path.Combine(output, code + "-terrain.png"));
                room.Capability = "物件材质：已就绪\n地表材质：有未同步的修改\n地形高度：有未同步的修改";
                NativeRoomWindow.Tick(window, room); Events();
                Assert(Width(panel) == 420 && (code == "zh-CN" || !UiLanguage.T(room.Capability).Contains("未同步的修改")),
                    code + " height and paint conflict labels");
                NativeRoomWindow.Close(window); Posted(Zero, 52); Events();
            }
        }

        [System.Runtime.InteropServices.DllImport("Qt5Widgets.dll", EntryPoint = "?setText@QAction@@QEAAXAEBVQString@@@Z", CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
        private static extern void SetActionTextForTest(IntPtr obj, ref IntPtr text);
    }
}
