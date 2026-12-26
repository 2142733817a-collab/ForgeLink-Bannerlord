using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using TaleWorlds.MountAndBlade;
using TaleWorlds.ScreenSystem;
using static System.IntPtr;

namespace ForgeLink.Editor.SoloSave
{
    internal sealed class SoloSaveController : IDisposable
    {
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly SettingsWindow ui = new SettingsWindow();
        private readonly EditorInput input = new EditorInput();
        private Settings settings;
        private string game, data, config, bin, message, warning;
        private bool enabled, initialized, ticking, layerHidden, carryEdits;
        private long nextPoll, nextResolve, nextError;
        private AutoSaveSession session;
        private UIntPtr pointer;
        private string raw, name, moduleDirectory;
        private static SoloSaveController active;
        internal static bool Writing => active?.session?.IsWriting == true;

        private static SaveMode Mode => SaveModes.Resolve(HostedRoom.IsRunning, Session.IsActive,
            Session.IsReady, Session.HasJoinedGuests, MapBootstrap.Busy,
            GuestReconnect.Pending || GuestRecovery.IsPending || DepartureCheckpoint.IsPending ||
            RoomUI.DisconnectPending || DisconnectSave.IsWriteInProgress ||
            (AutoBackup.IsWorking && !HostedRoom.IsRunning), SteamRelay.Active);

