#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace ForgeLink.Protocol
{
    // Pure data experiment. This type does not capture an editor brush, send a
    // network message, write to a scene, or save terrain.
    internal sealed class TerrainPaintFrame
    {
        private const int MaxSamples = 8 * 1024 * 1024;
        private readonly int[] ids;
        private readonly float[][] weights;
        public int NodeX { get; }
        public int NodeY { get; }
        public int Width { get; }
        public int Height { get; }
        public int LayerCount => ids.Length;
        // Heights are a separate single-channel grid, in metres. Its tag can
        // only be constructed by a height adapter, never by remote input or
        // the ordinary material constructor. Never normalize or quantize Z.
        internal const int HeightId = -1;
        internal bool IsHeight => ids[0] == HeightId;
        public string Schema { get; }
        public int Samples => Width * Height;

        public TerrainPaintFrame(int nodeX, int nodeY, int width, int height, string schema, int[] layerIds, float[][] layerWeights)
            : this(nodeX, nodeY, width, height, schema, layerIds, layerWeights, false) { }
        private TerrainPaintFrame(int nodeX, int nodeY, int width, int height, string schema, int[] layerIds, float[][] layerWeights, bool takeOwnership, bool heightGrid = false)
        {
            if (nodeX < 0 || nodeX > 255 || nodeY < 0 || nodeY > 255 || width < 2 || width > 2049 || height < 2 || height > 2049 ||
                !IsHash(schema) || layerIds == null || layerWeights == null || layerIds.Length < 1 || layerIds.Length > 32 || layerWeights.Length != layerIds.Length ||
                (long)width * height * layerIds.Length > MaxSamples)
                throw new InvalidDataException("Invalid terrain paint dimensions or schema.");
            int samples = checked(width * height);
            ids = (int[])layerIds.Clone(); weights = new float[ids.Length][];
            for (int layer = 0; layer < ids.Length; layer++)
            {
                if ((heightGrid ? ids.Length != 1 || ids[layer] != HeightId : ids[layer] < 0 || ids[layer] > 255) ||
                    (layer > 0 && ids[layer] <= ids[layer - 1]) ||
                    layerWeights[layer] == null || layerWeights[layer].Length != samples)
                    throw new InvalidDataException("Invalid terrain paint layer layout.");
                weights[layer] = takeOwnership ? layerWeights[layer] : (float[])layerWeights[layer].Clone();
                foreach (float value in weights[layer]) ValidateSample(value);
            }
            NodeX = nodeX; NodeY = nodeY; Width = width; Height = height; Schema = schema;
        }
        internal static TerrainPaintFrame TakeHeights(int x, int y, int width, int height, string schema, float[] data) =>
            new TerrainPaintFrame(x, y, width, height, schema, new[] { HeightId }, new[] { data }, true, true);
        internal void ValidateSample(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value) ||
                (IsHeight ? Math.Abs(value) > 10000f : value < 0 || value > 1))
                throw new InvalidDataException(IsHeight ? "Invalid terrain height." : "Invalid terrain paint weight.");
        }
        // Only callers that have just allocated the arrays may transfer them.
        internal static TerrainPaintFrame TakeOwnership(int nodeX, int nodeY, int width, int height, string schema, int[] ids, float[][] values)
        { return new TerrainPaintFrame(nodeX, nodeY, width, height, schema, ids, values, true); }
        public float Get(int layerId, int index)
        {
            int layer = Array.BinarySearch(ids, layerId);
            if (layer < 0 || index < 0 || index >= Samples) throw new ArgumentOutOfRangeException();
            return weights[layer][index];
        }
        public TerrainPaintFrame Clone() => new TerrainPaintFrame(NodeX, NodeY, Width, Height, Schema, ids, weights, false, IsHeight);
        internal float At(int layer, int sample) => weights[layer][sample];
        internal void Set(int layer, int sample, float value)
        {
            if (layer < 0 || layer >= LayerCount || sample < 0 || sample >= Samples)
                throw new InvalidDataException("Invalid terrain paint edit.");
            ValidateSample(value);
            weights[layer][sample] = value;
        }
        internal int[] LayerIds() => (int[])ids.Clone();
        internal float[] CopyLayer(int layer) => (float[])weights[layer].Clone();
        // Reuse is stricter than numeric equality. In particular, changing a
        // sign bit on zero must not make us reuse a different binary hash.
        [StructLayout(LayoutKind.Explicit)]
        private struct WeightBits
        {
            [FieldOffset(0)] public float Weight;
            [FieldOffset(0)] public int Bits;
        }
        internal bool MatchesLayer(int index, int id, float[] sampled)
        {
            if (sampled == null || sampled.Length < Samples || index < 0 || index >= ids.Length || ids[index] != id) return false;
            // No System.Memory dependency here: the game's AppDomain can have
            // a different binding for its Unsafe runtime than the test runner.
            var source = weights[index];
            var a = new WeightBits(); var b = new WeightBits();
            for (int i = 0; i < source.Length; i++)
            {
                a.Weight = source[i]; b.Weight = sampled[i];
                if (a.Bits != b.Bits) return false;
            }
            return true;
        }
        internal bool LayerEquals(TerrainPaintFrame other, int layer)
        {
            RequireSameLayout(other);
            if (layer < 0 || layer >= ids.Length) throw new ArgumentOutOfRangeException(nameof(layer));
            var first = weights[layer]; var second = other.weights[layer];
            if (ReferenceEquals(first, second)) return true;
            for (int i = 0; i < first.Length; i++) if (first[i] != second[i]) return false;
            return true;
        }
        internal void WriteLayer(int layer, BinaryWriter writer, byte[] buffer)
        {
            int total = checked(weights[layer].Length * sizeof(float));
            for (int offset = 0; offset < total;)
            {
                int count = Math.Min(buffer.Length, total - offset);
                Buffer.BlockCopy(weights[layer], offset, buffer, 0, count); writer.Write(buffer, 0, count); offset += count;
            }
        }
        internal void RequireSameLayout(TerrainPaintFrame other)
        {
            if (other == null || NodeX != other.NodeX || NodeY != other.NodeY || Width != other.Width || Height != other.Height ||
                Schema != other.Schema || ids.Length != other.ids.Length) throw new InvalidDataException("Terrain paint layouts do not match.");
            for (int i = 0; i < ids.Length; i++) if (ids[i] != other.ids[i]) throw new InvalidDataException("Terrain paint layers do not match.");
        }
        private static bool IsHash(string text)
        {
            if (text == null || text.Length != 64) return false;
            foreach (char c in text) if (!(c >= '0' && c <= '9') && !(c >= 'a' && c <= 'f')) return false;
            return true;
        }
    }

    internal sealed class TerrainPaintConflict
    {
        private readonly float[] baseline, host, peer;
        public int Index { get; }
        internal TerrainPaintConflict(int index, float[] baseline, float[] host, float[] peer)
        { Index = index; this.baseline = baseline; this.host = host; this.peer = peer; }
        public float[] Baseline() => (float[])baseline.Clone();
        public float[] Host() => (float[])host.Clone();
        public float[] Peer() => (float[])peer.Clone();
    }

    internal sealed class TerrainPaintPlan
    {
        private readonly TerrainPaintFrame proposed;
        private readonly IReadOnlyList<TerrainPaintConflict> conflicts;
        public int Applied { get; }
        public int AlreadyPresent { get; }
        public IReadOnlyList<TerrainPaintConflict> Conflicts => conflicts;
        public TerrainPaintPatch Accepted { get; }
        public TerrainPaintPatch Deferred { get; }
        internal TerrainPaintPlan(TerrainPaintFrame proposed, TerrainPaintConflict[] conflicts, int applied, int already,
            TerrainPaintPatch accepted, TerrainPaintPatch deferred)
        { this.proposed = proposed; this.conflicts = Array.AsReadOnly(conflicts); Applied = applied; AlreadyPresent = already; Accepted = accepted; Deferred = deferred; }
        public TerrainPaintFrame Proposed() => proposed.Clone();
    }

    internal sealed class TerrainPaintPatch
    {
        private const int MaxChangedPixels = 262144;
        private const int Magic = 0x31504c50; // "PLP1" in little-endian bytes.
        private const int FixedHeaderBytes = 60;
        public const int MaxWireBytes = 8 * 1024 * 1024;
        private sealed class Edit
        {
            public int Index;
            public float[] Before, After;
        }
        private sealed class Layout
        {
            private readonly int[] ids;
            public int NodeX { get; }
            public int NodeY { get; }
            public int Width { get; }
            public int Height { get; }
            public string Schema { get; }
            public int LayerCount => ids.Length;
            public Layout(TerrainPaintFrame frame)
            { NodeX = frame.NodeX; NodeY = frame.NodeY; Width = frame.Width; Height = frame.Height; Schema = frame.Schema; ids = frame.LayerIds(); }
            public int[] LayerIds() => (int[])ids.Clone();
            public void RequireSameLayout(TerrainPaintFrame frame)
            {
                if (frame == null || NodeX != frame.NodeX || NodeY != frame.NodeY || Width != frame.Width || Height != frame.Height ||
                    Schema != frame.Schema || ids.Length != frame.LayerCount) throw new InvalidDataException("Terrain paint layouts do not match.");
                int[] other = frame.LayerIds();
                for (int i = 0; i < ids.Length; i++) if (ids[i] != other[i]) throw new InvalidDataException("Terrain paint layers do not match.");
            }
            public void RequireSameLayout(Layout other)
            {
                if (other == null || NodeX != other.NodeX || NodeY != other.NodeY || Width != other.Width || Height != other.Height ||
                    Schema != other.Schema || ids.Length != other.ids.Length) throw new InvalidDataException("Terrain paint layouts do not match.");
                for (int i = 0; i < ids.Length; i++) if (ids[i] != other.ids[i]) throw new InvalidDataException("Terrain paint layers do not match.");
            }
        }
        private readonly Layout layout;
        private readonly Edit[] edits;
        public int Count => edits.Length;
        public int NodeX => layout.NodeX;
        public int NodeY => layout.NodeY;
        public long WireBytes => FixedHeaderBytes + (long)layout.LayerCount * 4 + (long)edits.Length * (4 + layout.LayerCount * 8);
        private TerrainPaintPatch(Layout layout, Edit[] edits) { this.layout = layout; this.edits = edits; }

        public static TerrainPaintPatch FromDifference(TerrainPaintFrame baseline, TerrainPaintFrame peer)
        {
            if (baseline == null) throw new ArgumentNullException(nameof(baseline));
            baseline.RequireSameLayout(peer);
            var edits = new List<Edit>();
            for (int index = 0; index < baseline.Samples; index++)
            {
                bool changed = false;
                for (int layer = 0; layer < baseline.LayerCount; layer++)
                    if (baseline.At(layer, index) != peer.At(layer, index)) { changed = true; break; }
                if (!changed) continue;
                if (edits.Count >= MaxChangedPixels) throw new InvalidDataException("Terrain paint change exceeds the experimental limit.");
                edits.Add(new Edit { Index = index, Before = Vector(baseline, index), After = Vector(peer, index) });
            }
            return new TerrainPaintPatch(new Layout(baseline), edits.ToArray());
        }
        public TerrainPaintPlan Analyze(TerrainPaintFrame host)
        {
            layout.RequireSameLayout(host);
            var proposed = host.Clone(); var conflicts = new List<TerrainPaintConflict>();
            var accepted = new List<Edit>(); var deferred = new List<Edit>();
            int applied = 0, already = 0;
            foreach (var edit in edits)
            {
                bool old = Matches(host, edit.Index, edit.Before), same = Matches(host, edit.Index, edit.After);
                if (!old && !same)
                {
                    conflicts.Add(new TerrainPaintConflict(edit.Index, (float[])edit.Before.Clone(), Vector(host, edit.Index), (float[])edit.After.Clone()));
                    deferred.Add(edit); continue;
                }
                accepted.Add(edit);
                if (same) already++;
                else { Write(proposed, edit.Index, edit.After); applied++; }
            }
            return new TerrainPaintPlan(proposed, conflicts.ToArray(), applied, already,
                new TerrainPaintPatch(layout, accepted.ToArray()), new TerrainPaintPatch(layout, deferred.ToArray()));
        }
        public TerrainPaintFrame AdvanceBaseline(TerrainPaintFrame baseline)
        {
            layout.RequireSameLayout(baseline);
            foreach (var edit in edits)
                if (!Matches(baseline, edit.Index, edit.Before) && !Matches(baseline, edit.Index, edit.After))
                    throw new InvalidDataException("Terrain paint acknowledgement differs from the shared baseline.");
            var next = baseline.Clone();
            foreach (var edit in edits) Write(next, edit.Index, edit.After);
            return next;
        }
        // A receiver supplies its independently verified scene layout. No data
        // from a network payload is ever allowed to define or allocate a scene.
        public byte[] Encode()
        {
            int layers = layout.LayerCount;
            long length = FixedHeaderBytes + (long)layers * 4 + (long)edits.Length * (4 + layers * 8);
            if (length > MaxWireBytes) throw new InvalidDataException("Paint patch exceeds the experimental transport limit.");
            using (var stream = new MemoryStream((int)length))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(Magic); writer.Write(layout.NodeX); writer.Write(layout.NodeY); writer.Write(layout.Width); writer.Write(layout.Height);
                writer.Write(layers); writer.Write(edits.Length);
                for (int i = 0; i < 64; i += 2) writer.Write(Convert.ToByte(layout.Schema.Substring(i, 2), 16));
                foreach (int id in layout.LayerIds()) writer.Write(id);
                foreach (var edit in edits)
                {
                    writer.Write(edit.Index);
                    foreach (float value in edit.Before) writer.Write(value);
                    foreach (float value in edit.After) writer.Write(value);
                }
                return stream.ToArray();
            }
        }
        public static TerrainPaintPatch Decode(byte[] bytes, TerrainPaintFrame expected)
        {
            if (expected == null || bytes == null || bytes.Length < FixedHeaderBytes || bytes.Length > MaxWireBytes)
                throw new InvalidDataException("Paint patch byte length or expected layout is invalid.");
            using (var stream = new MemoryStream(bytes, false))
            using (var reader = new BinaryReader(stream))
            {
                if (reader.ReadInt32() != Magic || reader.ReadInt32() != expected.NodeX || reader.ReadInt32() != expected.NodeY ||
                    reader.ReadInt32() != expected.Width || reader.ReadInt32() != expected.Height)
                    throw new InvalidDataException("Paint patch node geometry does not match the verified scene.");
                int layers = reader.ReadInt32(), count = reader.ReadInt32();
                if (layers != expected.LayerCount || count < 0 || count > MaxChangedPixels || count > expected.Samples ||
                    FixedHeaderBytes + (long)layers * 4 + (long)count * (4 + layers * 8) != bytes.Length)
                    throw new InvalidDataException("Paint patch dimensions or entry count are invalid.");
                string schema = BitConverter.ToString(reader.ReadBytes(32)).Replace("-", "").ToLowerInvariant();
                if (schema != expected.Schema) throw new InvalidDataException("Paint patch layer schema does not match the scene.");
                int[] ids = expected.LayerIds();
                for (int layer = 0; layer < layers; layer++)
                    if (reader.ReadInt32() != ids[layer]) throw new InvalidDataException("Paint patch layer order does not match the scene.");
                var result = new Edit[count]; int previous = -1;
                for (int i = 0; i < count; i++)
                {
                    int index = reader.ReadInt32();
                    if (index <= previous || index >= expected.Samples) throw new InvalidDataException("Paint patch pixel index is invalid or duplicated.");
                    var old = new float[layers]; var next = new float[layers]; bool changed = false;
                    for (int layer = 0; layer < layers; layer++) { old[layer] = reader.ReadSingle(); expected.ValidateSample(old[layer]); }
                    for (int layer = 0; layer < layers; layer++) { next[layer] = reader.ReadSingle(); expected.ValidateSample(next[layer]); if (old[layer] != next[layer]) changed = true; }
                    if (!changed) throw new InvalidDataException("Paint patch includes an unchanged pixel.");
                    result[i] = new Edit { Index = index, Before = old, After = next }; previous = index;
                }
                return new TerrainPaintPatch(new Layout(expected), result);
            }
        }
        public bool IsSubsetOf(TerrainPaintPatch original)
        {
            if (original == null) return false;
            try { layout.RequireSameLayout(original.layout); } catch (InvalidDataException) { return false; }
            int j = 0;
            foreach (var edit in edits)
            {
                while (j < original.edits.Length && original.edits[j].Index < edit.Index) j++;
                if (j >= original.edits.Length || original.edits[j].Index != edit.Index) return false;
                for (int layer = 0; layer < layout.LayerCount; layer++)
                    if (original.edits[j].Before[layer] != edit.Before[layer] || original.edits[j].After[layer] != edit.After[layer]) return false;
                j++;
            }
            return true;
        }
        // An edit is confirmed only while its complete resulting layer vector
        // is still present. Later local edits remain pending for the next round.
        public TerrainPaintPatch RetainPresent(TerrainPaintFrame current)
        {
            layout.RequireSameLayout(current);
            var present = new List<Edit>();
            foreach (var edit in edits) if (Matches(current, edit.Index, edit.After)) present.Add(edit);
            return new TerrainPaintPatch(layout, present.ToArray());
        }
        private static bool Matches(TerrainPaintFrame frame, int sample, float[] vector)
        {
            for (int layer = 0; layer < frame.LayerCount; layer++) if (frame.At(layer, sample) != vector[layer]) return false;
            return true;
        }
        private static void Write(TerrainPaintFrame frame, int sample, float[] vector)
        {
            for (int layer = 0; layer < frame.LayerCount; layer++) frame.Set(layer, sample, vector[layer]);
        }
        private static float[] Vector(TerrainPaintFrame frame, int sample)
        {
            var vector = new float[frame.LayerCount];
            for (int layer = 0; layer < vector.Length; layer++) vector[layer] = frame.At(layer, sample);
            return vector;
        }
    }

    // A proposal for both peers, not a live-editor commit. The caller must
    // recheck the captured states, apply both sides and exchange receipts
    // before adopting the proposed baseline.
    internal sealed class TerrainPaintReconcilePlan
    {
        private readonly TerrainPaintFrame host, guest, baseline;
        public TerrainPaintPlan ToHost { get; }
        public TerrainPaintPlan ToGuest { get; }
        internal TerrainPaintReconcilePlan(TerrainPaintFrame host, TerrainPaintFrame guest, TerrainPaintFrame baseline,
            TerrainPaintPlan toHost, TerrainPaintPlan toGuest)
        { this.host = host; this.guest = guest; this.baseline = baseline; ToHost = toHost; ToGuest = toGuest; }
        public TerrainPaintFrame HostProposed() => host.Clone();
        public TerrainPaintFrame GuestProposed() => guest.Clone();
        public TerrainPaintFrame BaselineProposed() => baseline.Clone();
    }
    internal static class TerrainPaintReconcile
    {
        public static TerrainPaintReconcilePlan Prepare(TerrainPaintFrame baseline, TerrainPaintFrame host, TerrainPaintFrame guest)
        {
            if (baseline == null) throw new ArgumentNullException(nameof(baseline));
            baseline.RequireSameLayout(host); baseline.RequireSameLayout(guest);
            var guestChanges = TerrainPaintPatch.FromDifference(baseline, guest);
            var toHost = guestChanges.Analyze(host);
            var hostAfter = toHost.Proposed();
            var acceptedBaseline = toHost.Accepted.AdvanceBaseline(baseline);
            var hostChanges = TerrainPaintPatch.FromDifference(acceptedBaseline, hostAfter);
            var toGuest = hostChanges.Analyze(guest);
            var newBaseline = toGuest.Accepted.AdvanceBaseline(acceptedBaseline);
            return new TerrainPaintReconcilePlan(hostAfter, toGuest.Proposed(), newBaseline, toHost, toGuest);
        }
    }
}
