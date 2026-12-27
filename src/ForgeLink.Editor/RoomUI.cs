using System;
using System.Net;
using System.Net.Sockets;
using TaleWorlds.Engine;
using TaleWorlds.InputSystem;
using TaleWorlds.MountAndBlade;
using TaleWorlds.ScreenSystem;

namespace ForgeLink.Editor
{
    internal sealed class RoomViewModel : INativeRoomModel, INavigationRoomModel
    {
        private string code = "", status = "创建房间前请先保存当前地图；加入者将下载临时地图。";
        private string scene = "";
        private readonly GracefulDisconnect disconnect;
        private DisconnectSave disconnectSave = new DisconnectSave();
        public RoomViewModel()
        {
            disconnect = new GracefulDisconnect(() => Session.IsActive, Session.RequestFinalSync, () => !DepartureCheckpoint.IsPending && Session.TryCompleteRoomDisconnect(),
                Session.CancelFinalSync, DisconnectNow, () => EditorTick.ClosePending, value => Status = value,
                isHost: () => HostedRoom.IsRunning, save: () => disconnectSave.Poll(),
                resetSave: () => disconnectSave = new DisconnectSave(), saveInProgress: () => DisconnectSave.IsWriteInProgress,
                checkpointSaving: () => DepartureCheckpoint.SaveStarted && Session.EmptyRoomSafeToSave,
                saveStarted: () => disconnectSave.Started,
                detachSave: () => DisconnectSave.TrackDetached(disconnectSave));
        }
        public string RoomCode { get => code; set => code = value; }
        public string Status { get => status; set => status = value; }
        public string Scene { get => scene; set => scene = value; }
        public string Members => Session.MembersText + (Session.UnsyncedPlacements == 0 ? "" :
            "\n本次有 " + Session.UnsyncedPlacements + " 个新增物件名称未识别，请保留本机地图。") + (string.IsNullOrEmpty(SteamRelay.NetworkStatus)
            ? "" : "\n" + SteamRelay.NetworkStatus);
        public string Capability => !Session.IsActive
            ? "物件及地表材质：未连接，不同步。\n地形高度：未连接，不同步。"
            : Session.HostAlone
                ? "房间保持开放，等待协作者加入。\n周期自动保存已暂停。\n" + Session.NavigationProgress
                : Session.MaterialProgress + "\n" + Session.TerrainProgress + "\n" + Session.NavigationProgress;
        public bool ShowNavigation => Session.IsReady;
        public bool CanToggleNavigation => Session.NavigationEditing || Session.NavigationAvailable;
        public string NavigationLabel => Session.NavigationEditing ? "结束编辑并同步导航网格" : "申请编辑导航网格";
        public void ToggleNavigation()
        {
            if (Session.NavigationEditing) Session.EndNavigation();
            else if (Session.NavigationAvailable) Session.RequestNavigation();
        }
        public string CloseProgress => EditorTick.ClosePending ? EditorTick.CloseProgress : disconnect.ProgressText;
        public bool ClosePending => EditorTick.ClosePending || disconnect.IsPending;
        public bool CloseNeedsDecision => EditorTick.ClosePending ? EditorTick.CloseNeedsDecision : disconnect.NeedsDecision;
        public string CloseWaitLabel => EditorTick.ClosePending ? "继续等待同步" : disconnect.DecisionWait;
        public string CloseSaveLabel => EditorTick.ClosePending ? "保存后关闭" : disconnect.DecisionAction;
        public string CloseCancelLabel => EditorTick.ClosePending ? "取消关闭" : "取消断开";
        internal bool DisconnectPending => disconnect.IsPending;
        public bool CanOpenDownloaded => MapBootstrap.CanOpenDownloaded;
        public void ExecuteHost()
        {
            if (GuestReconnect.Pending) { Status = "正在重连，请先点击断开连接。"; return; }
            if (MapBootstrap.Busy) { Status = "正在加入房间，请先断开再创建房间。"; return; }
            try
            {
                if (GuestRecovery.IsPending) throw new InvalidOperationException("正在保存掉线前的临时地图，请等待完成。");
                if (DisconnectSave.IsWriteInProgress || AutoBackup.IsWorking || SoloSave.SoloSaveController.Writing)
                    throw new InvalidOperationException("地图正在保存，请等待完成后再创建房间。");
                if (Session.IsActive || HostedRoom.IsRunning || SteamRelay.Active) throw new InvalidOperationException("请先断开当前房间");
                var current = MBEditor._editorScene;
                if (current == null || current.Pointer == UIntPtr.Zero) throw new InvalidOperationException("请先打开场景");
                if (!AutoBackup.TryResolve(current.GetName(), current.GetModulePath(), out _, out _))
                    throw new InvalidOperationException("请先将当前地图手动保存到模组目录，再创建房间。");
                if (!NativeToolbarGuard.TryLock(false, out var lockError)) throw new InvalidOperationException("无法禁用运行与 GI 按钮，请检查编辑器布局：" + lockError);
                var room = SteamRelay.NewCode();
                var reservation = new TcpListener(IPAddress.Loopback, 0);
                reservation.Start();
                int port = ((IPEndPoint)reservation.LocalEndpoint).Port;
                reservation.Stop();
                HostedRoom.Start("127.0.0.1", port, room.Secret, current.GetName());
                HostedRoom.OnReady = () => SteamRelay.StartHost(port);
                RoomCode = room.Value;
                Status = "正在创建 Steam 房间。加入者将下载临时地图。";
            }
            catch (Exception ex) { Status = ex.Message; if (!Session.IsActive && !HostedRoom.IsRunning && !SteamRelay.Active) NativeToolbarGuard.Release(); }
        }
        public void ExecuteJoin()
        {
            if (GuestReconnect.Pending) { Status = "正在重连，请等待或点击断开连接。"; return; }
            if (MapBootstrap.Busy) { Status = "正在加入房间，请等待或先断开。"; return; }
            try
            {
                if (GuestRecovery.IsPending) throw new InvalidOperationException("正在保存掉线前的临时地图，请等待完成后再加入。");
                if (DisconnectSave.IsWriteInProgress || AutoBackup.IsWorking || SoloSave.SoloSaveController.Writing)
                    throw new InvalidOperationException("地图正在保存，请等待完成后再加入房间。");
                if (Session.IsActive || HostedRoom.IsRunning || SteamRelay.Active) throw new InvalidOperationException("请先断开当前房间");
                var room = SteamRoomCode.Parse(RoomCode);
                if (!NativeToolbarGuard.TryLock(true, out var lockError)) throw new InvalidOperationException("无法禁用保存、运行、GI 或导航网格按钮，请检查编辑器布局：" + lockError);
                if (Session.CanResume(room.Secret))
                {
                    Session.PrepareResume(room.HostId);
                    int port = SteamRelay.StartGuest(room);
                    try { Session.Connect("127.0.0.1", port, room.Secret, Session.ResumeScene); }
                    catch { SteamRelay.Stop(); throw; }
                    Status = "正在重新连接当前地图，未同步的地表修改会继续发送。";
                    return;
                }
                MapBootstrap.Start(room);
                Status = "正在通过 Steam 下载房主的临时地图……";
            }
            catch (Exception ex) { Status = ex.Message; if (!Session.IsActive && !HostedRoom.IsRunning && !SteamRelay.Active) NativeToolbarGuard.Release(); }
        }
        public void ExecuteDisconnect()
        {
            if (GuestReconnect.Pending)
            {
                GuestReconnect.Cancel();
                if (Session.IsActive) Session.Stop("已取消重连。");
                Status = "已取消重连，请保留当前地图并核对修改。";
                return;
            }
            try { disconnect.Start(); }
            catch (Exception ex) { Status = "断开前同步无法启动：" + ex.Message; }
        }
        private void DisconnectNow()
        {
            bool wasHost = HostedRoom.IsRunning;
            if (Session.IsActive) Session.Stop("已断开连接");
            HostedRoom.Stop();
            MapBootstrap.Cancel();
            SteamRelay.Stop();
            if (!DisconnectSave.IsWriteInProgress && !AutoBackup.IsWorking) NativeToolbarGuard.Release();
            if (wasHost) RoomCode = "";
            Status = "已断开连接。";
        }
        internal void Tick()
        {
            // A departure saves through DepartureCheckpoint. Only the host's
            // explicit disconnect starts room shutdown, even for an empty room.
            disconnect.Tick();
        }
        internal void Dispose() => disconnect.Dispose();
        public void ExecuteCopyCode()
        {
            if (string.IsNullOrWhiteSpace(RoomCode)) { Status = "当前没有房间码。"; return; }
            try { Input.SetClipboardText(RoomCode); Status = "房间码已复制，请只分享给可信的协作者。"; }
            catch (Exception ex) { Status = "复制失败：" + ex.Message; }
        }
        public void ExecutePasteCode()
        {
            try { RoomCode = Input.GetClipboardText() ?? ""; Status = "请检查房间码并点击加入。"; }
            catch (Exception ex) { Status = "粘贴失败：" + ex.Message; }
        }
        public void ExecuteOpenDownloaded()
        {
            try { MapBootstrap.OpenDownloaded(); }
            catch (Exception ex) { Status = "无法打开下载的地图：" + ex.Message; }
        }
        public void ExecuteContinueClose() { if (EditorTick.ClosePending) EditorTick.ContinueClose(); else disconnect.ContinueWaiting(); }
        public void ExecuteCloseWithSavePrompt() { if (EditorTick.ClosePending) EditorTick.CloseWithSavePrompt(); else disconnect.ProceedAfterDecision(); }
        public void ExecuteCancelClose()
        {
            if (EditorTick.ClosePending) EditorTick.CancelClose();
            else disconnect.CancelDisconnect();
        }
    }

