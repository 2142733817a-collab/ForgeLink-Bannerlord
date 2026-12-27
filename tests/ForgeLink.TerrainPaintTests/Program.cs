using ForgeLink.Protocol;
using ForgeLink.Editor;

const int pixels = 16;
string schema = new('a', 64);
var empty = new[] { new float[pixels], new float[pixels], new float[pixels] };
var baseline = new TerrainPaintFrame(0, 0, 4, 4, schema, new[] { 1, 2, 3 }, empty);
var scratch = new float[pixels + 1];
scratch[pixels] = 1f;
Assert(baseline.MatchesLayer(0, 1, scratch), "capture compares only the active part of its scratch buffer");
Assert(!baseline.MatchesLayer(0, 2, scratch) && !baseline.MatchesLayer(0, 1, new float[pixels - 1]),
    "capture rejects mismatched slots and truncated buffers");
scratch[pixels - 1] = .00001f;
Assert(!baseline.MatchesLayer(0, 1, scratch), "a tiny edit at the far edge is not skipped");
scratch[pixels - 1] = -0.0f;
Assert(!baseline.MatchesLayer(0, 1, scratch), "binary differences are retained for native file verification");
scratch[pixels - 1] = float.NaN;
Assert(!baseline.MatchesLayer(0, 1, scratch), "non-finite input cannot reuse a valid frame");
var host = baseline.Clone();
var guest = baseline.Clone();
host.Set(0, 1, 0.4f); // Host paints one pixel.
guest.Set(1, 2, 0.7f); guest.Set(0, 2, 0.2f); // Guest paints another pixel.
host.Set(0, 3, 0.6f); guest.Set(2, 3, 0.8f); // Both edit the same pixel, with different layers.
host.Set(1, 4, 0.5f); guest.Set(1, 4, 0.5f); // Same result on both ends.
var patch = TerrainPaintPatch.FromDifference(baseline, guest);
var plan = patch.Analyze(host);
var proposed = plan.Proposed();
Assert(plan.Applied == 1 && plan.AlreadyPresent == 1 && plan.Conflicts.Count == 1, "non-overlapping, identical and conflicting edits are separated");
Assert(proposed.Get(1, 1) == 0.4f && proposed.Get(2, 2) == 0.7f && proposed.Get(1, 2) == 0.2f, "independent edits preserve the full layer vector");
Assert(proposed.Get(1, 3) == 0.6f && proposed.Get(3, 3) == 0, "same-pixel conflict keeps the host's whole vector");
Assert(plan.Conflicts[0].Host()[0] == 0.6f && plan.Conflicts[0].Peer()[2] == 0.8f, "conflict retains both sides");
Assert(plan.Accepted.Count == 2 && plan.Deferred.Count == 1, "only accepted pixels are acknowledged");
var twoWay = TerrainPaintReconcile.Prepare(baseline, host, guest);
var hostAfter = twoWay.HostProposed(); var guestAfter = twoWay.GuestProposed(); var sharedAfter = twoWay.BaselineProposed();
Assert(hostAfter.Get(1, 1) == 0.4f && guestAfter.Get(1, 1) == 0.4f && sharedAfter.Get(1, 1) == 0.4f,
    "host-only edits are proposed to the guest and advance the shared baseline");
Assert(hostAfter.Get(2, 2) == 0.7f && guestAfter.Get(2, 2) == 0.7f && sharedAfter.Get(2, 2) == 0.7f,
    "guest-only edits are proposed to the host and advance the shared baseline");
Assert(twoWay.ToHost.Conflicts.Count == 1 && twoWay.ToGuest.Conflicts.Count == 1 &&
       hostAfter.Get(1, 3) == 0.6f && guestAfter.Get(3, 3) == 0.8f && sharedAfter.Get(1, 3) == 0 && sharedAfter.Get(3, 3) == 0,
    "both directions retain conflicting local edits and their original shared baseline");
hostAfter.Set(1, 5, 0.2f); guestAfter.Set(0, 6, 0.9f);
var laterTwoWay = TerrainPaintReconcile.Prepare(sharedAfter, hostAfter, guestAfter);
Assert(laterTwoWay.HostProposed().Get(1, 6) == 0.9f && laterTwoWay.GuestProposed().Get(2, 5) == 0.2f &&
       laterTwoWay.ToHost.Conflicts.Count == 1, "later independent edits can still reconcile without dropping a pending conflict");
