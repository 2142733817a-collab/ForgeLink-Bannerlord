using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using ForgeLink.Protocol;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;

namespace ForgeLink.Editor
{
    // The editor accepts a save request without a durable-save callback. Watch
    // scene files off the UI thread and report an uncertain result explicitly.
    internal sealed class DisconnectSave
    {
        private static int writing;
        private static readonly List<DisconnectSave> detached = new List<DisconnectSave>();
        private Task<DisconnectSaveResult> observation;
        private string sceneName, moduleDirectory;
        private UIntPtr scenePointer;
        private readonly bool recovery;
        private long lastBusy = Stopwatch.GetTimestamp();
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?activeModalWidget@QApplication@@SAPEAVQWidget@@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr ActiveModalWidget();

        internal static bool IsWriteInProgress => Volatile.Read(ref writing) != 0;
        internal bool Started => observation != null;

        internal static void TrackDetached(DisconnectSave save)
        {
            if (save != null && save.Started && !detached.Contains(save)) detached.Add(save);
        }

        internal static void TickDetached()
        {
            for (int i = detached.Count - 1; i >= 0; i--)
            {
                try
                {
                    var result = detached[i].Poll();
                    if (result == DisconnectSaveResult.Pending) continue;
                    detached.RemoveAt(i);
                    if (result == DisconnectSaveResult.Observed) Log.FileOnly("后台自动保存已观察到地图文件稳定写入。");
                    else Log.Write("后台自动保存未能确认，请手动保存并检查地图。");
                }
                catch (Exception ex)
                {
                    detached.RemoveAt(i);
                    Log.Write("后台自动保存检查失败，请手动保存：" + ex.Message);
                }
            }
        }

        internal DisconnectSave() { }
        internal DisconnectSave(string module, string name, UIntPtr pointer)
        { recovery = true; moduleDirectory = module; sceneName = name; scenePointer = pointer; }

        internal DisconnectSaveResult Poll()
        {
            if (observation != null)
            {
                if (!observation.IsCompleted) return DisconnectSaveResult.Pending;
                return observation.GetAwaiter().GetResult();
            }
            if (recovery ? Session.IsActive : !HostedRoom.IsRunning || !Session.IsActive) return DisconnectSaveResult.Unconfirmed;
            var scene = MBEditor._editorScene;
            if (!MBEditor.IsEditModeOn || scene == null || scene.Pointer == UIntPtr.Zero || MBEditor.IsEditorMissionOn())
                return DisconnectSaveResult.Unconfirmed;
            if (Session.PaintBusy || Session.MaterialBusy || AutoBackup.IsWorking || IsWriteInProgress || !EditorIsIdle()) return DisconnectSaveResult.Pending;

            string name = scene.GetName();
            if (!AutoBackup.TryResolve(name, scene.GetModulePath(), out var directory, out _))
                return DisconnectSaveResult.Unconfirmed;
            if (scenePointer != UIntPtr.Zero && (scene.Pointer != scenePointer || sceneName != name || moduleDirectory != directory))
                return DisconnectSaveResult.Unconfirmed;
            scenePointer = scene.Pointer; sceneName = name; moduleDirectory = directory;

            IDisposable ticket = SceneWriteGate.TryEnter(directory, name);
            if (ticket == null) return DisconnectSaveResult.Pending;
            try
            {
                var before = HistoryWriter.Inventory(name, directory);
                if (!MBTestRun.SaveScene()) return DisconnectSaveResult.Unconfirmed;
                var held = ticket;
                Interlocked.Exchange(ref writing, 1);
                try { observation = Task.Run(() => Observe(name, directory, before, held)); }
                catch { Interlocked.Exchange(ref writing, 0); throw; }
                ticket = null;
                return DisconnectSaveResult.Pending;
            }
            finally { ticket?.Dispose(); }
        }

        private bool EditorIsIdle()
        {
            long now = Stopwatch.GetTimestamp();
            if (ActiveModalWidget() != IntPtr.Zero || (GetAsyncKeyState(1) & 0x8000) != 0 ||
                (GetAsyncKeyState(2) & 0x8000) != 0 || (GetAsyncKeyState(4) & 0x8000) != 0)
            { lastBusy = now; return false; }
            return now - lastBusy >= Stopwatch.Frequency / 4;
        }

        private static DisconnectSaveResult Observe(string name, string directory, List<HistoryWriter.SourceFile> before, IDisposable ticket)
        {
            try
            {
                var last = before;
                var stable = Stopwatch.StartNew(); var deadline = Stopwatch.StartNew(); bool changed = false;
                while (deadline.Elapsed < TimeSpan.FromSeconds(20))
                {
                    Thread.Sleep(500);
                    var current = HistoryWriter.Inventory(name, directory);
                    if (!HistoryWriter.SameInventory(before, current)) changed = true;
                    if (!HistoryWriter.SameInventory(last, current)) stable.Restart();
                    last = current;
                    if (changed && stable.Elapsed >= TimeSpan.FromSeconds(3))
                        return DisconnectSaveResult.Observed;
                }
                return DisconnectSaveResult.Unconfirmed;
            }
            catch (Exception ex)
            {
                Log.FileOnly("断开前保存文件检查失败：" + ex.Message);
                return DisconnectSaveResult.Unconfirmed;
            }
            finally { ticket.Dispose(); Interlocked.Exchange(ref writing, 0); }
        }
    }
}
