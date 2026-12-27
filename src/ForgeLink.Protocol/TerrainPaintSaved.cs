#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using K4os.Compression.LZ4;

namespace ForgeLink.Protocol
{
    // Read-only parser for the observed version-2 terrain_ed.bin format.
    // The scene supplies a separately verified live layout and schema; bytes
    // from a map are never allowed to define a writable native target.
    internal static class TerrainPaintSaved
    {
        private const int MaxBytes = 512 * 1024 * 1024;
        public static TerrainPaintSnapshot Read(Stream input, TerrainPaintSnapshot layout)
        {
            if (input == null || !input.CanRead || !input.CanSeek || layout == null) throw new ArgumentException("Saved terrain requires a readable, seekable file and live layout.");
            if (!BitConverter.IsLittleEndian || input.Position != 0 || input.Length < 53 || input.Length > MaxBytes)
                throw new InvalidDataException("Unsupported saved terrain input.");
            byte[] file;
            using (var reader = new BinaryReader(input, System.Text.Encoding.UTF8, true)) file = reader.ReadBytes(checked((int)input.Length));
            if (file.LongLength != input.Length) throw new InvalidDataException("Saved terrain file changed while reading.");
            int unpacked;
            using (var header = new BinaryReader(new MemoryStream(file, false)))
            {
                if (header.ReadUInt32() != 0x31304b4f) throw new InvalidDataException("Unknown saved terrain magic.");
                long packed = header.ReadInt64(), version = header.ReadInt64(), length = header.ReadInt64(), repeated = header.ReadInt64();
                if (version != 2 || packed != file.LongLength - 12 || repeated != packed || length < 8 || length > MaxBytes)
                    throw new InvalidDataException("Unsupported or inconsistent saved terrain header.");
                unpacked = checked((int)length);
            }
            var data = new byte[unpacked];
            try
            {
                if (LZ4Codec.Decode(file, 52, file.Length - 52, data, 0, data.Length) != data.Length)
                    throw new InvalidDataException("Saved terrain decompressed length does not match.");
            }
            catch (ArgumentException ex) { throw new InvalidDataException("Invalid saved terrain compression.", ex); }
            try
            {
              using (var reader = new BinaryReader(new MemoryStream(data, false)))
              {
                int nodesX = reader.ReadInt32(), nodesY = reader.ReadInt32();
                if (nodesX != layout.NodesX || nodesY != layout.NodesY) throw new InvalidDataException("Saved terrain node geometry differs from the active scene.");
                var frames = new List<TerrainPaintFrame>(); var seen = new HashSet<string>(StringComparer.Ordinal);
                for (int number = 0; number < checked(nodesX * nodesY); number++)
                {
                    int x = reader.ReadInt32(), y = reader.ReadInt32();
                    if (x < 0 || y < 0 || x >= nodesX || y >= nodesY || !seen.Add(x + ":" + y))
                        throw new InvalidDataException("Invalid or duplicate saved terrain node.");
                    Skip(reader, 16);
                    int normX = reader.ReadInt32(), normY = reader.ReadInt32();
                    Skip(reader, checked((long)Samples(normX, normY) * 16));
                    int width = reader.ReadInt32(), height = reader.ReadInt32(), count = Samples(width, height);
                    var expected = layout.BorrowNode(x, y);
                    if (width != expected.Width || height != expected.Height) throw new InvalidDataException("Saved terrain layer resolution differs from the active scene.");
                    if (expected.IsHeight)
                    {
                        // Auxiliary grid, then 16 dimension pairs. Slot 0
                        // holds the editable float heights ahead of paint.
                        Skip(reader, checked((long)count * 4));
                        if (reader.ReadInt32() != width || reader.ReadInt32() != height)
                            throw new InvalidDataException("Saved height resolution differs from the active scene.");
                        Skip(reader, 15 * 8);
                        int bytes = checked(count * sizeof(float));
                        byte[] raw = reader.ReadBytes(bytes);
                        if (raw.Length != bytes) throw new InvalidDataException("Saved terrain heights are truncated.");
                        var heights = new float[count];
                        Buffer.BlockCopy(raw, 0, heights, 0, bytes);
                        frames.Add(TerrainPaintFrame.TakeHeights(x, y, width, height, layout.Schema, heights));
                        int layers = reader.ReadInt32();
                        if (layers < 0 || layers > 15) throw new InvalidDataException("Unsupported terrain material count.");
                        var slots = new HashSet<int>();
                        for (int i = 0; i < layers; i++)
                        {
                            int slot = reader.ReadInt32();
                            if (slot < 1 || slot > 15 || !slots.Add(slot)) throw new InvalidDataException("Invalid terrain material slot.");
                            Skip(reader, bytes);
                        }
                        continue;
                    }
                    Skip(reader, checked((long)count * 8 + 128));
                    int[] ids = expected.LayerIds(); int recorded = reader.ReadInt32();
                    if (recorded < 0 || recorded > ids.Length) throw new InvalidDataException("Saved terrain has an unsupported layer count.");
                    var weights = new float[ids.Length][]; var used = new bool[ids.Length];
                    for (int i = 0; i < weights.Length; i++) weights[i] = new float[count];
                    for (int i = 0; i < recorded; i++)
                    {
                        int id = reader.ReadInt32(), index = Array.BinarySearch(ids, id);
                        if (index < 0 || used[index]) throw new InvalidDataException("Saved terrain has an unknown or duplicate layer.");
                        used[index] = true;
                        int bytes = checked(count * sizeof(float)); byte[] raw = reader.ReadBytes(bytes);
                        if (raw.Length != bytes) throw new InvalidDataException("Saved terrain weights are truncated.");
                        Buffer.BlockCopy(raw, 0, weights[index], 0, bytes);
                    }
                    frames.Add(TerrainPaintFrame.TakeOwnership(x, y, width, height, layout.Schema, ids, weights));
                }
                if (reader.BaseStream.Position != reader.BaseStream.Length) throw new InvalidDataException("Unexpected saved terrain trailing bytes.");
                return TerrainPaintSnapshot.ShareOwned(nodesX, nodesY, layout.NodeSize, frames);
              }
            }
            catch (EndOfStreamException ex) { throw new InvalidDataException("Saved terrain is truncated.", ex); }
        }
        private static int Samples(int x, int y)
        {
            if (x < 1 || y < 1 || x > 2049 || y > 2049) throw new InvalidDataException("Unsupported saved terrain resolution.");
            return checked(x * y);
        }
        private static void Skip(BinaryReader reader, long bytes)
        {
            if (bytes < 0 || bytes > reader.BaseStream.Length - reader.BaseStream.Position) throw new InvalidDataException("Saved terrain is truncated.");
            reader.BaseStream.Seek(bytes, SeekOrigin.Current);
        }
    }
}