var random = new Random(271828);
float[] options = { 0, 0.25f, 0.5f, 0.75f };
for (int trial = 0; trial < 100; trial++)
{
    var b = new TerrainPaintFrame(0, 0, 4, 4, schema, new[] { 1, 2 }, new[] { new float[16], new float[16] });
    var h = b.Clone(); var g = b.Clone();
    for (int i = 0; i < 16; i++) for (int layer = 0; layer < 2; layer++)
    { b.Set(layer, i, options[random.Next(options.Length)]); h.Set(layer, i, options[random.Next(options.Length)]); g.Set(layer, i, options[random.Next(options.Length)]); }
    var outcome = TerrainPaintReconcile.Prepare(b, h, g);
    var ph = outcome.HostProposed(); var pg = outcome.GuestProposed(); var pb = outcome.BaselineProposed(); int expectedConflicts = 0;
    for (int i = 0; i < 16; i++)
    {
        bool hostOld = true, guestOld = true, equal = true;
        for (int layer = 1; layer <= 2; layer++)
        { hostOld &= h.Get(layer, i) == b.Get(layer, i); guestOld &= g.Get(layer, i) == b.Get(layer, i); equal &= h.Get(layer, i) == g.Get(layer, i); }
        bool conflict = !hostOld && !guestOld && !equal;
        if (conflict) expectedConflicts++;
        for (int layer = 1; layer <= 2; layer++)
        {
            float expectedHost = conflict ? h.Get(layer, i) : hostOld ? g.Get(layer, i) : h.Get(layer, i);
            float expectedGuest = conflict ? g.Get(layer, i) : expectedHost;
            float expectedBase = conflict ? b.Get(layer, i) : expectedHost;
            Assert(ph.Get(layer, i) == expectedHost && pg.Get(layer, i) == expectedGuest && pb.Get(layer, i) == expectedBase,
                "three-way reconciliation preserves conflicts and converges every non-conflicting pixel");
        }
    }
    Assert(outcome.ToHost.Conflicts.Count == expectedConflicts && outcome.ToGuest.Conflicts.Count == expectedConflicts,
        "each overlapping conflict is reported on both sides");
}
var encoded = patch.Encode();
// The height channel is a separate, one-component signed grid. Neither
// a forged layer ID nor paint's [0, 1] constraints may cross this boundary.
TerrainPaintFrame H(int x, int y) => TerrainPaintFrame.TakeHeights(x, y, 4, 4, schema, Enumerable.Repeat(-23.5f, pixels).ToArray());
var ground = H(0, 0);
var slopes = ground.Clone();
slopes.Set(0, 5, 183.3731f); slopes.Set(0, 6, -30.118f);
var heightWire = TerrainPaintPatch.FromDifference(ground, slopes).Encode();
var roundtripHeight = TerrainPaintPatch.Decode(heightWire, ground).Analyze(ground);
Assert(roundtripHeight.Applied == 2 && roundtripHeight.Proposed().LayerEquals(slopes, 0),
    "signed heights survive encode, decode and merge exactly");
