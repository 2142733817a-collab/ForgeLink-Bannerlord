#nullable disable
using System;
using System.IO;
using System.IO.Compression;

namespace ForgeLink.Protocol
{
    // A patch is meaningful only against its exact acknowledged snapshot.
    // Align each array independently so appending a vertex does not shift every
    // edge and face in the patch. Index tables and lengths stay in plain form.
    internal static class NavigationTransfer
    {
        internal const int Chunk = 16 * 1024, Window = 8, MaxPacked = NavigationMeshData.MaxBytes + 1024 * 1024;
        internal static bool ValidHash(string hash)
        {
            if (hash == null || hash.Length != 64) return false;
            foreach (char c in hash) if (!(c >= '0' && c <= '9' || c >= 'a' && c <= 'f')) return false;
            return true;
        }
        private static void Difference(byte[] current, NavigationMeshData previous)
        {
            if (current.Length < NavigationMeshData.EmptyBytes || BitConverter.ToInt32(current, 0) != NavigationMeshData.Magic)
                throw new InvalidDataException("Navigation header missing.");
            int vertices = BitConverter.ToInt32(current, 4);
            if ((uint)vertices > NavigationMeshData.MaxVertices || vertices * 12 > current.Length - NavigationMeshData.EmptyBytes)
                throw new InvalidDataException("Invalid vertex count.");
            int edgeBase = 12 + vertices * 12, priorEdgeBase = 12 + previous.Vertices * 12;
            int edges = BitConverter.ToInt32(current, edgeBase - 4);
            if ((uint)edges > NavigationMeshData.MaxEdges || edges * 24 > current.Length - edgeBase - 264)
                throw new InvalidDataException("Invalid edge count.");
            int faceBase = edgeBase + 4 + edges * 24, priorFaceBase = priorEdgeBase + 4 + previous.Edges * 24;
            Xor(current, 8, previous.Bytes, 8, Math.Min(vertices, previous.Vertices) * 12);
            Xor(current, edgeBase, previous.Bytes, priorEdgeBase, Math.Min(edges, previous.Edges) * 24);
            Xor(current, faceBase, previous.Bytes, priorFaceBase,
                Math.Min(current.Length - faceBase, previous.Bytes.Length - priorFaceBase) - 260);
        }
        private static void Xor(byte[] data, int offset, byte[] basis, int start, int length)
        {
            for (int i = 0; i < length; i++) data[offset + i] ^= basis[start + i];
        }
        internal static byte[] Encode(NavigationMeshData mesh, NavigationMeshData basis)
        {
            byte[] bytes = mesh.Bytes;
            if (basis != null)
            {
                bytes = (byte[])bytes.Clone();
                Difference(bytes, basis);
            }
            using (var packed = new MemoryStream())
            {
                using (var zip = new DeflateStream(packed, CompressionLevel.Fastest, true)) zip.Write(bytes, 0, bytes.Length);
                if (packed.Length > MaxPacked) throw new InvalidDataException("Navigation transfer too large.");
                return packed.ToArray();
            }
        }

        internal static NavigationMeshData Decode(byte[] packed, int size, string hash, NavigationMeshData basis)
        {
            if (!ValidHash(hash) || size < NavigationMeshData.EmptyBytes || size > NavigationMeshData.MaxBytes ||
                packed == null || packed.Length == 0 || packed.Length > MaxPacked)
                throw new InvalidDataException("Navigation payload out of bounds.");
            var bytes = new byte[size];
            using (var input = new MemoryStream(packed, false))
            using (var zip = new DeflateStream(input, CompressionMode.Decompress))
            {
                int pos = 0;
                while (pos < size)
                {
                    int got = zip.Read(bytes, pos, size - pos);
                    if (got <= 0) throw new InvalidDataException("Short navigation transfer.");
                    pos += got;
                }
                if (zip.ReadByte() != -1) throw new InvalidDataException("Oversized navigation transfer.");
            }
            if (basis != null) Difference(bytes, basis);
            var mesh = NavigationMeshData.Parse(bytes);
            if (mesh.Hash != hash) throw new InvalidDataException("Navigation digest mismatch.");
            return mesh;
        }

        internal static int Append(byte[] bytes, int position, int offset, string data)
        {
            int expected = Math.Min(Chunk, bytes.Length - position);
            if (offset != position || expected <= 0 || data == null || data.Length != ((expected + 2) / 3) * 4)
                throw new InvalidDataException("Unexpected navigation chunk.");
            var chunk = Convert.FromBase64String(data);
            if (chunk.Length != expected) throw new InvalidDataException("Invalid navigation chunk size.");
            Buffer.BlockCopy(chunk, 0, bytes, position, expected);
            return position + expected;
        }
    }
}
