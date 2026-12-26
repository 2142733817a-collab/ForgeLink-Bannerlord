using ForgeLink.Prt;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

internal sealed class NativePrt
{
    static readonly int[] Permutation = [0, 2, 3, 1];
    static readonly float[] Normalization = [.56418958f, -.97720502f, .97720502f, -.97720502f];
    readonly Grid grid;
    readonly ProbeLayout? saved;
    readonly byte[] active, visible;
    readonly int[] cells;
    readonly Vector4[] samples;
    readonly float[] lamps;
    readonly byte[] transfer;
    readonly float peak;
    public int Count => samples.Length;

    float Value(int p, int d, int k, int c) => BitConverter.ToSingle(transfer, 480 * p + 80 * d + k * 16 + c * 4);
    float Sky(int p, int d) => Value(p, d, 0, 3);
    float Sh(int p, int d, int k, int c) => Value(p, d, Permutation[k], c) * Normalization[k];
    float Lamp(int p, int d, int c) => lamps[p * 18 + d * 3 + c];
    static void Set(byte[] mask, int index) => mask[index >> 3] |= (byte)(1 << (index & 7));

    public NativePrt(Grid grid, byte[] points, byte[] transfer, ProbeLayout? layout = null)
    {
        this.grid = grid;
        saved = layout;
        this.transfer = transfer;
        samples = MemoryMarshal.Cast<byte, Vector4>(points).ToArray();
        if (points.Length != Count * 16 || Count is <= 0 or >= 524288 || transfer.Length != Count * 480)
            throw new InvalidDataException("探针输出数量异常。");
        foreach (float v in MemoryMarshal.Cast<byte, float>(transfer))
            if (!float.IsFinite(v)) throw new InvalidDataException("GPU 光照结果无效。");
        cells = new int[Count];
        lamps = new float[Count * 18];
        active = new byte[(grid.Cells + 7) / 8];
        visible = layout?.Visible ?? new byte[active.Length];
        if (layout != null && (layout.Cells.Length != Count || visible.Length != active.Length ||
            !layout.Points.AsSpan().SequenceEqual(points))) throw new InvalidDataException("手动探针位置已改变，请重新载入。");
        var priority = new float[Count];
        peak = 1;
        for (int p = 0; p < Count; p++)
        {
            var sample = samples[p];
            cells[p] = layout?.Cells[p] ?? grid.Flat(new Vector3(sample.X, sample.Y, sample.Z));
            if (grid.Outline != null)
            {
                var center = ProbeLayout.Center(grid, cells[p]);
                if (!grid.Outline.Contains(center.X, center.Y) || !grid.Outline.Contains(sample.X, sample.Y))
                    throw new InvalidDataException("探针超出边界石多边形，已停止写回。");
            }
            if ((p > 0 && cells[p] <= cells[p - 1]) || !float.IsFinite(sample.W))
                throw new InvalidDataException("探针重复或顺序异常。");
            Set(active, cells[p]);
            Vector3 mean = default;
            float maxSky = 0, minSky = 1, maxRed = 0, minRed = float.MaxValue;
            for (int d = 0; d < 6; d++)
            {
                float sky = Sky(p, d);
                if (sky is < 0 or > 1.1f) throw new InvalidDataException("天空可见度超出范围。");
                maxSky = Math.Max(maxSky, sky); minSky = Math.Min(minSky, sky);
                var e = new Vector3(Value(p, d, 1, 3), Value(p, d, 2, 3), Value(p, d, 3, 3));
                if (e.X < 0 || e.Y < 0 || e.Z < 0) throw new InvalidDataException("光源能量异常。");
                Vector3 mapped = 2 * e / (1 + .75f * Math.Max(e.X, Math.Max(e.Y, e.Z)));
                mean += mapped;
                for (int c = 0; c < 3; c++) lamps[18 * p + 3 * d + c] = mapped[c];
            }
            mean /= 6;
            for (int d = 0; d < 6; d++)
                for (int c = 0; c < 3; c++)
                {
                    int i = p * 18 + d * 3 + c;
                    float l = lamps[i] = .4f * lamps[i] + .6f * mean[c];
                    if (!(l >= 0 && l < 32.76f)) throw new InvalidDataException("点光源数值超出范围。");
                    if (c == 0) { maxRed = Math.Max(maxRed, l); minRed = Math.Min(minRed, l); }
                    peak = Math.Max(peak, l);
                }
            priority[p] = sample.W + .12f * (maxSky - minSky) + .04f * Math.Min(1, maxRed - minRed);
        }
        if (layout == null)
            foreach (int p in Enumerable.Range(0, Count).OrderByDescending(p => priority[p]).Take(4000))
                if (samples[p].W > .15f) Set(visible, cells[p]);
    }

