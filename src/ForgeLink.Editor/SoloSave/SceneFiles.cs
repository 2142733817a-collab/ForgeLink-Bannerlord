using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Xml;

namespace ForgeLink.Editor.SoloSave
{
    // Resolving a destination never creates a scene. Only the editor can write
    // the live scene. The worker receives paths, never a native Scene or QWidget.
    internal sealed class SceneFiles
    {
        private static readonly HashSet<string> Shipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Native", "SandBox", "SandBoxCore", "StoryMode", "CustomBattle", "Multiplayer", "BirthAndDeath", "NavalDLC"
        };

        internal readonly string ModuleDir, Name, ScenePath, Backup;
        private readonly string objects, edit, storage;
        private SceneFiles(string moduleDir, string scene, string data)
        {
            Name = scene;
            ModuleDir = moduleDir;
            storage = data;
            objects = Path.Combine(moduleDir, "SceneObj", scene);
            edit = Path.Combine(moduleDir, "SceneEditData", scene);
            ScenePath = Path.Combine(objects, "scene.xscene");
            Backup = Path.Combine(data, "Backups", Path.GetFileName(moduleDir), scene + ".zip");
        }

        internal static SceneFiles Resolve(string game, string data, string raw, string scene, out string reason)
        {
            reason = "新场景请先手动保存一次";
            if (!PlainName(scene) || string.Equals(scene, "__default_new_editor_scene_", StringComparison.OrdinalIgnoreCase)
                || string.Equals(scene, "temp_mission_scene", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(raw)) return null;
            reason = "当前场景不在可保存的模组目录中";
            raw = raw.Replace('/', '\\');
            if (raw.StartsWith("$BASE\\", StringComparison.OrdinalIgnoreCase))
                raw = Path.Combine(game, raw.Substring(6));
            if (!Path.IsPathRooted(raw)) return null;
            string module = Path.GetFullPath(raw).TrimEnd('\\');
            if (!string.Equals(Path.GetDirectoryName(module), Path.GetFullPath(Path.Combine(game, "Modules")), StringComparison.OrdinalIgnoreCase)
                || !PlainName(Path.GetFileName(module))) return null;
            if (Shipped.Contains(Path.GetFileName(module)))
            {
                reason = "原版场景受保护，请先另存到自己的模组";
                return null;
            }
            var files = new SceneFiles(module, scene, data);
            reason = "新场景请先手动保存一次";
            if (!File.Exists(files.ScenePath)) return null;
            if (files.IsTemporaryMap())
            {
                reason = "联机临时地图请先另存到自己的模组";
                return null;
            }
            reason = "";
            return files;
        }

        private bool IsTemporaryMap() => File.Exists(Path.Combine(objects, ".forgelink-temporary"))
            || File.Exists(Path.Combine(edit, ".forgelink-temporary"));

        private static bool PlainName(string text) =>
            !string.IsNullOrWhiteSpace(text) && text.Trim() == text && !text.EndsWith(".", StringComparison.Ordinal)
            && text.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

        internal long Stamp()
        {
            var info = new FileInfo(ScenePath);
            return info.Exists && info.Length != 0 ? info.LastWriteTimeUtc.Ticks : 0;
        }

        private static void RequireRegular(string path)
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("场景或备份目录含链接，已跳过");
            if ((attributes & (FileAttributes.ReadOnly | FileAttributes.Directory)) == FileAttributes.ReadOnly)
                throw new IOException("场景包含只读文件，已跳过");
        }

        internal void CheckDestination()
        {
            RequireRegular(ModuleDir);
            RequireRegular(Path.GetDirectoryName(objects));
            RequireRegular(objects);
            RequireRegular(ScenePath);
            if (IsTemporaryMap()) throw new IOException("联机临时地图由 ForgeTools 管理");
            if (Directory.Exists(Path.GetDirectoryName(edit))) RequireRegular(Path.GetDirectoryName(edit));
            if (Directory.Exists(edit)) RequireRegular(edit);
            if (Stamp() == 0) throw new IOException("场景文件为空或已移除");
        }

