#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace ForgeLink.Protocol
{
    // Pure, bounded in-memory experiment: fingerprints terrain paint weights
    // and the supplied layer schema, not scene objects, assets, or live edits.
    internal sealed class TerrainPaintSnapshot
    {
        private const long MaxValues = 16L * 1024 * 1024;
        private readonly TerrainPaintFrame[] nodes;
        private string fingerprint;
        public int NodesX { get; }
        public int NodesY { get; }
        public float NodeSize { get; }
        public string Schema { get; }
        internal bool IsHeight => nodes[0].IsHeight;
        public TerrainPaintSnapshot(int nodesX, int nodesY, float nodeSize, IEnumerable<TerrainPaintFrame> source)
            : this(nodesX, nodesY, nodeSize, source, false) { }
        private TerrainPaintSnapshot(int nodesX, int nodesY, float nodeSize, IEnumerable<TerrainPaintFrame> source, bool shareOwnedFrames)
        {
            if (nodesX < 1 || nodesY < 1 || nodesX > 16 || nodesY > 16 || float.IsNaN(nodeSize) ||
                float.IsInfinity(nodeSize) || nodeSize <= 0 || nodeSize > 1000 || source == null)
                throw new InvalidDataException("Invalid terrain paint snapshot geometry.");
            NodesX = nodesX; NodesY = nodesY; NodeSize = nodeSize;
            nodes = new TerrainPaintFrame[checked(nodesX * nodesY)]; long values = 0; int[] firstIds = null;
            foreach (var frame in source)
            {
                if (frame == null || frame.NodeX < 0 || frame.NodeX >= nodesX || frame.NodeY < 0 || frame.NodeY >= nodesY)
                    throw new InvalidDataException("Terrain paint snapshot contains an invalid node.");
                int index = frame.NodeX * nodesY + frame.NodeY;
                if (nodes[index] != null) throw new InvalidDataException("Terrain paint snapshot contains duplicate nodes.");
                int[] ids = frame.LayerIds();
                if (firstIds == null) { firstIds = ids; Schema = frame.Schema; }
                else
                {
                    if (frame.Schema != Schema || ids.Length != firstIds.Length) throw new InvalidDataException("Terrain paint snapshot layer schemas differ.");
                    for (int i = 0; i < ids.Length; i++) if (ids[i] != firstIds[i]) throw new InvalidDataException("Terrain paint snapshot layer identities differ.");
                }
                values += (long)frame.Samples * frame.LayerCount;
                if (values > MaxValues) throw new InvalidDataException("Terrain paint snapshot exceeds its memory bound.");
                nodes[index] = shareOwnedFrames ? frame : frame.Clone();
            }
            foreach (var frame in nodes) if (frame == null) throw new InvalidDataException("Terrain paint snapshot is missing a node.");
        }
        // Internal callers must transfer frames that will no longer be mutated.
        internal static TerrainPaintSnapshot ShareOwned(int nodesX, int nodesY, float nodeSize, IEnumerable<TerrainPaintFrame> frames)
        { return new TerrainPaintSnapshot(nodesX, nodesY, nodeSize, frames, true); }
        public TerrainPaintFrame Get(int x, int y)
        {
            return BorrowNode(x, y).Clone();
        }
        // Internal algorithms may read this owned frame but must never call Set.
        internal TerrainPaintFrame BorrowNode(int x, int y)
        { if (x < 0 || x >= NodesX || y < 0 || y >= NodesY) throw new ArgumentOutOfRangeException(); return nodes[x * NodesY + y]; }
        public TerrainPaintSnapshot WithNode(TerrainPaintFrame replacement)
        {
            if (replacement == null || replacement.NodeX < 0 || replacement.NodeX >= NodesX || replacement.NodeY < 0 || replacement.NodeY >= NodesY)
                throw new InvalidDataException("Replacement terrain node is invalid.");
            int index = replacement.NodeX * NodesY + replacement.NodeY;
            nodes[index].RequireSameLayout(replacement);
            var frames = new TerrainPaintFrame[nodes.Length]; Array.Copy(nodes, frames, nodes.Length); frames[index] = replacement.Clone();
            return ShareOwned(NodesX, NodesY, NodeSize, frames);
        }
        public void RequireSameLayout(TerrainPaintSnapshot other)
        {
            if (other == null || NodesX != other.NodesX || NodesY != other.NodesY || NodeSize != other.NodeSize || Schema != other.Schema)
                throw new InvalidDataException("Terrain paint snapshots have different geometry or schemas.");
            for (int i = 0; i < nodes.Length; i++) nodes[i].RequireSameLayout(other.nodes[i]);
        }
        // The editor stores a shared vertex twice at an edge and four
        // times at a corner. Reject a partial seam before writing any node.
        // Leave pre-existing discontinuities outside the edit untouched.
        internal void ValidateHeightUpdate(TerrainPaintSnapshot after)
        {
            RequireSameLayout(after);
            if (!IsHeight) throw new InvalidDataException("Expected editable height samples.");
            for (int x = 0; x < NodesX; x++) for (int y = 0; y < NodesY; y++)
            {
                int n = x * NodesY + y;
                if (x + 1 < NodesX) CheckEdge(after, n, n + NodesY, true);
                if (y + 1 < NodesY) CheckEdge(after, n, n + 1, false);
            }
        }
        private void CheckEdge(TerrainPaintSnapshot after, int a, int b, bool alongX)
        {
            var left = nodes[a]; var right = nodes[b];
            var nextLeft = after.nodes[a]; var nextRight = after.nodes[b];
            if (ReferenceEquals(left, nextLeft) && ReferenceEquals(right, nextRight)) return;
            int count = alongX ? left.Width : left.Height;
            if (count != (alongX ? right.Width : right.Height))
                throw new InvalidDataException("Adjacent terrain nodes use different height resolutions.");
            for (int i = 0; i < count; i++)
            {
                int u = alongX ? (left.Height - 1) * left.Width + i : i * left.Width + left.Width - 1;
                int v = alongX ? i : i * right.Width;
                float first = nextLeft.At(0, u), second = nextRight.At(0, v);
                if (first != second && (first != left.At(0, u) || second != right.At(0, v)))
                    throw new InvalidDataException("地形接缝两侧的高度不一致，已保留原地形。");
            }
        }
        public string Fingerprint()
        {
            var cached = System.Threading.Volatile.Read(ref fingerprint);
            if (cached != null) return cached;
            if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Paint snapshot hashing requires little-endian floats.");
            using (var sha = SHA256.Create())
            using (var crypto = new CryptoStream(Stream.Null, sha, CryptoStreamMode.Write))
            using (var writer = new BinaryWriter(crypto, Encoding.UTF8, true))
            {
                writer.Write(0x31535050); writer.Write(NodesX); writer.Write(NodesY); writer.Write(NodeSize); writer.Write(Schema);
                var buffer = new byte[64 * 1024];
                foreach (var frame in nodes)
                {
                    writer.Write(frame.NodeX); writer.Write(frame.NodeY); writer.Write(frame.Width); writer.Write(frame.Height); writer.Write(frame.LayerCount);
                    int[] ids = frame.LayerIds();
                    for (int layer = 0; layer < ids.Length; layer++)
                    {
                        writer.Write(ids[layer]); frame.WriteLayer(layer, writer, buffer);
                    }
                }
                writer.Flush(); crypto.FlushFinalBlock();
                string computed = BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
                System.Threading.Interlocked.CompareExchange(ref fingerprint, computed, null);
                return fingerprint;
            }
        }
    }
    internal sealed class TerrainPaintSnapshotPlan
    {
        public TerrainPaintSnapshot Host { get; }
        public TerrainPaintSnapshot Guest { get; }
        public TerrainPaintSnapshot Baseline { get; }
        public int Conflicts { get; }
        internal TerrainPaintSnapshotPlan(TerrainPaintSnapshot host, TerrainPaintSnapshot guest, TerrainPaintSnapshot baseline, int conflicts)
        { Host = host; Guest = guest; Baseline = baseline; Conflicts = conflicts; }
    }
    internal static class TerrainPaintSnapshotReconcile
    {
        public static TerrainPaintSnapshotPlan Prepare(TerrainPaintSnapshot baseline, TerrainPaintSnapshot host, TerrainPaintSnapshot guest)
        {
            if (baseline == null) throw new ArgumentNullException(nameof(baseline));
            baseline.RequireSameLayout(host); baseline.RequireSameLayout(guest);
            var hosts = new List<TerrainPaintFrame>(); var guests = new List<TerrainPaintFrame>(); var bases = new List<TerrainPaintFrame>();
            int conflicts = 0;
            for (int x = 0; x < baseline.NodesX; x++) for (int y = 0; y < baseline.NodesY; y++)
            {
                var plan = TerrainPaintReconcile.Prepare(baseline.BorrowNode(x, y), host.BorrowNode(x, y), guest.BorrowNode(x, y));
                if (plan.ToHost.Conflicts.Count != plan.ToGuest.Conflicts.Count) throw new InvalidDataException("Paint conflict counts differ across peers.");
                conflicts = checked(conflicts + plan.ToHost.Conflicts.Count);
                hosts.Add(plan.HostProposed()); guests.Add(plan.GuestProposed()); bases.Add(plan.BaselineProposed());
            }
            return new TerrainPaintSnapshotPlan(TerrainPaintSnapshot.ShareOwned(baseline.NodesX, baseline.NodesY, baseline.NodeSize, hosts),
                TerrainPaintSnapshot.ShareOwned(baseline.NodesX, baseline.NodesY, baseline.NodeSize, guests),
                TerrainPaintSnapshot.ShareOwned(baseline.NodesX, baseline.NodesY, baseline.NodeSize, bases), conflicts);
        }
    }
}
