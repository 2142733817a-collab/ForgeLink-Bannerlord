using System;
using System.Diagnostics;

namespace ForgeLink.Editor
{
    // Editor thread only. Reuse the open scene and the original session's
    // memory-only credential; never fall back to a new download on failure.
    internal static class GuestReconnect
    {
        private const int Limit = 3;
        private static SteamRoomCode target;
        private static int attempts, lastSecond;
        private static long due;
        private static bool connecting;
        internal static bool Pending => target != null;

        internal static void Cancel()
        {
            target = null;
            attempts = 0;
            due = 0;
            lastSecond = -1;
            connecting = false;
        }

        internal static void OnStopped(bool interrupted)
        {
            var room = SteamRelay.GuestRoom;
            HostedRoom.Stop();
            SteamRelay.Stop();
            if (!interrupted || room == null || RoomUI.DisconnectPending || EditorTick.ClosePending ||
                !Session.CanResume(room.Secret) || MapBootstrap.Busy)
            {
                Cancel();
                return;
            }
            target = room;
            connecting = false;
            due = 0;
            lastSecond = -1;
        }

        internal static void Tick() => Tick(Stopwatch.GetTimestamp());

        internal static void Tick(long now)
        {
            if (!Pending) return;
            if (RoomUI.DisconnectPending || EditorTick.ClosePending || HostedRoom.IsRunning || MapBootstrap.Busy)
            { Cancel(); return; }
            if (connecting)
            {
                if (Session.IsReady)
                {
                    Cancel();
                    Log.Write("已重新连接原房间，请核对物件和地表同步状态。");
                }
                return;
            }
            if (Session.IsActive || SteamRelay.Active || !Session.CanResume(target.Secret))
            { Cancel(); return; }
            if (GuestRecovery.IsPending)
            {
                if (lastSecond != -2) RoomUI.Status("连接中断，正在保存恢复副本，保存完成后将自动重连。");
                lastSecond = -2;
                return;
            }
            if (!GuestRecovery.SaveConfirmed || attempts >= Limit)
            {
                Cancel();
                Log.Write(!GuestRecovery.SaveConfirmed ? "恢复副本保存未确认，已暂停重连。请先另存地图。" :
                    "自动重连未成功。请保留当前地图，检查房主是否仍在线，再点击加入房间。");
                return;
            }
            if (due == 0) due = now + (3L << attempts) * Stopwatch.Frequency;
            if (now < due)
            {
                int seconds = (int)Math.Ceiling((due - now) / (double)Stopwatch.Frequency);
                if (seconds != lastSecond)
                    RoomUI.Status("网络中断，" + seconds + " 秒后重连 " + (attempts + 1) + "/" + Limit + "，点击断开连接可取消。");
                lastSecond = seconds;
                return;
            }
            attempts++;
            due = 0;
            lastSecond = -1;
            try
            {
                var room = target;
                Session.PrepareResume(room.HostId);
                if (!NativeToolbarGuard.TryLock(true, out var error))
                    throw new InvalidOperationException(error);
                int port = SteamRelay.StartGuest(room);
                connecting = true;
                Session.Connect("127.0.0.1", port, room.Secret, Session.ResumeScene);
                RoomUI.Status("正在重连原房间 " + attempts + "/" + Limit + "，保留当前地图……");
            }
            catch (Exception ex)
            {
                connecting = false;
                if (Session.IsActive) Session.Stop("重连未完成，请核对当前地图。");
                SteamRelay.Stop();
                Log.FileOnly("重连未完成：" + ex.GetType().Name);
            }
        }
    }
}
