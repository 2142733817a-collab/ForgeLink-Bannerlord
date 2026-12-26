using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

// The editor stores one grid and a list of named layers. A position is present
// even for an inactive cell. The cell index, not floor(position), owns a probe.
internal sealed record ProbeLayout(int[] Cells, byte[] Points, byte[] Visible, long Offset, long Length)
{
    internal const string Input = "local-probes.bin";
    internal const long MaxBytes = 1024L * 1024 * 1024;
    static readonly UTF8Encoding Utf8 = new(false, true);

    internal static void Require(bool ok)
    {
        if (!ok) throw new InvalidDataException("原版探针数据不完整或超出上限，请检查本地探针文件。");
    }

    internal static Grid ReadGrid(BinaryReader r, bool exterior)
    {
        int x = r.ReadInt32(), y = r.ReadInt32(), z = r.ReadInt32();
        Require(x is >= 1 and <= 4096 && y is >= 1 and <= 4096 && z is >= 1 and <= 4096 &&
            (long)x * y * z <= ForgeLink.Prt.BakeRequest.MaxGridCells);
        Vector3 ReadVector() => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        var step = ReadVector();
        var low = ReadVector();
        var high = ReadVector();
        var grid = new Grid(x, y, z, low, step, exterior);
        for (int i = 0; i < 3; i++)
            Require(step[i] is >= .1f and <= 100 && Math.Abs(low[i]) <= 100000 &&
                Math.Abs(high[i] - grid.High[i]) < .03f);
        Require(r.ReadInt32() == 32);
        return grid;
    }

    internal static void Match(Grid a, Grid b)
    {
        if (a.X != b.X || a.Y != b.Y || a.Z != b.Z ||
            Vector3.Distance(a.Step, b.Step) > .0001f || Vector3.Distance(a.Low, b.Low) > .005f)
            throw new InvalidDataException("探针边界或网格间距与当前地图不匹配。请检查地图名、层级和边界，或改用自动布点。");
    }

    internal static Vector3 Center(Grid grid, int i) => grid.Low + grid.Step *
        new Vector3(i / grid.Z % grid.X + .5f, i / grid.Z / grid.X + .5f, i % grid.Z + .5f);

    internal static void CheckPoint(Grid grid, int i, Vector3 p)
    {
        var delta = Vector3.Abs((p - Center(grid, i)) / grid.Step);
        Require(delta.X <= 1.51f && delta.Y <= 1.51f && delta.Z <= 1.51f);
    }

    internal static Dictionary<string, ProbeLayout> Read(string file, Grid? expected, bool keep = true)
    {
        using var r = new BinaryReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read,
            131072, FileOptions.SequentialScan));
        var stream = r.BaseStream;
        Require(stream.Length is >= 80 and <= MaxBytes && r.ReadUInt32() == 0x35545250 &&
            r.ReadInt32() == stream.Length - 12 && r.ReadInt32() == 0);
        var grid = ReadGrid(r, expected?.Exterior ?? false);
        if (expected != null) Match(expected, grid);
        Require(r.ReadInt32() == 32);
        int count = r.ReadInt32();
        Require(count is >= 1 and <= 8);
        var layers = new Dictionary<string, ProbeLayout>(StringComparer.Ordinal);
        Span<byte> lighting = stackalloc byte[408];
        for (int layer = 0; layer < count; layer++)
        {
            long offset = stream.Position;
            int length = r.ReadInt32();
            Require(length is >= 0 and <= 256);
            string name = Utf8.GetString(r.ReadBytes(length));
            Require(!name.Any(char.IsControl) && !layers.ContainsKey(name) && r.ReadInt32() == grid.Cells);
            var cells = new List<int>();
            var points = new List<Vector4>();
            byte[] visible = new byte[(grid.Cells + 7) / 8];
            int active = 0, vis = 0;
            for (int i = 0; i < grid.Cells; i++)
            {
                int on = r.ReadByte(), show = r.ReadByte();
                var p = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                Require(on <= 1 && show <= 1 && float.IsFinite(r.ReadSingle()));
                if (on == 0) continue;
                CheckPoint(grid, i, p);
                Require(++active < 524288);
                if (show != 0)
                {
                    Require(++vis < 4096);
                    visible[i >> 3] |= (byte)(1 << (i & 7));
                }
                if (keep) { cells.Add(i); points.Add(new Vector4(p, 0)); }
                stream.ReadExactly(lighting);
                foreach (float v in MemoryMarshal.Cast<byte, float>(lighting)) Require(float.IsFinite(v));
            }
            Require(active > 0);
            layers.Add(name, new ProbeLayout(cells.ToArray(), MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(points)).ToArray(),
                visible, offset, stream.Position - offset));
        }
        Require(stream.Position == stream.Length);
        return layers;
    }
}
