using ForgeLink.Prt;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Xml.Linq;

internal sealed record Grid(int X, int Y, int Z, Vector3 Low, Vector3 Step, bool Exterior)
{
    public StoneOutline? Outline { get; init; }
    public int Area => checked(X * Y);
    public int Cells => checked(Area * Z);
    public Vector3 High => Low + Step * new Vector3(X, Y, Z);
    public const float OutdoorReach = 48f, IndoorReach = 14f;
    public float Reach => Exterior ? OutdoorReach : IndoorReach;
    public float Margin => Exterior ? .12f : .07f;
    public static Grid Choose(BakeRequest job, XElement xml, Navigation nav, IReadOnlyList<PrtEntry> prior)
    {
        bool outside = job.Terrain;
        float w = outside ? 2f : .85f, h = outside ? 2.5f : .85f;
        if (prior.Count != 0)
        {
            using var input = new BinaryReader(File.OpenRead("prt_data.bin"));
            input.BaseStream.Position = prior[0].Offset + 12;
            float a = input.ReadSingle(), b = input.ReadSingle(), c = input.ReadSingle();
            if (a == b && a is > .099f and <= 100f && c is > .099f and <= 100f) { w = a; h = c; }
        }
        var settings = xml.Element("prt_batch_data")?.Element("probe_bake_data");
        w = (float?)settings?.Attribute("grid_width") ?? w;
        h = (float?)settings?.Attribute("grid_height") ?? h;
        if (!(w >= .1f && w <= 100 && h >= .1f && h <= 100)) throw new InvalidDataException("请调整探针网格间距。");
        var step = new Vector3(w, w, h);
        Grid grid;
        if (File.Exists(ProbeLayout.Input))
        {
            // "Use saved probes" explicitly keeps the local grid. A newly moved
            // stone or a change of automatic density must not move these points.
            using var input = new BinaryReader(File.OpenRead(ProbeLayout.Input));
            input.BaseStream.Position = 12;
            grid = ProbeLayout.ReadGrid(input, outside);
            if (nav.Triangles.Count != 0 || job.Borders is { Length: 2 } ||
                job.SoftStones is { Length: >= 2 } || job.HardStones is { Length: >= 2 })
            {
                var requested = BakeBounds.Select(job, xml, nav, step);
                var overlap = Vector3.Min(grid.High, requested.High) - Vector3.Max(grid.Low, requested.Low);
                if (overlap.X <= 0 || overlap.Y <= 0 || overlap.Z <= 0)
                    throw new InvalidDataException("本地探针与当前地图范围没有交集，请检查同名地图或关闭「沿用本地探针」。");
            }
            BakeBounds.Describe(grid, "本地原范围");
        }
        else grid = BakeBounds.Select(job, xml, nav, step).Fit(step, outside);

        // All layer records share one grid in the editable PRT5 container.
        if (job.Selection != 0 && prior.Any(e => e.Name != job.Levels[BitOperations.TrailingZeroCount((uint)job.Selection)].Name))
        {
            using var previous = new BinaryReader(File.OpenRead("prt_data.bin"));
            foreach (var e in prior.Where(e => e.Name != job.Levels[BitOperations.TrailingZeroCount((uint)job.Selection)].Name))
            {
                previous.BaseStream.Position = e.Offset;
                var kept = ProbeLayout.ReadGrid(previous, outside);
                try { ProbeLayout.Match(kept, grid); }
                catch (InvalidDataException)
                {
                    throw new InvalidDataException("当前范围与其他层级不同。请切换回原范围，或一次烘焙全部层级。");
                }
            }
        }
        return grid;
    }

    internal int Flat(Vector3 p)
    {
        var q = (p - Low) / Step;
        if (!(q.X >= 0 && q.Y >= 0 && q.Z >= 0 && q.X < X && q.Y < Y && q.Z < Z))
            throw new InvalidDataException("探针超出网格。");
        return ((int)q.Y * X + (int)q.X) * Z + (int)q.Z;
    }
}

internal readonly record struct NavTriangle(Vector3 A, Vector3 B, Vector3 C, int Flags);

internal sealed class Navigation
{
    public readonly List<NavTriangle> Triangles = new();

    internal static byte[] Decode(byte[] data, int start, int size, int original)
    {
        if (size <= 0 || original <= 0 || original > 512 * 1024 * 1024 || start < 0 || start > data.Length - size)
            throw new InvalidDataException("地图压缩块长度异常。");
        return LZ4.LZ4Codec.Decode(data, start, size, original);
    }

