using System;
using HarmonyLib;
using TaleWorlds.InputSystem;
using TaleWorlds.MountAndBlade;

namespace ForgeLink.Editor
{
    public sealed class SubModule : MBSubModuleBase
    {
        private readonly EditorAddons addons = new EditorAddons();
        protected override void OnSubModuleLoad()
        {
            base.OnSubModuleLoad();
            try
            {
                Compatibility.Check();
                addons.Start();
                PrefabNames.WarmUp();
                var harmony = new Harmony("ForgeLink.Editor");
                harmony.CreateClassProcessor(typeof(EditorTick)).Patch();
                try
                {
                    harmony.CreateClassProcessor(typeof(PrtMissionReturn)).Patch();
                    harmony.CreateClassProcessor(typeof(PrtMissionPreview)).Patch();
                }
                catch (Exception ex) { Log.FileOnly("任务光照预览未加载 " + ex.Message); }
                try
                {
                    harmony.CreateClassProcessor(typeof(NativeFinalizerGuard)).Patch();
                    Log.FileOnly("联机空地址对象释放保护已加载。");
                }
                catch (Exception guardError) { Log.FileOnly("联机空地址对象释放保护未能加载：" + guardError.Message); }
                Session.OnStopped = GuestReconnect.OnStopped;
                var active = MBEditor._editorScene;
                TemporaryMaps.CleanupFinished(TemporaryMaps.ModuleDirectory,
                    active == null || active.Pointer == UIntPtr.Zero ? null : active.GetName());
                Log.FileOnly("ForgeTools " + ForgeLink.Protocol.VersionInfo.ModVersion);
                Log.FileOnly("编辑器程序集标识 " + typeof(SubModule).Module.ModuleVersionId);
                Log.Write("Loaded. 使用顶部 ForgeTools 连接按钮；连接后可编辑的根预制件和地表材质图层会尝试同步。");
            }
            catch (Exception e) { Log.Write("ForgeTools 未启动：" + e.Message); }
        }
        protected override void OnApplicationTick(float dt)
        {
            base.OnApplicationTick(dt);
            addons.Tick(dt);
            if (PrtMissionLighting.AwaitingScene && Mission.Current?.CurrentState == Mission.State.Continuing)
                PrtMissionLighting.Observe(Mission.Current.Scene);
        }

        protected override void OnSubModuleUnloaded()
        {
            addons.Dispose();
            GpuBake.Shutdown();
            PrtMissionLighting.Release();
            PrtMissionLighting.Remember(null);
            EditorTick.ReleaseCloseGuard();
            GuestReconnect.Cancel();
            Session.Stop("模组已关闭");
            AutoBackup.Tick(false, false);
            HostedRoom.Stop(); MapBootstrap.Cancel(true); SteamRelay.Stop(); NativeToolbarGuard.Release(); RoomUI.CloseAll();
            base.OnSubModuleUnloaded();
        }
    }

    [HarmonyPatch(typeof(Module), nameof(Module.StartMissionForEditorAux))]
    internal static class PrtMissionPreview
    {
        internal static void Prefix(string sceneName, bool forReplay)
        {
            PrtMissionLighting.Prepare(sceneName, forReplay);
        }
    }

    [HarmonyPatch(typeof(MBEditor), nameof(MBEditor.LeaveEditMissionMode))]
    internal static class PrtMissionReturn
    {
        internal static void Postfix() => PrtMissionLighting.Release();
    }

