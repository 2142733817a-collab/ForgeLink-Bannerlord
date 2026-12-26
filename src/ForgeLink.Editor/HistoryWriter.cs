using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Newtonsoft.Json;

namespace ForgeLink.Editor
{
    // File-only component: callers must ensure that the editor has finished saving.
    internal static class HistoryWriter
    {
        internal sealed class SourceFile
        {
            public string Relative;
            public string Source;
            public long Length;
            public long ModifiedTicks;
            public string Sha256;
        }
        internal sealed class Manifest
        {
            public int Version = 1;
            public string Scene;
            public string Module;
            public string CapturedUtc;
            public long Sequence;
            public string Source;
            public string SharedStateSha256;
            public List<SourceFile> Files;
        }
        private sealed class HistoryIdentity
        {
            public int Version;
            public string Module;
            public string Scene;
        }
        private sealed class HistorySlot
        {
            public string Path;
            public bool Exists;
            public long Sequence;
        }
        private const int SlotCount = 10;
        private const string ContainerMarker = ".forgelink-history-container.json";

        public static string Capture(string scene, string module, string moduleDir, string sharedStateJson)
        {
            if (string.IsNullOrWhiteSpace(scene) || scene == "." || scene == ".." ||
                scene.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || scene.IndexOfAny(new[] { '/', '\\' }) >= 0)
                throw new IOException("Invalid scene name; history was not created.");
            if (string.IsNullOrWhiteSpace(module) || string.IsNullOrWhiteSpace(moduleDir))
                throw new IOException("Invalid module; history was not created.");
            string parent = Path.GetFullPath(Path.Combine(moduleDir, "SceneObj"));
            RequireRealDirectory(parent);
            // A named mutex coordinates separate editor processes without leaving a lock
            // file among the user's maps. An abandoned mutex means the prior process died.
            string mutexName;
            using (var sha = SHA256.Create())
                mutexName = "ForgeLinkHistory_" + BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(parent.ToUpperInvariant() + "|" + scene.ToUpperInvariant()))).Replace("-", "");
            using (var mutex = new Mutex(false, mutexName))
            {
                bool acquired = false;
                try
                {
                    try { acquired = mutex.WaitOne(0); }
                    catch (AbandonedMutexException) { acquired = true; }
                    if (!acquired) throw new IOException("A history capture for this scene is already running.");
                    return CaptureLocked(scene, module, moduleDir, sharedStateJson, parent);
                }
                finally { if (acquired) mutex.ReleaseMutex(); }
            }
        }

        private static string CaptureLocked(string scene, string module, string moduleDir, string sharedStateJson, string parent)
        {
            var sources = Inventory(scene, moduleDir);
            if (!sources.Any(f => f.Relative.Equals("SceneObj/scene.xscene", StringComparison.OrdinalIgnoreCase)))
                throw new IOException("scene.xscene is missing; history was not created");
            string container = EnsureContainer(parent, scene, module);
            var slots = ReadSlots(container, scene, module);
            var usedSequences = new HashSet<long>();
            foreach (var slot in slots.Where(s => s.Exists))
                if (!usedSequences.Add(slot.Sequence))
                    throw new IOException("Duplicate history sequence numbers; no backup was replaced.");
            var targetSlot = slots.FirstOrDefault(s => !s.Exists) ?? slots.OrderBy(s => s.Sequence).First();
            long maximum = slots.Where(s => s.Exists).Select(s => s.Sequence).DefaultIfEmpty(0).Max();
            if (maximum == long.MaxValue) throw new IOException("History sequence exhausted; no backup was replaced.");
            if (targetSlot.Exists)
                VerifySnapshot(container, targetSlot.Path, scene, module, true);

            string label = Guid.NewGuid().ToString("N");
            string staging = Child(container, ".forgelink_" + scene + "_partial_" + label);
            if (Directory.Exists(staging) || File.Exists(staging)) throw new IOException("History staging path already exists.");
            Directory.CreateDirectory(staging);
            File.WriteAllText(Path.Combine(staging, ".forgelink-history.json"),
                JsonConvert.SerializeObject(new HistoryIdentity { Version = 2, Module = module, Scene = scene }));
            foreach (var file in sources)
            {
                var target = Path.Combine(staging, file.Relative.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.Copy(file.Source, target, false);
                file.Sha256 = Hash(target);
                if (Hash(file.Source) != file.Sha256) throw new IOException("A source file changed during history capture: " + file.Relative);
            }
            var after = Inventory(scene, moduleDir);
            if (!SameInventory(sources, after)) throw new IOException("Scene files changed during history capture");
            // Hash again after every copy so a later write to an earlier file cannot go unnoticed.
            foreach (var file in sources)
                if (Hash(file.Source) != file.Sha256) throw new IOException("Scene files changed during history verification: " + file.Relative);
            var sharedPath = Path.Combine(staging, "shared_state.json");
            File.WriteAllText(sharedPath, sharedStateJson);
            var manifest = new Manifest { Scene = scene, Module = module, CapturedUtc = DateTime.UtcNow.ToString("O"),
                Sequence = maximum + 1,
                Source = "previously saved scene files; shared_state is separately captured in memory",
                SharedStateSha256 = Hash(sharedPath), Files = sources };
            // Paths in the manifest are relative so history can be copied to another machine.
            foreach (var file in sources) file.Source = null;
            File.WriteAllText(Path.Combine(staging, "manifest.json"), JsonConvert.SerializeObject(manifest, Formatting.Indented));
            VerifySnapshot(container, staging, scene, module, true);

            string previous = null;
            if (targetSlot.Exists)
            {
                previous = Child(container, scene + "_ForgeLink_待清理_" + label);
                if (Directory.Exists(previous) || File.Exists(previous)) throw new IOException("History preservation path already exists.");
                // The old slot remains recoverable until the new snapshot is in place.
                Directory.Move(targetSlot.Path, previous);
            }
            try { Directory.Move(staging, targetSlot.Path); }
            catch
            {
                if (previous != null && !Directory.Exists(targetSlot.Path) && !File.Exists(targetSlot.Path))
                {
                    try { Directory.Move(previous, targetSlot.Path); }
                    catch { /* Both prior files and staging remain available for manual recovery. */ }
                }
                throw;
            }
            if (previous != null)
            {
                try { DeleteVerifiedSnapshot(container, previous, scene, module); }
                catch (Exception ex)
                {
                    throw new IOException("New backup saved at " + targetSlot.Path + "; previous backup retained at " + previous + ": " + ex.Message, ex);
                }
            }
            return targetSlot.Path;
        }

        private static string EnsureContainer(string parent, string scene, string module)
        {
            string container = Child(parent, scene + "_1");
            if (File.Exists(container)) throw new IOException("The history container path is already a file: " + container);
            if (Directory.Exists(container))
            {
                RequireRealDirectory(container);
                if (File.Exists(Path.Combine(container, "scene.xscene")))
                    throw new IOException("The history container path is an existing map: " + container);
                string marker = Path.Combine(container, ContainerMarker);
                if (File.Exists(marker))
                {
                    var identity = ReadIdentityFile(marker);
                    if (identity.Version != 3 || identity.Scene != scene || identity.Module != module)
                        throw new IOException("The history container belongs to another scene: " + container);
                }
                else
                {
                    // Earlier ForgeLink versions placed one snapshot or an old
                    // history folder at map_1. Keep all of it exactly in place.
                    var identity = ReadIdentity(container);
                    if ((identity.Version != 1 && identity.Version != 2) || identity.Scene != scene || identity.Module != module)
                        throw new IOException("The existing folder is not this scene's history: " + container);
                    if (identity.Version == 2)
                    {
                        var manifest = ReadManifest(container);
                        if (manifest.Version != 1 || manifest.Scene != scene || manifest.Module != module || manifest.Sequence < 1)
                            throw new IOException("The existing history manifest is invalid: " + container);
                    }
                }
                return container;
            }
            string staging = Child(parent, ".forgelink_history_container_" + Guid.NewGuid().ToString("N"));
            if (Directory.Exists(staging) || File.Exists(staging)) throw new IOException("History container staging path already exists.");
            Directory.CreateDirectory(staging);
            File.WriteAllText(Path.Combine(staging, ContainerMarker),
                JsonConvert.SerializeObject(new HistoryIdentity { Version = 3, Module = module, Scene = scene }));
            Directory.Move(staging, container);
            return container;
        }

        private static List<HistorySlot> ReadSlots(string container, string scene, string module)
        {
            var result = new List<HistorySlot>();
            for (int index = 1; index <= SlotCount; index++)
            {
                string path = Child(container, index.ToString(System.Globalization.CultureInfo.InvariantCulture));
                var slot = new HistorySlot { Path = path, Exists = Directory.Exists(path) };
                if (!slot.Exists && File.Exists(path)) throw new IOException("A numbered history path is already a file: " + path);
                if (slot.Exists)
                {
                    RequireRealDirectory(path);
                    if (File.Exists(Path.Combine(path, "scene.xscene")))
                        throw new IOException("A numbered history path is an existing map: " + path);
                    var identity = ReadIdentity(path);
                    if (identity.Module != module || identity.Scene != scene || identity.Version != 2)
                        throw new IOException("A numbered history path does not belong to this scene: " + path);
                    var manifest = ReadManifest(path);
                    if (manifest.Version != 1 || manifest.Scene != scene || manifest.Module != module || manifest.Sequence < 1)
                        throw new IOException("Invalid numbered history manifest: " + path);
                    slot.Sequence = manifest.Sequence;
                }
                result.Add(slot);
            }
            return result;
        }

        private static HistoryIdentity ReadIdentity(string directory)
        {
            return ReadIdentityFile(Path.Combine(directory, ".forgelink-history.json"));
        }

        private static HistoryIdentity ReadIdentityFile(string path)
        {
            RequireRealFile(path);
            try { return JsonConvert.DeserializeObject<HistoryIdentity>(File.ReadAllText(path)) ?? throw new IOException("Empty history marker: " + path); }
            catch (JsonException ex) { throw new IOException("Invalid history marker: " + path, ex); }
        }

        private static Manifest ReadManifest(string directory)
        {
            string path = Path.Combine(directory, "manifest.json");
            RequireRealFile(path);
            try { return JsonConvert.DeserializeObject<Manifest>(File.ReadAllText(path)) ?? throw new IOException("Empty history manifest: " + directory); }
            catch (JsonException ex) { throw new IOException("Invalid history manifest: " + directory, ex); }
        }

        private static string Child(string parent, string name)
        {
            string full = Path.GetFullPath(Path.Combine(parent, name));
            if (!string.Equals(Path.GetDirectoryName(full), parent, StringComparison.OrdinalIgnoreCase))
                throw new IOException("History path is outside the scene directory.");
            return full;
        }

        private static void RequireRealDirectory(string path)
        {
            if (!Directory.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("History directory is missing or is a link: " + path);
        }

        private static void RequireRealFile(string path)
        {
            if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("History file is missing or is a link: " + path);
        }

        private static void VerifySnapshot(string parent, string directory, string scene, string module, bool verifyHashes)
        {
            if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(directory)), parent, StringComparison.OrdinalIgnoreCase))
                throw new IOException("History snapshot is outside the scene directory.");
            RequireRealDirectory(parent);
            RequireRealDirectory(directory);
            var identity = ReadIdentity(directory);
            var manifest = ReadManifest(directory);
            if (identity.Version != 2 || identity.Scene != scene || identity.Module != module || manifest.Version != 1 ||
                manifest.Scene != scene || manifest.Module != module || manifest.Sequence < 1 || manifest.Files == null)
                throw new IOException("History ownership or manifest is invalid: " + directory);

            var expected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { ".forgelink-history.json", null }, { "manifest.json", null }, { "shared_state.json", manifest.SharedStateSha256 }
            };
            var expectedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in manifest.Files)
            {
                string relative = file.Relative;
                if (string.IsNullOrWhiteSpace(relative) || relative.Contains("\\") || Path.IsPathRooted(relative) ||
                    !(relative.StartsWith("SceneObj/", StringComparison.Ordinal) || relative.StartsWith("SceneEditData/", StringComparison.Ordinal)) ||
                    relative.Split('/').Any(part => part.Length == 0 || part == "." || part == "..") ||
                    string.IsNullOrWhiteSpace(file.Sha256) || expected.ContainsKey(relative))
                    throw new IOException("Invalid history file manifest: " + directory);
                expected.Add(relative, file.Sha256);
                int slash = relative.LastIndexOf('/');
                while (slash > 0)
                {
                    expectedDirs.Add(relative.Substring(0, slash));
                    slash = relative.LastIndexOf('/', slash - 1);
                }
            }
            if (!expected.ContainsKey("SceneObj/scene.xscene") || string.IsNullOrWhiteSpace(manifest.SharedStateSha256))
                throw new IOException("History snapshot is missing required data: " + directory);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            VerifyTree(directory, directory, expected, expectedDirs, seen, verifyHashes);
            if (seen.Count != expected.Count) throw new IOException("History snapshot is incomplete: " + directory);
        }

        private static void VerifyTree(string root, string directory, Dictionary<string, string> expected,
            HashSet<string> expectedDirs, HashSet<string> seen, bool verifyHashes)
        {
            RequireRealDirectory(directory);
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                string relative = entry.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Replace('\\', '/');
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Links in history snapshots are not supported: " + entry);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (!expectedDirs.Contains(relative)) throw new IOException("Unexpected directory in history snapshot: " + entry);
                    VerifyTree(root, entry, expected, expectedDirs, seen, verifyHashes);
                }
                else
                {
                    if (!expected.TryGetValue(relative, out string hash) || !seen.Add(relative))
                        throw new IOException("Unexpected file in history snapshot: " + entry);
                    if (verifyHashes && hash != null && !string.Equals(Hash(entry), hash, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("History checksum mismatch: " + entry);
                }
            }
        }

        private static void DeleteVerifiedSnapshot(string parent, string directory, string scene, string module)
        {
            if (!Path.GetFileName(directory).StartsWith(scene + "_ForgeLink_待清理_", StringComparison.Ordinal))
                throw new IOException("Refusing to delete an unrecognized history directory.");
            VerifySnapshot(parent, directory, scene, module, true);
            DeleteTreeWithoutLinks(directory);
        }

        private static void DeleteTreeWithoutLinks(string directory)
        {
            RequireRealDirectory(directory);
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Link appeared while replacing history: " + entry);
                if ((attributes & FileAttributes.Directory) != 0) DeleteTreeWithoutLinks(entry);
                else File.Delete(entry);
            }
            Directory.Delete(directory, false);
        }

        public static List<SourceFile> Inventory(string scene, string moduleDir)
        {
            var files = new List<SourceFile>();
            foreach (var part in new[] { "SceneObj", "SceneEditData" })
            {
                var root = Path.Combine(moduleDir, part, scene);
                if (!Directory.Exists(root)) continue;
                AddDirectory(files, root, root, part);
            }
            return files.OrderBy(f => f.Relative, StringComparer.Ordinal).ToList();
        }
        private static void AddDirectory(List<SourceFile> result, string root, string directory, string part)
        {
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) throw new IOException("Links in scene folders are not supported");
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                var info = new FileInfo(file);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Links in scene folders are not supported");
                var relative = file.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Replace('\\', '/');
                result.Add(new SourceFile { Relative = part + "/" + relative, Source = file, Length = info.Length, ModifiedTicks = info.LastWriteTimeUtc.Ticks });
            }
            foreach (var subdir in Directory.EnumerateDirectories(directory)) AddDirectory(result, root, subdir, part);
        }
        public static bool SameInventory(List<SourceFile> a, List<SourceFile> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (a[i].Relative != b[i].Relative || a[i].Length != b[i].Length || a[i].ModifiedTicks != b[i].ModifiedTicks) return false;
            return true;
        }
        private static string Hash(string path)
        {
            using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(input)).Replace("-", "").ToLowerInvariant();
        }
    }
}
