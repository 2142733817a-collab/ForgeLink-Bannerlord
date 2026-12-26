using ForgeLink.Editor;

static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
static AiHeightSnapshot Snapshot(float globalMax = 20)
{
    return new AiHeightSnapshot { NodesX = 1, NodesY = 1, NodeSize = 20, GlobalMin = -10, GlobalMax = globalMax,
        Frames = new[] { new AiHeightFrame { X = 0, Y = 0, Width = 21, Height = 21, Values = Enumerable.Repeat(5f, 441).ToArray() } } };
}
static bool Fails(Action action) { try { action(); return false; } catch (InvalidOperationException) { return true; } }
static AiHeightSnapshot TwoNodes()
{
    return new AiHeightSnapshot { NodesX = 2, NodesY = 1, NodeSize = 20, GlobalMin = -10, GlobalMax = 20,
        Frames = Enumerable.Range(0, 2).Select(x => new AiHeightFrame { X = x, Y = 0, Width = 21, Height = 21,
            Values = Enumerable.Repeat(5f, 441).ToArray() }).ToArray() };
}
var box = new AiBounds(-10, -10, 0, 30, 30, 10);
var before = Snapshot();
var undoAfter = Snapshot(); undoAfter.Frames[0].Values[120] = 5.3f; undoAfter.Frames[0].Values[121] = 5.2f;
var undoRecord = AiTerrainHeightUndo.Capture(before, undoAfter, box);
var undoCurrent = Snapshot(); undoCurrent.Frames[0].Values[120] = 5.3f; undoCurrent.Frames[0].Values[121] = 5.2f;
undoCurrent.Frames[0].Values[320] = 7f; // A later, independent edit in the same node.
var undone = undoRecord.Prepare(undoCurrent, box);
Check(undoRecord.ChangedSamples == 2 && undone.Frames[0].Values[120] == 5f && undone.Frames[0].Values[121] == 5f &&
    undone.Frames[0].Values[320] == 7f && undoCurrent.Frames[0].Values[120] == 5.3f,
    "Sparse undo must restore only its own samples and preserve later independent edits without mutating its input.");
undoCurrent.Frames[0].Values[120] = 6f;
Check(Fails(() => undoRecord.Prepare(undoCurrent, box)) && undoCurrent.Frames[0].Values[121] == 5.2f,
    "Undo must reject a conflict before restoring any samples.");
undoCurrent.Frames[0].Values[120] = 5.3f;
undoCurrent.Frames[0].Values[0] = 21f;
Check(Fails(() => undoRecord.Prepare(undoCurrent, box)), "Undo must reject out-of-range values anywhere in a touched node before re-encoding it.");
undoCurrent.Frames[0].Values[0] = 5f;
Check(Fails(() => undoRecord.Prepare(undoCurrent, new AiBounds(0, 0, 0, 4, 20, 10))) &&
    Fails(() => AiTerrainHeightUndo.Capture(before, undoAfter, new AiBounds(0, 0, 0, 4, 20, 10))),
    "Both recorded changes and undo execution must remain inside the current Box.");
var seamBefore = TwoNodes(); var seamAfter = TwoNodes();
seamAfter.Frames[0].Values[20 * 21 + 15] = 5.3f; seamAfter.Frames[1].Values[15] = 5.3f;
var seamBox = new AiBounds(15, 10, 0, 25, 20, 10); var seamUndo = AiTerrainHeightUndo.Capture(seamBefore, seamAfter, seamBox);
var seamCurrent = TwoNodes(); seamCurrent.Frames[0].Values[20 * 21 + 15] = 5.3f; seamCurrent.Frames[1].Values[15] = 5.3f;
seamCurrent.Frames[1].Values[400] = 6f;
var seamRestored = seamUndo.Prepare(seamCurrent, seamBox);
Check(seamRestored.Frames[0].Values[20 * 21 + 15] == 5 && seamRestored.Frames[1].Values[15] == 5 &&
    seamRestored.Frames[1].Values[400] == 6, "Undo across a terrain seam must restore both seam samples while preserving later unrelated work.");
seamCurrent.Frames[1].Values[15] = 5.4f;
Check(Fails(() => seamUndo.Prepare(seamCurrent, seamBox)), "A conflict on either side of a terrain seam must reject the whole undo.");
var ledger = new AiUndoLedger(); ledger.AddHeight("raise_terrain", undoRecord); ledger.AddBarrier("delete_object", null);
Check(ledger.Count == 2 && ledger.Latest.Height == null && ledger.Latest.Unavailable.Contains("不能逐步撤回"),
    "An unsupported operation must remain a visible undo barrier instead of being skipped.");