    [HarmonyPatch(typeof(MBEditor), nameof(MBEditor.TickSceneEditorPresentation))]
    public static class EditorTick
    {
        private static bool closeStartedForSaveOnly;
        private static readonly NativeCloseGuard CloseGuard = new NativeCloseGuard(
            () => Session.IsActive || DisconnectSave.IsWriteInProgress || AutoBackup.IsWorking,
            () => { closeStartedForSaveOnly = !Session.IsActive; if (Session.IsActive) Session.RequestFinalSync(); },
            () => !DepartureCheckpoint.IsPending && !DisconnectSave.IsWriteInProgress && !AutoBackup.IsWorking &&
                  (!Session.IsActive || Session.TryCompleteFinalSync()),
            Session.CancelFinalSync, Log.Write, saveInProgress: () => DisconnectSave.IsWriteInProgress || AutoBackup.IsWorking,
            mayCompleteWhenInactive: () => closeStartedForSaveOnly);
        internal static bool ClosePending => CloseGuard.IsPending;
        internal static bool CloseNeedsDecision => CloseGuard.NeedsDecision;
        internal static string CloseProgress => CloseGuard.ProgressText;
        internal static void ContinueClose() => CloseGuard.ContinueWaiting();
        internal static void CloseWithSavePrompt() => CloseGuard.CloseWithSavePrompt();
        internal static void CancelClose() => CloseGuard.CancelClose();
        internal static void ReleaseCloseGuard()
        {
            try { CloseGuard.Dispose(); } catch (Exception ex) { Log.FileOnly("关闭保护清理失败：" + ex.Message); }
        }
        public static void Postfix(float dt)
        {
            try
            {
                NativeFinalizerGuard.Report();
                DisconnectSave.TickDetached();
                if (!MBEditor.IsEditModeOn) { GpuBake.Shutdown(); GuestReconnect.Cancel(); ReleaseCloseGuard(); Session.Stop("Editor closed or left edit mode"); TemporaryMaps.Tick(null); AutoBackup.Tick(false, false); HostedRoom.Stop(); SteamRelay.Stop(); NativeToolbarGuard.Release(); RoomUI.CloseAll(); return; }
                try { RoomUI.Tick(); } catch (Exception ex) { Log.Write("连接面板错误：" + ex.Message); }
                try { GpuBake.Tick(); } catch (Exception ex) { Log.FileOnly("GPU 面板错误 " + ex.Message); }
                if (Session.IsReady && Input.IsKeyPressed(InputKey.F12)) Session.ShareSelected();
                Session.Tick(dt);
                DepartureCheckpoint.Tick();
                GuestRecovery.Tick();
                MapBootstrap.Tick();
                GuestReconnect.Tick();
                var active = MBEditor._editorScene;
                TemporaryMaps.Tick(active == null || active.Pointer == UIntPtr.Zero ? null : active.GetName());
                bool closeRequired = Session.IsActive || DisconnectSave.IsWriteInProgress || AutoBackup.IsWorking || CloseGuard.IsPending;
                if (!CloseGuard.Tick(closeRequired ? NativeMenu.EditorWindowHandle() : IntPtr.Zero, closeRequired, out var closeError))
                {
                    Session.Stop("关闭前同步保护不可用，房间已断开：" + closeError);
                    HostedRoom.Stop(); SteamRelay.Stop(); NativeToolbarGuard.Release();
                    Log.Write("关闭前同步保护不可用，房间已断开：" + closeError);
                }
                if (ClosePending && !NativeRoomWindow.IsActive) RoomUI.OpenPanel();
                try
                {
                    bool autoSave = AiAutosavePolicy.ShouldRun(Session.IsReady, HostedRoom.IsRunning, Session.HasJoinedGuests);
                    AutoBackup.Tick(autoSave, autoSave);
                }
                catch (Exception ex) { Log.Write("History tick failed: " + ex.Message); }
                bool required = Session.IsActive || HostedRoom.IsRunning || SteamRelay.Active || MapBootstrap.RequiresGuard || GuestReconnect.Pending ||
                                DisconnectSave.IsWriteInProgress || AutoBackup.IsWorking;
                var access = !Session.IsActive ? NavigationMode.Default :
                    Session.NavigationEditing ? NavigationMode.Editing :
                    Session.NavigationAvailable ? NavigationMode.Available : NavigationMode.Locked;
                NativeToolbarGuard.ConfigureNavigation(access, Session.RequestNavigation, Session.EndNavigation,
                    NativePaintSurface.IsNavigationToolActive);
                if (!NativeToolbarGuard.Tick(required, required && !HostedRoom.IsRunning, out var error))
                {
                    GuestReconnect.Cancel();
                    Session.Stop("运行按钮保护失效，已断开房间");
                    HostedRoom.Stop(); SteamRelay.Stop(); NativeToolbarGuard.Release();
                    Log.Write("工具栏按钮无法安全禁用，房间已断开：" + error);
                }
            }
            catch (Exception e) { Session.Fail("Editor integration failed: " + e); }
        }
    }
}
