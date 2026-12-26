using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

internal sealed class Terrain
{
    readonly int nx, ny;
    readonly float edgeSize;
    readonly List<float[]> heights = new();
    readonly List<(int Width, uint[] Color)> colors = new();
    public static IEnumerable<string> Maps(XElement xml) => xml.Element("terrain")?.Element("layers")?
        .Elements().Select(x => Map(x.Element("summer"))).Where(x => x != "" && x != "editor_grid_8") ?? [];

    static string Map(XElement? layer) =>
        (string?)layer?.Element("textures")?.Elements("texture").FirstOrDefault(t =>
            (string?)t.Attribute("type") == "diffusemap")?.Attribute("name") ?? "";

    static ReadOnlyMemory<byte>[] Blocks(byte[] data, int offset, int count, string name)
    {
        if (Encoding.ASCII.GetString(data, offset, 4) != name) throw new InvalidDataException("地形块缺失。");
        int index = BitConverter.ToInt32(data, offset + 8);
        int length = BitConverter.ToInt32(data, offset + 12);
        int size = BitConverter.ToInt32(data, offset + 16);
        int p = checked(index + 4 * count);
        if (BitConverter.ToInt64(data, p) != 3 || BitConverter.ToInt64(data, p + 8) != size ||
            BitConverter.ToInt64(data, p + 16) != length || length < 40)
            throw new InvalidDataException("地形索引与内容不一致。");
        byte[] raw = Navigation.Decode(data, checked(p + 40), length - 40, size);
        var result = new ReadOnlyMemory<byte>[count];
        int first = 0;
        for (int i = 0; i < count; i++)
        {
            if (BitConverter.ToInt32(data, index + i * 4) != first) throw new InvalidDataException("地形索引异常。");
            int end = i == count - 1 ? size : BitConverter.ToInt32(data, index + (i + 1) * 4);
            if (end <= first || end > raw.Length) throw new InvalidDataException("地形数据越界。");
            result[i] = raw.AsMemory(first, end - first);
            first = end;
        }
        return result;
    }

    static float Sample(ushort[] values, int width, int height, float x, float y)
    {
        float u = Math.Clamp(x * width - .5f, 0, width - 1);
        float v = Math.Clamp(y * height - .5f, 0, height - 1);
        int a = (int)u, b = (int)v;
        float t = u - a, s = v - b;
        int c = Math.Min(a + 1, width - 1), d = Math.Min(b + 1, height - 1);
        return (values[b * width + a] * (1 - t) + values[b * width + c] * t) * (1 - s)
             + (values[d * width + a] * (1 - t) + values[d * width + c] * t) * s;
    }

    static Vector3? LayerColor(XElement? layer, Assets assets)
    {
        string texture = Map(layer);
        if (layer == null || (string?)layer.Attribute("is_flora_layer") == "true" ||
            texture == "" || texture == "editor_grid_8") return null;
        var c = assets.Maps.GetValueOrDefault(texture, Albedo.Neutral).Mean;
        if ((string?)layer.Attribute("albedo_factor_mode") == "2" &&
            layer.Attribute("albedo_factor_color") is XAttribute mult)
            c *= new Vector3(mult.Value.Split(',').Select(t => XmlConvert.ToSingle(t.Trim())).ToArray());
        return c;
    }

    static (ReadOnlyMemory<byte>[] Elevation, ReadOnlyMemory<byte>[] Weight) ReadTiles(int nx, int ny)
    {
        if (nx <= 0 || ny <= 0 || (long)nx * ny > 1024) throw new InvalidDataException("地形尺寸异常。");
        if (!File.Exists("terrain.bin")) throw new InvalidDataException("请先保存地形以生成 terrain.bin。");
        var buf = File.ReadAllBytes("terrain.bin");
        if (!buf.AsSpan().StartsWith("ZGR6RTRN"u8)) throw new InvalidDataException("地形格式不受支持。");
        return (Blocks(buf, 32, nx * ny, "HGHT"), Blocks(buf, 72, nx * ny, "WGHT"));
    }

    internal static void AppendTiles(IncrementalHash key, XElement xml)
    {
        var terrain = xml.Element("terrain") ?? throw new InvalidDataException("地形配置缺失。");
        var tiles = ReadTiles((int?)terrain.Attribute("node_dimension_x") ?? 0, (int?)terrain.Attribute("node_dimension_y") ?? 0);
        foreach (var group in new[] { tiles.Elevation, tiles.Weight })
        foreach (var tile in group)
        {
            key.AppendData(BitConverter.GetBytes(tile.Length));
            key.AppendData(tile.Span);
        }
    }