var onePaintLayer = new TerrainPaintFrame(0, 0, 4, 4, schema, new[] { 1 }, new[] { new float[pixels] });
Reject(() => TerrainPaintPatch.Decode(heightWire, onePaintLayer), "height patch rejected by material receiver");
Reject(() => new TerrainPaintFrame(0, 0, 4, 4, schema, new[] { -1 }, new[] { new float[pixels] }), "untrusted height sentinel");
var wrongChannel = (byte[])heightWire.Clone(); Array.Copy(BitConverter.GetBytes(1), 0, wrongChannel, 60, 4);
Reject(() => TerrainPaintPatch.Decode(wrongChannel, ground), "material patch rejected by height receiver");
Reject(() => TerrainPaintPatch.Decode(wrongChannel, onePaintLayer), "paint cannot carry out-of-range heights");
foreach (float invalidHeight in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity, 10001f, -10001f })
{
    Reject(() => slopes.Set(0, 2, invalidHeight), "non-finite or out-of-range height");
    var badHeight = (byte[])heightWire.Clone();
    Array.Copy(BitConverter.GetBytes(invalidHeight), 0, badHeight, badHeight.Length - 4, 4);
    Reject(() => TerrainPaintPatch.Decode(badHeight, ground), "unsafe wire height");
}
var quad = new TerrainPaintSnapshot(2, 2, 100, new[] { ground, H(0,1), H(1,0), H(1,1) });
TerrainPaintSnapshot SetHeight(TerrainPaintSnapshot map, int x, int y, int index, float value)
{
    var n = map.Get(x, y); n.Set(0, index, value); return map.WithNode(n);
}
var corner = SetHeight(quad, 0, 0, 15, -23f);
Reject(() => quad.ValidateHeightUpdate(corner), "one-sided corner edit");
corner = SetHeight(SetHeight(corner, 0, 1, 12, -23f), 1, 0, 3, -23f);
Reject(() => quad.ValidateHeightUpdate(corner), "three-sided corner edit");
corner = SetHeight(corner, 1, 1, 0, -23f);
quad.ValidateHeightUpdate(corner);
var seam = SetHeight(quad, 0, 0, 13, 11f);
Reject(() => quad.ValidateHeightUpdate(seam), "one-sided X-edge edit");
seam.ValidateHeightUpdate(SetHeight(seam, 0, 1, 5, 12f));
quad.ValidateHeightUpdate(SetHeight(seam, 1, 0, 1, 11f));
var yEdge = SetHeight(quad, 0, 0, 7, -40f);
Reject(() => quad.ValidateHeightUpdate(yEdge), "one-sided Y-edge edit");
quad.ValidateHeightUpdate(SetHeight(yEdge, 0, 1, 4, -40f));
Console.WriteLine("PASS: exact signed heights, channel isolation, input bounds and edge/corner consistency");
var decoded = TerrainPaintPatch.Decode(encoded, baseline);
var replayed = decoded.Analyze(host);
Assert(replayed.Applied == plan.Applied && replayed.AlreadyPresent == plan.AlreadyPresent && replayed.Conflicts.Count == plan.Conflicts.Count &&
       replayed.Proposed().Get(2, 2) == proposed.Get(2, 2), "wire round-trip preserves merge behavior and layer vectors");
Assert(plan.Accepted.IsSubsetOf(decoded) && plan.Deferred.IsSubsetOf(decoded) && !decoded.IsSubsetOf(plan.Accepted),
    "acknowledged and deferred pixels are exact subsets of the original patch");
var truncated = encoded.Take(encoded.Length - 1).ToArray();
Reject(() => TerrainPaintPatch.Decode(truncated, baseline), "truncated paint patch");
var wrongSchema = (byte[])encoded.Clone(); wrongSchema[28] ^= 1;
Reject(() => TerrainPaintPatch.Decode(wrongSchema, baseline), "paint patch with a different layer schema");
var wrongLayer = (byte[])encoded.Clone(); wrongLayer[60] ^= 1;
Reject(() => TerrainPaintPatch.Decode(wrongLayer, baseline), "paint patch with different layer identities");
int firstEntry = 60 + 3 * 4, entryBytes = 4 + 3 * 8;
var duplicate = (byte[])encoded.Clone(); Array.Copy(duplicate, firstEntry, duplicate, firstEntry + entryBytes, 4);
Reject(() => TerrainPaintPatch.Decode(duplicate, baseline), "duplicate paint pixel");
var nonFinite = (byte[])encoded.Clone(); Array.Copy(BitConverter.GetBytes(float.NaN), 0, nonFinite, firstEntry + 4, 4);
Reject(() => TerrainPaintPatch.Decode(nonFinite, baseline), "non-finite wire weight");
var forged = (byte[])encoded.Clone(); Array.Copy(BitConverter.GetBytes(0.99f), 0, forged, firstEntry + 4 + 3 * 4, 4);
Assert(!TerrainPaintPatch.Decode(forged, baseline).IsSubsetOf(decoded), "an acknowledgement cannot invent a changed weight");
var nextBase = plan.Accepted.AdvanceBaseline(baseline);
Assert(nextBase.Get(2, 2) == 0.7f && nextBase.Get(3, 3) == 0, "acknowledgement advances accepted pixels only");
guest.Set(0, 2, 0.3f); // Simulates a later local edit after the first patch was captured.
var pending = TerrainPaintPatch.FromDifference(nextBase, guest);
Assert(pending.Count == 2, "conflict and later edit both remain pending");
empty[0][0] = 1;
Assert(baseline.Get(1, 0) == 0, "frame owns independent copies of input arrays");
var alteredConflict = plan.Conflicts[0].Peer(); alteredConflict[2] = 0;
Assert(plan.Conflicts[0].Peer()[2] == 0.8f, "returned conflict arrays cannot mutate the plan");
Reject(() => TerrainPaintPatch.FromDifference(baseline, new TerrainPaintFrame(0, 0, 4, 4, new string('b', 64), new[] { 1, 2, 3 }, new[] { new float[16], new float[16], new float[16] })), "schema mismatch");
Reject(() => new TerrainPaintFrame(0, 0, 4, 4, schema, new[] { 1, 1 }, new[] { new float[16], new float[16] }), "duplicate layer identity");
var invalid = new[] { new float[16] }; invalid[0][3] = float.NaN;
Reject(() => new TerrainPaintFrame(0, 0, 4, 4, schema, new[] { 1 }, invalid), "non-finite weight");
Reject(() => guest.Set(0, 0, float.PositiveInfinity), "non-finite paint edit");
var mismatchedBase = baseline.Clone(); mismatchedBase.Set(0, 2, 0.9f);
Reject(() => plan.Accepted.AdvanceBaseline(mismatchedBase), "baseline with an unrelated same-pixel change");
const int axis = 129;
var larger = new TerrainPaintFrame(2, 1, axis, axis, schema, new[] { 1, 2, 3, 4, 5, 6 },
    Enumerable.Range(0, 6).Select(_ => new float[axis * axis]).ToArray());
