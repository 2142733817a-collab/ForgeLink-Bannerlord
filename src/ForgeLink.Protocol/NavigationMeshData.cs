#nullable disable
using System;
using System.IO;
using System.Security.Cryptography;

namespace ForgeLink.Protocol
{
    // Only the bounded, uncompressed static NMG9 layout exported by this Kit
    // can reach the native reader. Network packets never supply resource paths.
    internal sealed class NavigationMeshData
    {
        internal const int MaxBytes = 64 * 1024 * 1024;
        internal const int EmptyBytes = 276;
        internal const int Magic = 0x39474D4E;
        internal const int MaxVertices = 2000000, MaxEdges = 3000000, MaxFaces = 1000000;
        internal readonly byte[] Bytes;
        internal readonly int Vertices, Edges, Faces;
        internal readonly string Hash;

        private NavigationMeshData(byte[] bytes, int vertices, int edges, int faces)
        {
            Bytes = bytes;
            Vertices = vertices; Edges = edges; Faces = faces;
            using (var sha = SHA256.Create())
                Hash = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        public static NavigationMeshData Empty()
        {
            var bytes = new byte[EmptyBytes];
            Buffer.BlockCopy(BitConverter.GetBytes(Magic), 0, bytes, 0, 4);
            bytes[16] = 32;
            return new NavigationMeshData(bytes, 0, 0, 0);
        }

        private static void Require(bool ok)
        {
            if (!ok) throw new InvalidDataException("Invalid or unsupported static navigation mesh.");
        }

        // The caller transfers ownership of a fresh byte array. Validate all
        // counts before allocating, indexing or crossing the native boundary.
        public static NavigationMeshData Parse(byte[] bytes)
        {
            Require(bytes != null && bytes.Length >= EmptyBytes && bytes.Length <= MaxBytes &&
                BitConverter.IsLittleEndian && BitConverter.ToInt32(bytes, 0) == Magic);
            int vertices = BitConverter.ToInt32(bytes, 4);
            Require(vertices >= 0 && vertices <= MaxVertices && vertices * 12 <= bytes.Length - EmptyBytes);
            int cursor = 8;
            for (int i = 0; i < vertices * 3; i++, cursor += 4)
                Require(Math.Abs(BitConverter.ToSingle(bytes, cursor)) <= 1000000f);
            int edges = BitConverter.ToInt32(bytes, cursor);
            int edgeBase = cursor += 4;
            Require(edges >= 0 && edges <= MaxEdges && edges * 24 <= bytes.Length - cursor - 264);
            for (int i = 0; i < edges; i++, cursor += 24)
            {
                int a = BitConverter.ToInt32(bytes, cursor + 4), b = BitConverter.ToInt32(bytes, cursor + 8);
                Require((uint)a < (uint)vertices && (uint)b < (uint)vertices && a != b &&
                    BitConverter.ToInt32(bytes, cursor) == -1 && BitConverter.ToInt64(bytes, cursor + 12) == -1 &&
                    BitConverter.ToUInt32(bytes, cursor + 20) <= 1);
            }
            int faces = BitConverter.ToInt32(bytes, cursor);
            cursor += 4;
            Require(faces >= 0 && faces <= MaxFaces && faces * 49 <= bytes.Length - cursor - 260);
            var uses = new byte[edges];
            var corners = new int[4];
            for (int i = 0; i < faces; i++)
            {
                Require(cursor <= bytes.Length - 264);
                int n = BitConverter.ToInt32(bytes, cursor);
                cursor += 4;
                Require((n == 3 || n == 4) && bytes.Length - cursor >= 8 * n + 21 + 260);
                for (int j = 0; j < n; j++, cursor += 4)
                {
                    int vertex = BitConverter.ToInt32(bytes, cursor);
                    Require((uint)vertex < (uint)vertices);
                    for (int k = 0; k < j; k++) Require(corners[k] != vertex);
                    corners[j] = vertex;
                }
                for (int j = 0; j < n; j++, cursor += 4)
                {
                    int edge = BitConverter.ToInt32(bytes, cursor);
                    Require((uint)edge < (uint)edges && ++uses[edge] <= 2);
                    int a = BitConverter.ToInt32(bytes, edgeBase + edge * 24 + 4);
                    int b = BitConverter.ToInt32(bytes, edgeBase + edge * 24 + 8);
                    int u = corners[j], v = corners[(j + 1) % n];
                    Require((a == u && b == v) || (a == v && b == u));
                }
                // Keep group IDs, per-face cost, usage mask and flags intact.
                Require(BitConverter.ToInt32(bytes, cursor) == 2 && BitConverter.ToUInt32(bytes, cursor + 4) <= 2 &&
                    BitConverter.ToUInt32(bytes, cursor + 8) <= 65535 &&
                    Math.Abs(BitConverter.ToSingle(bytes, cursor + 12)) <= 1000000f && bytes[cursor + 20] <= 1);
                cursor += 21;
            }
            // Extra dynamic links refer to runtime objects outside the static mesh.
            Require(cursor == bytes.Length - 260 && BitConverter.ToInt32(bytes, cursor) == 32);
            for (int i = cursor + 4; i < bytes.Length; i += 8) Require(BitConverter.ToInt64(bytes, i) == 0);
            return new NavigationMeshData(bytes, vertices, edges, faces);
        }
    }
}