var barrier = ledger.Latest; ledger.RemoveLatest(barrier); Check(ReferenceEquals(ledger.Latest.Height, undoRecord),
    "Undo entries must retain per-chat order and expose earlier work only after the latest step is handled.");
Check(Fails(() => ledger.RemoveLatest(barrier)), "A stale undo entry must not remove a different step.");
var otherLedger = new AiUndoLedger(); var paintRecord = new TestUndoRecord(3);
otherLedger.AddRecord("paint_terrain", paintRecord);
Check(ReferenceEquals(otherLedger.Latest.Record, paintRecord) && ReferenceEquals(ledger.Latest.Height, undoRecord),
    "Different chats must retain independent ordered undo records of different operation types.");
otherLedger.AddRecord("oversized", new TestUndoRecord(500001));
Check(otherLedger.Latest.Record == null && otherLedger.Latest.Unavailable.Contains("容量"),
    "An oversized step must remain a visible barrier rather than allowing undo to skip it.");
var plan = AiTerrainHeightPlan.Create(before, 5, 15, 1, 0.4f, box);
var valid = Snapshot(); valid.Frames[0].Values[120] += 0.3f;
Check(plan.Verify(valid) == 1 && before.Frames[0].Values[120] == 5, "A bounded raise must be verifiable without mutating the snapshot.");
var transposed = Snapshot(); transposed.Frames[0].Values[320] += 0.3f;
Check(Fails(() => plan.Verify(transposed)), "An X/Y-transposed brush outside its permitted footprint must fail.");
var tooHigh = Snapshot(); tooHigh.Frames[0].Values[120] += 2;
Check(Fails(() => plan.Verify(tooHigh)), "An unexpectedly large raise must fail.");
var lowered = Snapshot(); lowered.Frames[0].Values[120] -= 0.2f;
Check(Fails(() => plan.Verify(lowered)), "A raise brush must not lower terrain.");
var lowerPlan = AiTerrainHeightPlan.Create(before, 5, 15, 1, 0.2, box, true);
Check(lowerPlan.Verify(lowered) == 1 && Fails(() => lowerPlan.Verify(valid)), "A lower brush must lower rather than raise terrain.");
var lowRange = Snapshot(); lowRange.GlobalMin = 4.9f;
Check(Fails(() => AiTerrainHeightPlan.Create(lowRange, 5, 15, 1, 0.2, box, true)),
    "A lowering brush must not expand the existing global height encoding.");
var changedRange = Snapshot(21); changedRange.Frames[0].Values[120] += 0.3f;
Check(Fails(() => plan.Verify(changedRange)), "A changed global range must fail.");
Check(Fails(() => AiTerrainHeightPlan.Create(before, 5, 15, 1, 0.2, new AiBounds(3, 0, 0, 20, 20, 10))),
    "The entire brush and sampling margin must fit inside the selected box.");
Check(Fails(() => AiTerrainHeightPlan.Create(Snapshot(5.1f), 5, 15, 1, 0.2, box)),
    "A brush must not expand the existing global height encoding.");
var outsideRange = Snapshot(); outsideRange.Frames[0].Values[0] = 21;
Check(Fails(() => AiTerrainHeightPlan.Create(outsideRange, 5, 15, 1, 0.2, box)),
    "An affected node with an existing out-of-range sample must be rejected.");
var rough = Snapshot(); rough.Frames[0].Values[120] = 7; rough.Frames[0].Values[121] = 3;
var smooth = AiTerrainSmoothPlan.Create(rough, 5, 15, 1, 0.2, 2, box);
var smoothed = Snapshot(); smoothed.Frames[0].Values[120] = 6; smoothed.Frames[0].Values[121] = 4;
Check(smooth.Verify(smoothed) == 2, "A smooth brush can lower peaks and raise valleys within its sampled range.");
var outsideSmooth = Snapshot(); outsideSmooth.Frames[0].Values[120] = 6; outsideSmooth.Frames[0].Values[121] = 4; outsideSmooth.Frames[0].Values[320] = 5.1f;
Check(Fails(() => smooth.Verify(outsideSmooth)), "Smoothing must not affect transposed or other out-of-box samples.");
var overshoot = Snapshot(); overshoot.Frames[0].Values[120] = 7.1f; overshoot.Frames[0].Values[121] = 3;
Check(Fails(() => smooth.Verify(overshoot)), "Smoothing must not create a new peak beyond its sampled range.");
var changedSmoothRange = Snapshot(21); changedSmoothRange.Frames[0].Values[120] = 7; changedSmoothRange.Frames[0].Values[121] = 3;
Check(Fails(() => smooth.Verify(changedSmoothRange)), "Smoothing must not change global height encoding.");
Check(Fails(() => AiTerrainSmoothPlan.Create(rough, 5, 15, 1, 0.2, 2, new AiBounds(3, 0, 0, 20, 20, 10))),
    "The smoothing footprint and sampling margin must fit inside the box.");
