using ForgeLink.Prt;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

internal sealed partial class World
{
    internal Terrain? Landscape { get; }
    public int Missing { get; private set; }
    public int Neutral { get; private set; }
    sealed record Draw(int Mesh, int Mask, int Pixel, int W, int H, int Alpha, float[] Frame);
    readonly Dictionary<Geometry, int> ids = new();
    readonly List<Geometry> meshes = new();
    readonly Dictionary<Albedo, int> images = new();
    readonly List<Albedo> textures = new();
    readonly List<Draw> draws = new();
    int pixels, vertices, indices;

    static bool Usable(int mask, int cut, float[] transform)
    {
        if (transform.Length != 12 || !transform.All(float.IsFinite) || mask is <= 0 or > 255 || cut is < 0 or > 255)
            throw new InvalidDataException("网格变换无效。");
        var a = new Vector3(transform[0], transform[1], transform[2]);
        var b = new Vector3(transform[4], transform[5], transform[6]);
        var c = new Vector3(transform[8], transform[9], transform[10]);
        return Math.Abs(Vector3.Dot(a, Vector3.Cross(b, c))) >= 1e-10f;
    }

    void Add(Geometry mesh, int mask, Albedo texture, int cut, float[] transform)
    {
        if (!Usable(mask, cut, transform)) return;
        if (!ids.TryGetValue(mesh, out int id))
        {
            id = ids[mesh] = meshes.Count;
            meshes.Add(mesh);
            vertices = checked(vertices + mesh.Vertices.Length);
            indices = checked(indices + mesh.Indices.Length);
        }
        if (!images.TryGetValue(texture, out int offset))
        {
            offset = images[texture] = pixels;
            textures.Add(texture);
            pixels = checked(pixels + texture.Pixels.Length);
        }
        draws.Add(new Draw(id, mask, offset, texture.Width, texture.Height, cut, transform));
        if (vertices > 40000000 || indices > 180000000 || pixels > 100000000 ||
            draws.Count > 1000000 || meshes.Count > 100000)
            throw new InvalidDataException("此地图超出当前 GPU 烘焙容量。");
    }

    void Object(Assets assets, Surface d, float[] frame)
    {
        string key = Assets.Key(d);
        if (assets.Part(key) is not Geometry mesh)
        {
            if (!assets.Degenerate(key)) Missing++;
            return;
        }
        if (!assets.Maps.TryGetValue(d.Diffuse, out var tex))
        {
            tex = Albedo.Neutral;
            if (d.Diffuse != "") Neutral++;
        }
        Add(mesh, d.Mask, tex, d.Cutout, frame);
    }

    void Flora(BakeRequest job, Assets assets)
    {
        if (!File.Exists("flora.bin") || new FileInfo("flora.bin").Length <= 8) return;
        using var file = new BinaryReader(File.OpenRead("flora.bin"));
        if (!file.ReadBytes(4).AsSpan().SequenceEqual("FLR2"u8) || file.ReadInt32() != file.BaseStream.Length - 8)
            throw new InvalidDataException("植被文件无法读取。");
        int count = file.ReadInt32();
        if (count is < 0 or > 1000000) throw new InvalidDataException("植被数量超出支持范围。");
        var raw = new float[20];
        for (int i = 0; i < count; i++)
        {
            int n = file.ReadInt32();
            if (n is < 1 or > 1024) throw new InvalidDataException("植被名称异常。");
            string key = Encoding.UTF8.GetString(file.ReadBytes(n)) + "#" + file.ReadInt32();
            file.BaseStream.ReadExactly(MemoryMarshal.AsBytes(raw.AsSpan()));
            if (!job.Vegetation.TryGetValue(key, out var list) || list.Count == 0) { Missing++; continue; }
            foreach (var part in list)
            {
                var m = new float[12];
                for (int r = 0; r < 3; r++)
                    for (int c = 0; c < 4; c++)
                        m[r * 4 + c] = raw[r] * part.Frame[c] + raw[4 + r] * part.Frame[4 + c]
                            + raw[8 + r] * part.Frame[8 + c] + (c == 3 ? raw[12 + r] : 0);
                Object(assets, part, m);
            }
        }
        if (file.BaseStream.Position != file.BaseStream.Length) throw new InvalidDataException("植被文件长度异常。");
        Console.WriteLine($"Painted flora: {count} instances.");
    }