    internal static void Header(BinaryWriter w, Grid grid)
    {
        w.Write(grid.X); w.Write(grid.Y); w.Write(grid.Z);
        foreach (var v in new[] { grid.Step, grid.Low, grid.High })
        {
            w.Write(v.X); w.Write(v.Y); w.Write(v.Z);
        }
        w.Write(32);
    }

    static void Sized(BinaryWriter w, byte[] data) { w.Write(data.Length); w.Write(data); }
    static void Section(BinaryWriter w, Action write)
    {
        long start = w.BaseStream.Position;
        w.Write(0);
        write();
        long end = w.BaseStream.Position;
        w.BaseStream.Position = start;
        w.Write(checked((int)(end - start - 4)));
        w.BaseStream.Position = end;
    }

    // Native logical order is Y, X, Z. Sky planes reorder XY; SH interleaves
    // six directions and four bands. Lamp planes instead chunk the linear array.
    byte[] EnvironmentSlice(int z, List<int> probes)
    {
        using var b = new MemoryStream();
        using var w = new BinaryWriter(b);
        var sky = new ushort[grid.Area];
        for (int d = 0; d < 6; d++)
        {
            foreach (int p in probes)
            {
                int xy = cells[p] / grid.Z;
                int transposed = xy % grid.X * grid.Y + xy / grid.X;
                sky[transposed] = (ushort)(Sky(p, d) * 999);
            }
            GrayPng.WriteSized(w, grid.X, grid.Y, sky);
        }
        var coefficients = new ushort[grid.Area * 24];
        Array.Fill(coefficients, (ushort)1999);
        for (int c = 0; c < 3; c++)
        {
            foreach (int p in probes)
            {
                int xy = cells[p] / grid.Z;
                int index = ((xy / grid.X) * 4 * grid.X + xy % grid.X) * 6;
                for (int k = 0; k < 4; k++)
                    for (int d = 0; d < 6; d++)
                    {
                        float v = Sh(p, d, k, c);
                        if (Math.Abs(v) > 2) throw new InvalidDataException("球谐系数超出范围。");
                        coefficients[index + k * grid.X * 6 + d] = (ushort)((v + 2) * 999.75f);
                    }
            }
            GrayPng.WriteSized(w, grid.X * 6, grid.Y * 4, coefficients);
        }
        return b.ToArray();
    }

    byte[] LampSlice(int z, List<int> probes)
    {
        using var b = new MemoryStream();
        using var w = new BinaryWriter(b);
        var plane = new ushort[grid.Area];
        float scale = MathF.Floor(2000 * peak);
        for (int d = 0; d < 6; d++)
            for (int c = 0; c < 3; c++)
            {
                foreach (int p in probes) plane[cells[p] - z * grid.Area] = (ushort)(Lamp(p, d, c) / peak * scale);
                GrayPng.WriteSized(w, grid.X, grid.Y, plane);
            }
        return b.ToArray();
    }

    public void Encode(string file, Action<int, int> report)
    {
        using var w = new BinaryWriter(new FileStream(file, FileMode.CreateNew, FileAccess.Write));
        Header(w, grid);
        w.Write(grid.Cells);
        Sized(w, active); Sized(w, visible);
        w.Write(Count * 3);
        foreach (var p in samples) { w.Write(p.X); w.Write(p.Y); w.Write(p.Z); }
        var sky = Enumerable.Range(0, grid.Z).Select(_ => new List<int>()).ToArray();
        var lights = Enumerable.Range(0, grid.Z).Select(_ => new List<int>()).ToArray();
        for (int p = 0; p < Count; p++)
        {
            sky[cells[p] % grid.Z].Add(p);
            lights[cells[p] / grid.Area].Add(p);
        }
        // Bound memory on maps with broad XY slices. Preserve byte ordering
        // when multiple CPU threads compress the GPU readback planes.
        int threads = Math.Clamp(1500000 / grid.Area, 1, Math.Clamp(Environment.ProcessorCount / 2, 1, 6));
        void Slices(bool light)
        {
            for (int k = 0; k < grid.Z; k += threads)
            {
                var slices = new byte[Math.Min(threads, grid.Z - k)][];
                Parallel.For(0, slices.Length, i =>
                {
                    int z = k + i;
                    slices[i] = light ? LampSlice(z, lights[z]) : EnvironmentSlice(z, sky[z]);
                });
                foreach (var bytes in slices) w.Write(bytes);
                report(k + slices.Length + (light ? grid.Z : 0), grid.Z * 2);
            }
        }
        Section(w, () => Slices(false));
        w.Write(peak);
        Section(w, () => Slices(true));
    }

