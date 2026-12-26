#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ForgeLink.Protocol
{
    // Pure transaction planning; callers must actually apply and verify both
    // scenes and transmit the returned patches before accepting a baseline.
    internal sealed class TerrainPaintPatchSet
    {
        private const long MaxTotalWireBytes = 64L * 1024 * 1024;
        private readonly Dictionary<string, TerrainPaintPatch> patches = new Dictionary<string, TerrainPaintPatch>(StringComparer.Ordinal);
        public int Count => patches.Count;
        public IEnumerable<TerrainPaintPatch> Items => patches.Values.OrderBy(p => p.NodeX).ThenBy(p => p.NodeY);
        public TerrainPaintPatchSet(IEnumerable<TerrainPaintPatch> source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            long total = 0;
            foreach (var patch in source)
            {
                if (patch == null || patch.Count == 0 || patch.WireBytes > TerrainPaintPatch.MaxWireBytes ||
                    patches.Count >= 256 || patches.ContainsKey(Key(patch.NodeX, patch.NodeY)))
                    throw new InvalidDataException("Invalid, empty, duplicated or oversized paint patch.");
                total += patch.WireBytes;
                if (total > MaxTotalWireBytes) throw new InvalidDataException("Paint transaction exceeds its bounded transfer size.");
                patches.Add(Key(patch.NodeX, patch.NodeY), patch);
            }
        }
        public bool TryGet(int x, int y, out TerrainPaintPatch patch) => patches.TryGetValue(Key(x, y), out patch);
        public static TerrainPaintPatchSet Difference(TerrainPaintSnapshot baseline, TerrainPaintSnapshot current)
        {
            baseline.RequireSameLayout(current); var result = new List<TerrainPaintPatch>();
            for (int x = 0; x < baseline.NodesX; x++) for (int y = 0; y < baseline.NodesY; y++)
            {
                var oldNode = baseline.BorrowNode(x, y); var newNode = current.BorrowNode(x, y);
                if (ReferenceEquals(oldNode, newNode)) continue;
                var patch = TerrainPaintPatch.FromDifference(oldNode, newNode);
                if (patch.Count != 0) result.Add(patch);
            }
            return new TerrainPaintPatchSet(result);
        }
        internal static string Key(int x, int y) => x + ":" + y;
    }
    internal static class TerrainPaintTransaction
    {
        public static TerrainPaintHostPreparation PrepareHost(TerrainPaintSnapshot shared, TerrainPaintSnapshot hostNow, TerrainPaintPatchSet guestChanges)
        {
            if (shared == null || guestChanges == null) throw new ArgumentNullException();
            shared.RequireSameLayout(hostNow); var replacements = new Dictionary<string, TerrainPaintFrame>(StringComparer.Ordinal);
            var accepted = new List<TerrainPaintPatch>(); int conflicts = 0, applied = 0;
            foreach (var patch in guestChanges.Items)
            {
                var baseNode = shared.BorrowNode(patch.NodeX, patch.NodeY);
                patch.AdvanceBaseline(baseNode); // Reject edits based on a different shared scene.
                var plan = patch.Analyze(hostNow.BorrowNode(patch.NodeX, patch.NodeY));
                replacements.Add(TerrainPaintPatchSet.Key(patch.NodeX, patch.NodeY), plan.Proposed());
                conflicts = checked(conflicts + plan.Conflicts.Count);
                applied = checked(applied + plan.Applied);
                if (plan.Accepted.Count != 0) accepted.Add(plan.Accepted);
            }
            return new TerrainPaintHostPreparation(shared, Rebuild(hostNow, replacements), new TerrainPaintPatchSet(accepted), conflicts, applied);
        }
        public static TerrainPaintGuestPreparation PrepareGuest(TerrainPaintSnapshot shared, TerrainPaintSnapshot guestNow,
            TerrainPaintPatchSet originallySent, TerrainPaintPatchSet confirmedGuest, TerrainPaintPatchSet hostChanges)
        {
            if (shared == null || originallySent == null || confirmedGuest == null || hostChanges == null) throw new ArgumentNullException();
            shared.RequireSameLayout(guestNow);
            var interim = AdvanceSubset(shared, confirmedGuest, originallySent);
            var replacements = new Dictionary<string, TerrainPaintFrame>(StringComparer.Ordinal);
            var accepted = new List<TerrainPaintPatch>(); int conflicts = 0, applied = 0;
            foreach (var patch in hostChanges.Items)
            {
                var baseNode = interim.BorrowNode(patch.NodeX, patch.NodeY);
                patch.AdvanceBaseline(baseNode);
                var plan = patch.Analyze(guestNow.BorrowNode(patch.NodeX, patch.NodeY));
                replacements.Add(TerrainPaintPatchSet.Key(patch.NodeX, patch.NodeY), plan.Proposed());
                conflicts = checked(conflicts + plan.Conflicts.Count);
                applied = checked(applied + plan.Applied);
                if (plan.Accepted.Count != 0) accepted.Add(plan.Accepted);
            }
            return new TerrainPaintGuestPreparation(interim, Rebuild(guestNow, replacements), new TerrainPaintPatchSet(accepted), conflicts, applied);
        }
        internal static TerrainPaintPatchSet RetainPresent(TerrainPaintPatchSet candidates, TerrainPaintSnapshot actual)
        {
            var present = new List<TerrainPaintPatch>();
            foreach (var patch in candidates.Items)
            {
                var confirmed = patch.RetainPresent(actual.BorrowNode(patch.NodeX, patch.NodeY));
                if (confirmed.Count != 0) present.Add(confirmed);
            }
            return new TerrainPaintPatchSet(present);
        }
        internal static TerrainPaintSnapshot AdvanceSubset(TerrainPaintSnapshot baseline, TerrainPaintPatchSet confirmed, TerrainPaintPatchSet allowed)
        {
            var replacements = new Dictionary<string, TerrainPaintFrame>(StringComparer.Ordinal);
            foreach (var patch in confirmed.Items)
            {
                if (!allowed.TryGet(patch.NodeX, patch.NodeY, out var original) || !patch.IsSubsetOf(original))
                    throw new InvalidDataException("Paint acknowledgement is not a subset of the sent changes.");
                var frame = patch.AdvanceBaseline(baseline.BorrowNode(patch.NodeX, patch.NodeY));
                replacements.Add(TerrainPaintPatchSet.Key(patch.NodeX, patch.NodeY), frame);
            }
            return Rebuild(baseline, replacements);
        }
        private static TerrainPaintSnapshot Rebuild(TerrainPaintSnapshot source, Dictionary<string, TerrainPaintFrame> replacements)
        {
            if (replacements.Count == 0) return source;
            var frames = new List<TerrainPaintFrame>();
            for (int x = 0; x < source.NodesX; x++) for (int y = 0; y < source.NodesY; y++)
            {
                string key = TerrainPaintPatchSet.Key(x, y);
                frames.Add(replacements.TryGetValue(key, out var frame) ? frame : source.BorrowNode(x, y));
            }
            if (replacements.Count > frames.Count) throw new InvalidDataException("Unexpected paint transaction node.");
            return TerrainPaintSnapshot.ShareOwned(source.NodesX, source.NodesY, source.NodeSize, frames);
        }
    }
    internal sealed class TerrainPaintHostPreparation
    {
        private readonly TerrainPaintSnapshot shared;
        private readonly TerrainPaintPatchSet candidates;
        public TerrainPaintSnapshot ProposedHost { get; }
        public int Conflicts { get; }
        public int Applied { get; }
        internal TerrainPaintHostPreparation(TerrainPaintSnapshot shared, TerrainPaintSnapshot proposed, TerrainPaintPatchSet candidates, int conflicts, int applied)
        { this.shared = shared; ProposedHost = proposed; this.candidates = candidates; Conflicts = conflicts; Applied = applied; }
        public TerrainPaintHostOffer ConfirmHostActual(TerrainPaintSnapshot actual)
        {
            shared.RequireSameLayout(actual);
            var confirmed = TerrainPaintTransaction.RetainPresent(candidates, actual);
            var interim = TerrainPaintTransaction.AdvanceSubset(shared, confirmed, candidates);
            var outgoing = TerrainPaintPatchSet.Difference(interim, actual);
            return new TerrainPaintHostOffer(interim, confirmed, outgoing);
        }
    }
    internal sealed class TerrainPaintHostOffer
    {
        private readonly TerrainPaintSnapshot interim;
        public TerrainPaintPatchSet ConfirmedGuest { get; }
        public TerrainPaintPatchSet HostChanges { get; }
        internal TerrainPaintHostOffer(TerrainPaintSnapshot interim, TerrainPaintPatchSet confirmed, TerrainPaintPatchSet changes)
        { this.interim = interim; ConfirmedGuest = confirmed; HostChanges = changes; }
        public TerrainPaintSnapshot ConfirmGuestReceipt(TerrainPaintPatchSet receipt)
        { if (receipt == null) throw new ArgumentNullException(nameof(receipt)); return TerrainPaintTransaction.AdvanceSubset(interim, receipt, HostChanges); }
    }
    internal sealed class TerrainPaintGuestPreparation
    {
        private readonly TerrainPaintSnapshot interim;
        private readonly TerrainPaintPatchSet candidates;
        public TerrainPaintSnapshot ProposedGuest { get; }
        public int Conflicts { get; }
        public int Applied { get; }
        internal TerrainPaintGuestPreparation(TerrainPaintSnapshot interim, TerrainPaintSnapshot proposed, TerrainPaintPatchSet candidates, int conflicts, int applied)
        { this.interim = interim; ProposedGuest = proposed; this.candidates = candidates; Conflicts = conflicts; Applied = applied; }
        public TerrainPaintGuestReceipt ConfirmGuestActual(TerrainPaintSnapshot actual)
        {
            interim.RequireSameLayout(actual);
            var confirmed = TerrainPaintTransaction.RetainPresent(candidates, actual);
            return new TerrainPaintGuestReceipt(confirmed, TerrainPaintTransaction.AdvanceSubset(interim, confirmed, candidates));
        }
    }
    internal sealed class TerrainPaintGuestReceipt
    {
        public TerrainPaintPatchSet Accepted { get; }
        public TerrainPaintSnapshot Baseline { get; }
        internal TerrainPaintGuestReceipt(TerrainPaintPatchSet accepted, TerrainPaintSnapshot baseline) { Accepted = accepted; Baseline = baseline; }
    }
}