    public Navigation(int expected)
    {
        if (!File.Exists("navmesh.bin") || expected == 0)
        {
            if (expected > 0) throw new InvalidDataException("找不到地图的导航数据，请先保存地图。");
            return;
        }
        var buf = File.ReadAllBytes("navmesh.bin");
        if (buf.AsSpan().StartsWith("RNM1"u8) && BitConverter.ToInt32(buf, 8) == 3 && BitConverter.ToInt64(buf, 24) == buf.Length - 8)
            buf = Decode(buf, 48, buf.Length - 48, BitConverter.ToInt32(buf, 16));
        if (!buf.AsSpan().StartsWith("NMG9"u8)) throw new InvalidDataException("导航数据格式不受支持。");
        using var r = new BinaryReader(new MemoryStream(buf));
        r.ReadUInt32();
        int count = r.ReadInt32();
        if (count is < 3 or > 4000000) throw new InvalidDataException("导航顶点数量异常。");
        var vertices = new Vector3[count];
        r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(vertices.AsSpan()));
        if (vertices.Any(x => !float.IsFinite(x.LengthSquared()))) throw new InvalidDataException("导航坐标异常。");
        int nEdges = r.ReadInt32();
        if (nEdges is < 3 or > 6000000) throw new InvalidDataException("导航边数量异常。");
        var edges = new (int A, int B)[nEdges];
        for (int i = 0; i < nEdges; i++)
        {
            r.ReadInt32();
            edges[i] = (r.ReadInt32(), r.ReadInt32());
            r.BaseStream.Position += 12;
        }
        int faces = r.ReadInt32();
        if (faces is < 1 or > 1000000 || faces != expected)
            throw new InvalidDataException($"当前导航面数 {expected} 与文件 {faces} 不一致，请先保存地图。");
        Span<int> indices = stackalloc int[4];
        for (int f = 0; f < faces; f++)
        {
            int k = r.ReadInt32();
            if (k != 3 && k != 4) throw new InvalidDataException("导航面顶点数量异常。");
            for (int i = 0; i < k; i++) indices[i] = r.ReadInt32();
            for (int i = 0; i < k; i++)
            {
                var edge = edges[r.ReadInt32()];
                int a = indices[i], b = indices[(i + 1) % k];
                if (edge != (a, b) && edge != (b, a)) throw new InvalidDataException("导航连接关系错误。");
            }
            r.BaseStream.Position += 16;
            int mask = r.ReadInt32();
            r.ReadByte();
            for (int j = 1; j < k - 1; j++)
                Triangles.Add(new NavTriangle(vertices[indices[0]], vertices[indices[j]], vertices[indices[j + 1]], mask));
        }
        if (r.BaseStream.Position + 260 != buf.Length) throw new InvalidDataException("导航网格长度异常。");
        Console.WriteLine($"Navigation: {faces} faces, {Triangles.Count} triangles.");
    }

    // Sample actual walkable triangles. Keep separate Z cells for staircases
    // and balconies whose XY projections overlap.
    public byte[] Sources(Grid grid, BakeLevel layer, Terrain? landscape)
    {
        var cells = new HashSet<(int, int, int)>();
        var ground = new List<Vector3>();
        var step = grid.Step;
        var lo = grid.Low - Vector3.One;
        var hi = grid.High;
        void Add(Vector3 p)
        {
            if (p.X <= lo.X || p.Y <= lo.Y || p.Z <= lo.Z || p.X >= hi.X || p.Y >= hi.Y || p.Z >= hi.Z) return;
            if (grid.Outline != null && !grid.Outline.Contains(p.X, p.Y)) return;
            var s = p / (step * new Vector3(.33f, .33f, .35f));
            if (cells.Add(((int)MathF.Floor(s.X), (int)MathF.Floor(s.Y), (int)MathF.Floor(s.Z)))) ground.Add(p);
            if (ground.Count > 3000000) throw new InvalidDataException("导航采样过密，请缩小边界。");
        }
        var groups = Triangles.Where(t => layer.Matches(t.Flags) && (grid.Outline == null || grid.Outline.Overlaps(t))).GroupBy(t =>
        {
            float length = Math.Max(Vector3.Distance(t.A, t.B), Math.Max(Vector3.Distance(t.B, t.C), Vector3.Distance(t.C, t.A)));
            return (int)Math.Clamp(MathF.Ceiling(length / (step.X * .64f)), 1, 256);
        });
        foreach (var group in groups.OrderBy(g => g.Key))
        {
            int n = group.Key;
            foreach (var t in group)
                for (int i = 0; i < n; i++)
                    for (int j = i; j < n; j++)
                    {
                        float u = (i + 1f / 3) / n, v = (n - 1 - j + 1f / 3) / n;
                        Add(t.A * (1 - u - v) + t.B * u + t.C * v);
                    }
        }
        if (ground.Count == 0 && Triangles.Count == 0)
        {
            Console.WriteLine("未找到导航网格，使用边界内地形或室内网格采样。");
            for (int y = 0; y < grid.Y; y++)
                for (int x = 0; x < grid.X; x++)
                {
                    var p = grid.Low + step * new Vector3(x + .5f, y + .5f, 0);
                    if (grid.Outline != null && !grid.Outline.Contains(p.X, p.Y)) continue;
                    if (landscape != null)
                    {
                        p.Z = landscape.HeightAt(p.X, p.Y);
                        Add(p);
                    }
                    else
                    {
                        for (int k = 0; k < grid.Z; k += 3)
                            Add(p + new Vector3(0, 0, step.Z * (k + .5f) - .55f));
                    }
                }
        }
        if (ground.Count == 0) throw new InvalidDataException("烘焙范围没有有效导航面，请检查层级和边界探针。");
        Console.WriteLine($"Navigation seeds: {ground.Count * 2} at two heights.");
        var input = new Vector4[ground.Count * 2];
        for (int i = 0; i < ground.Count; i++)
        {
            input[i] = new Vector4(ground[i] + new Vector3(0, 0, .55f), grid.Reach);
            input[ground.Count + i] = new Vector4(ground[i] + new Vector3(0, 0, 1.7f), grid.Reach);
        }
        return MemoryMarshal.AsBytes(input.AsSpan()).ToArray();
    }
}
