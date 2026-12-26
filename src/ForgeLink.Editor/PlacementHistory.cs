using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;

namespace ForgeLink.Editor
{
    // A local, append-only record independent of temporary-map cleanup and the
    // five-minute backup. Never replay automatically: a later delete may be intentional.
    internal sealed class PlacementHistory : IDisposable
    {
        private readonly HashSet<string> added = new HashSet<string>(StringComparer.Ordinal);
        private readonly string scene;
        private StreamWriter output;
        private bool failed;
        internal PlacementHistory(string sceneName) { scene = sceneName; }
        internal void Write(string action, string id, string prefab, float[] frame)
        {
            if (failed) return;
            if (action == "delete" || action == "update")
            {
                if (!added.Contains(id)) return;
                if (action == "delete") added.Remove(id);
            }
            else added.Add(id);
            try
            {
                if (output == null)
                {
                    string folder = Path.Combine(Config.DirectoryName, "ObjectRecovery");
                    Directory.CreateDirectory(folder);
                    if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) throw new IOException();
                    string path = Path.Combine(folder, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" +
                        Guid.NewGuid().ToString("N") + ".jsonl");
                    output = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read),
                        new UTF8Encoding(false)) { AutoFlush = true };
                }
                output.WriteLine(JsonConvert.SerializeObject(new { utc = DateTime.UtcNow, scene, action, id, prefab, frame }));
            }
            catch (Exception ex)
            {
                failed = true;
                Log.Write("无法写入本机新增物件记录，请手动保留地图副本。" + ex.GetType().Name);
            }
        }
        public void Dispose()
        {
            try { output?.Dispose(); }
            catch (Exception ex) { Log.FileOnly("物件记录关闭失败：" + ex.GetType().Name); }
        }
    }
}
