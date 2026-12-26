#nullable disable
using System;
using System.IO;
using System.Security.Cryptography;

namespace ForgeLink.Protocol
{
    // Experimental bounded transport format. The connection layer must only
    // advance a peer's baseline after the receiver confirms successful apply.
    internal sealed class TerrainTransferDescriptor
    {
        public int Version { get; set; }
        public string Id { get; set; }
        public int NodeX { get; set; }
        public int NodeY { get; set; }
        public int Size { get; set; }
        public string Sha256 { get; set; }
    }

    internal sealed class TerrainTransferSender
    {
        public const int MaxChunkBytes = 8 * 1024;
        private readonly byte[] data;
        private int position;
        public TerrainTransferDescriptor Descriptor { get; }
        public bool Complete => position == data.Length;

        public TerrainTransferSender(TerrainPatch patch)
        {
            if (patch == null) throw new ArgumentNullException(nameof(patch));
            data = patch.Encode();
            Descriptor = new TerrainTransferDescriptor { Version = 1, Id = Guid.NewGuid().ToString("D"),
                NodeX = patch.NodeX, NodeY = patch.NodeY, Size = data.Length, Sha256 = Hash(data) };
        }
        public byte[] Next(out int offset)
        {
            if (Complete) throw new InvalidOperationException("Terrain transfer is already complete.");
            offset = position;
            int length = Math.Min(MaxChunkBytes, data.Length - position);
            var result = new byte[length];
            Buffer.BlockCopy(data, position, result, 0, length);
            position += length;
            return result;
        }
        internal static string Hash(byte[] data)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
        }
    }

    internal sealed class TerrainTransferReceiver
    {
        private const int HeaderSize = 24;
        private const int MaxSize = HeaderSize + 12 * TerrainPatch.MaxSamples;
        private readonly TerrainTransferDescriptor descriptor;
        private readonly MemoryStream data;
        private bool finished;

        public TerrainTransferReceiver(TerrainTransferDescriptor source)
        {
            if (source == null || source.Version != 1 || !Guid.TryParseExact(source.Id, "D", out Guid id) ||
                id == Guid.Empty || id.ToString("D") != source.Id || source.NodeX < 0 || source.NodeX > TerrainPatch.MaxNodeIndex ||
                source.NodeY < 0 || source.NodeY > TerrainPatch.MaxNodeIndex || source.Size < HeaderSize || source.Size > MaxSize ||
                !ValidHash(source.Sha256))
                throw new InvalidDataException("Invalid terrain transfer descriptor.");
            // Copy the descriptor: untrusted code cannot alter the bounds later.
            descriptor = new TerrainTransferDescriptor { Version = source.Version, Id = source.Id, NodeX = source.NodeX,
                NodeY = source.NodeY, Size = source.Size, Sha256 = source.Sha256 };
            data = new MemoryStream(source.Size);
        }
        public void Append(int offset, byte[] chunk)
        {
            if (finished || chunk == null || chunk.Length < 1 || chunk.Length > TerrainTransferSender.MaxChunkBytes ||
                offset != data.Length || data.Length > descriptor.Size - chunk.Length)
                throw new InvalidDataException("Invalid or out-of-order terrain transfer chunk.");
            data.Write(chunk, 0, chunk.Length);
        }
        public TerrainPatch Finish()
        {
            if (finished || data.Length != descriptor.Size) throw new InvalidDataException("Incomplete terrain transfer.");
            finished = true;
            byte[] payload = data.ToArray();
            if (!string.Equals(TerrainTransferSender.Hash(payload), descriptor.Sha256, StringComparison.Ordinal))
                throw new InvalidDataException("Terrain transfer checksum mismatch.");
            var patch = TerrainPatch.Decode(payload);
            if (patch.NodeX != descriptor.NodeX || patch.NodeY != descriptor.NodeY)
                throw new InvalidDataException("Terrain transfer node identity mismatch.");
            return patch;
        }
        private static bool ValidHash(string value)
        {
            if (value == null || value.Length != 64) return false;
            foreach (char c in value) if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
            return true;
        }
    }
}
