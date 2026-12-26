using ForgeLink.Editor;
using ForgeLink.Protocol;

static void Check(bool value, string message) { if (!value) throw new Exception(message); }
const string schema = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
var inheritedOwners = AiFloraDensityOwners.Resolve(new[] { 2, 0, 0, 0 }, new[] { -1, 0, 0, 0 },
    new bool[,] { { true, true }, { false, false }, { false, false }, { false, false } });
Check(Enumerable.Range(0, 4).All(season => inheritedOwners[season, 0] == 0 && inheritedOwners[season, 1] == 0),
    "Preset seasons must update their common material once, preserving inheritance.");
var separateOwners = AiFloraDensityOwners.Resolve(new[] { 1, 1, 1, 1 }, new[] { -1, 0, 0, 0 },
    new bool[,] { { true }, { true }, { true }, { true } });
Check(Enumerable.Range(0, 4).All(season => separateOwners[season, 0] == season),
    "Independently configured seasons must retain their separate controls.");
Check(AiFloraDensityOwners.AddTargets(new[] { 5, 0, 0, 0 }, new[] { -1, 0, 0, 0 }).SequenceEqual(new[] { true, false, false, false }),
    "The three inherited season lists must be copied before adding a preset species.");
Check(AiFloraDensityOwners.AddTargets(new[] { 5, 2, 0, 0 }, new[] { -1, -1, 0, 1 }).SequenceEqual(new[] { true, true, false, false }),
    "The two inherited season lists must identify their distinct independent owners.");
Check(AiFloraDensityOwners.AddTargets(new[] { 0, 0, 0, 0 }, new[] { -1, 0, 0, 0 }).All(value => value),
    "A new empty layer retains explicit seasonal configurations.");
bool externalAddRejected = false;
try { AiFloraDensityOwners.AddTargets(new[] { 1, 0, 0, 0 }, new[] { -1, -2, 0, 0 }); }
catch (InvalidOperationException) { externalAddRejected = true; }
Check(externalAddRejected, "Adding a species must not override an unverified external parent.");
foreach (var badParents in new[] { new[] { -1, -1, 0, 0 }, new[] { -1, 2, 1, 0 } })
{
    bool denied = false;
    try { AiFloraDensityOwners.Resolve(new[] { 1, 0, 0, 0 }, badParents, new bool[,] { { true }, { false }, { false }, { false } }); }
    catch (InvalidOperationException) { denied = true; }
    Check(denied, "External or cyclic inheritance must be rejected before modifying a material.");
}
bool missingInheritedKind = false;
try { AiFloraDensityOwners.Resolve(new[] { 1, 0, 0, 0 }, new[] { -1, 0, 0, 0 }, new bool[,] { { false }, { false }, { false }, { false } }); }
catch (InvalidOperationException) { missingInheritedKind = true; }
Check(missingInheritedKind, "An inherited season may not silently invent a missing plant kind.");
TerrainPaintFrame Frame(int x) => new(x, 0, 5, 5, schema, new[] { 1, 2 }, new[] { new float[25], new float[25] });
var before = new TerrainPaintSnapshot(2, 1, 20, new[] { Frame(0), Frame(1) });
var heights = new AiHeightSnapshot { NodesX = 2, NodesY = 1, NodeSize = 20, GlobalMin = 0, GlobalMax = 10,
    Frames = new[] { new AiHeightFrame { X = 0, Y = 0, Width = 5, Height = 5, Values = Enumerable.Repeat(5f, 25).ToArray() },
        new AiHeightFrame { X = 1, Y = 0, Width = 5, Height = 5, Values = Enumerable.Repeat(5f, 25).ToArray() } } };
var floraBox = new AiBounds(-3, -3, -10, 23, 23, 20);
Check(AiLayerFloraFootprint.RequireInside(before, heights, 2, 1, floraBox) == null,
    "An empty material has no painted flora footprint.");
var oneArea = before.Get(0, 0); oneArea.Set(1, 12, .5f);
var insideFlora = before.WithNode(oneArea);
Check(AiLayerFloraFootprint.RequireInside(insideFlora, heights, 2, 1, floraBox).HasValue,
    "A fully contained existing paint area may be considered for a layer configuration change.");
var anotherArea = before.Get(1, 0); anotherArea.Set(1, 17, .2f);
var sharedFlora = insideFlora.WithNode(anotherArea);
bool floraScopeRejected = false;
try { AiLayerFloraFootprint.RequireInside(sharedFlora, heights, 2, 1, floraBox); }
catch (InvalidOperationException) { floraScopeRejected = true; }
Check(floraScopeRejected, "Changing a shared layer must reject when any painted region lies outside the chat Box.");
double diagonalFlora = 40 / Math.Sqrt(2);
var rotatedFlora = AiBounds.FromFrame(10, 10, 5, diagonalFlora, diagonalFlora, 0, -diagonalFlora, diagonalFlora, 0, 0, 0, 30);
Check(AiLayerFloraFootprint.RequireInside(insideFlora, heights, 2, 1, rotatedFlora).HasValue,
    "The conservative flora footprint can fit inside a rotated Box.");
