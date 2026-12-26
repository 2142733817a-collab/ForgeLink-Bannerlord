using System;
using System.Diagnostics;

namespace ForgeLink.Editor
{
    // A roster removal is processed on the editor thread after the room's
    // earlier messages. Save the host scene even if other guests remain.
    internal static class DepartureCheckpoint
    {
        private static long generation, savingGeneration, requestedAt, nextAttempt;
        private static int retries;
        private static bool pending, warnedSlow;
        private static DisconnectSave save;
        internal static bool IsPending => pending;
        internal static bool SaveStarted => pending && save != null && save.Started;

        internal static void Request()
        {
            if (!Session.IsReady || !HostedRoom.IsRunning) return;
            generation++;
            if (!pending) { pending = true; requestedAt = Stopwatch.GetTimestamp(); nextAttempt = 0; retries = 0; warnedSlow = false; }
            Session.RequestDepartureSync();
            Log.FileOnly("协作者离开：已请求同步剩余参与者的修改并保存房主地图。");
        }

        internal static void Tick()
        {
            if (!pending) return;
            if (!Session.IsReady || !HostedRoom.IsRunning) { Reset(); return; }
            try
            {
                long now = Stopwatch.GetTimestamp();
                // Once a write has begun, always collect its result even if a
                // second departure has requested another sync meanwhile.
                if (save != null && save.Started)
                {
                    var result = save.Poll();
                    if (result == DisconnectSaveResult.Pending) return;
                    Complete(result, now);
                    return;
                }
                if (now < nextAttempt) return;
                // A last departure needs no new empty-room terrain round.
                // Continue an existing exchange, or wait briefly for a round
                // involving collaborators who remain in the room.
                bool paintWaiting = Session.PaintBusy || (Session.HasJoinedGuests && Session.DepartureSyncPending &&
                    now - requestedAt < 15L * Stopwatch.Frequency);
                if (Session.HasPendingIncoming || paintWaiting)
                {
                    if (!warnedSlow && now - requestedAt >= 30L * Stopwatch.Frequency)
                    { warnedSlow = true; Log.Write("玩家掉线后的同步仍在等待，请暂时不要关闭房间。"); }
                    return;
                }
                if (save == null) { save = new DisconnectSave(); savingGeneration = generation; }
                var state = save.Poll();
                if (state != DisconnectSaveResult.Pending) Complete(state, now);
            }
            catch (Exception ex)
            {
                Log.FileOnly("掉线后的自动保存出错：" + ex.GetType().Name + " " + ex.Message);
                Complete(DisconnectSaveResult.Unconfirmed, Stopwatch.GetTimestamp());
            }
        }

        private static void Complete(DisconnectSaveResult result, long now)
        {
            save = null;
            if (result == DisconnectSaveResult.Observed)
            {
                Log.FileOnly("玩家掉线后，已请求保存并观察到房主地图文件稳定写入。");
                retries = 0;
                if (savingGeneration == generation) { pending = false; return; }
                requestedAt = now; nextAttempt = 0; warnedSlow = false;
                return;
            }
            if (retries++ < 2)
            {
                nextAttempt = now + 5L * Stopwatch.Frequency;
                Log.FileOnly("玩家掉线后的保存未确认，将重试。");
                return;
            }
            pending = false;
            Log.Write("玩家掉线后的自动保存未能确认，请房主手动保存并检查地图。");
        }

        internal static void Reset()
        {
            // A native save request can outlive the room. Keep observing it
            // after closing rather than dropping its completion or warning.
            if (save != null && save.Started) DisconnectSave.TrackDetached(save);
            pending = false; save = null; generation = savingGeneration = requestedAt = nextAttempt = 0;
            retries = 0; warnedSlow = false;
        }
    }
}
