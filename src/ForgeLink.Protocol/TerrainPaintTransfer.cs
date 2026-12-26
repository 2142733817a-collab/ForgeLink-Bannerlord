#nullable disable
using System;
using System.IO;

namespace ForgeLink.Protocol
{
    // Development-only paint transport. It supplies bounded, ordered chunks
    // and an end-to-end hash, but does not send data or alter an editor scene.
    internal sealed class TerrainPaintTransferSender
    {
        private readonly byte[] data;
        private int position;
        public TerrainTransferDescriptor Descriptor { get; }
        public bool Complete => position == data.Length;
        public TerrainPaintTransferSender(TerrainPaintPatch patch)
        {
            if (patch == null) throw new ArgumentNullException(nameof(patch));
            data = patch.Encode();
            Descriptor = new TerrainTransferDescriptor { Version = 2, Id = Guid.NewGuid().ToString("D"), NodeX = patch.NodeX,
                NodeY = patch.NodeY, Size = data.Length, Sha256 = TerrainTransferSender.Hash(data) };
        }
        public byte[] Next(out int offset)
        {
            if (Complete) throw new InvalidOperationException("Paint transfer is already complete.");
            offset = position;
            int length = Math.Min(TerrainTransferSender.MaxChunkBytes, data.Length - position);
            var part = new byte[length]; Buffer.BlockCopy(data, position, part, 0, length); position += length;
            return part;
        }
    }
    internal sealed class TerrainPaintTransferReceiver
    {
        private readonly TerrainTransferDescriptor descriptor;
        private readonly TerrainPaintFrame expected;
        private readonly MemoryStream data;
        private bool finished;
        public TerrainPaintTransferReceiver(TerrainTransferDescriptor source, TerrainPaintFrame sceneLayout)
        {
            if (source == null || sceneLayout == null || source.Version != 2 ||
                !Guid.TryParseExact(source.Id, "D", out Guid id) || id == Guid.Empty || id.ToString("D") != source.Id ||
                source.NodeX != sceneLayout.NodeX || source.NodeY != sceneLayout.NodeY || source.Size < 60 ||
                source.Size > TerrainPaintPatch.MaxWireBytes || !ValidHash(source.Sha256))
                throw new InvalidDataException("Invalid paint transfer descriptor or scene identity.");
            descriptor = new TerrainTransferDescriptor { Version = source.Version, Id = source.Id, NodeX = source.NodeX,
                NodeY = source.NodeY, Size = source.Size, Sha256 = source.Sha256 };
            // Decoding reads only immutable node geometry, schema and layer ids.
            expected = sceneLayout; data = new MemoryStream(source.Size);
        }
        public void Append(int offset, byte[] chunk)
        {
            if (finished || chunk == null || chunk.Length < 1 || chunk.Length > TerrainTransferSender.MaxChunkBytes ||
                offset != data.Length || data.Length > descriptor.Size - chunk.Length)
                throw new InvalidDataException("Invalid or out-of-order paint transfer chunk.");
            data.Write(chunk, 0, chunk.Length);
        }
        public TerrainPaintPatch Finish()
        {
            if (finished || data.Length != descriptor.Size) throw new InvalidDataException("Incomplete paint transfer.");
            finished = true;
            byte[] bytes = data.ToArray();
            if (!string.Equals(TerrainTransferSender.Hash(bytes), descriptor.Sha256, StringComparison.Ordinal))
                throw new InvalidDataException("Paint transfer checksum mismatch.");
            return TerrainPaintPatch.Decode(bytes, expected);
        }
        private static bool ValidHash(string value)
        {
            if (value == null || value.Length != 64) return false;
            foreach (char c in value) if (!(c >= '0' && c <= '9') && !(c >= 'a' && c <= 'f')) return false;
            return true;
        }
    }
}
