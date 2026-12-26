using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace ForgeLink.Editor
{
    // Files are read off the editor thread. Actual object changes are made on
    // the editor thread and only when an unambiguous safe replay is possible.
    internal static class GuestRecoveryReplay
    {
        private static Task<List<RecoveryOperationRef>> loading;
        private static Queue<RecoveryOperationRef> operations;
        private static Func<RecoveryOperationRef, ulong, bool> apply;
        private static ulong hostId;
        private static long lastBusy;
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?activeModalWidget@QApplication@@SAPEAVQWidget@@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr ActiveModalWidget();

        internal static void Start(string module, string localScene, string roomScene, ulong host,
            Func<RecoveryOperationRef, ulong, bool> applyOperation)
        {
            Reset();
            if (module == null || host == 0 || applyOperation == null) return;
            hostId = host; apply = applyOperation; lastBusy = Stopwatch.GetTimestamp();
            loading = Task.Run(() => GuestRecoveryJournal.Load(module, localScene, roomScene, host));
        }

        internal static void Tick()
        {
            if (loading != null)
            {
                if (!loading.IsCompleted) return;
                try
                {
                    operations = new Queue<RecoveryOperationRef>(loading.GetAwaiter().GetResult());
                    if (operations.Count != 0) Log.FileOnly("发现待核对的断线物件记录：" + operations.Count);
                }
                catch (Exception ex) { Log.FileOnly("恢复记录读取失败，原临时地图继续保留：" + ex.Message); }
                loading = null;
            }
            if (operations == null || operations.Count == 0 || apply == null ||
                EditorTick.ClosePending || RoomUI.DisconnectPending || DisconnectSave.IsWriteInProgress || Session.PaintBusy) return;
            long now = Stopwatch.GetTimestamp();
            if (ActiveModalWidget() != IntPtr.Zero || (GetAsyncKeyState(1) & 0x8000) != 0 ||
                (GetAsyncKeyState(2) & 0x8000) != 0 || (GetAsyncKeyState(4) & 0x8000) != 0)
            { lastBusy = now; return; }
            if (now - lastBusy < Stopwatch.Frequency / 4) return;
            var item = operations.Dequeue();
            try
            {
                if (apply(item, hostId)) Log.FileOnly("断线物件恢复已交给普通同步流程：" + item.Operation.Prefab);
                else Log.FileOnly("断线物件身份或状态无法确认，恢复副本继续保留：" + item.Operation.Prefab);
            }
            catch (Exception ex) { Log.FileOnly("断线物件恢复跳过，恢复副本继续保留：" + ex.Message); }
        }

        internal static void Reset()
        {
            // An already-running read has no engine access or side effects.
            loading = null; operations = null; apply = null; hostId = 0; lastBusy = 0;
        }
    }
}