    public Terrain(XElement xml, Assets assets)
    {
        var terrain = xml.Element("terrain") ?? throw new InvalidDataException("地形配置缺失。");
        nx = (int?)terrain.Attribute("node_dimension_x") ?? 0;
        ny = (int?)terrain.Attribute("node_dimension_y") ?? 0;
        edgeSize = (float?)terrain.Attribute("node_size") ?? 0;
        float min = (float?)terrain.Attribute("min_height") ?? float.NaN;
        float max = (float?)terrain.Attribute("max_height") ?? float.NaN;
        if (!(edgeSize > 0) || !(max >= min && max - min < 100000))
            throw new InvalidDataException("地形尺寸异常。");
        var layers = terrain.Element("layers")?.Elements().Select(x => LayerColor(x.Element("summer"), assets)).ToArray() ?? [];
        var (elevation, weight) = ReadTiles(nx, ny);
        int vertices = 0;
        for (int tile = 0; tile < nx * ny; tile++)
        {
            Program.Progress(14 + tile * 3 / (nx * ny), "读取地形与图层");
            var blob = elevation[tile].Span;
            if (BitConverter.ToInt32(blob) != blob.Length - 4) throw new InvalidDataException("地形高度长度异常。");
            var raw = GrayPng.Decode(blob[4..], 16, out int n, out int m);
            if (n != m || n is not (33 or 65 or 129 or 257 or 513 or 1025) || (vertices += n * n) > 30000000)
                throw new InvalidDataException("地形网格分辨率不受支持。");
            var h = new float[n * n];
            var tint = new Vector3[n * n];
            Array.Fill(tint, layers.FirstOrDefault() ?? Albedo.Neutral.Mean);
            for (int k = 0; k < h.Length; k++) h[k] = min + raw[k] * ((max - min) / 65535f);
            var bytes = weight[tile].Span;
            int l = 0;
            while (bytes.Length > 0)
            {
                int present = BitConverter.ToInt32(bytes);
                bytes = bytes[4..];
                if (present is not (0 or 1)) throw new InvalidDataException("地形图层标记异常。");
                if (present == 1)
                {
                    int length = BitConverter.ToInt32(bytes);
                    var png = bytes.Slice(4, length);
                    bytes = bytes[(4 + length)..];
                    if (l < layers.Length && layers[l] is Vector3 paint)
                    {
                        var samples = GrayPng.Decode(png, 8, out int width, out int height);
                        for (int y = 0; y < n; y++)
                            for (int x = 0; x < n; x++)
                            {
                                int i = y * n + x;
                                float alpha = Sample(samples, width, height, (x + .5f) / n, (y + .5f) / n) / 255f;
                                tint[i] = Vector3.Lerp(tint[i], paint, alpha);
                            }
                    }
                }
                l++;
            }
            if (l < layers.Length) throw new InvalidDataException("地形图层数据不完整。");
            heights.Add(h);
            var pixels = new uint[tint.Length];
            for (int k = 0; k < pixels.Length; k++) pixels[k] = Albedo.Encode(tint[k]);
            colors.Add((n, pixels));
        }
        Console.WriteLine($"Terrain {nx}x{ny}, {vertices} vertices, {layers.Length} summer layers.");
    }

    public float HeightAt(float x, float y)
    {
        int i = Math.Clamp((int)(x / edgeSize), 0, nx - 1), j = Math.Clamp((int)(y / edgeSize), 0, ny - 1);
        int index = j * nx + i, n = colors[index].Width;
        int ix = (int)MathF.Round(Math.Clamp(x / edgeSize - i, 0, 1) * (n - 1));
        int iy = (int)MathF.Round(Math.Clamp(y / edgeSize - j, 0, 1) * (n - 1));
        return heights[index][iy * n + ix];
    }

    internal IEnumerable<(Geometry Mesh, Albedo Color)> Tiles()
    {
        var triangles = new Dictionary<int, int[]>();
        for (int i = 0; i < colors.Count; i++)
        {
            int n = colors[i].Width;
            int u = i % nx, v = i / nx;
            if (!triangles.TryGetValue(n, out var idx))
            {
                idx = triangles[n] = new int[(n - 1) * (n - 1) * 6];
                int k = 0;
                for (int y = 0; y < n - 1; y++)
                    for (int x = 0; x < n - 1; x++)
                    {
                        int a = y * n + x;
                        idx[k++] = a; idx[k++] = a + 1; idx[k++] = a + n;
                        idx[k++] = a + 1; idx[k++] = a + n + 1; idx[k++] = a + n;
                    }
            }
            var vertices = new Vertex[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    int j = y * n + x;
                    var p = new Vector3((u + x / (n - 1f)) * edgeSize, (v + y / (n - 1f)) * edgeSize, heights[i][j]);
                    vertices[j] = new Vertex(p, new Vector2((x + .5f) / n, (y + .5f) / n));
                }
            yield return (new Geometry(vertices, idx), new Albedo(n, n, colors[i].Color, default));
        }
    }
}
