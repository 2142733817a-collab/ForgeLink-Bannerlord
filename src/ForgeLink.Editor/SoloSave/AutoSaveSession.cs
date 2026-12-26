using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ForgeLink.Editor.SoloSave
{
    // One instance per scene identity. Everything except Prepare/Verify runs on
    // the editor thread, including final checks and the call to the native saver.
    internal sealed class AutoSaveSession : IDisposable
    {
        internal delegate bool SaveScene(bool quiet, out bool suppressed);
        private readonly SceneFiles files;
        private readonly Settings settings;
        private readonly Action<string> log, warn;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private Task<SceneFiles.Prepared> preparing;
        private Task verifying;
        private SceneFiles.Prepared ready;
        private IDisposable writeLock;
        private int roots;
        private long due, lastInput, lastActivityUtc, stamp, checkAt;
        private bool activity, suspended, disposed;
        private string status;
        private long saveMs;

        internal string Status => status;
        internal bool NeedsSaveCheck(long now) => activity && now >= due && !suspended && preparing == null && verifying == null;
        internal bool HasPendingEdits => activity && !suspended;
        internal bool IsWriting => writeLock != null;

        internal AutoSaveSession(SceneFiles files, Settings settings, long now, int roots, Action<string> log, Action<string> warn)
        {
            this.files = files;
            this.settings = settings;
            this.roots = roots;
            this.log = log;
            this.warn = warn;
            Reset(now, files.Stamp());
        }

        private void Reset(long now, long currentStamp)
        {
            due = now + settings.Minutes * 60000L;
            lastInput = now;
            stamp = currentStamp;
            checkAt = now + 1500;
            activity = suspended = false;
            status = "当前场景已就绪";
            ready?.Dispose();
            ready = null;
        }

        private void DiskChanged(long now, long currentStamp)
        {
            // A manual save and another edit can both occur between the two
            // file polls. Retain activity newer than the saved version.
            bool editedSince = activity && currentStamp != 0 && lastActivityUtc > currentStamp;
            Reset(now, currentStamp);
            activity = editedSince;
            status = currentStamp == 0 ? "找不到场景文件，请先手动保存" : "检测到文件更新，已重新计时";
        }

        // now is monotonic. A busy viewport postpones a due save; it must not
        // reset the whole interval each time the artist touches the mouse.
        internal void Tick(long now, int rootCount, bool input, bool blocked, bool canSave, SaveScene request, bool hasTerrain,
            Func<bool> stillCurrent = null)
        {
            if (disposed || !settings.Enabled) return;
            if (input || roots != rootCount)
            {
                activity = true;
                lastInput = now;
                lastActivityUtc = DateTime.UtcNow.Ticks;
            }
            roots = rootCount;
            if (blocked) lastInput = now;

            if (verifying != null)
            {
                if (!verifying.IsCompleted) return;
                try
                {
                    verifying.GetAwaiter().GetResult();
                    stamp = files.Stamp();
                    status = "上次自动保存  " + DateTime.Now.ToString("HH:mm:ss");
                    log("写盘已核实 " + files.Name + " (" + saveMs + " ms)");
                }
                catch (Exception error) { Fail(now, error, true); }
                finally { verifying = null; ReleaseLock(); }
                return;
            }

            if (preparing != null)
            {
                if (!preparing.IsCompleted) return;
                try { ready = preparing.GetAwaiter().GetResult(); }
                catch (Exception error) { Fail(now, error, false); return; }
                finally { preparing = null; }
            }

            if (now >= checkAt)
            {
                checkAt = now + 1500;
                long disk = files.Stamp();
                if (disk != stamp)
                {
                    DiskChanged(now, disk);
                    return;
                }
            }

            if (suspended || stamp == 0 || !activity || now < due || !canSave) return;
            if (ready == null)
            {
                status = settings.Backup ? "正在后台备份上一次存档" : "正在检查场景文件";
                var token = lifetime.Token;
                long expected = stamp;
                preparing = Task.Run(() => files.Prepare(expected, settings.Backup, token), token);
                return;
            }

            if (blocked || now - lastInput < settings.IdleSeconds * 1000L)
            {
                status = "等待操作暂停后保存";
                return;
            }
            if (hasTerrain != ready.Terrain)
            {
                ready.Dispose();
                ready = null;
                due = now + settings.Minutes * 60000L;
                status = "地形已创建或移除，请先手动保存";
                warn(status);
                log(files.Name + " " + status);
                return;
            }

            bool attempted = false;
            try
            {
                writeLock = ForgeLink.Protocol.SceneWriteGate.TryEnter(files.ModuleDir, files.Name);
                if (writeLock == null) { status = "等待其他保存操作完成"; return; }
                if (stillCurrent != null && !stillCurrent()) return;
                files.CheckDestination();
                long currentStamp = files.Stamp();
                if (currentStamp != ready.OriginalStamp)
                {
                    DiskChanged(now, currentStamp);
                    return;
                }
                ready.Publish();
                ready.Dispose();
                ready = null;
                attempted = true;
                var watch = Stopwatch.StartNew();
                bool accepted = request(settings.Quiet, out var hidden);
                saveMs = watch.ElapsedMilliseconds;
                log("原生保存 " + files.Name + "，耗时 " + saveMs + " ms，隐藏进度窗 " + hidden + "，请求返回 " + accepted);
                if (!accepted) throw new IOException("编辑器未接受保存请求");
                long original = stamp;
                var token = lifetime.Token;
                activity = false;
                due = now + saveMs + settings.Minutes * 60000L;
                status = "正在确认写入结果";
                verifying = Task.Run(() => files.Verify(original, hasTerrain, token), token);
            }
            catch (Exception error) { Fail(now, error, attempted); }
            finally { if (verifying == null) ReleaseLock(); }
        }

        private void Fail(long now, Exception error, bool attempted)
        {
            ready?.Dispose(); ready = null;
            due = now + settings.Minutes * 60000L;
            if (attempted)
            {
                // Do not roll a possibly damaged scene over its good backup.
                suspended = true;
                stamp = files.Stamp();
            }
            status = attempted ? "写入未确认，请检查地图和备份" : "已跳过本次保存，详情见日志";
            log("自动保存失败 " + files.Name + " " + error);
            warn("自动保存未完成，" + error.Message);
        }

        private void ReleaseLock()
        {
            writeLock?.Dispose();
            writeLock = null;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            lifetime.Cancel();
            ready?.Dispose();
            ReleaseLock();
            // Never block a scene switch or shutdown on a worker. Any stale
            // completion can only release its own temporary file.
            Task pending = (Task)preparing ?? verifying;
            if (pending == null) { lifetime.Dispose(); return; }
            pending.ContinueWith(t =>
            {
                if (t.IsFaulted) { _ = t.Exception; }
                else if (t.Status == TaskStatus.RanToCompletion && t is Task<SceneFiles.Prepared> prepared)
                    prepared.Result.Dispose();
                lifetime.Dispose();
            }, TaskScheduler.Default);
        }
    }
}
