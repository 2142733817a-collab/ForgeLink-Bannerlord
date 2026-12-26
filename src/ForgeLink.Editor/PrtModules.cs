using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TaleWorlds.Engine;
using TaleWorlds.ModuleManager;
using Path = System.IO.Path;

namespace ForgeLink.Editor
{
    // The module ID, display name and physical folder can all be different.
    // Use the same ordered set of active modules for TPACs and flora. In
    // particular, a Steam Workshop ID is not the folder name on disk.
    internal static class PrtModules
    {
        private static KeyValuePair<string, string>[] Active()
        {
            var roots = new List<KeyValuePair<string, string>>();
            try
            {
                foreach (var module in ModuleHelper.GetActiveModules())
                {
                    if (string.IsNullOrWhiteSpace(module.FolderPath)) continue;
                    var root = PrtScenePath.Full(module.FolderPath, PrtScenePath.Bin);
                    if (Directory.Exists(root)) roots.Add(new KeyValuePair<string, string>(module.Id, root));
                }
            }
            catch (Exception e) { Log.FileOnly("无法完整读取编辑器的模组目录 " + e.Message); }
            return roots.ToArray();
        }

        internal static bool Registered(string root) =>
            Active().Any(m => PrtScenePath.Same.Equals(m.Value, root));

        internal static string ById(string id) =>
            Active().FirstOrDefault(m => PrtScenePath.Same.Equals(m.Key, id)).Value;

        internal static string[] PreviewRoots(string source) =>
            new[] { source, Path.Combine(PrtScenePath.Modules, "Native") }
                .Concat(Active().Select(m => m.Value)).Distinct(PrtScenePath.Same).ToArray();

        internal static string[] ResourceRoots(string source)
        {
            var active = Active();
            var roots = new List<string> { Path.Combine(PrtScenePath.Modules, "Native") };
            if (active.Length > 0) roots.AddRange(active.Select(m => m.Value));
            else
            {
                // Older editor launch modes may not populate ModuleHelper.
                // This fallback is for reading resources only.
                foreach (var id in Utilities.GetCommandLineModuleNames() ?? Array.Empty<string>())
                    if (PrtScenePath.Valid(id)) roots.Add(Path.Combine(PrtScenePath.Modules, id));
            }
            roots.Add(source);
            return roots.Where(Directory.Exists).Distinct(PrtScenePath.Same).ToArray();
        }
    }
}
