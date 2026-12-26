using BCnEncoder.Decoder;
using BCnEncoder.Shared;
using ForgeLink.Prt;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using TpacTool.Lib;

internal readonly record struct Vertex(Vector3 Position, Vector2 UV);
internal sealed record Geometry(Vertex[] Vertices, int[] Indices);
internal sealed record Albedo(int Width, int Height, uint[] Pixels, Vector3 Mean)
{
    public static readonly Albedo Neutral = new(1, 1, [0xff6c6c6c], new Vector3(.18f));
    static uint Channel(float value) => (uint)MathF.Round(MathF.Sqrt(Math.Clamp(value, 0, 1)) * 255);
    public static uint Encode(Vector3 rgb, uint alpha = 255) =>
        Channel(rgb.X) | Channel(rgb.Y) << 8 | Channel(rgb.Z) << 16 | alpha << 24;

    static float Linear(float s) => s < .04045f ? s / 12.92f : MathF.Pow((s + .055f) / 1.055f, 2.4f);

    public static Albedo Decode(byte[] encoded, int sourceWidth, int sourceHeight, CompressionFormat format, int maxSide)
    {
        var decoder = new BcDecoder();
        decoder.Options.IsParallel = false;
        var rgba = decoder.DecodeRaw(encoded, sourceWidth, sourceHeight, format);
        if (rgba.Length != sourceWidth * sourceHeight) throw new InvalidDataException("贴图大小与描述不符。");
        // Some assets have no mip chain. Downsample in sRGB space before linearizing.
        int scale = (Math.Max(sourceWidth, sourceHeight) + maxSide - 1) / maxSide;
        int width = (sourceWidth + scale - 1) / scale, height = (sourceHeight + scale - 1) / scale;
        uint[] result = new uint[width * height];
        Vector3 sum = default;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                Vector4 color = default;
                int count = 0;
                for (int j = y * scale; j < Math.Min((y + 1) * scale, sourceHeight); j++)
                    for (int i = x * scale; i < Math.Min((x + 1) * scale, sourceWidth); i++)
                    {
                        var c = rgba[j * sourceWidth + i];
                        color += new Vector4(c.r, c.g, c.b, c.a);
                        count++;
                    }
                color /= 255 * count;
                var linear = new Vector3(Linear(color.X), Linear(color.Y), Linear(color.Z));
                sum += linear;
                result[y * width + x] = Encode(linear, (uint)MathF.Round(color.W * 255));
            }
        return new Albedo(width, height, result, sum / result.Length);
    }
}

// Read only the selected LOD0 geometry and small diffuse mip levels. Original
// packages stay open read-only. The small temporary package limits TPAC decoding
// to an individual asset, including its referenced binary streams.
internal sealed class Assets
{
    static readonly Guid PixelData = new("54d56503-9944-4140-ad17-55bbd9ce9e39");
    readonly Dictionary<string, Geometry> parts = new(StringComparer.OrdinalIgnoreCase);
    public readonly Dictionary<string, Albedo> Maps = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> wanted, colors;
    readonly HashSet<string> winterCutouts;
    readonly HashSet<string> required = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> degenerate = new(StringComparer.OrdinalIgnoreCase);

    public static string Key(string model, string part, int faces) => model + "\0" + part + "\0" + faces;
    public static string Key(Surface d) => Key(d.Model, d.Part, d.Faces);
    public Geometry? Part(string key) => parts.GetValueOrDefault(key);
    public bool Degenerate(string key) => degenerate.Contains(key);

    public static string[] Locate(BakeRequest job) => job.Packages
        .SelectMany(x => Directory.EnumerateFiles(x, "*.tpac").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    internal static HashSet<string> WinterMasks(BakeRequest job, IEnumerable<string> terrainMaps)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Winter branch masks at this scale gave closer sky visibility in the
        // same-position native bakes. Keep opaque and terrain maps unchanged.
        if (job.VegetationSeason != "winter") return result;
        var painted = job.Vegetation.Values.SelectMany(list => list);
        result.UnionWith(painted.Where(s => s.Cutout > 0 && !string.IsNullOrEmpty(s.Diffuse)).Select(s => s.Diffuse));
        result.ExceptWith(job.Draws.Concat(painted).Where(s => s.Cutout == 0).Select(s => s.Diffuse));
        result.ExceptWith(terrainMaps);
        return result;
    }

