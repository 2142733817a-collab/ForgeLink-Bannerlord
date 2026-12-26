using ForgeLink.Prt;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using static ProbeLayout;

// Recover a working copy from an existing PRT4 without running DXR or touching
// the runtime file. Lighting is quantized, but cell flags and active XYZ are exact.
internal sealed class RuntimeProbes
{
    readonly Grid grid;
    readonly byte[] visible;
    readonly int[] cells;
    readonly Vector3[] positions;
    readonly float[] values;
    public int Count => cells.Length;

    RuntimeProbes(Grid grid, BinaryReader r)
    {
        this.grid = grid;
        Require(r.ReadInt32() == grid.Cells);
        byte[] Mask()
        {
            int n = r.ReadInt32();
            Require(n == (grid.Cells + 7) / 8);
            var v = r.ReadBytes(n);
            Require(v.Length == n);
            return v;
        }
        var active = Mask();
        visible = Mask();
        int n = r.ReadInt32();
        Require(n > 0 && n % 3 == 0 && n / 3 < 524288 && n / 3 <= grid.Cells);
        cells = new int[n / 3];
        positions = new Vector3[Count];
        int p = 0, vis = 0;
        for (int i = 0; i < grid.Cells; i++)
        {
            int bit = 1 << (i & 7);
            bool on = (active[i >> 3] & bit) != 0;
            if ((visible[i >> 3] & bit) != 0) Require(on && ++vis < 4096);
            if (!on) continue;
            Require(p < Count);
            cells[p] = i;
            var point = positions[p++] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            CheckPoint(grid, i, point);
        }
        Require(p == Count);
        values = new float[Count * 102];
    }

    public static RuntimeProbes Read(Stream file, PrtEntry entry, Grid common)
    {
        if (entry.Version != 4) throw new InvalidDataException("从光照提取探针需要 PRT4。请保留原文件，或先用 GPU 烘焙全部层级。");
        file.Position = entry.Offset;
        using var r = new BinaryReader(file, Encoding.UTF8, true);
        var grid = ReadGrid(r, common.Exterior);
        Match(common, grid);
        var result = new RuntimeProbes(grid, r);
        result.Decode(r, entry.Offset + entry.Length);
        return result;
    }

    void Decode(BinaryReader r, long end)
    {
        var f = r.BaseStream;
        long Section()
        {
            int bytes = r.ReadInt32();
            Require(bytes > 0 && f.Position + bytes <= end);
            return f.Position + bytes;
        }
        long stop = Section();
        ushort[] ReadPlane(bool sh = false)
        {
            int w = sh ? grid.X * 6 : grid.X, h = sh ? grid.Y * 4 : grid.Y;
            int size = r.ReadInt32();
            Require(size > 0 && size <= 4L * w * h + 65536 && f.Position + size <= stop);
            var plane = GrayPng.Decode(r.ReadBytes(size), 16, out int x, out int y, w, h);
            Require(w == x && h == y);
            return plane;
        }
        var perSlice = Enumerable.Range(0, grid.Z).Select(_ => new List<int>()).ToArray();
        for (int p = 0; p < Count; p++) perSlice[cells[p] % grid.Z].Add(p);
        for (int z = 0; z < grid.Z; z++)
        {
            Program.Progress(5 + z * 60 / grid.Z, "提取探针位置与环境遮光");
            for (int d = 0; d < 6; d++)
            {
                var sky = ReadPlane();
                foreach (int p in perSlice[z])
                {
                    int xy = cells[p] / grid.Z;
                    int offset = 102 * p + d * 17;
                    values[offset + 15] = 1;
                    float v = sky[xy % grid.X * grid.Y + xy / grid.X] / 999f;
                    Require(v <= 1.1f);
                    values[offset + 16] = v;
                }
            }
            for (int c = 0; c < 3; c++)
            {
                var coeff = ReadPlane(true);
                foreach (int p in perSlice[z])
                {
                    int xy = cells[p] / grid.Z;
                    int start = (xy / grid.X * 4 * grid.X + xy % grid.X) * 6;
                    for (int k = 0; k < 4; k++)
                        for (int d = 0; d < 6; d++)
                        {
                            float v = coeff[start + k * grid.X * 6 + d] / 999.75f - 2;
                            Require(v <= 2.01f);
                            values[102 * p + d * 17 + k * 3 + c] = v;
                        }
                }
            }
        }
        Require(f.Position == stop);
        float peak = r.ReadSingle();
        Require(peak is >= 0 and < 32.768f);
        float scale = MathF.Floor(2000 * peak);
        stop = Section();
        int first = 0;
        for (int z = 0; z < grid.Z; z++)
        {
            Program.Progress(65 + z * 30 / grid.Z, "提取探针灯光");
            int last = first;
            while (last < Count && cells[last] < (z + 1) * grid.Area) last++;
            for (int d = 0; d < 6; d++)
                for (int c = 0; c < 3; c++)
                {
                    var plane = ReadPlane();
                    for (int p = first; p < last; p++)
                    {
                        ushort q = plane[cells[p] - z * grid.Area];
                        Require(q <= scale + 1);
                        values[102 * p + d * 17 + 12 + c] = scale == 0 ? 0 : q / scale * peak;
                    }
                }
            first = last;
        }
        Require(f.Position == stop && stop == end);
    }

    public void Write(BinaryWriter w)
    {
        w.Write(grid.Cells);
        int p = 0;
        for (int i = 0; i < grid.Cells; i++)
        {
            bool active = p < Count && cells[p] == i;
            w.Write(active);
            w.Write((visible[i >> 3] & (1 << (i & 7))) != 0);
            var pos = active ? positions[p] : Center(grid, i);
            w.Write(pos.X); w.Write(pos.Y); w.Write(pos.Z); w.Write(1f);
            if (active) w.Write(MemoryMarshal.AsBytes(values.AsSpan(102 * p++, 102)));
        }
    }
}