        private bool CheckScene(CancellationToken token)
        {
            CheckDestination();
            bool terrain = File.Exists(Path.Combine(objects, "terrain.bin"));
            using (var stream = SharedRead(ScenePath))
            using (var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
            {
                if (reader.MoveToContent() != XmlNodeType.Element || reader.Name != "scene" ||
                    !string.Equals(reader.GetAttribute("name"), Name, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("场景名称或文件不匹配，请先手动保存");
                while (reader.Read())
                {
                    token.ThrowIfCancellationRequested();
                    if (reader.Depth == 1 && reader.NodeType == XmlNodeType.Element && reader.Name == "terrain"
                        && string.Equals(reader.GetAttribute("enabled"), "true", StringComparison.OrdinalIgnoreCase))
                        terrain = true;
                }
            }
            if (terrain)
            {
                foreach (string file in new[] { Path.Combine(objects, "terrain.bin"), Path.Combine(edit, "terrain_ed.bin") })
                {
                    if (!File.Exists(file) || new FileInfo(file).Length == 0) throw new IOException("缺少地形或编辑数据，已暂停自动保存");
                    RequireRegular(file);
                }
                // In this editor, a newly created procedural terrain can produce
                // an 8-byte FLR2 header without its required count. It cannot be
                // loaded again. Never patch a user's binary or rotate it over a
                // good backup. A valid empty FLR2 has a four-byte count.
                string flora = Path.Combine(objects, "flora.bin");
                if (!File.Exists(flora)) throw new IOException("请先手动保存并确认地形植被数据完整");
                RequireRegular(flora);
                using (var reader = new BinaryReader(SharedRead(flora)))
                {
                    long length = reader.BaseStream.Length;
                    if (length < 12 || reader.ReadUInt32() != 0x32524C46 || reader.ReadUInt32() != length - 8)
                        throw new IOException("植被数据不完整，请检查 flora.bin 并手动保存");
                }
            }
            return terrain;
        }

        private static FileStream SharedRead(string path) => new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 81920, FileOptions.SequentialScan);

        private IEnumerable<string> EnumerateFiles(string folder, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            RequireRegular(folder);
            foreach (var file in Directory.EnumerateFiles(folder))
            {
                token.ThrowIfCancellationRequested();
                RequireRegular(file);
                yield return file;
            }
            foreach (var subdir in Directory.EnumerateDirectories(folder))
                foreach (var file in EnumerateFiles(subdir, token)) yield return file;
        }

        private Dictionary<string, (long size, long modified)> Inventory(CancellationToken token)
        {
            var entries = new Dictionary<string, (long, long)>(StringComparer.OrdinalIgnoreCase);
            foreach (var folder in new[] { objects, edit })
                if (Directory.Exists(folder))
                    foreach (var path in EnumerateFiles(folder, token))
                    {
                        var info = new FileInfo(path);
                        entries.Add(path, (info.Length, info.LastWriteTimeUtc.Ticks));
                    }
            return entries;
        }

        internal sealed class Prepared : IDisposable
        {
            internal readonly long OriginalStamp;
            internal readonly bool Terrain;
            private string temporary;
            private readonly string final;
            internal Prepared(long stamp, bool terrain, string temp, string destination)
            {
                OriginalStamp = stamp;
                Terrain = terrain;
                temporary = temp;
                final = destination;
            }

            // No previous backup is replaced until all data is ready and the
            // main thread has rechecked the active scene and its write stamp.
            internal void Publish()
            {
                if (temporary == null) return;
                if (File.Exists(final))
                {
                    RequireRegular(final);
                    File.Replace(temporary, final, null);
                }
                else File.Move(temporary, final);
                temporary = null;
            }

            public void Dispose()
            {
                if (temporary == null) return;
                try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                temporary = null;
            }
        }

        internal Prepared Prepare(long expectedStamp, bool backup, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            bool terrain = CheckScene(token);
            if (Stamp() != expectedStamp) throw new IOException("准备期间场景文件已变化");
            // The backup switch only controls the ZIP. Keep identical destination
            // and disk-space checks when the user chooses to skip the copy.
            var entries = Inventory(token);
            long size = entries.Values.Sum(f => f.size);
            const long margin = 64L * 1024 * 1024;
            RequireSpace(Path.GetPathRoot(ScenePath), size + margin);
            if (!backup) return new Prepared(expectedStamp, terrain, null, Backup);

            foreach (var folder in new[] { storage, Path.Combine(storage, "Backups"), Path.GetDirectoryName(Backup) })
            {
                Directory.CreateDirectory(folder);
                RequireRegular(folder);
            }
            RequireSpace(Path.GetPathRoot(Backup), size + margin);
            string temp = Backup + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var prepared = new Prepared(expectedStamp, terrain, temp, Backup);
            try
            {
                var buffer = new byte[131072];
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var zip = new ZipArchive(output, ZipArchiveMode.Create))
                {
                    foreach (var entry in entries)
                    {
                        token.ThrowIfCancellationRequested();
                        string relative = entry.Key.Substring(ModuleDir.Length + 1).Replace('\\', '/');
                        var item = zip.CreateEntry(relative, CompressionLevel.Fastest);
                        using (var source = SharedRead(entry.Key))
                        using (var dest = item.Open())
                        {
                            int count;
                            long total = 0;
                            while ((count = source.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                token.ThrowIfCancellationRequested();
                                dest.Write(buffer, 0, count);
                                total += count;
                            }
                            if (total != entry.Value.size) throw new IOException("备份期间文件长度变化");
                        }
                    }
                }
                var after = Inventory(token);
                if (entries.Count != after.Count || entries.Any(pair => !after.TryGetValue(pair.Key, out var found) || found != pair.Value))
                    throw new IOException("备份期间场景文件已变化");
                RequireSpace(Path.GetPathRoot(ScenePath), size + margin);
                token.ThrowIfCancellationRequested();
                return prepared;
            }
            catch { prepared.Dispose(); throw; }
        }

        private static void RequireSpace(string root, long minimum)
        {
            if (new DriveInfo(root).AvailableFreeSpace < minimum) throw new IOException("磁盘空间不足，已跳过自动保存");
        }

        internal void Verify(long original, bool expectedTerrain, CancellationToken token)
        {
            // SaveScene() also returns true when the editor could not commit the
            // files. Check the actual on-disk document and terrain independently.
            for (int attempt = 0; attempt < 30; ++attempt)
            {
                token.ThrowIfCancellationRequested();
                long stamp = Stamp();
                if (stamp != 0 && stamp != original)
                {
                    if (CheckScene(token) != expectedTerrain) throw new IOException("保存后地形状态异常，请检查备份");
                    if (stamp == Stamp()) return;
                }
                if (token.WaitHandle.WaitOne(100)) token.ThrowIfCancellationRequested();
            }
            throw new IOException("未确认场景写入，请检查文件并手动保存");
        }
    }
}