        internal void Start(string editorBin, string moduleRoot)
        {
            try
            {
                bin = editorBin;
                game = Path.GetFullPath(Path.Combine(bin, "..", ".."));
                data = Path.Combine(moduleRoot, "AutoSave");
                if (Directory.Exists(data) && (File.GetAttributes(data) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("自动保存目录是链接");
                config = Path.Combine(data, "Settings.xml");
                try { settings = Settings.LoadOrMigrate(config, Path.Combine(game, "Modules", "EditorChinese", "AutoSave", "Settings.xml")); }
                catch (Exception error)
                {
                    settings = new Settings(enabled: false);
                    message = "设置读取失败，请重新设置并确认";
                    Log("设置读取失败 " + error);
                }
                ScreenLayer.OnLayerActiveStateChanged += LayerChanged;
                active = this;
                enabled = true;
            }
            catch (Exception error) { Log("初始化失败 " + error.Message); }
        }

        private void LayerChanged(ScreenLayer layer)
        {
            if (layer?.GetType().FullName == "TaleWorlds.MountAndBlade.View.Screens.SceneEditorLayer")
                layerHidden = !layer.IsActive;
        }

        internal void Tick()
        {
            if (!enabled || ticking || clock.ElapsedMilliseconds < nextPoll) return;
            long now = clock.ElapsedMilliseconds;
            nextPoll = now + 100;
            ticking = true;
            try
            {
                if (layerHidden || !MBEditor.IsEditModeOn || MBEditor.IsEditorMissionOn())
                {
                    ForgetScene();
                    nextPoll = now + 500;
                    return;
                }
                if (!initialized)
                {
                    if (!Qt.Ready) return;
                    try { Qt.Verify(bin); }
                    catch (Exception error) { enabled = false; Log(error.Message); return; }
                    initialized = true;
                    Log("已加载单机保存设置，启用 " + settings.Enabled + "，间隔 " + settings.Minutes + " 分钟");
                }
                var mode = Mode;
                if (mode != SaveMode.Solo) ForgetScene();
                if (!Qt.Editor(out var root, out var bar))
                {
                    nextPoll = now + 500;
                    return;
                }
                bool pause = GpuBake.BlocksSoloSave || EditorTick.ClosePending;
                string status = settings.Enabled && pause ? "正在烘焙或等待应用光照，暂缓自动保存。" :
                    message ?? session?.Status ?? (settings.Enabled ? "新场景请先手动保存一次" : "自动保存已关闭");
                bool configuring = ui.Tick(root, bar, settings, status, Apply, mode);
                if (warning != null) { Qt.Warn(root, warning); warning = null; }
                if (mode != SaveMode.Solo || !settings.Enabled) return;
                bool activity = input.Sample(out bool busy);
                var scene = PrtScenePath.Visible();
                if (scene == null || scene.Pointer == UIntPtr.Zero || !scene.IsLoadingFinished() ||
                    !scene.IsEditorScene() || scene.IsDefaultEditorScene())
                {
                    ForgetScene();
                    return;
                }

                string activeName = scene.GetName(), module = scene.GetModulePath();
                if (pointer != scene.Pointer || name != activeName || raw != module)
                {
                    ForgetScene();
                    pointer = scene.Pointer;
                    name = activeName;
                    raw = module;
                }
                if (session == null)
                {
                    if (now < nextResolve) return;
                    nextResolve = now + 3000;
                    var map = PrtScenePath.Resolve(scene);
                    var target = SceneFiles.Resolve(game, data, map?.Module, name, out var reason);
                    if (target == null) { message = reason; return; }
                    message = null;
                    moduleDirectory = target.ModuleDir;
                    session = new AutoSaveSession(target, settings, now, scene.RootEntityCount, Log, text => warning = text);
                }
                bool allowed = false;
                if (!pause && !configuring && session.NeedsSaveCheck(now))
                {
                    var saveAction = Qt.Child(root, "QAction", "actionSave_Scene");
                    allowed = saveAction != Zero && Qt.CanTrigger(saveAction) && Qt.Enabled(root);
                }
                session.Tick(now, scene.RootEntityCount, carryEdits || (activity && !configuring),
                    busy || configuring || pause, allowed, RequestSave, scene.ContainsTerrain, StillCurrent);
                carryEdits = false;
            }
            catch (Exception error)
            {
                if (now >= nextError) { Log("运行出错 " + error); nextError = now + 30000; }
                warning = "无法执行自动保存，请检查保存设置";
                nextPoll = now + 1500;
            }
            finally { ticking = false; }
        }

        private bool StillCurrent()
        {
            if (layerHidden || Mode != SaveMode.Solo || GpuBake.BlocksSoloSave || EditorTick.ClosePending)
                return false;
            var scene = PrtScenePath.Visible();
            return scene != null && scene.Pointer == pointer && scene.IsLoadingFinished() && scene.IsEditorScene()
                && !scene.IsDefaultEditorScene() && PrtScenePath.Resolve(scene)?.Is(moduleDirectory, name) == true;
        }

        private static bool RequestSave(bool quiet, out bool hidden)
        {
            return QuietProgress.Save(quiet, MBTestRun.SaveScene, out hidden);
        }

        private void Apply(Settings next)
        {
            if (Mode != SaveMode.Solo) return;
            try { next.Save(config); }
            catch (Exception error)
            {
                message = "设置写入失败，仍使用原设置";
                Log("无法写入设置 " + error.Message);
                throw;
            }
            carryEdits = next.Enabled && session != null && session.HasPendingEdits;
            session?.Dispose();
            session = null;
            nextResolve = 0;
            settings = next;
            message = null;
            if (!settings.Enabled) ForgetScene();
            Log("已应用设置，启用 " + next.Enabled + "，间隔 " + next.Minutes + " 分钟，空闲 " + next.IdleSeconds
                + " 秒，隐藏进度窗 " + next.Quiet + "，备份 " + next.Backup);
        }

        private void ForgetScene()
        {
            session?.Dispose();
            session = null;
            carryEdits = false;
            moduleDirectory = name = raw = null;
            pointer = UIntPtr.Zero;
            nextResolve = 0;
            if (settings != null && settings.Enabled) message = null;
        }

        public void Dispose()
        {
            enabled = false;
            ScreenLayer.OnLayerActiveStateChanged -= LayerChanged;
            try
            {
                ForgetScene();
                if (initialized && Qt.Ready && Qt.Editor(out var root, out var bar)) ui.Close(root, bar);
            }
            catch (Exception error) { Log("退出清理 " + error.Message); }
            if (active == this) active = null;
        }

        private void Log(string line)
        {
            Editor.Log.FileOnly("单机保存 " + line);
            try
            {
                if (data == null || Directory.Exists(data) && (File.GetAttributes(data) & FileAttributes.ReparsePoint) != 0) return;
                Directory.CreateDirectory(data);
                string path = Path.Combine(data, "AutoSave.log");
                if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return;
                if (File.Exists(path) && new FileInfo(path).Length > 1024 * 1024)
                    File.WriteAllText(path, "");
                File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + line + Environment.NewLine, Encoding.UTF8);
            }
            catch { /* A read-only log must not affect editing or translation. */ }
        }
    }
}
