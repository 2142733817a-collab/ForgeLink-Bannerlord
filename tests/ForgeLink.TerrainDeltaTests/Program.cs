using ForgeLink.Protocol;
using System.IO;

// One cell per edit: different edits merge, overlapping incompatible edits do not.
var baseline = new float[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 };
var peer = (float[])baseline.Clone(); peer[1] = 2.5f; peer[5] = 6.25f;
var patch = TerrainPatch.FromDifference(1, 2, 3, 3, baseline, peer);
Assert(patch.Count == 2, "only changed samples are encoded");
var wire = patch.Encode();
Assert(wire.Length == 24 + 2 * 12, "compact fixed-size encoding");
var decoded = TerrainPatch.Decode(wire);
Assert(decoded.NodeX == 1 && decoded.NodeY == 2 && decoded.Width == 3 && decoded.Height == 3, "node identity preserved");
var host = (float[])baseline.Clone(); host[0] = 1.75f;
var original = (float[])host.Clone();
Assert(decoded.TryMerge(host, out var merged, out var conflict) && conflict == -1, "disjoint changes merge");
Assert(host.SequenceEqual(original), "host input unchanged");
Assert(merged[0] == 1.75f && merged[1] == 2.5f && merged[5] == 6.25f, "both users' changes retained");

host[1] = 7f;
original = (float[])host.Clone();
Assert(!decoded.TryMerge(host, out merged, out conflict) && merged == null && conflict == 1, "same cell conflict rejected");
Assert(host.SequenceEqual(original), "conflict leaves all host samples untouched");
var plan = decoded.Analyze(host);
var proposal = plan.CopyProposedHeights();
Assert(!plan.IsComplete && plan.Conflicts.Count == 1 && plan.Conflicts[0].Index == 1, "only conflicting sample is flagged");
Assert(plan.Conflicts[0].Baseline == 2 && plan.Conflicts[0].Host == 7 && plan.Conflicts[0].Peer == 2.5f, "all sides of conflict are preserved");
Assert(plan.AppliedCount == 1 && proposal[1] == 7 && proposal[5] == 6.25f, "safe samples proposed independently from the conflict");
Assert(host.SequenceEqual(original), "fine-grained planning does not mutate the original map");
Assert(plan.Accepted.Count == 1 && plan.Deferred.Count == 1, "accepted and deferred changes kept separately");
Assert(plan.Accepted.IsSubsetOf(decoded) && plan.Deferred.IsSubsetOf(decoded), "accepted and deferred acknowledgements refer to original edits");
Assert(!decoded.IsSubsetOf(plan.Accepted), "acknowledgement cannot invent edits");
var advanced = TerrainPatch.Decode(plan.Accepted.Encode()).AdvanceBaseline(baseline);
Assert(advanced[1] == baseline[1] && advanced[5] == peer[5] && baseline[5] == 6, "only acknowledged baseline samples advance");
var peerEditedAgain = (float[])peer.Clone(); peerEditedAgain[5] = 6.5f;
var remaining = TerrainPatch.FromDifference(1, 2, 3, 3, advanced, peerEditedAgain);
Assert(remaining.Count == 2, "conflict and edits made during transfer remain pending");
var wrongBaseline = (float[])baseline.Clone(); wrongBaseline[5] = 99;
MustReject(() => plan.Accepted.AdvanceBaseline(wrongBaseline), "acknowledgement for another baseline");
proposal[5] = -123;
Assert(plan.CopyProposedHeights()[5] == 6.25f, "callers cannot mutate stored proposal");
host[1] = peer[1];
Assert(decoded.TryMerge(host, out merged, out conflict), "identical concurrent change converges");

MustReject(() => TerrainPatch.FromDifference(0, 0, 3, 3, baseline, new float[8]), "different sample counts");
var nonfinite = (float[])peer.Clone(); nonfinite[2] = float.NaN;
MustReject(() => TerrainPatch.FromDifference(0, 0, 3, 3, baseline, nonfinite), "non-finite source height");
MustReject(() => TerrainPatch.FromDifference(-1, 0, 3, 3, baseline, peer), "negative node coordinate");
MustReject(() => TerrainPatch.Decode(wire[..^1]), "truncated payload");
MustReject(() => TerrainPatch.Decode(wire.Concat(new byte[] { 0 }).ToArray()), "trailing payload");
var wrongMagic = (byte[])wire.Clone(); wrongMagic[0] ^= 1;
MustReject(() => TerrainPatch.Decode(wrongMagic), "wrong magic");
var wrongCount = (byte[])wire.Clone(); BitConverter.GetBytes(int.MaxValue).CopyTo(wrongCount, 20);
MustReject(() => TerrainPatch.Decode(wrongCount), "oversized declared count");
var duplicate = (byte[])wire.Clone(); Array.Copy(duplicate, 24, duplicate, 36, 4);
MustReject(() => TerrainPatch.Decode(duplicate), "duplicate sample index");
var outOfRange = (byte[])wire.Clone(); BitConverter.GetBytes(9).CopyTo(outOfRange, 24);
MustReject(() => TerrainPatch.Decode(outOfRange), "out-of-range sample index");
var nanPayload = (byte[])wire.Clone(); BitConverter.GetBytes(float.NaN).CopyTo(nanPayload, 28);
MustReject(() => TerrainPatch.Decode(nanPayload), "non-finite network height");
var sameValue = (byte[])wire.Clone(); Array.Copy(sameValue, 28, sameValue, 32, 4);
MustReject(() => TerrainPatch.Decode(sameValue), "unchanged network entry");
var empty = TerrainPatch.FromDifference(0, 0, 3, 3, baseline, baseline);
Assert(empty.Count == 0 && TerrainPatch.Decode(empty.Encode()).TryMerge(baseline, out var copy, out _) && copy.SequenceEqual(baseline), "empty patch");