var largerHost = larger.Clone(); var largerGuest = larger.Clone();
for (int i = 0; i < 1000; i++) { largerHost.Set(0, i, 0.25f); largerGuest.Set(1, 2000 + i, 0.75f); }
var largerPlan = TerrainPaintPatch.FromDifference(larger, largerGuest).Analyze(largerHost);
Assert(largerPlan.Applied == 1000 && largerPlan.Conflicts.Count == 0 && largerPlan.Proposed().Get(1, 999) == 0.25f,
    "realistic 129-by-129 terrain node preserves a thousand independent changes on each side");
var node1 = new TerrainPaintFrame(1, 0, 4, 4, schema, new[] { 1, 2, 3 }, new[] { new float[16], new float[16], new float[16] });
var mapBase = new TerrainPaintSnapshot(2, 1, 100, new[] { baseline, node1 });
var mapReverseOrder = new TerrainPaintSnapshot(2, 1, 100, new[] { node1, baseline });
Assert(mapBase.Fingerprint() == mapReverseOrder.Fingerprint(), "map fingerprint is independent of node enumeration order");
var hostNode0 = baseline.Clone(); hostNode0.Set(0, 1, 0.4f); hostNode0.Set(0, 3, 0.6f);
var guestNode0 = baseline.Clone(); guestNode0.Set(2, 3, 0.8f);
var guestNode1 = node1.Clone(); guestNode1.Set(1, 2, 0.7f);
var mapHost = new TerrainPaintSnapshot(2, 1, 100, new[] { hostNode0, node1 });
var mapGuest = new TerrainPaintSnapshot(2, 1, 100, new[] { guestNode0, guestNode1 });
Assert(mapBase.WithNode(hostNode0).Fingerprint() == mapHost.Fingerprint() && mapBase.Get(0, 0).Get(1, 1) == 0,
    "replacing a node produces a new snapshot without changing the original");
Reject(() => mapBase.WithNode(new TerrainPaintFrame(0, 0, 4, 4, new string('b', 64), new[] { 1, 2, 3 },
    new[] { new float[16], new float[16], new float[16] })), "replacement with a different layer schema");
var mapPlan = TerrainPaintSnapshotReconcile.Prepare(mapBase, mapHost, mapGuest);
Assert(mapPlan.Conflicts == 1 && mapPlan.Guest.Get(0, 0).Get(1, 1) == 0.4f &&
       mapPlan.Host.Get(1, 0).Get(2, 2) == 0.7f && mapPlan.Baseline.Get(1, 0).Get(2, 2) == 0.7f,
    "multi-node reconciliation propagates independent edits while retaining overlapping conflicts");
