#nullable disable
using System;
using System.Collections.Generic;
using System.IO;

namespace ForgeLink.Protocol
{
    internal readonly struct TerrainSampleConflict
    {
        public readonly int Index;
        public readonly float Baseline;
        public readonly float Host;
        public readonly float Peer;
        public TerrainSampleConflict(int index, float baseline, float host, float peer)
        { Index = index; Baseline = baseline; Host = host; Peer = peer; }
    }

    // A plan is only an in-memory proposal. Conflicts retain all three values so
    // that a later UI can resolve them without discarding either user's change.
    internal sealed class TerrainMergePlan
    {
        private readonly float[] proposed;
        private readonly IReadOnlyList<TerrainSampleConflict> conflicts;
        public int AppliedCount { get; }
        public int AlreadyPresentCount { get; }
        public IReadOnlyList<TerrainSampleConflict> Conflicts => conflicts;
        public bool IsComplete => conflicts.Count == 0;
        // Separate patches allow a sender to advance only acknowledged samples;
        // conflicting samples remain based on the original shared baseline.
        public TerrainPatch Accepted { get; }
        public TerrainPatch Deferred { get; }

        internal TerrainMergePlan(float[] proposed, TerrainSampleConflict[] conflicts, int applied, int alreadyPresent,
            TerrainPatch accepted, TerrainPatch deferred)
        {
            this.proposed = proposed;
            this.conflicts = Array.AsReadOnly(conflicts);
            AppliedCount = applied;
            AlreadyPresentCount = alreadyPresent;
            Accepted = accepted;
            Deferred = deferred;
        }
        public float[] CopyProposedHeights() => (float[])proposed.Clone();
    }

    // Experimental, pure data logic only. This class does not read/write an
    // engine scene or send network traffic. The caller must establish that both
    // peers use the same saved map, node dimensions and common baseline.
    internal sealed class TerrainPatch
    {
        private const int Magic = 0x31504c54; // "TLP1" in little-endian bytes.
        private const int HeaderBytes = 24;
        private const int EntryBytes = 12;
        public const int MaxAxisVertices = 1025;
        public const int MaxNodeIndex = 255;
        public const int MaxSamples = MaxAxisVertices * MaxAxisVertices;

        private readonly SampleEdit[] edits;
        public int NodeX { get; }
        public int NodeY { get; }
        public int Width { get; }
        public int Height { get; }
        public int Count => edits.Length;

        private readonly struct SampleEdit
        {
            public readonly int Index;
            public readonly float Expected;
            public readonly float Value;
            public SampleEdit(int index, float expected, float value)
            { Index = index; Expected = expected; Value = value; }
        }

        private TerrainPatch(int nodeX, int nodeY, int width, int height, SampleEdit[] edits)
        { NodeX = nodeX; NodeY = nodeY; Width = width; Height = height; this.edits = edits; }

        public static TerrainPatch FromDifference(int nodeX, int nodeY, int width, int height, float[] baseline, float[] peer)
        {
            int sampleCount = ValidateGeometry(nodeX, nodeY, width, height);
            ValidateSamples(baseline, sampleCount);
            ValidateSamples(peer, sampleCount);
            var changes = new List<SampleEdit>();
            for (int i = 0; i < sampleCount; i++)
                if (baseline[i] != peer[i]) changes.Add(new SampleEdit(i, baseline[i], peer[i]));
            return new TerrainPatch(nodeX, nodeY, width, height, changes.ToArray());
        }

        // The proposal operates per sample, not per whole terrain node. A
        // conflicting sample keeps the host value and is recorded for later
        // resolution. This does not commit the proposal to an editor scene.
        public TerrainMergePlan Analyze(float[] host)
        {
            ValidateSamples(host, ValidateGeometry(NodeX, NodeY, Width, Height));
            var result = (float[])host.Clone();
            var conflicts = new List<TerrainSampleConflict>();
            var accepted = new List<SampleEdit>();
            var deferred = new List<SampleEdit>();
            int applied = 0, alreadyPresent = 0;
            foreach (var edit in edits)
            {
                if (host[edit.Index] != edit.Expected && host[edit.Index] != edit.Value)
                {
                    conflicts.Add(new TerrainSampleConflict(edit.Index, edit.Expected, host[edit.Index], edit.Value));
                    deferred.Add(edit);
                    continue;
                }
                accepted.Add(edit);
                if (host[edit.Index] == edit.Value) alreadyPresent++;
                else { result[edit.Index] = edit.Value; applied++; }
            }
            return new TerrainMergePlan(result, conflicts.ToArray(), applied, alreadyPresent,
                new TerrainPatch(NodeX, NodeY, Width, Height, accepted.ToArray()),
                new TerrainPatch(NodeX, NodeY, Width, Height, deferred.ToArray()));
        }

