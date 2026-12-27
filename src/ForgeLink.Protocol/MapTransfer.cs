#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace ForgeLink.Protocol
{
    // A map transfer is deliberately file-only: it does not save the live scene
    // or overwrite a scene the receiver is already editing.
    internal sealed class MapFileInfo
    {
        public string Path { get; set; }
        public long Size { get; set; }
        public string Sha256 { get; set; }
    }
    internal sealed class MapManifest
    {
        public int Version { get; set; }
        public string Scene { get; set; }
        public long TotalBytes { get; set; }
        public List<MapFileInfo> Files { get; set; }
        public List<string> ManagedScripts { get; set; }
        public List<PrefabResourceInfo> PrefabResources { get; set; }
    }

    internal sealed class IncompleteFloraException : IOException
    {
        public const string Text = "地图植被数据不完整。请房主检查 flora.bin，确认地图可重新打开后再试。";
        public IncompleteFloraException() : base(Text) { }
    }

    internal static class MapTransfer
    {
        public const int MaxFiles = 4096;
        public const long MaxTotalBytes = 1024L * 1024 * 1024;
        public const int MaxChunkBytes = 12 * 1024;
        // Negotiated by map_request_files. Legacy clients still receive plain chunks.
        public const string WindowedTransfer = "deflate-window-v1";
        public const int WindowBytes = 512 * 1024;
        private static readonly Regex SafeScene = new Regex("^[A-Za-z][A-Za-z0-9_-]{0,79}$", RegexOptions.CultureInvariant);
        private static readonly Regex Sha = new Regex("^[0-9a-f]{64}$", RegexOptions.CultureInvariant);
        private static readonly Regex Device = new Regex("^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\\..*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static MapManifest BuildManifest(string moduleDirectory, string scene)
        {
            ValidateScene(scene);
            string root = Path.GetFullPath(moduleDirectory);
            EnsureDirectory(root);
            var files = new List<MapFileInfo>();
            foreach (string part in new[] { "SceneObj", "SceneEditData" })
            {
                string parent = Path.Combine(root, part);
                string sceneDir = Path.Combine(parent, scene);
                if (!Directory.Exists(sceneDir)) continue;
                EnsureDirectory(parent);
                if (part == "SceneObj") CheckFloraFile(sceneDir);
                Walk(sceneDir, sceneDir, part + "/" + scene, files);
            }
            var manifest = new MapManifest { Version = 1, Scene = scene, Files = files.OrderBy(x => x.Path, StringComparer.Ordinal).ToList() };
            manifest.TotalBytes = manifest.Files.Sum(x => x.Size);
            ValidateManifest(manifest);
            return manifest;
        }

        // A newly scripted terrain can have a bare FLR2 header, with no
        // record count. Native scene loading faults even when the transport
        // checksum is correct. Never rewrite it or reject other file formats.
        internal static void CheckFloraFile(string sceneDirectory)
        {
            EnsureDirectory(sceneDirectory);
            string file = Path.Combine(sceneDirectory, "flora.bin");
            if (!File.Exists(file)) return;
            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("地图文件不能是链接");
            using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var reader = new BinaryReader(input))
            {
                if (input.Length < 4 || reader.ReadUInt32() != 0x32524C46) return;
                if (input.Length < 12 || reader.ReadUInt32() != input.Length - 8)
                    throw new IncompleteFloraException();
            }
        }

        private static void Walk(string root, string current, string prefix, List<MapFileInfo> files)
        {
            EnsureDirectory(current);
            foreach (string path in Directory.EnumerateFiles(current))
            {
                var info = new FileInfo(path);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("地图文件不能是链接");
                string relative = path.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Replace('\\', '/');
                string wirePath = prefix + "/" + relative;
                ValidatePath(wirePath, null);
                long size = info.Length, modified = info.LastWriteTimeUtc.Ticks;
                if (size < 0 || size > MaxTotalBytes || files.Count >= MaxFiles) throw new IOException("地图文件超过传输限制");
                string sha;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) sha = Hash(stream);
                info.Refresh();
                if (info.Length != size || info.LastWriteTimeUtc.Ticks != modified) throw new IOException("地图文件在读取时发生变化，请等保存完成后重试");
                files.Add(new MapFileInfo { Path = wirePath, Size = size, Sha256 = sha });
            }
            foreach (string child in Directory.EnumerateDirectories(current)) Walk(root, child, prefix, files);
        }

        public static void ValidateManifest(MapManifest manifest)
        {
            if (manifest == null || manifest.Version != 1) throw new InvalidDataException("不支持的地图清单");
            if (manifest.ManagedScripts != null) ManagedScriptCatalogWire.Validate(manifest.ManagedScripts);
            PrefabResourceIndex.Validate(manifest.PrefabResources);
            if (manifest.PrefabResources != null && manifest.PrefabResources.Any(item => item.ManagedScripts != null &&
                (manifest.ManagedScripts == null || item.ManagedScripts.Any(name => !manifest.ManagedScripts.Contains(name)))))
                throw new InvalidDataException("预制体脚本与房主脚本清单不一致。");
            ValidateScene(manifest.Scene);
            if (manifest.Files == null || manifest.Files.Count < 1 || manifest.Files.Count > MaxFiles) throw new InvalidDataException("地图文件数量无效");
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            bool hasScene = false;
            foreach (var file in manifest.Files)
            {
                if (file == null) throw new InvalidDataException("地图文件信息无效");
                ValidatePath(file.Path, manifest.Scene);
                if (!paths.Add(file.Path)) throw new InvalidDataException("地图包含重复文件名");
                if (file.Size < 0 || file.Size > MaxTotalBytes || total > MaxTotalBytes - file.Size || !Sha.IsMatch(file.Sha256 ?? ""))
                    throw new InvalidDataException("地图大小或校验信息无效");
                total += file.Size;
                if (string.Equals(file.Path, "SceneObj/" + manifest.Scene + "/scene.xscene", StringComparison.OrdinalIgnoreCase)) hasScene = true;
            }
            if (!hasScene || total != manifest.TotalBytes) throw new InvalidDataException("地图清单不完整");
        }

        // Compare the complete saved scene and editor data, not just a scene
        // name: equal names can refer to different versions of a map.
        public static bool SameFiles(MapManifest first, MapManifest second)
        {
            if (first == null || second == null || first.Scene != second.Scene || first.TotalBytes != second.TotalBytes ||
                first.Files == null || second.Files == null || first.Files.Count != second.Files.Count) return false;
            for (int i = 0; i < first.Files.Count; i++)
            {
                var a = first.Files[i]; var b = second.Files[i];
                if (a == null || b == null || a.Path != b.Path || a.Size != b.Size || a.Sha256 != b.Sha256) return false;
            }
            return true;
        }

        public static string SourcePath(string moduleDirectory, MapFileInfo file, string scene)
        {
            ValidatePath(file.Path, scene);
            string root = Path.GetFullPath(moduleDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string full = Path.GetFullPath(Path.Combine(root, file.Path.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("地图路径越界");
            return full;
        }

        public static string Hash(Stream input)
        {
            using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(input)).Replace("-", "").ToLowerInvariant();
        }
        public static void ValidateScene(string scene)
        {
            if (!SafeScene.IsMatch(scene ?? "") || Device.IsMatch(scene)) throw new InvalidDataException("场景名不支持自动传输");
        }
        private static void ValidatePath(string path, string scene)
        {
            if (string.IsNullOrEmpty(path) || path.Length > 512 || path.Contains('\\') || path.StartsWith("/", StringComparison.Ordinal))
                throw new InvalidDataException("地图路径无效");
            string[] parts = path.Split('/');
            if (parts.Length < 3 || parts.Length > 32 || (parts[0] != "SceneObj" && parts[0] != "SceneEditData")) throw new InvalidDataException("地图路径无效");
            ValidateScene(parts[1]);
            if (scene != null && !string.Equals(parts[1], scene, StringComparison.Ordinal)) throw new InvalidDataException("地图场景名不匹配");
            foreach (string part in parts)
            {
                if (string.IsNullOrEmpty(part) || part == "." || part == ".." || part.EndsWith(" ", StringComparison.Ordinal) || part.EndsWith(".", StringComparison.Ordinal) ||
                    part.IndexOfAny(new[] { '<', '>', ':', '"', '|', '?', '*', '\0' }) >= 0 || part.Any(c => c < 32) || Device.IsMatch(part))
                    throw new InvalidDataException("地图路径包含不安全的文件名");
            }
        }
        private static void EnsureDirectory(string directory)
        {
            if (!Directory.Exists(directory) || (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("地图目录不存在或包含链接");
        }
    }

    // Only writes inside a freshly-created, uniquely-named staging directory.
    internal sealed class MapStaging : IDisposable
    {
        private readonly MapManifest manifest;
        private readonly string parent;
        private int index;
        private long offset;
        private FileStream output;
        private bool committed;
        public string Root { get; }
        public MapManifest Manifest => manifest;
        public int NextFile => index;
        public long Received { get; private set; }

        public MapStaging(string downloadRoot, MapManifest manifest)
        {
            MapTransfer.ValidateManifest(manifest);
            parent = Path.GetFullPath(downloadRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            Directory.CreateDirectory(parent);
            if ((File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0) throw new IOException("下载目录不能是链接");
            Root = Path.Combine(parent, "incoming_" + Guid.NewGuid().ToString("N"));
            if (Directory.Exists(Root) || File.Exists(Root)) throw new IOException("临时地图目录已存在");
            Directory.CreateDirectory(Root);
            using (var marker = new FileStream(Path.Combine(Root, ".forgelink-incoming"), FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            this.manifest = manifest;
        }

        public void Write(int fileIndex, long fileOffset, byte[] data)
        {
            if (fileIndex != index || index >= manifest.Files.Count || fileOffset != offset || data == null || data.Length < 1 || data.Length > MapTransfer.MaxChunkBytes)
                throw new InvalidDataException("地图分片顺序或大小无效");
            var file = manifest.Files[index];
            if (offset > file.Size - data.Length) throw new InvalidDataException("地图分片超出文件大小");
            if (output == null)
            {
                string destination = MapTransfer.SourcePath(Root, file, manifest.Scene);
                Directory.CreateDirectory(Path.GetDirectoryName(destination));
                output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            }
            output.Write(data, 0, data.Length);
            offset += data.Length;
            Received += data.Length;
        }

        public void FinishFile(int fileIndex)
        {
            if (fileIndex != index || index >= manifest.Files.Count || offset != manifest.Files[index].Size) throw new InvalidDataException("地图文件尚未接收完整");
            var file = manifest.Files[index];
            string destination = MapTransfer.SourcePath(Root, file, manifest.Scene);
            if (output == null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destination));
                output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            }
            output.Dispose(); output = null;
            using (var input = new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.Read))
                if (MapTransfer.Hash(input) != file.Sha256) throw new InvalidDataException("地图文件校验失败");
            index++; offset = 0;
        }

        public string Finish()
        {
            if (index != manifest.Files.Count || output != null) throw new InvalidDataException("地图下载未完成");
            return Root;
        }
        public void Commit()
        {
            if (index != manifest.Files.Count || output != null) throw new InvalidDataException("地图下载未完成");
            committed = true;
        }
        public void Dispose()
        {
            output?.Dispose(); output = null;
            if (committed) return;
            try
            {
                string full = Path.GetFullPath(Root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!string.Equals(Path.GetDirectoryName(full), parent, StringComparison.OrdinalIgnoreCase) ||
                    !Regex.IsMatch(Path.GetFileName(full), "^incoming_[0-9a-f]{32}$", RegexOptions.CultureInvariant) ||
                    !File.Exists(Path.Combine(full, ".forgelink-incoming"))) return;
                // The random staging folder belongs to this transfer. Refuse
                // recursive cleanup if any parent or descendant is a link.
                for (var dir = new DirectoryInfo(parent); dir != null; dir = dir.Parent)
                    if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) return;
                VerifyNoLinks(full);
                Directory.Delete(full, true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        private static void VerifyNoLinks(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("临时目录包含链接");
            foreach (string item in Directory.EnumerateFileSystemEntries(path))
            {
                var attributes = File.GetAttributes(item);
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("临时目录包含链接");
                if ((attributes & FileAttributes.Directory) != 0) VerifyNoLinks(item);
            }
        }
    }
}
