using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using ForgeLink.Prt;

internal sealed class GpuBaker : IDisposable
{
    readonly BakeRequest job;
    readonly List<PrtEntry> prior;
    readonly Navigation nav;
    readonly Grid grid;
    readonly XElement xml;
    readonly byte[] lamps;
    readonly BakeCache.Keys fingerprint;
    readonly string[] packages;
    readonly uint[]? columns;
    Tracer? tracer;
    Terrain? landscape;
    int done, layers;
    string title = "";
    int missingMaps;
    readonly Stopwatch wall = Stopwatch.StartNew();

    public GpuBaker(BakeRequest job)
    {
        this.job = job;
        xml = XElement.Load("scene.xscene");
        prior = PrtFile.Previous();
        nav = new Navigation(job.NavFaces);
        grid = Grid.Choose(job, xml, nav, prior);
        columns = grid.Outline?.ColumnMask(grid);
        if (columns != null)
        {
            int active = columns.Sum(word => BitOperations.PopCount(word));
            if (active == 0) throw new InvalidDataException("边界石围成的区域内没有网格中心，请减小间距或调整边界石。");
            Console.WriteLine($"Boundary mask: {active}/{grid.Area} columns, {grid.Area - active} excluded.");
        }
        BakeCache.OrderInputs(job);
        lamps = World.LampBytes(job);
        packages = Assets.Locate(job);
        fingerprint = BakeCache.Fingerprint(job, packages, xml, grid, nav, lamps);
    }

    public void Dispose() => tracer?.Dispose();

    void Report(double fraction, string label, bool force = false) =>
        Program.Progress(20 + (int)(77 * (done + fraction) / layers), title + " " + label, force);

    void Ready()
    {
        if (tracer != null) return;
        Program.Progress(2, "检查显卡与 DXR 支持", true);
        tracer = new Tracer { IsolateLevels = job.Levels.Length > 1 };
        tracer.Report = (kernel, n, total) =>
        {
            double t = (double)n / total;
            switch (kernel)
            {
                case "Build": Program.Progress(17 + (int)(t * 2), "建立 GPU 光线追踪场景"); break;
                case "Place": Report(.08 * t, "生成探针"); break;
                case "Refine": Report(.08 + .04 * t, "调整探针位置"); break;
                case "Integrate": Report(.12 + .72 * t, $"光线追踪  {n / 6}/{total / 6}"); break;
            }
        };
        if ((job.Terrain && nav.Triangles.Count == 0) ||
            !World.TryUpload(tracer, job, fingerprint.Resources, lamps, out missingMaps))
        {
            var world = new World(job, xml, packages);
            landscape = world.Landscape;
            missingMaps = world.Neutral;
            Program.Progress(17, "上传场景和材质", true);
            world.Upload(tracer, lamps, fingerprint.Resources);
        }
        Console.WriteLine($"GPU setup: {tracer.CompileSeconds:F3}s PSO, {tracer.UploadSeconds:F3}s upload, {tracer.BuildSeconds:F3}s acceleration structures.");
    }

    static uint F(float v) => BitConverter.SingleToUInt32Bits(v);
    uint[] Constants(int i, int paths) =>
    [
        0, 1u << i, (uint)paths, paths == 512 ? 4u : 2u,
        (uint)grid.X, (uint)grid.Y, (uint)grid.Z, (uint)job.Lights.Count,
        F(grid.Low.X), F(grid.Low.Y), F(grid.Low.Z), F(grid.Reach),
        F(grid.Step.X), F(grid.Step.Y), F(grid.Step.Z), F(1),
        437u, grid.Exterior ? 13u : 9u, F(1), F(grid.Margin), 0
    ];

