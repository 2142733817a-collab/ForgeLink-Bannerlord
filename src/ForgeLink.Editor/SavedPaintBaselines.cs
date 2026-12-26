using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ForgeLink.Protocol;

namespace ForgeLink.Editor
{
    // Experimental, host-side read-only cache. Parsing and hashing never run
    // on the editor thread. Its source session integration is not released yet.
    internal sealed class SavedPaintBaselines : IDisposable
    {
        private const int Limit = 3;
        private readonly object gate = new object();
        private readonly string sceneFile, terrainFile;
        private readonly List<TerrainPaintSnapshot> snapshots = new List<TerrainPaintSnapshot>();
        private Task worker;
        private int generation;
        private bool disposed;
        private string error;
        private Stamp cachedScene, cachedTerrain;
        private string cachedSchema;
        private sealed class Stamp { public long Length, WriteTime; }
        public SavedPaintBaselines(string sceneFile, string terrainFile)
        {
            this.sceneFile = Path.GetFullPath(sceneFile ?? throw new ArgumentNullException(nameof(sceneFile)));
            this.terrainFile = Path.GetFullPath(terrainFile ?? throw new ArgumentNullException(nameof(terrainFile)));
        }
        public bool Refresh(TerrainPaintSnapshot layout)
        {
            if (layout == null) throw new ArgumentNullException(nameof(layout));
            lock (gate)
            {
                if (disposed || (worker != null && !worker.IsCompleted)) return false;
                Stamp sceneStamp, terrainStamp;
                try
                {
                    sceneStamp = GetStamp(sceneFile, 64L * 1024 * 1024);
                    terrainStamp = GetStamp(terrainFile, 512L * 1024 * 1024);
                    if (SameStamp(cachedScene, sceneStamp) && SameStamp(cachedTerrain, terrainStamp) && cachedSchema == layout.Schema)
                    { error = null; return false; }
                }
                catch (Exception ex) { error = ex.GetType().Name + ": " + ex.Message; return false; }
                int epoch = generation;
                worker = Task.Run(() => Read(layout, epoch, sceneStamp, terrainStamp));
                return true;
            }
        }
        public bool IsRefreshing { get { lock (gate) return worker != null && !worker.IsCompleted; } }
        public string LastError { get { lock (gate) return error; } }
        public TerrainPaintSnapshot Latest { get { lock (gate) return disposed || snapshots.Count == 0 ? null : snapshots[snapshots.Count - 1]; } }
        public TerrainPaintSnapshot Find(string hash)
        {
            lock (gate) return disposed ? null : snapshots.FirstOrDefault(snapshot => snapshot.Fingerprint() == hash);
        }
        private void Read(TerrainPaintSnapshot layout, int epoch, Stamp sceneBefore, Stamp terrainBefore)
        {
            try
            {
                string schema;
                using (var stream = Open(sceneFile)) schema = TerrainPaintSchema.Fingerprint(stream);
                if (schema != layout.Schema) throw new InvalidDataException("Saved terrain layer definitions do not match the active scene.");
                TerrainPaintSnapshot snapshot;
                using (var stream = Open(terrainFile)) snapshot = TerrainPaintSaved.Read(stream, layout);
                CheckStamp(sceneBefore, GetStamp(sceneFile, 64L * 1024 * 1024));
                CheckStamp(terrainBefore, GetStamp(terrainFile, 512L * 1024 * 1024));
                string hash = snapshot.Fingerprint();
                lock (gate)
                {
                    if (disposed || epoch != generation) return;
                    snapshots.RemoveAll(value => value.Fingerprint() == hash);
                    snapshots.Add(snapshot);
                    while (snapshots.Count > Limit) snapshots.RemoveAt(0);
                    cachedScene = sceneBefore; cachedTerrain = terrainBefore; cachedSchema = layout.Schema;
                    error = null;
                }
            }
            catch (Exception ex)
            {
                lock (gate) if (!disposed && epoch == generation) error = ex.GetType().Name + ": " + ex.Message;
            }
        }
        private static Stamp GetStamp(string path, long max)
        {
            var info = new FileInfo(path); info.Refresh();
            if (!info.Exists || info.Length < 1 || info.Length > max || (info.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Saved terrain file is missing or unsupported.");
            return new Stamp { Length = info.Length, WriteTime = info.LastWriteTimeUtc.Ticks };
        }
        private static void CheckStamp(Stamp first, Stamp second)
        { if (!SameStamp(first, second)) throw new IOException("Saved terrain changed while it was being read."); }
        private static bool SameStamp(Stamp first, Stamp second)
        { return first != null && second != null && first.Length == second.Length && first.WriteTime == second.WriteTime; }
        private static FileStream Open(string path) => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        public void Dispose()
        {
            lock (gate) { disposed = true; generation++; snapshots.Clear(); error = null; }
        }
    }
}
