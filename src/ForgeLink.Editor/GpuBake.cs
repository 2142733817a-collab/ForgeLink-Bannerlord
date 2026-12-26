using ForgeLink.Prt;
using Newtonsoft.Json;
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;
using Path = System.IO.Path;

namespace ForgeLink.Editor
{
    internal static class GpuBake
    {
        private static BakeRun running;
        private static string status, history, sceneName, moduleDir, rawModule;
        private static UIntPtr scenePointer;
        private static bool undo, records;
        private static bool hasData, pendingReload, confirming;
        private static bool localProbes, useSavedProbes;
        private static long nextProbeCheck;
        private static bool waitingForProbes;
        private static string pendingHash;
        private static Task<string> saveDialog;
        private static string exportHash;
        private static long nextCheck;
        private static bool ticking;

        internal static bool BlocksSoloSave => ticking || running != null || waitingForProbes || confirming ||
            saveDialog != null || (pendingReload && pendingHash != null);

        private static bool BusyElsewhere => Session.IsActive || MapBootstrap.Busy || HostedRoom.IsRunning ||
            SoloSave.SoloSaveController.Writing ||
            AutoBackup.IsWorking || DisconnectSave.IsWriteInProgress || EditorTick.ClosePending;

        private static void Display(string text)
        {
            status = text;
            Log.FileOnly("GPU 烘焙 " + text);
            NativeMenu.ShowStatus("ForgeTools · " + UiLanguage.T(text));
        }

        private static void Refresh()
        {
            undo = PrtFiles.CanUndo(history);
            records = history != null && Directory.Exists(history);
            localProbes = history != null && PrtFiles.HasLocalProbes(sceneName);
            if (!localProbes) useSavedProbes = false;
        }

        private static void BindMap(PrtScenePath map)
        {
            history = moduleDir = null;
            if (map != null)
            {
                moduleDir = map.Module;
                history = PrtFiles.HistoryFor(moduleDir, map.Name);
                PrtMissionLighting.Remember(map);
            }
            Refresh();
            ReadLighting();
        }

        private static void ReadLighting()
        {
            hasData = pendingReload = confirming = false;
            pendingHash = null;
            if (history == null) return;
            var folder = Path.Combine(moduleDir, "SceneObj", sceneName);
            hasData = File.Exists(Path.Combine(folder, "prt_data.bin"));
            if (!hasData) return;
            try
            {
                if (!PrtSceneFlag.Enabled(Path.Combine(folder, "scene.xscene")))
                {
                    pendingReload = true;
                    status = "已找到光照文件，地图尚未启用。可直接应用，无需重算。";
                }
            }
            catch (Exception ex) { Log.FileOnly("读取地图光照标记失败 " + ex.Message); }
        }

        private sealed class DialogOwner : System.Windows.Forms.IWin32Window
        {
            public IntPtr Handle { get; }
            public DialogOwner(IntPtr handle) { Handle = handle; }
        }

