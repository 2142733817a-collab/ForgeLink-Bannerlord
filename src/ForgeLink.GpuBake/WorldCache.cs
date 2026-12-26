using ForgeLink.Prt;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

// Keep the read-only mesh/texture data and terrain instances separate from the
// editable draw list. Rebuild every transform, layer mask and lamp on a warm run.
// Cached light transport has its own per-level keys and is never assumed current.
internal sealed partial class World
{
    const int CacheLimit = 512 * 1024 * 1024;
    const int DrawSize = 72;
    readonly record struct Template(int Index, bool Neutral);
    readonly Dictionary<string, Template> templates = new(StringComparer.Ordinal);
    readonly int primaryCount, fixedNeutral;

    static string TemplateKey(Surface d) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Assets.Key(d) + "\0" + d.Diffuse)));

    void WriteTemplates(byte[] key, string digest)
    {
        using var table = new MemoryStream();
        using var writer = new BinaryWriter(table);
        writer.Write(primaryCount);
        writer.Write(fixedNeutral);
        foreach (var item in templates)
        {
            writer.Write(Convert.FromHexString(item.Key));
            writer.Write(item.Value.Index);
            writer.Write(item.Value.Neutral);
        }
        writer.Flush();
        string payload = Convert.ToHexString(key) + "\n" + digest + "\n" + Convert.ToBase64String(table.ToArray());
        string signature = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
        File.WriteAllText("world.txt", signature + "\n" + payload);
    }

    static byte[]? Rebuild(BakeRequest job, byte[] key, byte[] lamps, out int neutral)
    {
        neutral = 0;
        string metadata = Path.Combine(job.CacheBase, "world.txt"), path = Path.Combine(job.CacheBase, "world.bin");
        var info = new FileInfo(path);
        if (!File.Exists(metadata) || new FileInfo(metadata).Length > 52 * 1024 * 1024 ||
            !info.Exists || info.Length is < 28 or > CacheLimit) return null;
        var text = File.ReadAllText(metadata);
        var fields = text.Split('\n');
        if (fields.Length != 4 || fields[0].Length != 64 || fields[1] != Convert.ToHexString(key) ||
            fields[0] != Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text[65..])))) return null;

        using var table = new MemoryStream(Convert.FromBase64String(fields[3]), false);
        using var reader = new BinaryReader(table);
        int primary = reader.ReadInt32();
        int fallback = reader.ReadInt32();
        if ((table.Length - 8) % 37 != 0 || primary is < 0 or > 1000000 || fallback is < 0 or > 1000000)
            return null;
        var bindings = new Dictionary<string, Template>(StringComparer.Ordinal);
        while (table.Position < table.Length)
        {
            string name = Convert.ToHexString(reader.ReadBytes(32));
            int i = reader.ReadInt32();
            if (i < -1 || i >= primary || !bindings.TryAdd(name, new Template(i, reader.ReadBoolean()))) return null;
        }

        // Unknown mesh/material pairs trigger a fresh read of the asset packages.
        var instances = new List<(Surface Object, int Draw)>();
        foreach (var d in job.Draws)
        {
            if (!Usable(d.Mask, d.Cutout, d.Frame)) continue;
            if (!bindings.TryGetValue(TemplateKey(d), out var original)) return null;
            if (original.Index < 0) continue;
            if (original.Neutral) fallback++;
            instances.Add((d, original.Index));
        }
        byte[] raw = File.ReadAllBytes(path);
        if (raw.Length != info.Length || !raw.AsSpan().StartsWith("FLD1"u8) ||
            Convert.ToHexString(SHA256.HashData(raw)) != fields[2]) return null;
        int meshes = BitConverter.ToInt32(raw, 4), count = BitConverter.ToInt32(raw, 8);
        int oldLamps = BitConverter.ToInt32(raw, 24);
        if (meshes is < 1 or > 100000 || count < primary || count > 1000000 || oldLamps is < 0 or > 4096) return null;
        int start = 28 + meshes * 16, end = raw.Length - oldLamps * 48;
        int newCount = count - primary + instances.Count;
        int length = end + DrawSize * (instances.Count - primary) + lamps.Length;
        if (start + count * DrawSize > end || newCount is < 1 or > 1000000 || length > CacheLimit) return null;
        // Preserve the order of the live draw list even after insertion/deletion.
        byte[] rows = new byte[instances.Count * DrawSize];
        for (int i = 0; i < instances.Count; i++)
        {
            var (d, record) = instances[i];
            var row = rows.AsSpan(i * DrawSize, DrawSize);
            raw.AsSpan(start + record * DrawSize, 24).CopyTo(row);
            BitConverter.TryWriteBytes(row[4..], d.Mask);
            BitConverter.TryWriteBytes(row[20..], d.Cutout);
            MemoryMarshal.AsBytes(d.Frame.AsSpan()).CopyTo(row[24..]);
        }
        byte[] data = raw;
        if (instances.Count != primary || length != raw.Length)
        {
            data = new byte[length];
            raw.AsSpan(0, start).CopyTo(data);
            int from = start + primary * DrawSize;
            raw.AsSpan(from, end - from).CopyTo(data.AsSpan(start + rows.Length));
        }
        rows.CopyTo(data, start);
        BitConverter.TryWriteBytes(data.AsSpan(8), newCount);
        BitConverter.TryWriteBytes(data.AsSpan(24), lamps.Length / 48);
        lamps.CopyTo(data, data.Length - lamps.Length);
        neutral = fallback;
        Console.WriteLine($"Reused {meshes} meshes. {primary} -> {instances.Count} static objects, {newCount} total instances.");
        return data;
    }

    public static bool TryUpload(Tracer tracer, BakeRequest job, byte[] key, byte[] lamps, out int neutral)
    {
        neutral = 0;
        if (string.IsNullOrEmpty(job.CacheBase)) return false;
        byte[]? data;
        try { data = Rebuild(job, key, lamps, out neutral); }
        catch (Exception e) when (e is IOException or FormatException or UnauthorizedAccessException)
        {
            Console.WriteLine("World cache unavailable: " + e.Message);
            return false;
        }
        if (data == null) return false;
        Program.Progress(16, "复用模型和贴图，更新物件位置与灯光", true);
        using var source = new MemoryStream(data, false);
        tracer.Load(source);
        return true;
    }
}