Assert(mapPlan.Host.Get(0, 0).Get(1, 3) == 0.6f && mapPlan.Guest.Get(0, 0).Get(3, 3) == 0.8f,
    "multi-node reconciliation preserves both conflicting vectors");
var guestSent = TerrainPaintPatchSet.Difference(mapBase, mapGuest);
var hostPrepared = TerrainPaintTransaction.PrepareHost(mapBase, mapHost, guestSent);
Assert(hostPrepared.Conflicts == 1 && hostPrepared.ProposedHost.Get(1, 0).Get(2, 2) == 0.7f,
    "host proposal preserves overlap and stages independent guest changes");
var hostAppliedNode1 = hostPrepared.ProposedHost.Get(1, 0); hostAppliedNode1.Set(0, 5, 0.4f);
var hostActual = new TerrainPaintSnapshot(2, 1, 100, new[] { hostPrepared.ProposedHost.Get(0, 0), hostAppliedNode1 });
var offer = hostPrepared.ConfirmHostActual(hostActual);
var guestLaterNode1 = mapGuest.Get(1, 0); guestLaterNode1.Set(1, 5, 0.8f); guestLaterNode1.Set(2, 7, 0.9f);
var guestLater = new TerrainPaintSnapshot(2, 1, 100, new[] { mapGuest.Get(0, 0), guestLaterNode1 });
var guestPrepared = TerrainPaintTransaction.PrepareGuest(mapBase, guestLater, guestSent, offer.ConfirmedGuest, offer.HostChanges);
Assert(guestPrepared.Conflicts == 2 && guestPrepared.ProposedGuest.Get(0, 0).Get(1, 1) == 0.4f &&
       guestPrepared.ProposedGuest.Get(1, 0).Get(3, 7) == 0.9f && guestPrepared.ProposedGuest.Get(1, 0).Get(2, 5) == 0.8f,
    "guest proposal keeps newer local edits and identifies overlapping host edits");
var receipt = guestPrepared.ConfirmGuestActual(guestPrepared.ProposedGuest);
var hostShared = offer.ConfirmGuestReceipt(receipt.Accepted);
Assert(hostShared.Fingerprint() == receipt.Baseline.Fingerprint() && hostShared.Get(1, 0).Get(1, 5) == 0 &&
       hostShared.Get(1, 0).Get(2, 5) == 0 && hostShared.Get(1, 0).Get(3, 7) == 0,
    "both shared baselines advance only for verified non-conflicting acknowledgements");
Reject(() => offer.ConfirmGuestReceipt(guestSent), "invented guest acknowledgement");
var duplicatePatch = guestSent.Items.First();
Reject(() => new TerrainPaintPatchSet(new[] { duplicatePatch, duplicatePatch }), "duplicate transaction node");
var editedAfterHostApply = hostPrepared.ProposedHost.Get(1, 0); editedAfterHostApply.Set(1, 2, 0.5f);
var hostOverwroteAccepted = new TerrainPaintSnapshot(2, 1, 100, new[] { hostPrepared.ProposedHost.Get(0, 0), editedAfterHostApply });
var revisedOffer = hostPrepared.ConfirmHostActual(hostOverwroteAccepted);
Assert(!revisedOffer.ConfirmedGuest.TryGet(1, 0, out _), "host does not acknowledge a guest edit that is no longer present");
var guestEditedAfterApply0 = guestPrepared.ProposedGuest.Get(0, 0); guestEditedAfterApply0.Set(0, 1, 0.2f);
var guestEditedAfterApply = new TerrainPaintSnapshot(2, 1, 100, new[] { guestEditedAfterApply0, guestPrepared.ProposedGuest.Get(1, 0) });
var revisedReceipt = guestPrepared.ConfirmGuestActual(guestEditedAfterApply);
Assert(revisedReceipt.Baseline.Get(0, 0).Get(1, 1) == 0 &&
       offer.ConfirmGuestReceipt(revisedReceipt.Accepted).Fingerprint() == revisedReceipt.Baseline.Fingerprint(),
    "guest does not acknowledge a host edit that was changed again during application");
string originalSnapshotHash = mapBase.Fingerprint(); node1.Set(0, 0, 1);
Assert(mapBase.Fingerprint() == originalSnapshotHash && mapHost.Fingerprint() != originalSnapshotHash,
    "snapshots own their values and fingerprints include changes");