    public World(BakeRequest job, XElement xml, string[] packages)
    {
        var assets = new Assets(job, Terrain.Maps(xml), packages, (n, total) =>
            Program.Progress(3 + n * 10 / total, $"读取模型和贴图  {n}/{total}"));
        foreach (var d in job.Draws)
        {
            if (!Usable(d.Mask, d.Cutout, d.Frame)) continue;
            int start = draws.Count, oldNeutral = Neutral;
            Object(assets, d, d.Frame);
            templates.TryAdd(TemplateKey(d), new Template(draws.Count == start ? -1 : start, Neutral != oldNeutral));
        }
        primaryCount = draws.Count;
        int primaryNeutral = Neutral;
        if (job.Terrain)
        {
            Flora(job, assets);
            Landscape = new Terrain(xml, assets);
            int mask = (1 << job.Levels.Length) - 1;
            foreach (var tile in Landscape.Tiles())
                Add(tile.Mesh, mask, tile.Color, 0, [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0]);
        }
        fixedNeutral = Neutral - primaryNeutral;
        Console.WriteLine($"World: {draws.Count} draws, missing {Missing}, neutral fallback {Neutral}, {vertices} vertices, {indices / 3} triangles.");
        if (Missing > 0) throw new InvalidDataException($"有 {Missing} 个网格实例未匹配游戏资源，已停止烘焙。请检查模组资源和烘焙记录。");
        if (draws.Count == 0) throw new InvalidDataException("未找到可烘焙的静态网格。");
    }

    public static byte[] LampBytes(BakeRequest job)
    {
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        foreach (var lamp in job.Lights)
        {
            if (lamp.Position.Length != 3 || lamp.Color.Length != 3 ||
                !lamp.Position.All(float.IsFinite) || !lamp.Color.All(c => c >= 0 && float.IsFinite(c)) ||
                !float.IsFinite(lamp.Power) || lamp.Power < 0 || !(lamp.Radius > 0 && lamp.Radius <= 5000) ||
                lamp.Mask is <= 0 or > 255) throw new InvalidDataException("灯光范围、颜色或强度无效。");
            writer.Write(MemoryMarshal.AsBytes(lamp.Position.AsSpan()));
            writer.Write(lamp.Radius);
            writer.Write(MemoryMarshal.AsBytes(lamp.Color.AsSpan()));
            writer.Write(lamp.Power);
            writer.Write(lamp.Mask);
            writer.Write(lamp.Shadow ? 1 : 0);
            writer.Write(0L);
        }
        return data.ToArray();
    }

    public void Upload(Tracer tracer, byte[] lamps, byte[]? key = null)
    {
        long length = 28L + meshes.Count * 16L + draws.Count * 72L + vertices * 20L +
            indices * 4L + pixels * 4L + lamps.Length;
        bool persist = key != null && length <= CacheLimit;
        using var temp = new FileStream(persist ? "world.bin" : Path.GetRandomFileName(), FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.None, 131072, (persist ? FileOptions.None : FileOptions.DeleteOnClose) | FileOptions.SequentialScan);
        using var writer = new BinaryWriter(temp, Encoding.UTF8, true);
        writer.Write("FLD1"u8);
        writer.Write(meshes.Count); writer.Write(draws.Count); writer.Write(vertices);
        writer.Write(indices); writer.Write(pixels); writer.Write(lamps.Length / 48);
        int v = 0, i = 0;
        foreach (var m in meshes)
        {
            writer.Write(v); writer.Write(m.Vertices.Length); writer.Write(i); writer.Write(m.Indices.Length);
            v += m.Vertices.Length; i += m.Indices.Length;
        }
        foreach (var d in draws)
        {
            writer.Write(d.Mesh); writer.Write(d.Mask); writer.Write(d.Pixel);
            writer.Write(d.W); writer.Write(d.H); writer.Write(d.Alpha);
            writer.Write(MemoryMarshal.AsBytes(d.Frame.AsSpan()));
        }
        foreach (var m in meshes) writer.Write(MemoryMarshal.AsBytes(m.Vertices.AsSpan()));
        foreach (var m in meshes) writer.Write(MemoryMarshal.AsBytes(m.Indices.AsSpan()));
        foreach (var t in textures) writer.Write(MemoryMarshal.AsBytes(t.Pixels.AsSpan()));
        writer.Write(lamps);
        writer.Flush();
        if (temp.Length != length) throw new InvalidDataException("场景缓存长度不一致。");
        if (persist)
        {
            temp.Position = 0;
            string hash = Convert.ToHexString(SHA256.HashData(temp));
            WriteTemplates(key!, hash);
        }
        temp.Position = 0;
        tracer.Load(temp);
    }
}