        // Acknowledged changes advance the peer's baseline, not its live scene.
        // Edits made during transmission therefore remain pending in the next diff.
        public float[] AdvanceBaseline(float[] baseline)
        {
            ValidateSamples(baseline, ValidateGeometry(NodeX, NodeY, Width, Height));
            foreach (var edit in edits)
                if (baseline[edit.Index] != edit.Expected && baseline[edit.Index] != edit.Value)
                    throw new InvalidDataException("Terrain acknowledgement does not match the shared baseline.");
            var result = (float[])baseline.Clone();
            foreach (var edit in edits) result[edit.Index] = edit.Value;
            return result;
        }

        // A host acknowledgement must not invent, alter, or duplicate a sample
        // the sender did not include in its original patch.
        public bool IsSubsetOf(TerrainPatch original)
        {
            if (original == null || NodeX != original.NodeX || NodeY != original.NodeY || Width != original.Width || Height != original.Height)
                return false;
            int j = 0;
            foreach (var edit in edits)
            {
                while (j < original.edits.Length && original.edits[j].Index < edit.Index) j++;
                if (j >= original.edits.Length || original.edits[j].Index != edit.Index ||
                    original.edits[j].Expected != edit.Expected || original.edits[j].Value != edit.Value) return false;
                j++;
            }
            return true;
        }

        // The strict form remains available for callers that require every
        // sample in a node to merge before applying any of that node.
        public bool TryMerge(float[] host, out float[] merged, out int conflictIndex)
        {
            var plan = Analyze(host);
            if (!plan.IsComplete) { merged = null; conflictIndex = plan.Conflicts[0].Index; return false; }
            merged = plan.CopyProposedHeights();
            conflictIndex = -1;
            return true;
        }

        public byte[] Encode()
        {
            int size = checked(HeaderBytes + EntryBytes * edits.Length);
            using (var stream = new MemoryStream(size))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(Magic);
                writer.Write(NodeX); writer.Write(NodeY); writer.Write(Width); writer.Write(Height); writer.Write(edits.Length);
                foreach (var edit in edits) { writer.Write(edit.Index); writer.Write(edit.Expected); writer.Write(edit.Value); }
                return stream.ToArray();
            }
        }

        public static TerrainPatch Decode(byte[] bytes)
        {
            if (bytes == null || bytes.Length < HeaderBytes || bytes.Length > HeaderBytes + (long)EntryBytes * MaxSamples)
                throw new InvalidDataException("Terrain patch byte length is invalid.");
            using (var stream = new MemoryStream(bytes, false))
            using (var reader = new BinaryReader(stream))
            {
                if (reader.ReadInt32() != Magic) throw new InvalidDataException("Unknown terrain patch format.");
                int x = reader.ReadInt32(), y = reader.ReadInt32(), width = reader.ReadInt32(), height = reader.ReadInt32(), count = reader.ReadInt32();
                int samples = ValidateGeometry(x, y, width, height);
                if (count < 0 || count > samples || HeaderBytes + (long)count * EntryBytes != bytes.Length)
                    throw new InvalidDataException("Terrain patch entry count is invalid.");
                var changes = new SampleEdit[count];
                int previous = -1;
                for (int i = 0; i < count; i++)
                {
                    int index = reader.ReadInt32();
                    float expected = reader.ReadSingle(), value = reader.ReadSingle();
                    if (index <= previous || index >= samples || !Finite(expected) || !Finite(value) || expected == value)
                        throw new InvalidDataException("Terrain patch contains an invalid, duplicate or unordered sample.");
                    changes[i] = new SampleEdit(index, expected, value);
                    previous = index;
                }
                return new TerrainPatch(x, y, width, height, changes);
            }
        }

        private static int ValidateGeometry(int x, int y, int width, int height)
        {
            if (x < 0 || y < 0 || x > MaxNodeIndex || y > MaxNodeIndex ||
                width < 2 || height < 2 || width > MaxAxisVertices || height > MaxAxisVertices)
                throw new InvalidDataException("Terrain node geometry is invalid or unsupported.");
            return width * height;
        }

        private static void ValidateSamples(float[] values, int expected)
        {
            if (values == null || values.Length != expected) throw new InvalidDataException("Terrain sample count is invalid.");
            foreach (float value in values) if (!Finite(value)) throw new InvalidDataException("Terrain sample must be finite.");
        }
        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
