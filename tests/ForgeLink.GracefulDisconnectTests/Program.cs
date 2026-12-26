using ForgeLink.Editor;

bool active = true, complete = false, closing = false, host = true;
int requested = 0, cancelled = 0, finished = 0, saves = 0;
long now = 0; string status = "";
DisconnectSaveResult saveResult = DisconnectSaveResult.Pending;
var subject = new GracefulDisconnect(() => active, () => requested++, () => complete, () => cancelled++,
    () => { finished++; active = false; }, () => closing, value => status = value, () => now, 1,
    () => host, () => { saves++; return saveResult; });
now = 3600; subject.Tick();
Assert(!subject.IsPending && active && requested == 0 && finished == 0, "elapsed time alone never starts a disconnect");
now = 0;
subject.Start(); subject.Start(); subject.Tick();
Assert(requested == 1 && subject.IsPending && subject.NeedsDecision && saves == 0,
    "an incomplete sync immediately offers a decision without the old fixed countdown");
Assert(active && finished == 0, "the pending decision keeps the room connected");
complete = true; now = 1; subject.Tick(); subject.Tick();
Assert(saves == 1 && active && finished == 0, "host waits for save observation");
saveResult = DisconnectSaveResult.Unconfirmed; subject.Tick();
Assert(subject.NeedsDecision && active && finished == 0, "unconfirmed save keeps the room connected");
subject.ContinueWaiting(); saveResult = DisconnectSaveResult.Observed; now = 2; subject.Tick();
Assert(finished == 1 && !active, "host disconnects after observed save and final sync");
active = true; host = false; complete = true; now = 20; subject.Start(); now = 30; subject.Tick();
Assert(finished == 2 && !active && saves == 3, "guest disconnects without saving the host map");
active = true; complete = false; now = 40; subject.Start(); closing = true; subject.Tick(); subject.Dispose();
Assert(cancelled == 0 && active && !subject.IsPending, "window close takes over the final sync");
closing = false; subject.Start(); subject.CancelDisconnect();
Assert(cancelled == 1 && active && status.Contains("取消断开"), "cancel keeps the room connected");
Console.WriteLine("PASS: immediate sync decision, host save, uncertainty, guest and close transitions");
static void Assert(bool value, string message) { if (!value) throw new Exception(message); }
