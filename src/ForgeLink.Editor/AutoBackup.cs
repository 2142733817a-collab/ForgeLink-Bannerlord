using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using ForgeLink.Protocol;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;
using FilePath = System.IO.Path;

namespace ForgeLink.Editor
{
    // For a connected host, first preserve the last on-disk files, then ask the
    // editor to save the active scene. Guests never run either operation.
    internal static class AutoBackup
    {
        private static UIntPtr currentPointer;
        private static string sceneKey;
        private static long nextDue;
        private static long generation;
        private static long nextGateTry;
        private static int running;
        private static int saveVerifying;
        private sealed class Completion
        {
            public bool Success;
            public string Message, Key, ModuleDirectory, Scene;
            public UIntPtr Pointer;
            public long Generation;
        }
        private static Completion completed;
        private static Completion pendingSave;
        private static string saveReport;
        internal static bool IsWorking => Volatile.Read(ref running) != 0 || Volatile.Read(ref saveVerifying) != 0;
        internal static bool IsSaving => Volatile.Read(ref saveVerifying) != 0;
        internal static bool WaitingForTerrain { get; private set; }
        public static void Tick(bool connected, bool isHost)
        {
            WaitingForTerrain = false;
            var checkedSave = Interlocked.Exchange(ref saveReport, null);
            if (checkedSave != null)
            {
                if (!connected || !isHost || checkedSave.StartsWith("Automatic save:", StringComparison.Ordinal)) Log.FileOnly(checkedSave);
                else Log.Write(checkedSave);
            }
            var result = Interlocked.Exchange(ref completed, null);
            if (result != null)
                if (result.Success || !connected || !isHost) Log.FileOnly(result.Message);
                else Log.Write(result.Message);
            if (!connected || !isHost) { Reset(); return; }
            var scene = MBEditor._editorScene;
            if (!MBEditor.IsEditModeOn || scene == null || scene.Pointer == UIntPtr.Zero)
            { Reset(); return; }
            var name = scene.GetName();
            var path = scene.GetModulePath();
            var key = path + "|" + name;
            if (currentPointer != scene.Pointer || sceneKey != key)
            {
                generation++; currentPointer = scene.Pointer; sceneKey = key;
                nextDue = Stopwatch.GetTimestamp() + 300L * Stopwatch.Frequency;
            }
            // The disconnect flow owns the next save; an already running
            // history copy is allowed to finish, but no second save may start.
            if (RoomUI.DisconnectPending || EditorTick.ClosePending || DepartureCheckpoint.IsPending || DisconnectSave.IsWriteInProgress) { pendingSave = null; return; }
            if (result != null && result.Success) pendingSave = result;
            // Paint and height rounds may overlap indefinitely on a slow
            // connection. Let both drain before a due snapshot/save, without
            // holding them during disk copies or while waiting on a download.
            if (Session.PaintBusy && !Session.MaterialBusy && !IsWorking && !MBEditor.IsEditorMissionOn())
            {
                long now = Stopwatch.GetTimestamp();
                WaitingForTerrain = pendingSave != null ? now >= nextGateTry : now >= nextDue;
            }
            if (pendingSave != null)
            {
                if (Session.PaintBusy || Session.MaterialBusy) return;
                // Never save a different scene, a reconnected session, or a
                // scene whose backup did not finish successfully.
                if (pendingSave.Generation != generation || pendingSave.Pointer != scene.Pointer || pendingSave.Key != key)
                {
                    Log.FileOnly("Automatic save skipped: the session or active scene changed while history was captured.");
                    pendingSave = null;
                }
                else if (!MBEditor.IsEditorMissionOn())
                {
                    if (Stopwatch.GetTimestamp() < nextGateTry) return;
                    IDisposable ticket = null;
                    try
                    {
                        ticket = SceneWriteGate.TryEnter(pendingSave.ModuleDirectory, pendingSave.Scene);
                        if (ticket == null) { nextGateTry = Stopwatch.GetTimestamp() + Stopwatch.Frequency; return; }
                        var beforeSave = HistoryWriter.Inventory(pendingSave.Scene, pendingSave.ModuleDirectory);
                        if (!MBTestRun.SaveScene())
                        {
                            Log.Write("自动保存未被编辑器接受，请手动保存；上次已保存的地图备份仍在。");
                            pendingSave = null;
                        }
                        else
                        {
                            var job = pendingSave; var heldTicket = ticket;
                            Interlocked.Exchange(ref saveVerifying, 1);
                            try { Task.Run(() => VerifySave(job, beforeSave, heldTicket)); }
                            catch { Interlocked.Exchange(ref saveVerifying, 0); throw; }
                            ticket = null; pendingSave = null;
                        }
                    }
                    catch (Exception ex) { pendingSave = null; Log.Write("自动保存请求失败，请手动保存；上次已保存的地图备份仍在：" + ex.Message); }
                    finally { ticket?.Dispose(); }
                }
            }
            if (pendingSave != null || Session.PaintBusy || Session.MaterialBusy || Stopwatch.GetTimestamp() < nextDue || Volatile.Read(ref running) != 0 || Volatile.Read(ref saveVerifying) != 0 || MBEditor.IsEditorMissionOn()) return;
            nextDue = Stopwatch.GetTimestamp() + 300L * Stopwatch.Frequency;
            try
            {
                if (!TryResolve(name, path, out var moduleDir, out var module))
                { Log.Write("History skipped: the saved scene files could not be safely located."); return; }
                // All engine access stays on the editor thread; the worker receives only strings.
                var snapshotTimer = Stopwatch.StartNew();
                var sharedJson = JsonConvert.SerializeObject(Session.RecoveryState(scene), Formatting.Indented);
                snapshotTimer.Stop();
                Log.FileOnly("History snapshot on editor thread: " + snapshotTimer.ElapsedMilliseconds + " ms");
                Interlocked.Exchange(ref running, 1);
                var job = new Completion { Pointer = scene.Pointer, Key = key, Generation = generation, ModuleDirectory = moduleDir, Scene = name };
                Task.Run(() =>
                {
                    var workerTimer = Stopwatch.StartNew();
                    try
                    {
                        // Avoid starting a copy in the middle of a visible file write. Stability
                        // is a heuristic, not a transaction guarantee from the editor.
                        var last = HistoryWriter.Inventory(name, moduleDir);
                        var stable = Stopwatch.StartNew();
                        var deadline = Stopwatch.StartNew();
                        while (stable.Elapsed < TimeSpan.FromSeconds(3))
                        {
                            if (deadline.Elapsed > TimeSpan.FromSeconds(45)) throw new IOException("Scene files did not settle");
                            Thread.Sleep(500);
                            var current = HistoryWriter.Inventory(name, moduleDir);
                            if (!HistoryWriter.SameInventory(last, current)) stable.Restart();
                            last = current;
                        }
                        Log.FileOnly("History disk copy started");
                        var backupPath = HistoryWriter.Capture(name, module, moduleDir, sharedJson);
                        job.Success = true;
                        job.Message = "History captured (previously saved map plus separate shared-object record): " + backupPath + " | worker elapsed: " + workerTimer.ElapsedMilliseconds + " ms";
                    }
                    catch (Exception ex) { job.Message = "History failed; automatic save skipped: " + ex.Message; }
                    finally { Interlocked.Exchange(ref completed, job); Interlocked.Exchange(ref running, 0); }
                });
            }
            catch (Exception ex) { Log.Write("History failed: " + ex.Message); }
        }
        private static void Reset()
        {
            if (sceneKey != null || currentPointer != UIntPtr.Zero) generation++;
            currentPointer = UIntPtr.Zero; sceneKey = null; nextDue = 0; pendingSave = null; nextGateTry = 0;
        }
        private static void VerifySave(Completion job, System.Collections.Generic.List<HistoryWriter.SourceFile> before, IDisposable ticket)
        {
            try
            {
                var last = before;
                var stable = Stopwatch.StartNew(); var deadline = Stopwatch.StartNew(); bool changed = false;
                while (true)
                {
                    Thread.Sleep(500);
                    var current = HistoryWriter.Inventory(job.Scene, job.ModuleDirectory);
                    if (!HistoryWriter.SameInventory(before, current)) changed = true;
                    if (!HistoryWriter.SameInventory(last, current)) stable.Restart();
                    last = current;
                    if (changed && stable.Elapsed >= TimeSpan.FromSeconds(3))
                    {
                        Interlocked.Exchange(ref saveReport, "Automatic save: observed stable scene-file changes after editor request; full content and reload are not verified.");
                        return;
                    }
                    if (deadline.Elapsed >= TimeSpan.FromSeconds(20))
                    {
                        Interlocked.Exchange(ref saveReport, "自动保存后未能确认地图文件已写入；如果有未保存的编辑，请手动保存。");
                        return;
                    }
                }
            }
            catch (Exception ex) { Interlocked.Exchange(ref saveReport, "自动保存后的文件检查失败，请手动保存：" + ex.Message); }
            finally { ticket.Dispose(); Interlocked.Exchange(ref saveVerifying, 0); }
        }
        internal static bool TryResolve(string name, string raw, out string moduleDir, out string module)
        {
            moduleDir = null; module = null;
            if (string.IsNullOrWhiteSpace(name) || name == "__default_new_editor_scene_" || name == "." || name == ".." ||
                name.IndexOfAny(FilePath.GetInvalidFileNameChars()) >= 0 || string.IsNullOrWhiteSpace(raw)) return false;
            string gameRoot = FilePath.GetFullPath(FilePath.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", ".."));
            if (raw.StartsWith("$BASE/", StringComparison.Ordinal) || raw.StartsWith("$BASE\\", StringComparison.Ordinal))
                raw = FilePath.Combine(gameRoot, raw.Substring(6));
            moduleDir = FilePath.GetFullPath(raw).TrimEnd(FilePath.DirectorySeparatorChar, FilePath.AltDirectorySeparatorChar);
            string modulesDir = FilePath.GetFullPath(FilePath.Combine(gameRoot, "Modules")).TrimEnd(FilePath.DirectorySeparatorChar);
            if (!string.Equals(FilePath.GetDirectoryName(moduleDir), modulesDir, StringComparison.OrdinalIgnoreCase)) return false;
            module = FilePath.GetFileName(moduleDir);
            return File.Exists(FilePath.Combine(moduleDir, "SceneObj", name, "scene.xscene"));
        }
    }
}
