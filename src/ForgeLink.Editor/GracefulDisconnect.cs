using System;
using System.Diagnostics;

namespace ForgeLink.Editor
{
    internal enum DisconnectSaveResult { Pending, Observed, Unconfirmed }

    // A requested disconnect waits for the last supported changes. A host
    // then asks the native editor to save; guests never save the host's map.
    internal sealed class GracefulDisconnect
    {
        private readonly Func<bool> active, complete, closePending, isHost, saveInProgress, checkpointSaving, saveStarted;
        private readonly Action request, cancel, finish, resetSave, detachSave;
        private readonly Func<DisconnectSaveResult> save;
        private readonly Action<string> status;
        private readonly Func<long> clock;
        private readonly long frequency;
        private bool pending, decision, saving, saveProblem, syncSkipped, saveObserved;
        private long nextCheck, savingStarted;
        private string problem;

        public GracefulDisconnect(Func<bool> active, Action request, Func<bool> complete, Action cancel,
            Action finish, Func<bool> closePending, Action<string> status, Func<long> clock = null, long frequency = 0,
            Func<bool> isHost = null, Func<DisconnectSaveResult> save = null, Action resetSave = null, Func<bool> saveInProgress = null,
            Func<bool> checkpointSaving = null,
            Func<bool> saveStarted = null, Action detachSave = null)
        {
            this.active = active; this.request = request; this.complete = complete; this.cancel = cancel;
            this.finish = finish; this.closePending = closePending; this.status = status;
            this.clock = clock ?? Stopwatch.GetTimestamp; this.frequency = frequency > 0 ? frequency : Stopwatch.Frequency;
            this.isHost = isHost ?? (() => false); this.save = save; this.resetSave = resetSave ?? (() => { });
            this.saveInProgress = saveInProgress ?? (() => false);
            this.checkpointSaving = checkpointSaving ?? (() => false);
            this.saveStarted = saveStarted ?? (() => false);
            this.detachSave = detachSave ?? (() => { });
        }
        internal bool IsPending => pending;
        internal bool NeedsDecision => pending && decision;
        internal string DecisionWait => saveProblem ? "重试保存" : "继续等待同步";
        internal string DecisionAction => saveProblem ? "我已手动保存，断开" : (isHost() ? "保存并断开" : "直接断开");
        internal string ProgressText
        {
            get
            {
                if (!pending) return "";
                if (saveProblem) return problem + "\n可重试，或手动保存后选择断开；请勿继续编辑。";
                if (saving) return "正在请求保存房主地图并检查文件，请勿继续编辑。";
                if (decision) return "最后同步尚未完成。可继续等待，或停止等待后断开；未同步的修改可能不会到达。";
                return "正在处理最后的修改，同步完成后立即断开。";
            }
        }

        public void Start()
        {
            if (pending) return;
            if (!active()) { finish(); status("已断开连接；请自行确认地图已保存。"); return; }
            request(); resetSave(); nextCheck = 0;
            pending = true; decision = saving = saveProblem = syncSkipped = saveObserved = false; problem = null;
            status("正在同步最后的修改，完成后立即断开。");
        }
        public void Tick()
        {
            if (!pending) return;
            if (closePending()) { if (saveStarted()) detachSave(); pending = false; decision = false; return; }
            if (!active())
            {
                if (saveStarted()) detachSave();
                pending = false; status("连接已断开，请手动保存并检查未同步的修改。"); return;
            }
            try
            {
                long now = clock();
                if (saveProblem) return;
                if (checkpointSaving())
                {
                    // The last guest's departure already started the native
                    // save after draining received changes. The checkpoint
                    // keeps observing the write after the room is closed.
                    pending = false; cancel(); finish();
                    status("房间已关闭，房主地图正在后台保存。");
                    return;
                }
                if (saving)
                {
                    if (save == null) { SaveFailed("无法请求编辑器保存。"); return; }
                    var result = save();
                    if (result == DisconnectSaveResult.Pending && saveStarted() && (syncSkipped || complete()))
                    {
                        // The editor accepted the save request. Keep checking
                        // its result in the background; do not keep the room
                        // open for the disk-observation interval.
                        detachSave(); pending = false; finish();
                        status(syncSkipped ? "房间已关闭，地图正在后台保存；部分同步尚未确认。" :
                            "房间已关闭，房主地图正在后台保存。");
                        return;
                    }
                    if (result == DisconnectSaveResult.Observed)
                    {
                        if (!saveObserved) { saveObserved = true; nextCheck = 0; }
                        if (now < nextCheck) return;
                        nextCheck = now + Math.Max(1, frequency / 4);
                        if (!syncSkipped && !complete())
                        {
                            request(); resetSave(); saving = saveObserved = false; decision = false;
                            nextCheck = 0;
                            status("保存期间仍有修改需要同步，将再次同步并保存，请勿继续编辑。");
                            return;
                        }
                        pending = false; finish();
                        status(syncSkipped ? "已观察到地图文件写入；仍有未完成的同步，房间已断开。" : "已请求保存并观察到地图文件写入，房间已断开。");
                    }
                    else if (result == DisconnectSaveResult.Unconfirmed)
                        SaveFailed("无法确认保存结果。没有文件变化也可能表示地图此前已保存。");
                    else if (!saveInProgress() && now - savingStarted >= 60L * frequency)
                        SaveFailed("保存等待时间过长，尚未确认结果。");
                    return;
                }
                if (now < nextCheck) return;
                nextCheck = now + Math.Max(1, frequency / 4);
                if (complete()) BeginSaveOrFinish(now, false);
                else if (!decision)
                {
                    decision = true;
                    status("最后同步尚未完成，请选择继续等待或停止等待。");
                }
            }
            catch (Exception ex)
            {
                if (saving) SaveFailed("断开前保存未完成：" + ex.Message);
                else
                {
                    decision = true;
                    status("断开前同步未完成：" + ex.Message);
                }
            }
        }

        internal void ContinueWaiting()
        {
            if (!NeedsDecision) return;
            if (saveProblem)
            {
                resetSave(); saveProblem = decision = saveObserved = false; saving = true; savingStarted = clock();
                status("正在重试保存房主地图。");
            }
            else { decision = false; nextCheck = 0; status("继续等待最后一次同步。"); }
        }
        internal void ProceedAfterDecision()
        {
            if (!NeedsDecision) return;
            if (saveProblem)
            {
                // The user explicitly confirms that they saved manually.
                pending = false; cancel(); finish();
                status("房间已断开；请确认刚才手动保存的地图。");
                return;
            }
            cancel();
            status("已停止等待同步；尚未同步的修改可能不会到达。");
            BeginSaveOrFinish(clock(), true);
        }
        internal void CancelDisconnect()
        {
            if (!pending) return;
            if (saveStarted()) detachSave();
            pending = decision = saving = saveProblem = false; cancel();
            status("已取消断开，房间保持连接；如果已发出保存请求，编辑器仍可能继续保存。");
        }
        private void BeginSaveOrFinish(long now, bool skipped)
        {
            decision = false; syncSkipped = skipped; saveObserved = false;
            if (!isHost()) { pending = false; finish(); return; }
            saving = true; savingStarted = now;
            status(skipped ? "已停止等待同步，正在请求保存房主地图。" : "同步处理完毕，正在请求保存房主地图。");
        }
        private void SaveFailed(string message)
        {
            saving = false; saveProblem = decision = true; problem = message;
            status(message);
        }
        public void Dispose()
        {
            if (!pending) return;
            if (saveStarted()) detachSave();
            pending = false;
            if (!closePending()) cancel();
        }
    }
}
