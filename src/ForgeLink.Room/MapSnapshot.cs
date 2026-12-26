using System.Security.Cryptography;
using ForgeLink.Protocol;

namespace ForgeLink.Room;

// One byte stream in manifest order. Only capture needs the editor's write
// gate. The temporary file also disappears if the room process is terminated.
internal sealed class MapSnapshot : IDisposable
{
    public MapManifest Manifest { get; }
    public FileStream Data { get; }
    private MapSnapshot(MapManifest manifest, FileStream data) { Manifest = manifest; Data = data; }
    public void Dispose() => Data.Dispose();

    public static MapSnapshot Capture(string module, string scene, string[]? scripts, CancellationToken cancel)
    {
        var manifest = MapTransfer.BuildManifest(module, scene);
        manifest.ManagedScripts = scripts?.ToList();
        manifest.PrefabResources = PrefabResourceIndex.Discover(module, scene, scripts);
        MapTransfer.ValidateManifest(manifest);
        var data = new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536,
            FileOptions.DeleteOnClose | FileOptions.Asynchronous);
        try
        {
            var buffer = new byte[65536];
            foreach (var item in manifest.Files)
            {
                cancel.ThrowIfCancellationRequested();
                string source = MapTransfer.SourcePath(module, item, scene);
                if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Map source became a link");
                using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long remaining = item.Size;
                while (remaining > 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    int count = input.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                    if (count == 0) throw new IOException("Truncated map source");
                    hash.AppendData(buffer, 0, count);
                    data.Write(buffer, 0, count);
                    remaining -= count;
                }
                if (input.ReadByte() != -1 || !Convert.ToHexString(hash.GetHashAndReset()).Equals(item.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Map source changed during capture");
            }
            if (!MapTransfer.SameFiles(manifest, MapTransfer.BuildManifest(module, scene)))
                throw new IOException("Map source changed during capture");
            data.Flush();
            return new MapSnapshot(manifest, data);
        }
        catch { data.Dispose(); throw; }
    }
}

// Only idle snapshots are cached. A retry takes exclusive ownership until
// it finishes sending. New join attempts always use a new random ID.
internal sealed class MapSnapshotCache
{
    private readonly Dictionary<Guid, (MapSnapshot Snapshot, long Generation)> idle = new();
    private long generation;
    public MapSnapshot? Take(Guid id)
    {
        lock (idle) return idle.Remove(id, out var entry) ? entry.Snapshot : null;
    }

    public void Park(Guid id, MapSnapshot snapshot)
    {
        if (id == Guid.Empty) { snapshot.Dispose(); return; }
        lock (idle)
        {
            if (idle.Remove(id, out var old)) old.Snapshot.Dispose();
            while (idle.Count >= 5 || idle.Values.Sum(s => s.Snapshot.Manifest.TotalBytes) + snapshot.Manifest.TotalBytes > MapTransfer.MaxTotalBytes)
            {
                var victim = idle.MinBy(s => s.Value.Generation);
                idle.Remove(victim.Key);
                victim.Value.Snapshot.Dispose();
            }
            idle.Add(id, (snapshot, ++generation));
            _ = ExpireAsync(id, generation);
        }
    }

    private async Task ExpireAsync(Guid id, long parked)
    {
        await Task.Delay(TimeSpan.FromMinutes(3));
        lock (idle)
        {
            if (idle.TryGetValue(id, out var current) && current.Generation == parked)
            {
                idle.Remove(id);
                current.Snapshot.Dispose();
            }
        }
    }
}