// Match the observed 129x129-node scale, with conflicts and compatible
// edits interleaved in the same node rather than separated into whole nodes.
const int axis = 129;
var bigBase = Enumerable.Range(0, axis * axis).Select(i => (float)(i % 100) / 10).ToArray();
var bigPeer = (float[])bigBase.Clone();
var bigHost = (float[])bigBase.Clone();
var changedIndices = new List<int>();
for (int i = 0; i < 500; i++)
{
    int index = i * 31; // Unique and inside a 129x129 node.
    changedIndices.Add(index);
    bigPeer[index] = bigBase[index] + 1f;
    if (i % 5 == 0) bigHost[index] = bigBase[index] + 2f; // incompatible
    else if (i % 5 == 1) bigHost[index] = bigPeer[index]; // converged
}
bigHost[^1] += 3f; // Host-only edit outside the peer patch.
var bigOriginal = (float[])bigHost.Clone();
var bigPatch = TerrainPatch.Decode(TerrainPatch.FromDifference(4, 4, axis, axis, bigBase, bigPeer).Encode());
var bigPlan = bigPatch.Analyze(bigHost);
var bigProposed = bigPlan.CopyProposedHeights();
Assert(bigPatch.Count == 500 && bigPlan.Conflicts.Count == 100 && bigPlan.AlreadyPresentCount == 100 && bigPlan.AppliedCount == 300,
    "realistic node reports sample-level conflicts and compatible changes");
for (int i = 0; i < changedIndices.Count; i++)
{
    int index = changedIndices[i];
    Assert(bigProposed[index] == (i % 5 == 0 ? bigHost[index] : bigPeer[index]), "fine-grained proposal preserved the correct side");
}
Assert(bigProposed[^1] == bigHost[^1] && bigHost.SequenceEqual(bigOriginal), "unrelated host edits and input retained");

// A large changed node is transported in bounded chunks with an end-to-end
// checksum, independently of the network implementation.
var fullPeer = bigBase.Select(v => v + 1f).ToArray();
var fullPatch = TerrainPatch.FromDifference(3, 4, axis, axis, bigBase, fullPeer);
var sender = new TerrainTransferSender(fullPatch);
var receiver = new TerrainTransferReceiver(sender.Descriptor);
int chunks = 0;
while (!sender.Complete)
{
    byte[] chunk = sender.Next(out int offset);
    Assert(chunk.Length <= TerrainTransferSender.MaxChunkBytes, "bounded transport chunk");
    receiver.Append(offset, chunk); chunks++;
}
Assert(chunks > 20, "large node is split into multiple chunks");
var transferred = receiver.Finish();
Assert(transferred.Count == axis * axis && transferred.TryMerge(bigBase, out var fullMerged, out _) && fullMerged.SequenceEqual(fullPeer),
    "all large-node changes survive chunk transfer");
MustReject(() => receiver.Finish(), "duplicate finish");

var orderSender = new TerrainTransferSender(fullPatch);
var orderReceiver = new TerrainTransferReceiver(orderSender.Descriptor);
var firstChunk = orderSender.Next(out int firstOffset);
MustReject(() => orderReceiver.Append(firstOffset + 1, firstChunk), "out-of-order chunk");
orderReceiver.Append(firstOffset, firstChunk);
MustReject(() => orderReceiver.Append(firstOffset, firstChunk), "replayed chunk");
MustReject(() => orderReceiver.Finish(), "incomplete transfer");

var tamperSender = new TerrainTransferSender(fullPatch);
var tamperReceiver = new TerrainTransferReceiver(tamperSender.Descriptor);
bool altered = false;
while (!tamperSender.Complete)
{
    var chunk = tamperSender.Next(out int offset);
    if (!altered) { chunk[^1] ^= 1; altered = true; }
    tamperReceiver.Append(offset, chunk);
}
MustReject(() => tamperReceiver.Finish(), "tampered transfer checksum");
var invalidDescriptor = new TerrainTransferDescriptor { Version=1, Id=Guid.NewGuid().ToString("D"), NodeX=0, NodeY=0, Size=int.MaxValue, Sha256=new string('a', 64) };
MustReject(() => new TerrainTransferReceiver(invalidDescriptor), "oversized transfer descriptor");
var wrongNodeSender = new TerrainTransferSender(fullPatch);
var wrongNode = new TerrainTransferDescriptor { Version=1, Id=wrongNodeSender.Descriptor.Id, NodeX=0, NodeY=0,
    Size=wrongNodeSender.Descriptor.Size, Sha256=wrongNodeSender.Descriptor.Sha256 };
var wrongNodeReceiver = new TerrainTransferReceiver(wrongNode);
while (!wrongNodeSender.Complete) { var chunk = wrongNodeSender.Next(out int offset); wrongNodeReceiver.Append(offset, chunk); }
MustReject(() => wrongNodeReceiver.Finish(), "transfer node identity mismatch");
Console.WriteLine("PASS: terrain delta, fine-grained conflicts, acknowledgements, bounded transfer and integrity checks");
static void Assert(bool ok, string message) { if (!ok) throw new Exception(message); }
static void MustReject(Action action, string message)
{
    try { action(); } catch (InvalidDataException) { return; }
    throw new Exception("Accepted invalid data: " + message);
}
