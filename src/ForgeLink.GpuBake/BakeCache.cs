using ForgeLink.Prt;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

// Dependencies cover every unoccluded hit inside a lamp's radius, even for a
// zero intensity. Changing color or power cannot change subsequent ray directions.
// All geometry, material, placement and lamp volume changes invalidate the layout.
internal sealed record BakeData(int Paths, byte[] Points, byte[] Transfer, byte[] Dependencies)
{
    public int Count => Points.Length / 16;
    public int Bounces => Paths == 512 ? 4 : 2;
}

internal static class BakeCache
{
    // The geometry cache now resolves short texture mip tails. Discard older
    // neutral texture fallbacks as well as the associated lighting transfers.
    const int Version = 5;
    static readonly byte[] Magic = "FLPRTC01"u8.ToArray();
    public static string FileName(int i) => $"cache-{i}.bin";

    // Mesh resources are reusable across object moves and light edits. Transfer
    // data is more restrictive: each level must have exactly the same occluders.
    public sealed record Keys(byte[] Resources, byte[][] Layers);

    // The editor enumerates the same objects in a different order after a
    // mission. Keep GPU upload order and dependency bit indices consistent
    // with the cache key. Never round positions, remove duplicates or sort
    // vertices within a triangle. Light power/color are only tie breakers.
    static int CompareBits(float[] a, float[] b) =>
        MemoryMarshal.AsBytes(a.AsSpan()).SequenceCompareTo(MemoryMarshal.AsBytes(b.AsSpan()));

    public static void OrderInputs(BakeRequest job)
    {
        job.Draws.Sort((a, b) =>
        {
            int c = string.CompareOrdinal(a.Model, b.Model);
            if (c == 0) c = string.CompareOrdinal(a.Part, b.Part);
            if (c == 0) c = string.CompareOrdinal(a.Diffuse, b.Diffuse);
            if (c == 0) c = a.Faces.CompareTo(b.Faces);
            if (c == 0) c = a.Cutout.CompareTo(b.Cutout);
            if (c == 0) c = CompareBits(a.Frame, b.Frame);
            return c != 0 ? c : a.Mask.CompareTo(b.Mask);
        });
        job.Lights.Sort((a, b) =>
        {
            int c = CompareBits(a.Position, b.Position);
            if (c == 0) c = a.Radius.CompareTo(b.Radius);
            if (c == 0) c = a.Mask.CompareTo(b.Mask);
            if (c == 0) c = a.Shadow.CompareTo(b.Shadow);
            if (c == 0) c = CompareBits(a.Color, b.Color);
            return c != 0 ? c : a.Power.CompareTo(b.Power);
        });
    }