Reject(() => new TerrainPaintSnapshot(2, 1, 100, new[] { baseline, baseline }), "duplicate snapshot node");
Reject(() => new TerrainPaintSnapshot(2, 1, 100, new[] { baseline }), "missing snapshot node");
Reject(() => mapBase.RequireSameLayout(new TerrainPaintSnapshot(2, 1, 101, new[] { baseline, node1 })), "different node size");
var largePatch = TerrainPaintPatch.FromDifference(larger, largerGuest);
var sender = new TerrainPaintTransferSender(largePatch);
var receiver = new TerrainPaintTransferReceiver(sender.Descriptor, larger);
var corruptReceiver = new TerrainPaintTransferReceiver(sender.Descriptor, larger);
var outOfOrder = new TerrainPaintTransferReceiver(sender.Descriptor, larger);
Reject(() => outOfOrder.Append(1, new byte[] { 1 }), "out-of-order paint chunk");
Reject(() => outOfOrder.Finish(), "incomplete paint transfer");
int chunks = 0;
while (!sender.Complete)
{
    byte[] part = sender.Next(out int offset); receiver.Append(offset, part);
    byte[] corrupt = (byte[])part.Clone(); if (chunks == 0) corrupt[corrupt.Length - 1] ^= 1;
    corruptReceiver.Append(offset, corrupt); chunks++;
}
Assert(chunks > 1 && receiver.Finish().IsSubsetOf(largePatch), "multiple verified chunks reproduce the original patch");
Reject(() => corruptReceiver.Finish(), "paint transfer with a corrupted chunk");
Reject(() => receiver.Finish(), "repeated paint transfer completion");
Reject(() => new TerrainPaintTransferReceiver(sender.Descriptor, baseline), "paint transfer targeting the wrong node");
string xmlA = "<scene><terrain><layers><layer name='soil'><summer enabled='true' scale='2'><texture name='mud' type='diffuse'/></summer></layer><layer name='snow'/></layers></terrain></scene>";
string xmlEquivalent = "<scene> <terrain> <layers><!-- ignored --><layer name='soil'><summer scale='2' enabled='true'><texture type='diffuse' name='mud'/></summer></layer> <layer name='snow'/> </layers> </terrain></scene>";
string schemaA = Schema(xmlA);
Assert(schemaA == Schema(xmlEquivalent), "irrelevant whitespace, comments and attribute order do not change the layer schema");
using (var namesStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(xmlA)))
    Assert(TerrainPaintSchema.LayerNames(namesStream).SequenceEqual(new[] { "soil", "snow" }), "saved layer identifiers retain their order");
Assert(schemaA != Schema(xmlA.Replace("name='mud'", "name='sand'")), "texture changes alter the layer schema");
Assert(schemaA != Schema("<scene><terrain><layers><layer name='snow'/><layer name='soil'><summer enabled='true' scale='2'><texture name='mud' type='diffuse'/></summer></layer></layers></terrain></scene>"), "layer order is part of identity");
Reject(() => Schema("<scene><terrain><layers><layer name='same'/><layer name='same'/></layers></terrain></scene>"), "duplicate layer names");
Reject(() => Schema("<!DOCTYPE scene [<!ENTITY x 'mud'>]><scene><terrain><layers><layer name='&x;'/></layers></terrain></scene>"), "DTD-bearing scene");
Reject(() => Schema("<scene><terrain/><terrain/></scene>"), "missing layers");
var savedLayout = new TerrainPaintSnapshot(1, 1, 100, new[] {
    new TerrainPaintFrame(0, 0, 2, 2, schemaA, new[] { 1, 2 }, new[] { new float[4], new float[4] }) });