    internal void WriteEditableLayer(BinaryWriter w)
    {
        w.Write(grid.Cells);
        using var source = saved == null ? null : new BinaryReader(new FileStream(ProbeLayout.Input, FileMode.Open,
            FileAccess.Read, FileShare.Read, 131072, FileOptions.SequentialScan));
        if (source != null)
        {
            source.BaseStream.Position = saved!.Offset;
            int nameBytes = source.ReadInt32();
            source.BaseStream.Position += nameBytes;
            ProbeLayout.Require(source.ReadInt32() == grid.Cells);
        }
        Span<byte> record = stackalloc byte[18];
        Span<byte> previousLighting = stackalloc byte[408];
        int p = 0;
        for (int i = 0; i < grid.Cells; i++)
        {
            bool present = p < Count && i == cells[p];
            if (source != null)
            {
                // Keep every native cell record, including moved cells that
                // are currently disabled. Replace only its lighting payload.
                source.BaseStream.ReadExactly(record);
                ProbeLayout.Require((record[0] != 0) == present);
                w.Write(record);
                if (present) source.BaseStream.ReadExactly(previousLighting);
            }
            else
            {
                w.Write(present);
                w.Write((visible[i >> 3] & (1 << (i & 7))) != 0);
                var pos = present ? new Vector3(samples[p].X, samples[p].Y, samples[p].Z) :
                    ProbeLayout.Center(grid, i);
                w.Write(pos.X); w.Write(pos.Y); w.Write(pos.Z); w.Write(1f);
            }
            if (!present) continue;
            for (int d = 0; d < 6; d++)
            {
                for (int k = 0; k < 4; k++)
                    for (int c = 0; c < 3; c++) w.Write(Sh(p, d, k, c));
                for (int c = 0; c < 3; c++) w.Write(Lamp(p, d, c));
                w.Write(1f); w.Write(Sky(p, d));
            }
            p++;
        }
        ProbeLayout.Require(p == Count);
        if (source != null) ProbeLayout.Require(source.BaseStream.Position == saved!.Offset + saved.Length);
    }

    public void Verify(string path, Action<int, int> report)
    {
        using var r = new BinaryReader(File.OpenRead(path));
        void Require(bool ok) { if (!ok) throw new InvalidDataException("PRT 图层回读校验失败。"); }
        void Same(byte[] bytes) { Require(r.ReadInt32() == bytes.Length && r.ReadBytes(bytes.Length).SequenceEqual(bytes)); }
        Require(r.ReadInt32() == grid.X && r.ReadInt32() == grid.Y && r.ReadInt32() == grid.Z);
        foreach (var p in new[] { grid.Step, grid.Low, grid.High })
            Require(r.ReadSingle() == p.X && r.ReadSingle() == p.Y && r.ReadSingle() == p.Z);
        Require(r.ReadInt32() == 32 && r.ReadInt32() == grid.Cells);
        Same(active); Same(visible);
        Require(r.ReadInt32() == Count * 3);
        foreach (var p in samples) Require(r.ReadSingle() == p.X && r.ReadSingle() == p.Y && r.ReadSingle() == p.Z);
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 6) };
        var batch = new List<(int X, int Y, byte[] Bytes)>();
        int memory = 0;
        void ValidateBatch()
        {
            Parallel.ForEach(batch, options, item =>
            {
                GrayPng.Decode(item.Bytes, 16, out int w, out int h, item.X, item.Y, true);
                Require(w == item.X && h == item.Y);
            });
            batch.Clear();
            memory = 0;
        }
        for (int stage = 0; stage < 2; stage++)
        {
            if (stage == 1) Require(r.ReadSingle() == peak);
            long length = r.ReadInt32();
            long end = r.BaseStream.Position + length;
            Require(length > 0 && end <= r.BaseStream.Length);
            for (int z = 0; z < grid.Z; z++)
            {
                for (int i = 0; i < (stage == 0 ? 9 : 18); i++)
                {
                    bool sh = stage == 0 && i >= 6;
                    int x = sh ? grid.X * 6 : grid.X, y = sh ? grid.Y * 4 : grid.Y;
                    int n = r.ReadInt32();
                    Require(n > 0 && n < x * y * 4L + 65536 && n <= end - r.BaseStream.Position);
                    if (batch.Count > 0 && memory + n > 16 * 1024 * 1024) ValidateBatch();
                    batch.Add((x, y, r.ReadBytes(n)));
                    memory += n;
                }
                if (batch.Count >= 54 || z == grid.Z - 1) ValidateBatch();
                report(z + 1 + stage * grid.Z, grid.Z * 2);
            }
            Require(r.BaseStream.Position == end);
        }
        Require(r.BaseStream.Position == r.BaseStream.Length);
    }
}

