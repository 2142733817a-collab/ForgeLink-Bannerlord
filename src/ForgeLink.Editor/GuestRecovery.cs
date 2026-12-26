using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace ForgeLink.Editor
{
    // Keep an interrupted guest's own temporary scene. It never writes the
    // owner's map and is deliberately not treated as proof of synchronization.
    internal static class GuestRecovery
    {
        private static DisconnectSave save;
        private static string module, scene;
        private static UIntPtr pointer;
        private static long nextAttempt;
        private static int retries;
        internal static bool IsPending => save != null;
        internal static bool SaveConfirmed { get; private set; }

        internal static bool Request(string moduleDirectory, string name, UIntPtr activePointer, string roomScene,
            ulong hostId, List<RecoveryOperation> changes)
        {
            if (save != null) return false;
            SaveConfirmed = false;
            if (!TemporaryMaps.PinRecovery(moduleDirectory, name))
            {
                Log.Write("无法保护掉线前的临时地图；请勿切换场景，先手动另存当前工作。");
                return false;
            }
            try { GuestRecoveryJournal.Write(moduleDirectory, name, roomScene, hostId, changes); }
            catch (Exception ex) { Log.FileOnly("掉线修改记录未能写入，临时地图会继续保留：" + ex.Message); }
            module = moduleDirectory; scene = name; pointer = activePointer;
            save = new DisconnectSave(module, scene, pointer);
            nextAttempt = 0; retries = 0;
            Log.Write("连接中断，正在保存加入者的临时恢复地图，请稍候。");
            return true;
        }

        internal static void Tick()
        {
            if (save == null || Stopwatch.GetTimestamp() < nextAttempt) return;
            try
            {
                var result = save.Poll();
                if (result == DisconnectSaveResult.Pending) return;
                if (result == DisconnectSaveResult.Observed)
                {
                    Log.Write("掉线前的临时地图已请求保存并观察到文件写入；重连后请核对未同步修改。恢复副本不会自动清理。");
                    Log.FileOnly("临时恢复地图：" + System.IO.Path.Combine(module, "SceneObj", scene));
                    SaveConfirmed = true;
                    save = null; return;
                }
                if (retries++ < 2)
                { save = new DisconnectSave(module, scene, pointer); nextAttempt = Stopwatch.GetTimestamp() + 5L * Stopwatch.Frequency; return; }
                save = null;
                Log.Write("掉线后的临时地图保存未能确认；请勿切换场景，先手动另存当前工作。");
            }
            catch (Exception ex)
            {
                save = null;
                Log.Write("掉线后的临时地图保存失败，请勿切换场景并手动另存：" + ex.Message);
            }
        }
    }
}