        private static Task<string> ChooseLightingPath()
        {
            var selected = new TaskCompletionSource<string>();
            IntPtr owner;
            using (var process = Process.GetCurrentProcess()) owner = process.MainWindowHandle;
            var thread = new Thread(() =>
            {
                try
                {
                    using (var dialog = new System.Windows.Forms.SaveFileDialog
                    {
                        Title = UiLanguage.T("另存原版地图光照"),
                        FileName = "prt_data.bin", DefaultExt = "bin",
                        Filter = UiLanguage.T("原版地图光照") + " (*.bin)|*.bin", OverwritePrompt = true,
                        RestoreDirectory = true, CheckPathExists = true,
                        InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
                    })
                    {
                        var result = owner == IntPtr.Zero ? dialog.ShowDialog() : dialog.ShowDialog(new DialogOwner(owner));
                        selected.SetResult(result == System.Windows.Forms.DialogResult.OK ? dialog.FileName : null);
                    }
                }
                catch (Exception ex) { selected.TrySetException(ex); }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return selected.Task;
        }

        internal static void Tick()
        {
            if (ticking) return;
            ticking = true;
            try
            {
                long now = Stopwatch.GetTimestamp();
                if (now < nextCheck) return;
                nextCheck = now + Stopwatch.Frequency / 20;
                var scene = PrtScenePath.Visible();
                UIntPtr ptr = scene?.Pointer ?? UIntPtr.Zero;
                var name = ptr == UIntPtr.Zero ? null : scene.GetName();
                string raw = scene?.GetModulePath();
                if (scenePointer != ptr || name != sceneName || rawModule != raw)
                {
                    running?.Cancel(false);
                    saveDialog = null;
                    useSavedProbes = false;
                    NativeMenu.PrtPanel.ForceProbeBounds = false;
                    waitingForProbes = false;
                    NativeMenu.PrtPanel.StopLoading();
                    scenePointer = ptr; sceneName = name; rawModule = raw; status = null;
                    BindMap(null);
                    nextProbeCheck = 0;
                }
                // Saving a new map or finishing a mission may make its index
                // available after the initial view change, with no new HWND.
                if (scene != null && history == null && now >= nextProbeCheck)
                {
                    nextProbeCheck = now + Stopwatch.Frequency;
                    var map = PrtScenePath.Resolve(scene);
                    if (map != null) BindMap(map);
                }
                if (saveDialog != null)
                {
                    if (!saveDialog.IsCompleted) return;
                    var selected = saveDialog;
                    saveDialog = null;
                    try
                    {
                        string path = selected.GetAwaiter().GetResult();
                        if (path == null) return;
                        if (BusyElsewhere || PrtScenePath.Resolve(scene)?.Is(moduleDir, name) != true)
                            throw new IOException("地图目录已改变或正在联机、保存，请稍后重试。");
                        PrtFiles.SaveLightingCopy(moduleDir, name, exportHash, path);
                        Display("已保存原版光照 · " + path);
                    }
                    catch (Exception ex) { Display("未另存光照 · " + ex.Message); }
                    return;
                }
                if (running != null && BusyElsewhere) running.Cancel(false);
                if (confirming && BusyElsewhere) confirming = false;
                if (now >= nextProbeCheck && history != null && running == null)
                {
                    nextProbeCheck = now + Stopwatch.Frequency;
                    localProbes = PrtFiles.HasLocalProbes(sceneName);
                    if (!localProbes) useSavedProbes = false;
                }
                if (BusyElsewhere) { NativeMenu.PrtPanel.StopLoading(); waitingForProbes = false; }
                var oldChoice = NativeMenu.PrtPanel.Choice;
                bool wasTwoPoints = NativeMenu.PrtPanel.ForceProbeBounds;
                NativeMenu.PrtPanel.Tick(running?.Progress ?? status, running != null, undo, records,
                    hasData || pendingReload, pendingReload, confirming, hasData, localProbes, useSavedProbes, Dispatch);
                if (waitingForProbes && !NativeMenu.PrtPanel.LoadPending)
                {
                    waitingForProbes = false;
                    Display(NativeMenu.PrtPanel.NativeProbesReady ?
                        "原版探针已载入 · 可显示和调整，改完请保存到本地" :
                        "请重新进入 PRT 工具，展开「保存与加载」从本地加载探针。");
                }
                if (oldChoice != NativeMenu.PrtPanel.Choice && running == null) status = null;
                if (wasTwoPoints != NativeMenu.PrtPanel.ForceProbeBounds && running == null)
                    Display(wasTwoPoints ? "自动范围 · 3 块以上同类边界石围成多边形，边界外不布点" :
                        "PRT 双点 · 使用两个 prt_border_probe 的位置和高度");
                var task = running;
                if (task == null || !task.Work.IsCompleted) return;
                running = null;
                bool success = false;
                try
                {
                    task.Work.GetAwaiter().GetResult();
                    if (task.Cancelled) throw new OperationCanceledException();
                    if (ptr != task.Pointer || task.Files.Scene != name || BusyElsewhere)
                        throw new InvalidOperationException("编辑环境已改变，未写回烘焙。");
                    task.Publish(scene);
                    success = true;
                    hasData = true;
                    if (!task.Extract)
                    {
                        // Even an identical incremental result can follow a
                        // mission preview that discarded the editor's GI state.
                        pendingReload = true;
                        pendingHash = task.Files.NewHash;
                    }
                    Display(task.Message());
                }
                catch (OperationCanceledException) { Display("已取消，保留原烘焙。"); }
                catch (Exception e)
                {
                    Log.FileOnly("GPU 任务失败 " + e);
                    Display("未写回 · " + e.Message);
                }
                finally
                {
                    task.Close(success);
                    Refresh();
                }
            }
            finally { ticking = false; }
        }

        private static void Dispatch(BakeCommand command, BakeChoice choice)
        {
            try
            {
                if (command == BakeCommand.Cancel) { running?.Cancel(false); return; }
                if (running != null) return;
                bool confirmed = confirming && command == BakeCommand.ConfirmReload;
                confirming = false;
                if (command == BakeCommand.CancelReload || (command == BakeCommand.ConfirmReload && !confirmed)) return;
                if (command == BakeCommand.ShadowsOn || command == BakeCommand.ShadowsOff)
                {
                    // This is a view setting. Never change the atmosphere, sun
                    // direction, per-light shadow flags or scene files to preview.
                    var view = MBEditor.GetEditorSceneView();
                    if (view == null || view.Pointer == UIntPtr.Zero) throw new InvalidOperationException("编辑器视口尚未就绪。");
                    bool enabled = command == BakeCommand.ShadowsOn;
                    view.SetSceneUsesShadows(enabled);
                    Display(enabled ? "实时阴影已开启 · 日影随太阳方向变化" : "实时阴影已隐藏 · 保留烘焙光照");
                    return;
                }
                if (command == BakeCommand.Folder)
                {
                    if (history != null && Directory.Exists(history))
                        Process.Start(new ProcessStartInfo { FileName = history, UseShellExecute = true })?.Dispose();
                    return;
                }
                if (BusyElsewhere) throw new InvalidOperationException("联机、下载或保存期间无法写回。请在离线编辑时烘焙。");
                var scene = PrtScenePath.Visible();
                var map = PrtScenePath.Require(scene);
                if (scene.Pointer != scenePointer || map.Name != sceneName ||
                    (moduleDir != null && !map.Is(moduleDir, sceneName)))
                    throw new InvalidOperationException("当前地图刚刚切换，请稍后再试。");
                if (history == null) BindMap(map);
                if (command == BakeCommand.SaveLighting)
                {
                    if (scene.Pointer != scenePointer || scene.GetName() != sceneName)
                        throw new InvalidOperationException("地图已切换，请重新打开 PRT 面板。");
                    exportHash = PrtFiles.CheckReload(moduleDir, sceneName, true);
                    if (pendingHash != null && exportHash != pendingHash)
                        throw new IOException("地图光照已被其他操作修改，请重新打开地图核对。");
                    saveDialog = ChooseLightingPath();
                    return;
                }
                if (command == BakeCommand.ProbeMode || command == BakeCommand.LoadProbes || command == BakeCommand.ShowProbes)
                {
                    if (scene.Pointer != scenePointer || scene.GetName() != sceneName) throw new InvalidOperationException("地图已切换，请重新打开 PRT 面板。");
                    if (command == BakeCommand.ShowProbes)
                    {
                        bool shown = NativeMenu.PrtPanel.ShowProbes();
                        Display(shown ? "已显示启用的探针 · 用原版选择工具调整，改完请保存到本地" : "已隐藏启用的探针");
                        return;
                    }
                    if (!PrtFiles.HasLocalProbes(sceneName)) throw new InvalidOperationException("请先生成探针，或用原版保存到本地。");
                    if (command == BakeCommand.LoadProbes)
                    {
                        PrtFiles.CheckLocalProbes(sceneName);
                        NativeMenu.PrtPanel.LoadProbes();
                        waitingForProbes = true;
                        Display("正在载入原版探针 · 大地图可能需要数秒");
                        return;
                    }
                    useSavedProbes = !useSavedProbes;
                    Display(useSavedProbes ? "沿用本地范围、间距和位置 · 手调后请先「保存到本地」" : "将按所选范围重新布点 · 覆盖当前光照和本地探针，可撤销一次");
                    return;
                }
                if (command == BakeCommand.Reload || confirmed)
                {
                    if (!(hasData || pendingReload) || scene.Pointer != scenePointer || scene.GetName() != sceneName)
                        throw new InvalidOperationException("当前地图已切换，请重新检查光照。");
                    // A freshly verified bake has its own explicit Save & Reopen
                    // action. A manual reload or repair still gets confirmation.
                    if (!confirmed && !PrtReload.CanApplyBake(pendingReload, hasData, pendingHash))
                    { confirming = true; return; }
                    PrtReload.Apply(moduleDir, sceneName, scenePointer, hasData, pendingHash, () => BusyElsewhere);
                    var reopened = PrtScenePath.Visible();
                    if (reopened == null || PrtScenePath.Resolve(reopened)?.Is(moduleDir, sceneName) != true)
                        throw new InvalidOperationException("已请求加载光照，正在等待地图视口。");
                    scenePointer = reopened.Pointer;
                    rawModule = reopened.GetModulePath();
                    NativeMenu.PrtPanel.StopLoading();
                    waitingForProbes = false;
                    BindMap(map);
                    Display(hasData ? "已保存并重开地图 · 已启用烘焙光照" : "已保存并重开地图 · 已恢复无烘焙状态");
                    return;
                }
                if (command == BakeCommand.Restore)
                {
                    PrtFiles.Undo(moduleDir, scene.GetName());
                    Refresh();
                    ReadLighting();
                    pendingReload = true;
                    Display("已撤销 GPU 烘焙 · 待重开地图刷新光照");
                    return;
                }
                running = new BakeRun(scene, moduleDir, command == BakeCommand.All, choice,
                    command == BakeCommand.ExtractProbes, useSavedProbes);
                status = null;
                records = true;
            }
            catch (Exception e)
            {
                Log.FileOnly("GPU 烘焙启动失败 " + e);
                Display(e.Message);
                Refresh();
            }
        }

        internal static void Shutdown()
        {
            var task = running;
            running = null;
            saveDialog = null;
            scenePointer = UIntPtr.Zero; sceneName = null;
            moduleDir = rawModule = null; history = null; status = null;
            pendingHash = null; hasData = pendingReload = confirming = false;
            localProbes = useSavedProbes = waitingForProbes = false;
            NativeMenu.PrtPanel.StopLoading();
            if (task == null) return;
            task.Cancel(true);
            task.Work.ContinueWith(t => { var ignored = t.Exception; task.Close(false); }, TaskScheduler.Default);
        }

        private sealed class BakeRun
        {
            internal readonly PrtFiles Files;
            internal readonly UIntPtr Pointer;
            internal readonly Task Work;
            internal readonly bool Extract;
            private readonly bool useSaved;
            private readonly BakeRequest request;
            private readonly string initial, exe;
            private readonly BakeChoice mode;
            private readonly bool all;
            private readonly CancellationTokenSource cancel = new CancellationTokenSource();
            private readonly Stopwatch watch = Stopwatch.StartNew();
            private readonly object sync = new object();
            private Process process;
            private volatile string progress = "读取场景快照…";
            private volatile string error, gridSummary;
            internal bool Cancelled => cancel.IsCancellationRequested;
            internal string Progress => Cancelled ? "正在取消…" : progress;

            private static byte[] Serialize(BakeRequest job) => Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(job,
                Formatting.None, new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.None, Culture = CultureInfo.InvariantCulture }));

            internal BakeRun(Scene scene, string module, bool all, BakeChoice mode, bool extract, bool useSaved)
            {
                this.all = all; this.mode = mode;
                Extract = extract;
                this.useSaved = !extract && useSaved;
                Pointer = scene.Pointer;
                exe = Path.Combine(TemporaryMaps.ModuleDirectory, "Gpu", "ForgeTools.GpuBake.exe");
                if (!File.Exists(exe)) throw new FileNotFoundException("缺少 GPU 烘焙程序，请完整解压并安装 ForgeTools。");
                Files = new PrtFiles(module, scene.GetName());
                try
                {
                    if (extract)
                    {
                        Log.FileOnly($"从已有 PRT 提取探针 {Files.Scene} · {Files.Id}");
                        Work = Task.Run(() => Execute(new byte[0]));
                        return;
                    }
                    using (Files.Lock())
                        request = PrtSnapshot.Take(scene, Files.Folder, module, mode, all, Files.Cache);
                    request.ForceProbeBounds = !this.useSaved && NativeMenu.PrtPanel.ForceProbeBounds;
                    var bytes = Serialize(request);
                    initial = PrtFiles.Digest(bytes);
                    Log.FileOnly($"GPU 开始 {mode} {(all ? "全部" : "单层")} {request.Scene} · {Files.Id} · {request.Draws.Count} 个实例，{request.Lights.Count} 盏灯");
                    Work = Task.Run(() => Execute(bytes));
                }
                catch
                {
                    Files.Finish(false);
                    cancel.Dispose();
                    throw;
                }
            }

            private void LogLine(string text, StreamWriter log)
            {
                if (text == null) return;
                lock (log)
                {
                    try { log.WriteLine(text); }
                    catch (Exception) { return; }
                }
                var data = text.Split('\t');
                if (data.Length == 3 && data[0] == "PRT") progress = data[1] + "% · " + data[2];
                if (data.Length == 2 && data[0] == "ERROR") error = data[1];
                if (data.Length == 2 && data[0] == "GRID") gridSummary = data[1];
            }

            private void Execute(byte[] input)
            {
                var token = cancel.Token;
                Files.Snapshot(input, token);
                Files.CaptureProbes(useSaved, Extract);
                token.ThrowIfCancellationRequested();
                progress = Extract ? "正在提取原版探针…" : "启动 GPU 烘焙…";
                var settings = new ProcessStartInfo
                {
                    FileName = exe, Arguments = (Extract ? "--probes \"" : "--bake \"") + Files.Job + "\"", WorkingDirectory = Path.GetDirectoryName(exe),
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
                };
                using (var log = new StreamWriter(Path.Combine(Files.Job, "bake.log"), false, new UTF8Encoding(false)) { AutoFlush = true })
                using (var child = new Process { StartInfo = settings })
                {
                    child.OutputDataReceived += (_, e) => LogLine(e.Data, log);
                    child.ErrorDataReceived += (_, e) => LogLine(e.Data, log);
                    lock (sync)
                    {
                        token.ThrowIfCancellationRequested();
                        if (!child.Start()) throw new IOException("无法启动 GPU 烘焙程序。");
                        process = child;
                    }
                    try
                    {
                        child.BeginOutputReadLine(); child.BeginErrorReadLine();
                        int stopTicks = 0;
                        while (!child.WaitForExit(250))
                        {
                            if (token.IsCancellationRequested && ++stopTicks >= 12) Kill(child);
                            if (watch.Elapsed.TotalHours > 6) throw new TimeoutException("GPU 烘焙等待超时。");
                        }
                        child.WaitForExit();
                        token.ThrowIfCancellationRequested();
                        if (child.ExitCode == 2) throw new OperationCanceledException();
                        if (child.ExitCode != 0) throw new InvalidOperationException(error ?? "烘焙程序异常退出，请查看记录并检查显卡驱动。");
                    }
                    finally
                    {
                        lock (sync) { Kill(child); process = null; }
                    }
                }
                token.ThrowIfCancellationRequested();
                progress = "校验场景和烘焙结果…";
                if (!Extract) Files.CheckOutput(request);
                Files.CheckProbes(Extract);
            }

            private static void Kill(Process child)
            {
                try { if (child != null && !child.HasExited) child.Kill(); }
                catch (Exception e) { Log.FileOnly("GPU 进程退出检查 " + e.Message); }
            }

            internal void Cancel(bool shutdown)
            {
                if (!Cancelled)
                {
                    cancel.Cancel();
                    try
                    {
                        using (new FileStream(Path.Combine(Files.Job, "cancel"), FileMode.CreateNew, FileAccess.Write)) { }
                    }
                    catch (Exception) { } // Execute also observes the token and enforces a timeout.
                }
                if (shutdown) lock (sync) Kill(process);
            }

            internal void Publish(Scene scene)
            {
                var liveScene = PrtScenePath.Visible();
                if (liveScene == null || liveScene.Pointer != Pointer || scene.Pointer != Pointer ||
                    PrtScenePath.Resolve(liveScene)?.Is(Files.Module, Files.Scene) != true)
                    throw new InvalidOperationException("地图目录已改变。");
                using (Files.Lock())
                {
                    if (Extract)
                    {
                        cancel.Token.ThrowIfCancellationRequested();
                        Files.CommitExtracted();
                        return;
                    }
                    var live = PrtSnapshot.Take(scene, Files.Folder, Files.Module, mode, all, Files.Cache);
                    live.ForceProbeBounds = request.ForceProbeBounds;
                    if (PrtFiles.Digest(Serialize(live)) != initial)
                        throw new InvalidOperationException("烘焙期间场景或灯光发生了变化，请保存后重试。");
                    cancel.Token.ThrowIfCancellationRequested();
                    Files.Commit();
                }
            }

            internal string Message()
            {
                if (UiLanguage.Active != "zh-CN")
                {
                    string time = watch.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " " + UiLanguage.T("秒");
                    if (Extract) return UiLanguage.T("已提取原版探针") + " · " + time + " · " + UiLanguage.T("点击「载入原版探针」开始编辑");
                    var summary = Files.Traced == 0 ? UiLanguage.T("已复用缓存") : UiLanguage.T("已烘焙层级") + " " + Files.LayerCount;
                    summary += " · " + time + " · " + UiLanguage.T("探针计数") + " " +
                        (mode == BakeChoice.Incremental ? Files.Traced + "/" : "") + Files.Total;
                    if (Files.Full > 0) summary += " · " + UiLanguage.T("完整计算层级") + " " + Files.Full;
                    if (Files.Neutral > 0) summary += " · " + UiLanguage.T("默认反射色实例") + " " + Files.Neutral;
                    if (Files.ActivationChanged) summary += " · " + UiLanguage.T("已启用地图光照");
                    return summary + " · " + UiLanguage.T(pendingReload ? "点「应用光照」保存并重开地图" : "光照文件未变") +
                        (string.IsNullOrEmpty(Files.ProbeMessage) ? "" : " · " + UiLanguage.T(Files.ProbeMessage)) +
                        (string.IsNullOrEmpty(gridSummary) ? "" : Environment.NewLine + gridSummary);
                }
                string timing = watch.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " 秒";
                if (Extract) return "已提取原版探针 · " + timing + " · 点击「载入原版探针」开始编辑";
                string notes = mode == BakeChoice.Incremental ? $" · 重算 {Files.Traced}/{Files.Total} 个探针" : $" · {Files.Total} 个探针";
                if (Files.Full > 0) notes += $" · {Files.Full} 层完整计算";
                if (Files.Neutral > 0) notes += $" · {Files.Neutral} 个实例使用默认反射色";
                return (Files.Traced == 0 ? "已复用缓存" : $"已烘焙 {Files.LayerCount} 层") + " · " + timing + notes +
                    (Files.ActivationChanged ? " · 已启用地图光照" : "") +
                    (pendingReload ? " · 点「应用光照」保存并重开地图" : " · 光照文件未变") +
                    (string.IsNullOrEmpty(Files.ProbeMessage) ? "" : " · " + Files.ProbeMessage) +
                    (string.IsNullOrEmpty(gridSummary) ? "" : Environment.NewLine + gridSummary);
            }

            internal void Close(bool published)
            {
                Files.Finish(published, Extract);
                cancel.Dispose();
            }
        }
    }
}