    internal static class RoomUI
    {
        private static ScreenBase screen;
        private static RoomViewModel model;
        internal static bool DisconnectPending => model != null && model.DisconnectPending;
        public static void Tick()
        {
            HostedRoom.Poll();
            try { SteamRelay.Tick(); }
            catch (Exception ex)
            {
                if (Session.IsActive) Session.Stop("Steam 联机发生错误：" + ex.Message);
                else { SteamRelay.Stop(); HostedRoom.Stop(); Log.Write("Steam 联机发生错误：" + ex.Message); }
            }
            var current = ScreenManager.TopScreen;
            if (current == null) { CloseAll(); return; }
            if (screen != null && screen != current) CloseAll();
            if (model == null)
            {
                screen = current;
                model = new RoomViewModel();
                MapBootstrap.RestorePending();
            }
            model.Tick();
            NativeMenu.Tick(OpenPanel, AiEditorBridge.Open, AiEditorBridge.ToggleRecording, () => AiEditorBridge.RecordButtonText, AiEditorBridge.ChooseRecordingDirectory);
            AiEditorBridge.Tick();
            if (model != null)
            {
                var active = MBEditor._editorScene;
                string label = active == null || active.Pointer == UIntPtr.Zero ? "场景：未打开" : "场景：" + active.GetName();
                if (model.Scene != label) model.Scene = label;
            }
            if (model != null && model.ClosePending && !NativeRoomWindow.IsActive) OpenPanel();
            if (NativeRoomWindow.IsActive) NativeRoomWindow.Tick(NativeMenu.EditorWindow(), model);
        }
        public static void OpenPanel()
        {
            if (screen == null || model == null) return;
            try
            {
                NativeRoomWindow.Open(NativeMenu.EditorWindow(), model);
            }
            catch (Exception ex) { ClosePanel(); Log.Write("连接面板加载失败：" + ex.Message); }
        }
        public static void ClosePanel()
        {
            if (!NativeRoomWindow.IsActive) return;
            try { NativeRoomWindow.Close(NativeMenu.EditorWindow()); } catch { }
        }
        public static void CloseAll()
        {
            AiEditorBridge.Close();
            ClosePanel();
            NativeMenu.Close();
            model?.Dispose();
            screen = null; model = null;
        }
        public static void Status(string value)
        {
            if (model == null) return;
            model.Status = value.StartsWith("Connected; shared objects:", StringComparison.Ordinal)
                ? value.Replace("Connected; shared objects:", "已连接。共享物件数：") : value;
        }
    }
}