Check(Fails(() => AiTerrainSmoothPlan.Create(rough, 5, 15, 1, 0.2, 2, new AiBounds(-10, -10, 4, 30, 30, 10))),
    "Smoothing must reject a source height outside the box.");
Check(Fails(() => AiTerrainSmoothPlan.Create(outsideRange, 5, 15, 1, 0.2, 2, box)),
    "Smoothing must reject an affected node with a pre-existing out-of-range height.");
Check(AiTerrainSmoothPlan.Create(before, 5, 15, 1, 0.2, 2, box).Verify(Snapshot()) == 0,
    "Smoothing an already flat region may produce no changes.");
bool invalidSmooth = false;
try { AiTerrainSmoothPlan.Create(rough, 5, 15, 9, 0.2, 2, box); } catch (ArgumentException) { invalidSmooth = true; }
Check(invalidSmooth, "Unbounded smoothing parameters must be rejected.");
var flatten = AiTerrainFlattenPlan.Create(rough, 5, 15, 1, 0.2, 2, 5, box);
Check(flatten.Verify(smoothed) == 2, "Flattening must permit heights on both sides to approach the target.");
var away = Snapshot(); away.Frames[0].Values[120] = 7.1f; away.Frames[0].Values[121] = 3;
Check(Fails(() => flatten.Verify(away)), "Flattening must not move a height away from the target.");
Check(Fails(() => flatten.Verify(outsideSmooth)), "Flattening must reject samples outside the brush footprint.");
Check(Fails(() => flatten.Verify(changedSmoothRange)), "Flattening must not change global height encoding.");
Check(Fails(() => AiTerrainFlattenPlan.Create(rough, 5, 15, 1, 0.2, 2, 11, box)),
    "A flatten target outside the box must be rejected before editing.");
Check(Fails(() => AiTerrainFlattenPlan.Create(rough, 5, 15, 1, 0.2, 2, 20, new AiBounds(-10, -10, -10, 30, 30, 30))),
    "A flatten target outside the global height encoding must be rejected.");
Check(AiTerrainFlattenPlan.Create(before, 5, 15, 1, 0.2, 2, 5, box).Verify(Snapshot()) == 0,
    "Flattening an already level area may produce no changes.");
var scatterBox = new AiBounds(-10, 0, -7, 20, 30, 17);
var scatterBounds = AiScatterBounds.ForBrush(before, 10, scatterBox, 5, 15, 1, 1);
Check(scatterBox.Contains(scatterBounds) && scatterBounds.MinX == -9 && scatterBounds.MaxZ == 16,
    "Local scatter must reserve the brush, sampling halo and complete plant model.");
Check(Fails(() => AiScatterBounds.ForBrush(before, 10, new AiBounds(0, 0, -7, 20, 30, 17), 5, 15, 1, 1)) &&
      Fails(() => AiScatterBounds.ForBrush(before, 10, new AiBounds(-10, 0, 0, 20, 30, 17), 5, 15, 1, 1)) &&
      Fails(() => AiScatterBounds.ForBrush(before, double.NaN, scatterBox, 5, 15, 1, 1)),
    "Scatter must reject insufficient horizontal or vertical clearance and invalid resource bounds.");
var remotePeak = Snapshot(); remotePeak.Frames[0].Values[20 * 21] = 19;
Check(scatterBox.Contains(AiScatterBounds.ForBrush(remotePeak, 10, scatterBox, 5, 15, 1, 1)),
    "Terrain far outside the local brush should not force an oversized Box.");
var localPeak = Snapshot(); localPeak.Frames[0].Values[120] = 8;
Check(Fails(() => AiScatterBounds.ForBrush(localPeak, 10, scatterBox, 5, 15, 1, 1)),
    "A local slope must have enough vertical clearance for the full plant model.");
var interpolationPeak = Snapshot(); interpolationPeak.Frames[0].Values[10 * 21 + 15] = 8;
Check(Fails(() => AiScatterBounds.ForBrush(interpolationPeak, 10, scatterBox, 5, 15, 1, 1)),
    "Scatter height bounds must include neighboring samples used by terrain interpolation.");
Console.WriteLine("PASS: height plans enforce the box, native X/Y order, existing global range, and bounded raise");

sealed class TestUndoRecord : IAiUndoRecord
{
    public int Samples { get; }
    public TestUndoRecord(int samples) { Samples = samples; }
}