floraScopeRejected = false;
try { AiLayerFloraFootprint.RequireInside(sharedFlora, heights, 2, 1, rotatedFlora); }
catch (InvalidOperationException) { floraScopeRejected = true; }
Check(floraScopeRejected, "A rotated Box must reject a shared layer beyond its actual volume.");
var box = new AiBounds(0, 0, 0, 40, 20, 10);
var plan = AiTerrainPaintPlan.Create(before, 2, 20, 10, 5, 0.8, box, (x, y) => 5);
Check(plan.ChangedSamples > 0 && before.Get(0, 0).Get(2, 22) == 0 && before.Get(1, 0).Get(2, 2) == 0,
    "Planning must not change the live snapshot.");
Check(plan.Proposed.Get(0, 0).Get(2, 22) > 0 && plan.Proposed.Get(1, 0).Get(2, 2) > 0,
    "A brush on a node boundary must update both matching edge samples.");
Check(plan.Proposed.Get(0, 0).Get(1, 22) == 0 && plan.Proposed.Get(0, 0).Get(2, 0) == 0,
    "Unselected layers and samples outside the brush must remain unchanged.");
var paintUndo = AiTerrainPaintUndo.Capture(before, plan.Proposed, 2, "mud", box, plan.Affected);
var unexpectedFrame = plan.Proposed.Get(0, 0); unexpectedFrame.Set(1, 0, 0.2f);
bool unexpectedUndoRejected = false;
try { AiTerrainPaintUndo.Capture(before, plan.Proposed.WithNode(unexpectedFrame), 2, "mud", box, plan.Affected); }
catch (InvalidOperationException) { unexpectedUndoRejected = true; }
Check(unexpectedUndoRejected, "Undo capture must reject unexpected changes outside the recorded operation even when they remain inside the Box.");
var laterFrame = plan.Proposed.Get(0, 0); laterFrame.Set(1, 0, 0.35f);
var laterElsewhere = plan.Proposed.WithNode(laterFrame);
var restored = paintUndo.Prepare(laterElsewhere, box, (x, y) => 5);
Check(restored.Get(0, 0).Get(2, 22) == 0 && restored.Get(1, 0).Get(2, 2) == 0 && restored.Get(0, 0).Get(2, 0) == 0.35f,
    "A sparse paint undo must restore both sides of a seam while preserving a later unrelated edit on the same layer and node.");
var conflictFrame = plan.Proposed.Get(0, 0); conflictFrame.Set(1, 22, 0.1f);
var conflict = plan.Proposed.WithNode(conflictFrame); bool undoRejected = false;
try { paintUndo.Prepare(conflict, box, (x, y) => 5); } catch (InvalidOperationException) { undoRejected = true; }
Check(undoRejected && conflict.Get(0, 0).Get(2, 22) == 0.1f, "A later overlapping paint edit must reject undo without changing the current snapshot.");
undoRejected = false;
try { paintUndo.Prepare(plan.Proposed, box, (x, y) => 11); } catch (InvalidOperationException) { undoRejected = true; }
Check(undoRejected, "Undo must reject if changed terrain places any restored sample outside the authorized height range.");
undoRejected = false;
try { paintUndo.Prepare(plan.Proposed, new AiBounds(17, 0, 0, 40, 20, 10), (x, y) => 5); } catch (InvalidOperationException) { undoRejected = true; }
Check(undoRejected, "Undo must reject a Box that no longer contains the recorded operation.");
var erased = AiTerrainPaintPlan.Create(plan.Proposed, 2, 20, 10, 5, 0.5, box, (x, y) => 5, true);
Check(erased.ChangedSamples > 0 && erased.Proposed.Get(0, 0).Get(2, 22) < plan.Proposed.Get(0, 0).Get(2, 22) &&
    erased.Proposed.Get(1, 0).Get(2, 2) < plan.Proposed.Get(1, 0).Get(2, 2) &&
    erased.Proposed.Get(0, 0).Get(1, 22) == plan.Proposed.Get(0, 0).Get(1, 22) && erased.Proposed.Get(0, 0).Get(2, 0) == 0,
    "Erasing must lower only the selected layer inside the brush, including both sides of a node seam.");