    public Assets(BakeRequest job, IEnumerable<string> terrainMaps, string[] packages, Action<int, int> progress)
    {
        winterCutouts = WinterMasks(job, terrainMaps);
        var objects = job.Draws.Concat(job.Vegetation.Values.SelectMany(list => list));
        wanted = objects.Select(d => d.Model).ToHashSet(StringComparer.OrdinalIgnoreCase);
        colors = objects.Select(d => d.Diffuse).Concat(terrainMaps).Where(x => x != "")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var d in objects) required.Add(Key(d));
        for (int i = 0; i < packages.Length; i++)
        {
            progress(i, packages.Length);
            string path = packages[i];
            try { ReadPackage(path); }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                Console.WriteLine($"Skip {Path.GetFileName(path)}: {ex.GetBaseException().Message}");
            }
        }
        Console.WriteLine($"TPAC: {packages.Length} packages, {parts.Count}/{required.Count} parts, {Maps.Count}/{colors.Count} diffuse textures.");
        foreach (string key in required.Where(x => !parts.ContainsKey(x) && !degenerate.Contains(x)).Take(15))
            Console.WriteLine("Missing LOD0: " + key.Replace('\0', ' '));
        foreach (string key in colors.Except(Maps.Keys, StringComparer.OrdinalIgnoreCase).Take(15))
            Console.WriteLine("Missing texture: " + key);
    }

    static int Bounded(int n, int max) => n >= 0 && n <= max ? n : throw new InvalidDataException("TPAC 长度异常。");
    void ReadPackage(string path)
    {
        using var f = File.OpenRead(path);
        using var r = new BinaryReader(f);
        byte[] header = r.ReadBytes(36);
        int version = BitConverter.ToInt32(header, 4), count = Bounded(BitConverter.ToInt32(header, 24), 500000);
        if (version != 2) throw new InvalidDataException("仅支持 TPAC 2。");
        for (int j = 0; j < count; j++)
        {
            long start = f.Position;
            var type = new Guid(r.ReadBytes(16));
            f.Position += 20;
            string name = Encoding.UTF8.GetString(r.ReadBytes(Bounded(r.ReadInt32(), 10000)));
            int meta = Bounded(checked((int)r.ReadInt64()), 128 * 1024 * 1024);
            long mp = f.Position;
            f.Position += meta + 8;
            int segments = Bounded(r.ReadInt32(), 32768);
            long segmentPos = f.Position;
            f.Position += 69L * segments;
            int deps = Bounded(r.ReadInt32(), 1000000);
            f.Position += 48L * deps;
            long next = f.Position;
            if (next > f.Length) throw new InvalidDataException("TPAC 记录截断。");
            bool material = type == Texture.TYPE_GUID && colors.Contains(name);
            if (!material && !(type == Metamesh.TYPE_GUID && wanted.Contains(name))) continue;
            try
            {
                if (material)
                {
                    f.Position = mp;
                    var map = TextureMip(r, r.ReadBytes(meta), segmentPos, segments, winterCutouts.Contains(name) ? 64 : 128);
                    if (map != null) Maps[name] = map;
                }
                else
                {
                    int bytes = Bounded(checked((int)(next - start)), 128 * 1024 * 1024);
                    f.Position = start;
                    using var mini = new MemoryStream();
                    using var writer = new BinaryWriter(mini);
                    writer.Write(header, 0, 24);
                    writer.Write(1);
                    writer.Write(bytes + 36);
                    writer.Write(0);
                    writer.Write(r.ReadBytes(bytes));
                    long total = 0;
                    for (int k = 0; k < segments; k++)
                    {
                        int pos = checked((int)(segmentPos - start) + 36 + k * 69);
                        byte[] buffer = mini.GetBuffer();
                        long offset = BitConverter.ToInt64(buffer, pos), actual = BitConverter.ToInt64(buffer, pos + 8);
                        long size = BitConverter.ToInt64(buffer, pos + 16);
                        if (size < 0 || size > 134217728 || actual < 0 || actual > 268435456 ||
                            offset < 0 || offset > f.Length - size || (total += actual) > 536870912 || mini.Length + size > 536870912)
                            throw new InvalidDataException("模型数据越界。");
                        BitConverter.TryWriteBytes(buffer.AsSpan(pos, 8), mini.Length);
                        f.Position = offset;
                        writer.Write(r.ReadBytes((int)size));
                    }
                    mini.Position = 0;
                    // TpacTool's deferred vertex buffers require a real file even
                    // when constructed from a BinaryReader. Never open the source for writes.
                    string record = Path.GetRandomFileName();
                    using (var tmp = new FileStream(record, FileMode.CreateNew, FileAccess.Write)) mini.CopyTo(tmp);
                    try
                    {
                        if (new AssetPackage(record).Items.Single() is Metamesh model) ReadMesh(model);
                    }
                    finally { File.Delete(record); }
                }
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                Console.WriteLine($"Unreadable asset {name}: {ex.GetBaseException().Message}");
            }
            finally { f.Position = next; }
        }
    }

    static Albedo? TextureMip(BinaryReader br, byte[] meta, long segmentPos, int segments, int maxSide)
    {
        var text = Encoding.ASCII.GetString(meta);
        foreach (var (code, codec, unit) in new[]
        {
            ("DXT1", CompressionFormat.Bc1WithAlpha, 8), ("DXT3", CompressionFormat.Bc2, 16),
            ("DXT5", CompressionFormat.Bc3, 16), ("BC7", CompressionFormat.Bc7, 16),
            ("R8G8B8A8_UNORM", CompressionFormat.Rgba, 4), ("B8G8R8A8_UNORM", CompressionFormat.Bgra, 4)
        })
        {
            int p = text.IndexOf(code, StringComparison.Ordinal);
            if (p < 19) continue;
            int width = BitConverter.ToInt32(meta, p - 19), height = BitConverter.ToInt32(meta, p - 15);
            if (width is < 1 or > 16384 || height is < 1 or > 16384) continue;
            int mipCount = meta[p - 7];
            for (int i = 0; i < segments; i++)
            {
                br.BaseStream.Position = segmentPos + 69L * i;
                long pos = br.ReadInt64(), size = br.ReadInt64(), stored = br.ReadInt64();
                br.BaseStream.Position += 16;
                if (new Guid(br.ReadBytes(16)) != PixelData || size != stored || pos < 0 || size < 0 ||
                    pos > br.BaseStream.Length - size) continue;
                if (!TextureMips.Pick(width, height, unit, mipCount, size,
                    out int w, out int h, out int offset, out int bytes, maxSide)) continue;
                br.BaseStream.Position = pos + offset;
                byte[] pixels = br.ReadBytes(bytes);
                if (pixels.Length != bytes) throw new EndOfStreamException("贴图数据不完整。");
                return Albedo.Decode(pixels, w, h, codec, maxSide);
            }
        }
        return null;
    }

    void ReadMesh(Metamesh model)
    {
        foreach (var part in model.Meshes.Where(m => m.Lod == 0))
        {
            string key = Key(model.Name, part.Name, checked((int)part.FaceCount));
            if (!required.Contains(key)) continue;
            var stream = part.VertexStream?.Data;
            if (stream?.Positions == null || stream.Indices == null) continue;
            int nv = stream.Positions.Length;
            if (nv is < 3 or > 10000000 || stream.Indices.Length != checked(part.FaceCount * 3)) continue;
            var v = new Vertex[nv];
            for (int i = 0; i < nv; i++)
            {
                var pos = stream.Positions[i];
                var uv = stream.Uv1 is { Length: > 0 } ? stream.Uv1[i] : default;
                if (!float.IsFinite(pos.LengthSquared()) || !float.IsFinite(uv.LengthSquared()))
                    throw new InvalidDataException("模型坐标异常。");
                v[i] = new Vertex(pos, uv);
            }
            var indices = new int[stream.Indices.Length];
            int at = 0;
            for (int i = 0; i < indices.Length; i += 3)
            {
                int a = stream.Indices[i], b = stream.Indices[i + 1], c = stream.Indices[i + 2];
                var edge = Vector3.Cross(v[b].Position - v[a].Position, v[c].Position - v[a].Position);
                if (edge.LengthSquared() <= 1e-18f) continue;
                indices[at++] = a; indices[at++] = b; indices[at++] = c;
            }
            if (at == 0) { degenerate.Add(key); continue; }
            if (at != indices.Length) Array.Resize(ref indices, at);
            parts[key] = new Geometry(v, indices);
        }
    }
}