    public static Keys Fingerprint(BakeRequest job, string[] packages, XElement xml, Grid grid, Navigation nav, byte[] lamps)
    {
        using var key = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var fixedInputs = new BakeRequest
        {
            Scene = job.Scene, Vegetation = job.Vegetation, VegetationSeason = job.VegetationSeason, Levels = job.Levels,
            Terrain = job.Terrain, Packages = job.Packages
        };
        key.AppendData(JsonSerializer.SerializeToUtf8Bytes(fixedInputs, JobJson.Default.BakeRequest));
        key.AppendData(Encoding.UTF8.GetBytes(xml.Element("terrain")?.ToString(SaveOptions.DisableFormatting) ?? ""));
        using var fields = new MemoryStream();
        using var writer = new BinaryWriter(fields);
        void AppendFields()
        {
            writer.Flush();
            key.AppendData(fields.GetBuffer(), 0, checked((int)fields.Length));
            fields.SetLength(0);
        }
        writer.Write(Version);
        // Adding an opaque instance that shares a cutout texture can change
        // its selected mip even if all painted flora are unchanged.
        var masks = Assets.WinterMasks(job, Terrain.Maps(xml));
        writer.Write(masks.Count);
        foreach (string name in masks.OrderBy(x => x, StringComparer.Ordinal)) writer.Write(name);
        // Saving rewrites the compression headers even for unchanged data.
        // Sign the exact height/weight tiles and navigation triangles used
        // by this bake. Publish still checks every original file byte.
        if (job.Terrain) Terrain.AppendTiles(key, xml);
        writer.Write(File.Exists("flora.bin") ? PrtFile.Hash("flora.bin") : "");
        foreach (var file in packages)
        {
            var info = new FileInfo(file);
            writer.Write(file);
            writer.Write(info.Length);
            writer.Write(info.LastWriteTimeUtc.Ticks);
        }
        AppendFields();
        byte[] assets = key.GetHashAndReset();
        key.AppendData(assets);
        writer.Write(job.NavFaces);
        writer.Write(nav.Triangles.Count);
        key.AppendData(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(nav.Triangles)));
        writer.Write(grid.X); writer.Write(grid.Y); writer.Write(grid.Z);
        foreach (var p in new[] { grid.Step, grid.Low })
        {
            writer.Write(p.X); writer.Write(p.Y); writer.Write(p.Z);
        }
        // Moving an inset stone can leave every grid dimension unchanged.
        grid.Outline?.Fingerprint(writer);
        // The dependency bitset uses the original lamp ordering. Volume,
        // membership and cast-shadow changes always rebuild it.
        writer.Write(lamps.Length);
        for (int i = 0; i < lamps.Length; i += 48)
        {
            writer.Write(lamps.AsSpan(i, 16));
            writer.Write(lamps.AsSpan(i + 32, 16));
        }
        AppendFields();
        byte[] common = key.GetHashAndReset();
        var layers = new byte[job.Levels.Length][];
        for (int i = 0; i < layers.Length; i++)
        {
            key.AppendData(common);
            writer.Write(i);
            foreach (var s in job.Draws)
            {
                if ((s.Mask & (1 << i)) == 0) continue;
                writer.Write(s.Model); writer.Write(s.Part); writer.Write(s.Faces);
                writer.Write(s.Diffuse); writer.Write(s.Cutout);
                if (s.Frame.Length != 12) throw new InvalidDataException("网格变换无效。");
                writer.Write(MemoryMarshal.AsBytes(s.Frame.AsSpan()));
            }
            AppendFields();
            layers[i] = key.GetHashAndReset();
        }
        return new Keys(assets, layers);
    }

    public static void Save(int i, BakeData data, byte[] key, byte[] lamps, string layerFile)
    {
        string name = FileName(i);
        using var w = new BinaryWriter(new FileStream(name, FileMode.CreateNew, FileAccess.Write));
        using var sum = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Field(byte[] part) { sum.AppendData(part); w.Write(part); }
        Field(Magic);
        Field(key);
        Field(Convert.FromHexString(PrtFile.Hash(layerFile)));
        Field(BitConverter.GetBytes(data.Paths));
        Field(BitConverter.GetBytes(data.Count));
        Field(BitConverter.GetBytes(lamps.Length));
        Field(lamps);
        Field(data.Points);
        Field(data.Transfer);
        Field(data.Dependencies);
        w.Write(sum.GetHashAndReset());
    }

    public static BakeData? TryRead(BakeRequest job, int index, PrtEntry? previous, byte[] key, byte[] lamps,
                                    out int[] changed, out int paths)
    {
        paths = 128;
        changed = [];
        if (previous == null || previous.Version != 4 || string.IsNullOrEmpty(job.CacheBase)) return null;
        string file = Path.Combine(job.CacheBase, FileName(index));
        if (!File.Exists(file)) return null;
        try
        {
            using var r = new BinaryReader(File.OpenRead(file));
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] Field(int n)
            {
                if (n == 0) return [];
                var bytes = r.ReadBytes(n);
                if (bytes.Length != n) throw new EndOfStreamException();
                hash.AppendData(bytes);
                return bytes;
            }
            if (!Field(8).SequenceEqual(Magic)) return null;
            byte[] signature = Field(32);
            byte[] body = Field(32);
            int quality = BitConverter.ToInt32(Field(4));
            int count = BitConverter.ToInt32(Field(4));
            int size = BitConverter.ToInt32(Field(4));
            if (quality is not (128 or 512) || count is < 1 or >= 524288 || size < 0 || size > 4096 * 48 || size % 48 != 0)
                return null;
            if (Convert.ToHexString(body) != PrtFile.LayerHash(previous)) return null;
            paths = quality;
            if (size != lamps.Length || !signature.SequenceEqual(key)) return null;
            int words = (job.Lights.Count + 31) / 32;
            if (r.BaseStream.Position + size + count * (496L + 4 * words) + 32 != r.BaseStream.Length) return null;
            var baseline = Field(size);
            var points = Field(16 * count);
            var transfer = Field(480 * count);
            var dependencies = Field(count * words * 4);
            if (!hash.GetHashAndReset().SequenceEqual(r.ReadBytes(32))) return null;
            var bits = new uint[words];
            for (int j = 0; j < job.Lights.Count; j++)
            {
                int start = j * 48;
                if (!baseline.AsSpan(start, 16).SequenceEqual(lamps.AsSpan(start, 16)) ||
                    !baseline.AsSpan(start + 32, 16).SequenceEqual(lamps.AsSpan(start + 32, 16))) return null;
                if (!baseline.AsSpan(start + 16, 16).SequenceEqual(lamps.AsSpan(start + 16, 16)))
                    bits[j >> 5] |= 1u << (j & 31);
            }
            var deps = MemoryMarshal.Cast<byte, uint>(dependencies);
            var dirty = new List<int>();
            if (bits.Any(x => x != 0))
                for (int j = 0; j < count; j++)
                    for (int k = 0; k < words; k++)
                        if ((bits[k] & deps[j * words + k]) != 0) { dirty.Add(j); break; }
            foreach (var v in MemoryMarshal.Cast<byte, float>(points))
                if (!float.IsFinite(v)) return null;
            changed = dirty.ToArray();
            Console.WriteLine($"Incremental level {index + 1}: {bits.Sum(v => BitOperations.PopCount(v))} lamps changed, affected {changed.Length}/{count} probes.");
            return new BakeData(paths, points, transfer, dependencies);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Console.WriteLine("Cache ignored: " + e.Message);
            return null;
        }
    }
}