internal static class PrtFile
{
    public static List<PrtEntry> Previous()
    {
        if (!File.Exists("prt_data.bin")) return [];
        using var f = File.OpenRead("prt_data.bin");
        return PrtEntry.ReadDirectory(f);
    }

    public static string Hash(string path)
    {
        using var s = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(s));
    }

    public static string LayerHash(PrtEntry previous)
    {
        using var input = File.OpenRead("prt_data.bin");
        input.Position = previous.Offset;
        return Copy(input, null, previous.Length);
    }

    static string Copy(Stream input, Stream? output, int length)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[131072];
        while (length > 0)
        {
            int size = Math.Min(length, buffer.Length);
            input.ReadExactly(buffer, 0, size);
            hash.AppendData(buffer, 0, size);
            output?.Write(buffer, 0, size);
            length -= size;
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public static string Merge(List<PrtEntry> old, Dictionary<string, string> updates)
    {
        if (updates.Count == 0) throw new InvalidDataException("没有需要写入的层级。");
        var entries = new List<(string Name, string? File, long Offset, int Size)>();
        void Add(string name, string file) => entries.Add((name, file, 0, checked((int)new FileInfo(file).Length)));
        foreach (var layer in old)
        {
            if (updates.TryGetValue(layer.Name, out string? updated)) Add(layer.Name, updated);
            else
            {
                if (layer.Version != 4) throw new InvalidDataException("无法混合旧版 PRT3 和 PRT4，请烘焙全部层级。");
                entries.Add((layer.Name, null, layer.Offset, layer.Length));
            }
        }
        foreach ((string name, string file) in updates)
            if (!entries.Any(x => x.Name == name)) Add(name, file);
        int offset = 8 + entries.Sum(e => 8 + Encoding.UTF8.GetByteCount(e.Name));
        var sums = new List<string>();
        using (var w = new BinaryWriter(new FileStream("result.bin", FileMode.CreateNew, FileAccess.Write)))
        {
            w.Write(offset); w.Write("PRT4"u8); w.Write(entries.Count);
            int payload = 0;
            foreach (var e in entries)
            {
                var key = Encoding.UTF8.GetBytes(e.Name);
                w.Write(key.Length); w.Write(key); w.Write(payload);
                payload = checked(payload + e.Size + 4);
            }
            foreach (var e in entries)
            {
                w.Write(e.Size);
                using var source = File.OpenRead(e.File ?? "prt_data.bin");
                source.Position = e.Offset;
                sums.Add(Copy(source, w.BaseStream, e.Size));
            }
        }
        using var result = File.OpenRead("result.bin");
        var parsed = PrtEntry.ReadDirectory(result);
        if (entries.Count != parsed.Count) throw new InvalidDataException("PRT 层级数量变化。");
        for (int i = 0; i < entries.Count; i++)
        {
            result.Position = parsed[i].Offset;
            if (entries[i].Name != parsed[i].Name || sums[i] != Copy(result, null, parsed[i].Length))
                throw new InvalidDataException("PRT 合并校验失败。");
        }
        return Hash("result.bin");
    }
}