    byte[] Place(int index, uint[] constants)
    {
        var anchors = nav.Sources(grid, job.Levels[index], landscape);
        int anchorBytes = anchors.Length;
        if (columns != null)
        {
            Array.Resize(ref anchors, anchorBytes + columns.Length * 4);
            Buffer.BlockCopy(columns, 0, anchors, anchorBytes, columns.Length * 4);
            constants[20] = (uint)anchorBytes;
        }
        var result = tracer!.Dispatch("Place", constants, anchors, 4 * grid.Cells, anchorBytes / 16, 8192, true);
        constants[20] = 0;
        var keys = MemoryMarshal.Cast<byte, uint>(result);
        var points = new List<Vector4>();
        for (int i = 0; i < keys.Length; i++)
        {
            uint k = keys[i];
            if (k == 0) continue;
            var subcell = new Vector3(i / grid.Z % grid.X + (k & 255) / 255f,
                i / grid.Z / grid.X + ((k >> 8) & 255) / 255f, i % grid.Z + ((k >> 16) & 255) / 255f);
            var p = grid.Low + subcell * grid.Step;
            if (columns != null)
            {
                int xy = i / grid.Z;
                if ((columns[xy >> 5] & (1u << (xy & 31))) == 0)
                    throw new InvalidDataException("GPU 返回了边界外的探针列，已停止写回。");
                if (!grid.Outline!.Contains(p.X, p.Y)) continue;
            }
            points.Add(new Vector4(p, 0));
        }
        int n = points.Count;
        if (n == 0) throw new InvalidDataException("没有生成有效探针，请检查边界和导航网格。");
        if (n >= 524288) throw new InvalidDataException($"有效探针 {n} 个，超过 PRT 上限，请增大探针间距或缩小范围。");
        var samples = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(points)).ToArray();
        var refined = tracer.Dispatch("Refine", constants, samples, n * 16, n, 8192);
        if (grid.Outline != null)
        {
            // Wall avoidance can push a marginal sample across the boundary.
            // Keep its valid original position instead of leaking light outside.
            var output = MemoryMarshal.Cast<byte, Vector4>(refined);
            for (int i = 0; i < n; i++)
                if (!grid.Outline.Contains(output[i].X, output[i].Y))
                    output[i] = new Vector4(points[i].X, points[i].Y, points[i].Z, output[i].W);
        }
        return refined;
    }

    BakeData Trace(int index, int paths, BakeData? previous, int[] affected, ProbeLayout? layout)
    {
        Ready();
        var watch = Stopwatch.StartNew();
        var constants = Constants(index, paths);
        tracer!.SelectLevel(constants[1]);
        byte[] input;
        if (previous == null) input = layout?.Points ?? Place(index, constants);
        else
        {
            input = new byte[16 * affected.Length];
            for (int k = 0; k < affected.Length; k++)
                previous.Points.AsSpan(16 * affected[k], 16).CopyTo(input.AsSpan(16 * k));
        }
        int count = input.Length / 16;
        double placed = watch.Elapsed.TotalSeconds;
        watch.Restart();
        int bounce = (int)constants[3];
        int batch = 6 * Math.Clamp(196608 / (paths * bounce), 8, 1024);
        int stride = (job.Lights.Count + 31) / 32 * 4;
        var (result, dependencies) = tracer!.TraceLighting(constants, input, batch);
        Console.WriteLine($"Layer {index + 1} {job.Levels[index].Name}: {count} probes * 6 * {paths} paths, {bounce} bounces. Placement {placed:F3}s, trace and readback {watch.Elapsed.TotalSeconds:F3}s.");
        if (previous == null)
            return new BakeData(paths, input, result, dependencies);
        for (int k = 0; k < affected.Length; k++)
        {
            result.AsSpan(k * 480, 480).CopyTo(previous.Transfer.AsSpan(affected[k] * 480));
            if (stride != 0)
                dependencies.AsSpan(k * stride, stride).CopyTo(previous.Dependencies.AsSpan(affected[k] * stride));
        }
        return previous;
    }

    public void Run()
    {
        // The runtime merge keeps prior layers in place and appends new ones.
        // Follow that order for PRT5 too, without changing any shader mask bits.
        var targets = Enumerable.Range(0, job.Levels.Length)
            .Where(i => job.Selection == 0 || job.Selection == 1 << i)
            .OrderBy(i =>
            {
                int slot = prior.FindIndex(p => p.Name == job.Levels[i].Name);
                return slot < 0 ? int.MaxValue : slot;
            }).ToArray();
        layers = targets.Length;
        var updates = new Dictionary<string, string>(StringComparer.Ordinal);
        var manual = File.Exists(ProbeLayout.Input) ? ProbeLayout.Read(ProbeLayout.Input, grid) : null;
        if (manual != null && targets.Any(i => !manual.ContainsKey(job.Levels[i].Name)))
            throw new InvalidDataException("原版探针缺少要烘焙的层级。请检查层级选择，或改用自动布点。");
        using var editor = new EditablePrt(grid, prior, manual);
        // A cache hit authenticates the runtime layer only. A user can have
        // saved an older working copy with the same positions in the meantime.
        bool refreshEdit = File.Exists("external-probes") || manual == null && !File.Exists(EditablePrt.Prior);
        bool editFailed = false;
        void WriteEditable(string name, NativePrt layer)
        {
            if (editFailed) return;
            try { editor.Add(name, layer); }
            catch (Exception e) when (e is IOException or InvalidDataException)
            {
                editor.Discard(e);
                editFailed = true;
            }
        }
        int traced = 0, total = 0, fallback = 0;
        foreach (int index in targets)
        {
            var level = job.Levels[index];
            var layout = manual?[level.Name];
            var key = fingerprint.Layers[index];
            if (layout != null)
            {
                // Invalidate the automatic placement cache and also detect changes
                // to visibility or a cell index even when XYZ stayed the same.
                using var digest = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
                digest.AppendData(key);
                digest.AppendData(MemoryMarshal.AsBytes(layout.Cells.AsSpan()));
                digest.AppendData(layout.Points);
                digest.AppendData(layout.Visible);
                key = digest.GetHashAndReset();
                Console.WriteLine($"Using {layout.Cells.Length} native probes in level {index + 1}.");
            }
            title = layers > 1 ? $"层级 {done + 1}/{layers}" : "当前层级";
            int[] dirty = [];
            int paths = job.Mode == "Quality" ? 512 : 128;
            BakeData? old = null;
            if (job.Mode == "Incremental")
            {
                old = BakeCache.TryRead(job, index, prior.SingleOrDefault(p => p.Name == level.Name),
                    key, lamps, out dirty, out paths);
                if (old == null)
                {
                    fallback++;
                    Console.WriteLine($"Level {index + 1}: cache invalid or unavailable, full recalculation.");
                    Program.Progress(2, title + " 缓存不适用，完整计算", true);
                }
                else if (dirty.Length == 0)
                {
                    if (refreshEdit && !editFailed)
                        WriteEditable(level.Name, new NativePrt(grid, old.Points, old.Transfer, layout));
                    total += old.Count;
                    done++;
                    continue;
                }
            }
            var data = Trace(index, paths, old, dirty, layout);
            total += data.Count;
            traced += old == null ? data.Count : dirty.Length;
            var prt = new NativePrt(grid, data.Points, data.Transfer, layout);
            string body = $"layer-{index}.bin";
            prt.Encode(body, (n, m) => Report(.84 + .09 * n / m, "编码 PRT 光照"));
            prt.Verify(body, (n, m) => Report(.93 + .06 * n / m, "回读校验"));
            WriteEditable(level.Name, prt);
            BakeCache.Save(index, data, key, lamps, body);
            updates.Add(level.Name, body);
            done++;
        }
        Program.Progress(98, "验证层级与文件完整性", true);
        string hash;
        if (updates.Count == 0)
        {
            File.Copy("prt_data.bin", "result.bin");
            hash = PrtFile.Hash("result.bin");
        }
        else hash = PrtFile.Merge(prior, updates);
        foreach (string temp in updates.Values) File.Delete(temp);
        if (!editFailed)
        {
            if (updates.Count == 0 && !refreshEdit)
            {
                editor.Dispose();
                File.Delete(EditablePrt.FileName);
            }
            else
            {
                try { editor.Complete("result.bin"); }
                catch (Exception e) when (e is IOException or InvalidDataException)
                {
                    editor.Discard(e);
                }
            }
        }
        Console.WriteLine($"Summary: {layers} layers, {traced}/{total} probes traced, full fallback {fallback}, elapsed {wall.Elapsed.TotalSeconds:F3}s. SHA256 {hash}");
        File.WriteAllText("result.txt", $"{hash}\t{traced}\t{total}\t{layers}\t{fallback}\t{missingMaps}");
        Program.Progress(99, "烘焙完成，准备写回", true);
    }
}
