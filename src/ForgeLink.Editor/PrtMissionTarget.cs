using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ForgeLink.Editor
{
    // With duplicate temp_mission_scene names the engine can retain a stale
    // global index even while starting a mission from the file it just saved.
    // Track changes since this map was opened, never compare clocks between mods.
    internal sealed class PrtMissionTarget
    {
        private readonly Dictionary<string, string> before = new Dictionary<string, string>(PrtScenePath.Same);

        private static string Stamp(PrtScenePath path)
        {
            if (path == null) return "";
            var f = new FileInfo(path.Xml);
            return f.CreationTimeUtc.Ticks + "/" + f.LastWriteTimeUtc.Ticks + "/" + f.Length;
        }

        internal PrtMissionTarget(PrtScenePath source)
        {
            foreach (string module in PrtModules.PreviewRoots(source.Module))
            {
                try { before[module] = Stamp(PrtScenePath.FromModule(PrtScenePath.Preview, module)); }
                catch (Exception e) { Log.FileOnly("跳过无法核对的任务目录 " + module + " " + e.Message); }
            }
        }

        internal PrtScenePath Select(PrtScenePath source, Guid token, bool report = true)
        {
            var changed = new List<PrtScenePath>();
            var existing = new List<PrtScenePath>();
            foreach (string module in PrtModules.PreviewRoots(source.Module))
            {
                if (!before.TryGetValue(module, out string previous)) continue;
                var path = PrtScenePath.FromModule(PrtScenePath.Preview, module);
                if (path == null) continue;
                existing.Add(path);
                if (previous != Stamp(path)) changed.Add(path);
            }
            var indexed = PrtScenePath.Indexed(PrtScenePath.Preview);
            if (changed.Count == 1)
            {
                var saved = changed[0];
                if (saved.Token() != token) return null;
                if (report && (indexed == null || !saved.Is(indexed.Module, indexed.Name)))
                    Log.FileOnly("任务索引与实际保存位置不同，采用本次保存并核对过的场景 " + saved.Module);
                return saved;
            }
            // If nothing was rewritten, only a unique scene matching both
            // the original token and the index is sufficient. Don't guess.
            if (changed.Count != 0 || indexed == null ||
                !existing.Any(p => p.Is(indexed.Module, indexed.Name)) || indexed.Token() != token)
                return null;
            return existing.Any(p => !p.Is(indexed.Module, indexed.Name) && p.Token() == token) ? null : indexed;
        }
    }
}