var savedPayload = SavedPayload(1, 0.25f);
string restoredHash;
using (var stream = new MemoryStream(PackSaved(savedPayload)))
{
    var restored = TerrainPaintSaved.Read(stream, savedLayout);
    restoredHash = restored.Fingerprint();
    Assert(restored.Get(0, 0).Get(1, 0) == 0.25f && restored.Get(0, 0).Get(1, 3) == 0.25f &&
        restored.Get(0, 0).Get(2, 0) == 0, "saved sparse layers reconstruct all weights with missing layers as zero");
}
Reject(() => TerrainPaintSaved.Read(new MemoryStream(PackSaved(SavedPayload(3, 0.25f))), savedLayout), "unknown saved layer");
Reject(() => TerrainPaintSaved.Read(new MemoryStream(PackSaved(SavedPayload(1, float.NaN))), savedLayout), "invalid saved layer weight");
Reject(() => TerrainPaintSaved.Read(new MemoryStream(PackSaved(savedPayload.Concat(new byte[] { 0 }).ToArray())), savedLayout), "saved terrain trailing bytes");
Reject(() => TerrainPaintSaved.Read(new MemoryStream(PackSaved(savedPayload.Take(20).ToArray())), savedLayout), "truncated saved terrain");
var invalidHeader = PackSaved(savedPayload); invalidHeader[0] ^= 1;
Reject(() => TerrainPaintSaved.Read(new MemoryStream(invalidHeader), savedLayout), "saved terrain magic");
string cacheRoot = Path.Combine(Path.GetTempPath(), "ForgeLinkPaintCacheTests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(cacheRoot);
string cacheScene = Path.Combine(cacheRoot, "scene.xscene"), cacheTerrain = Path.Combine(cacheRoot, "terrain_ed.bin");
try
{
    File.WriteAllText(cacheScene, xmlA); File.WriteAllBytes(cacheTerrain, PackSaved(savedPayload));
    using var cache = new SavedPaintBaselines(cacheScene, cacheTerrain);
    Assert(cache.Refresh(savedLayout), "saved-baseline worker starts"); WaitCache(cache);
    Assert(cache.LastError == null && cache.Find(restoredHash) != null, "background cache finds the verified saved baseline");
    Assert(!cache.Refresh(savedLayout), "an unchanged saved map does not trigger another read");
    File.WriteAllText(cacheScene, xmlA.Replace("name='mud'", "name='sand'"));
    Assert(cache.Refresh(savedLayout), "saved-baseline worker can refresh"); WaitCache(cache);
    Assert(cache.LastError != null && cache.Find(restoredHash) != null, "changed saved definitions are rejected while the previously verified baseline remains available");
    cache.Dispose(); Assert(cache.Find(restoredHash) == null && !cache.Refresh(savedLayout), "disposed cache cannot publish or schedule more work");
}
finally { File.Delete(cacheScene); File.Delete(cacheTerrain); Directory.Delete(cacheRoot); }
Console.WriteLine("PASS: conservative multi-layer paint merges, conflict preservation and acknowledged baselines; data only");

static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }
static void Reject(Action action, string message) { try { action(); } catch (InvalidDataException) { return; } throw new Exception("Accepted invalid " + message); }
static string Schema(string xml) { using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(xml)); return TerrainPaintSchema.Fingerprint(stream); }
static void WaitCache(SavedPaintBaselines cache)
{
    var timer = System.Diagnostics.Stopwatch.StartNew();
    while (cache.IsRefreshing && timer.Elapsed < TimeSpan.FromSeconds(5)) Thread.Sleep(10);
    if (cache.IsRefreshing) throw new Exception("Saved-baseline worker timed out.");
}
static byte[] SavedPayload(int id, float value)
{
    using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream);
    writer.Write(1); writer.Write(1); writer.Write(0); writer.Write(0); writer.Write(new byte[16]);
    writer.Write(2); writer.Write(2); writer.Write(new byte[64]); writer.Write(2); writer.Write(2);
    writer.Write(new byte[160]); writer.Write(1); writer.Write(id);
    for (int i = 0; i < 4; i++) writer.Write(value);
    writer.Flush(); return stream.ToArray();
}
static byte[] PackSaved(byte[] payload)
{
    var compressed = new byte[K4os.Compression.LZ4.LZ4Codec.MaximumOutputSize(payload.Length)];
    int length = K4os.Compression.LZ4.LZ4Codec.Encode(payload, 0, payload.Length, compressed, 0, compressed.Length);
    if (length < 1) throw new Exception("Could not encode test terrain.");
    using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream);
    writer.Write(0x31304b4f); writer.Write((long)length + 40); writer.Write(2L); writer.Write((long)payload.Length); writer.Write((long)length + 40);
    writer.Write(new byte[16]); writer.Write(compressed, 0, length); writer.Flush(); return stream.ToArray();
}