var eraseUndo = AiTerrainPaintUndo.Capture(plan.Proposed, erased.Proposed, 2, "mud", box, erased.Affected);
undoRejected = false;
try { paintUndo.Prepare(erased.Proposed, box, (x, y) => 5); } catch (InvalidOperationException) { undoRejected = true; }
Check(undoRejected, "Undo cannot skip a later overlapping erase step.");
var afterEraseUndo = eraseUndo.Prepare(erased.Proposed, box, (x, y) => 5);
var afterBothUndo = paintUndo.Prepare(afterEraseUndo, box, (x, y) => 5);
Check(afterBothUndo.Fingerprint() == before.Fingerprint(), "Undoing erase then paint must recover both steps in order.");
var asymmetric = AiTerrainPaintPlan.Create(before, 2, 5, 15, 1, 0.8, new AiBounds(-5, -5, 0, 45, 25, 10), (x, y) => 5);
Check(asymmetric.Proposed.Get(0, 0).Get(2, 8) > 0 && asymmetric.Proposed.Get(0, 0).Get(2, 16) == 0,
    "Native terrain rows advance world X and columns advance world Y.");
bool rejected = false;
try { AiTerrainPaintPlan.Create(before, 2, 20, 10, 5, 0.8, new AiBounds(16, 0, 0, 40, 20, 10), (x, y) => 5); }
catch (InvalidOperationException) { rejected = true; }
Check(rejected, "A brush whose sampling margin crosses the user's box must be rejected.");
rejected = false;
try { AiTerrainPaintPlan.Create(before, 2, 20, 10, 5, 0.8, box, (x, y) => x > 19 ? 11 : 5); }
catch (InvalidOperationException) { rejected = true; }
Check(rejected && before.Get(0, 0).Get(2, 22) == 0, "A terrain height outside the box must reject the entire proposal.");
var newLayer = AiTerrainLayerPlan.Create(before, new[] { "base", "mud" }, "rock_cliff", 20, 10, 5, 0.8, box, (x, y) => 5);
TerrainPaintFrame WithEmptyRock(int x) => new(x, 0, 5, 5, schema, new[] { 1, 2, 3 }, new[] { new float[25], new float[25], new float[25] });
var added = new TerrainPaintSnapshot(2, 1, 20, new[] { WithEmptyRock(0), WithEmptyRock(1) });
newLayer.VerifyAdded(added, new[] { "base", "mud", "rock_cliff" });
Check(newLayer.Brush.ChangedSamples > 0, "A new layer must preflight the actual contained brush before mutating the scene.");
var paintedWeights = new float[25]; paintedWeights[22] = 0.4f;
var paintedLayer = new TerrainPaintSnapshot(2, 1, 20, new[] {
    new TerrainPaintFrame(0, 0, 5, 5, schema, new[] { 1, 2, 3 }, new[] { new float[25], new float[25], paintedWeights }), WithEmptyRock(1) });
Check(newLayer.VerifyPainted(paintedLayer, new[] { "base", "mud", "rock_cliff" }, (x, y) => 5) == 1,
    "A native brush result inside the approved area must be counted.");
bool badAdded = false;
var outsideWeights = new float[25]; outsideWeights[0] = 0.01f;
var unexpected = new TerrainPaintSnapshot(2, 1, 20, new[] { WithEmptyRock(0),
    new TerrainPaintFrame(1, 0, 5, 5, schema, new[] { 1, 2, 3 }, new[] { new float[25], new float[25], outsideWeights }) });
try { newLayer.VerifyAdded(unexpected, new[] { "base", "mud", "rock_cliff" }); } catch (InvalidOperationException) { badAdded = true; }
Check(badAdded, "A new layer with any preexisting nonzero weight must fail validation.");
badAdded = false;
try { newLayer.VerifyPainted(unexpected, new[] { "base", "mud", "rock_cliff" }, (x, y) => 5); } catch (InvalidOperationException) { badAdded = true; }
Check(badAdded, "A native brush result outside the approved footprint must fail validation.");
badAdded = false;
var changedOld = new float[25]; changedOld[0] = 0.1f;
var altered = new TerrainPaintSnapshot(2, 1, 20, new[] {
    new TerrainPaintFrame(0, 0, 5, 5, schema, new[] { 1, 2, 3 }, new[] { changedOld, new float[25], new float[25] }), WithEmptyRock(1) });
try { newLayer.VerifyAdded(altered, new[] { "base", "mud", "rock_cliff" }); } catch (InvalidOperationException) { badAdded = true; }
Check(badAdded, "Adding a material must reject any change to an existing layer.");
badAdded = false;
try { newLayer.VerifyAdded(added, new[] { "mud", "base", "rock_cliff" }); } catch (InvalidOperationException) { badAdded = true; }
Check(badAdded, "Adding a material must reject a reordered existing layer list.");
badAdded = false;
try { AiTerrainLayerPlan.Create(before, new[] { "base", "mud" }, "rock_cliff", 20, 10, 5, 0.8,
    new AiBounds(16, 0, 0, 40, 20, 10), (x, y) => 5); } catch (InvalidOperationException) { badAdded = true; }
Check(badAdded, "Layer creation must reject an out-of-box brush before adding global metadata.");
Console.WriteLine("PASS: terrain paint plans preserve original data, cross-node seams, other layers and box boundaries");
