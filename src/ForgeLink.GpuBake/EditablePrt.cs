using ForgeLink.Prt;
using System.Text;

// Single PRT5 envelope for every level, just like the native inspector.
// A freshly computed layer is written before its unquantized GPU data is freed.
internal sealed class EditablePrt : IDisposable
{
    internal const string FileName = "prt_edit_data.bin";
    internal const string Prior = "prior-probes.bin";
    readonly Grid grid;
    readonly HashSet<string> written = new(StringComparer.Ordinal);
    readonly BinaryWriter output;
    readonly IReadOnlyList<PrtEntry> prior;
    readonly string? original;
    Dictionary<string, ProbeLayout>? layouts;
    bool closed;
    public EditablePrt(Grid grid, IReadOnlyList<PrtEntry>? prior = null, Dictionary<string, ProbeLayout>? manual = null)
    {
        this.grid = grid;
        this.prior = prior ?? [];
        layouts = manual;
        if (prior != null) original = manual != null ? ProbeLayout.Input : File.Exists(Prior) ? Prior : null;
        output = new BinaryWriter(new FileStream(FileName, FileMode.CreateNew, FileAccess.Write, FileShare.None, 262144));
        output.Write("PRT5"u8); output.Write(0); output.Write(0);
        NativePrt.Header(output, grid);
        output.Write(32); output.Write(0);
    }

    public void Dispose() => output.Dispose();

    void Begin(string name, int active)
    {
        var bytes = Encoding.UTF8.GetBytes(name);
        ProbeLayout.Require(written.Add(name) && bytes.Length <= 256 && written.Count <= 8 &&
            active is > 0 and < 524288 &&
            output.BaseStream.Position + 8 + bytes.Length + 18L * grid.Cells + 408L * active <= ProbeLayout.MaxBytes);
        output.Write(bytes.Length);
        output.Write(bytes);
    }

    public void Add(string name, NativePrt layer)
    {
        // Targets arrive in PRT4 directory order. Emit the unmodified prefix
        // before this layer, rather than moving the selected layer to the front.
        // This also keeps a partial bake streaming, even for very large grids.
        Preserve(prior.TakeWhile(e => e.Name != name), "prt_data.bin");
        Begin(name, layer.Count);
        layer.WriteEditableLayer(output);
    }

    void CopyLayer(Stream input, string name, ProbeLayout entry)
    {
        ProbeLayout.Require(written.Add(name) && output.BaseStream.Position + entry.Length <= ProbeLayout.MaxBytes);
        input.Position = entry.Offset;
        byte[] buffer = new byte[131072];
        for (long n = entry.Length; n > 0;)
        {
            int part = (int)Math.Min(buffer.Length, n);
            input.ReadExactly(buffer, 0, part);
            output.Write(buffer, 0, part);
            n -= part;
        }
    }

    void Preserve(IEnumerable<PrtEntry> entries, string runtime)
    {
        var remaining = entries.Where(e => !written.Contains(e.Name)).ToList();
        if (remaining.Count == 0) return;
        if (original != null) layouts ??= ProbeLayout.Read(original, grid, false);
        using var input = original == null ? null : File.OpenRead(original);
        using var file = File.OpenRead(runtime);
        foreach (var e in remaining)
        {
            if (input != null && layouts!.TryGetValue(e.Name, out var record))
            {
                CopyLayer(input, e.Name, record);
                continue;
            }
            var layer = RuntimeProbes.Read(file, e, grid);
            Begin(e.Name, layer.Count);
            layer.Write(output);
        }
    }

    public void Complete(string runtime)
    {
        using var file = File.OpenRead(runtime);
        var entries = PrtEntry.ReadDirectory(file);
        Preserve(entries, runtime);
        ProbeLayout.Require(written.SetEquals(entries.Select(e => e.Name)) && written.Count is >= 1 and <= 8);
        int size = checked((int)output.BaseStream.Position - 12);
        output.BaseStream.Position = 4; output.Write(size);
        output.BaseStream.Position = 68; output.Write(written.Count);
        output.Dispose();
        closed = true;
        var verified = ProbeLayout.Read(FileName, grid, false);
        ProbeLayout.Require(verified.OrderBy(kv => kv.Value.Offset).Select(kv => kv.Key)
            .SequenceEqual(entries.Select(e => e.Name), StringComparer.Ordinal));
        File.WriteAllText("probes.sha256", PrtFile.Hash(FileName));
        Console.WriteLine($"PRT5: {written.Count} levels, {size + 12} bytes, verified.");
    }

    public void Discard(Exception error)
    {
        if (!closed) Dispose();
        if (File.Exists(FileName)) File.Delete(FileName);
        Console.WriteLine("PRT5: " + error.Message);
        File.WriteAllText("probes.error", error.Message);
    }

    public static void FromExisting()
    {
        Program.Progress(1, "检查地图的 PRT 文件", true);
        using var input = File.OpenRead("prt_data.bin");
        var layers = PrtEntry.ReadDirectory(input);
        ProbeLayout.Require(layers.Count is >= 1 and <= 8);
        input.Position = layers[0].Offset;
        using var r = new BinaryReader(input);
        Grid grid = ProbeLayout.ReadGrid(r, false);
        using var edit = new EditablePrt(grid);
        edit.Complete("prt_data.bin");
        Program.Progress(99, "原版探针文件已回读校验", true);
    }
}
