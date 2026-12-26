using ForgeLink.Prt;
using ForgeLink.Protocol;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace ForgeLink.Editor
{
    // The GPU worker reads a private snapshot. Only the editor is allowed to
    // publish its validated result, after rechecking the live and saved scene.
    internal sealed partial class PrtFiles
    {
        private const string Prt = "prt_data.bin";
        private const string SceneFile = "scene.xscene";
        private const string AtmosphereFile = "atmosphere.xml";
        private const string EnabledFile = "scene.enabled";
        private static readonly string[] Inputs = { SceneFile, "navmesh.bin", "terrain.bin", "flora.bin", AtmosphereFile, Prt };
        private readonly Dictionary<string, string> hashes = new Dictionary<string, string>();
        internal readonly string Module, Scene, Folder, History, Cache, Job, Id;
        private string Destination => Path.Combine(Folder, Prt);
        internal string OldHash => hashes[Prt];
        internal string NewHash { get; private set; }
        private string enabledHash;
        internal bool ActivationChanged => enabledHash != null;
        internal bool LightingChanged => OldHash != NewHash || ActivationChanged;
        internal bool Changed => LightingChanged || ProbeChanged;
        private string superseded;
        internal int Traced, Total, LayerCount, Full, Neutral;
        private string initialStamp;
        private const string Empty = "-";

        internal static string Digest(byte[] data)
        {
            using (var algorithm = new SHA256Cng()) return Hex(algorithm.ComputeHash(data));
        }
        private static string Hex(byte[] data) => BitConverter.ToString(data).Replace("-", "");
        private static void NoLinks(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("GPU 烘焙不会通过链接修改文件，请使用本地地图副本。");
        }
        private static string Hash(string path)
        {
            if (!File.Exists(path)) return Empty;
            NoLinks(path);
            using (var input = File.OpenRead(path))
            using (var sha = new SHA256Cng()) return Hex(sha.ComputeHash(input));
        }
        private static void CreateFolder(string path)
        {
            Directory.CreateDirectory(path);
            NoLinks(path);
        }
        internal static string HistoryFor(string moduleDir, string scene)
        {
            string root = Path.Combine(Config.DirectoryName, "GpuBake");
            var key = Digest(Encoding.UTF8.GetBytes(Path.Combine(moduleDir, scene).ToUpperInvariant()));
            string prefix = new string(scene.Take(18).Where(x => char.IsLetterOrDigit(x) || x == '_').ToArray());
            return Path.Combine(root, prefix + "-" + key.Substring(0, 16));
        }

        private void ValidateMap()
        {
            NoLinks(Module);
            NoLinks(Path.Combine(Module, "SceneObj"));
            NoLinks(Folder);
            NoLinks(Path.Combine(Folder, "scene.xscene"));
        }

        internal PrtFiles(string moduleDir, string name)
        {
            Module = moduleDir; Scene = name;
            Folder = Path.Combine(Module, "SceneObj", name);
            ValidateMap();
            History = HistoryFor(moduleDir, name);
            Cache = Path.Combine(History, "cache");
            CreateFolder(Path.GetDirectoryName(History));
            CreateFolder(History);
            CreateFolder(Cache);
            Id = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 12);
            Job = Path.Combine(History, Id);
            initialStamp = Stamp();
            CreateFolder(Job);
        }

        private string Stamp()
        {
            var result = new StringBuilder();
            foreach (string name in Inputs)
            {
                var file = new FileInfo(Path.Combine(Folder, name));
                if (!file.Exists) { result.Append("-/"); continue; }
                NoLinks(file.FullName);
                if (file.Length > 1024L * 1024 * 1024) throw new IOException(name + " 大于 1 GB，无法安全烘焙。");
                result.Append(file.Length).Append(' ').Append(file.LastWriteTimeUtc.Ticks).Append('/');
            }
            return result.ToString();
        }

        internal IDisposable Lock()
        {
            var gate = SceneWriteGate.TryEnter(Module, Scene);
            if (gate == null) throw new IOException("地图正在保存或传输，请稍后再试。");
            return gate;
        }

        internal void Snapshot(byte[] request, CancellationToken token)
        {
            using (Lock())
            {
                ValidateMap();
                if (Stamp() != initialStamp) throw new IOException("读取期间地图有变化，请保存后重试。");
                foreach (string name in Inputs)
                {
                    token.ThrowIfCancellationRequested();
                    string file = Path.Combine(Folder, name), copy = Path.Combine(Job, name);
                    if (File.Exists(file)) File.Copy(file, copy);
                    hashes[name] = Hash(copy);
                }
                if (Stamp() != initialStamp || hashes["scene.xscene"] == Empty) throw new IOException("地图在读取时发生了变化。");
                using (var f = new FileStream(Path.Combine(Job, "request.json"), FileMode.CreateNew, FileAccess.Write))
                    f.Write(request, 0, request.Length);
            }
        }

        private static void AssertSame(string actual, string wanted)
        {
            if (actual != wanted) throw new IOException("地图或原版 PRT 在烘焙期间已变化，已取消本次写回。");
        }

        internal void CheckOutput(BakeRequest request)
        {
            string[] status = File.ReadAllText(Path.Combine(Job, "result.txt")).Split('\t');
            if (status.Length != 6 || status[0].Length != 64 ||
                !int.TryParse(status[1], out Traced) || !int.TryParse(status[2], out Total) ||
                !int.TryParse(status[3], out LayerCount) || !int.TryParse(status[4], out Full) ||
                !int.TryParse(status[5], out Neutral) || Total < 1 || Traced < 0 || Traced > Total ||
                LayerCount != (request.Selection == 0 ? request.Levels.Length : 1))
                throw new InvalidDataException("光照任务结果不完整。");
            string file = Path.Combine(Job, "result.bin");
            NewHash = Hash(file);
            if (NewHash != status[0]) throw new InvalidDataException("GPU 输出文件校验失败。");
            List<PrtEntry> output;
            using (var input = File.OpenRead(file)) output = PrtEntry.ReadDirectory(input);
            var keep = new List<PrtEntry>();
            if (OldHash != Empty)
                using (var input = File.OpenRead(Path.Combine(Job, Prt))) keep = PrtEntry.ReadDirectory(input);
            var selected = new HashSet<string>(request.Levels.Where((x, i) => request.Selection == 0 || request.Selection == 1 << i)
                .Select(x => x.Name), StringComparer.Ordinal);
            var expected = new HashSet<string>(keep.Select(x => x.Name), StringComparer.Ordinal);
            expected.UnionWith(selected);
            if (!expected.SetEquals(output.Select(x => x.Name)) || output.Any(x => x.Version != 4))
                throw new InvalidDataException("烘焙层级清单与当前地图不一致。");
            foreach (var entry in keep.Where(x => !selected.Contains(x.Name)))
            {
                var other = output.Single(x => x.Name == entry.Name);
                if (other.Length != entry.Length || LayerDigest(file, other) != LayerDigest(Path.Combine(Job, Prt), entry))
                    throw new InvalidDataException("未选中的层级发生变化，已中止写回。");
            }
            // Do the XML work off the editor thread on the isolated snapshot.
            // A cache hit can still repair a map exported by an older ForgeLink.
            string original = Path.Combine(Job, SceneFile);
            if (!PrtSceneFlag.Enabled(original))
            {
                byte[] enabled = PrtSceneFlag.Set(File.ReadAllBytes(original), true);
                using (var writer = new FileStream(Path.Combine(Job, EnabledFile), FileMode.CreateNew, FileAccess.Write))
                    writer.Write(enabled, 0, enabled.Length);
                enabledHash = Digest(enabled);
            }
            foreach (string name in Inputs) AssertSame(Hash(Path.Combine(Folder, name)), hashes[name]);
            AssertSame(Stamp(), initialStamp);
        }

        private static string LayerDigest(string path, PrtEntry entry)
        {
            using (var sha = new SHA256Cng())
            using (var file = File.OpenRead(path))
            {
                file.Position = entry.Offset;
                var block = new byte[65536];
                for (int n = entry.Length; n > 0;)
                {
                    int read = file.Read(block, 0, Math.Min(n, block.Length));
                    if (read == 0) throw new EndOfStreamException();
                    sha.TransformBlock(block, 0, read, block, 0);
                    n -= read;
                }
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                return Hex(sha.Hash);
            }
        }

        private static void AtomicText(string file, string text)
        {
            string staged = Path.Combine(Path.GetDirectoryName(file), Path.GetRandomFileName());
            bool created = false;
            try
            {
                using (var s = new FileStream(staged, FileMode.CreateNew, FileAccess.Write))
                {
                    created = true;
                    using (var w = new StreamWriter(s, new UTF8Encoding(false))) w.Write(text);
                }
                if (File.Exists(file)) { NoLinks(file); File.Replace(staged, file, null); }
                else File.Move(staged, file);
                created = false;
            }
            finally { if (created) RemoveOwned(staged); }
        }

        private static void Replace(string source, string destination, string oldHash, string newHash, Action afterSwap = null)
        {
            // ReplaceFile requires both files on the destination volume. Keep the
            // replaced bytes until the swap and their original hash are verified.
            // Leave room under .NET Framework's legacy Windows path limit for
            // long scene names and the displaced file used by ReplaceFile.
            string staging = Path.Combine(Path.GetDirectoryName(destination), ".fl-" + Guid.NewGuid().ToString("N") + ".tmp");
            string saved = staging + ".old";
            bool created = false;
            try
            {
                if (source != null)
                {
                    File.Copy(source, staging);
                    created = true;
                    File.SetAttributes(staging, FileAttributes.Normal);
                    AssertSame(Hash(staging), newHash);
                }
                AssertSame(Hash(destination), oldHash);
                if (source == null) File.Move(destination, saved);
                else if (oldHash == Empty) File.Move(staging, destination);
                else File.Replace(staging, destination, saved);
                created = false;
                try
                {
                    if (oldHash != Empty && Hash(saved) != oldHash)
                        throw new IOException("地图文件同时写入，已停止替换。");
                    afterSwap?.Invoke();
                }
                catch
                {
                    // Keep the displaced PRT until activation succeeds. If a
                    // different writer took over, never overwrite their bytes.
                    if (Hash(destination) != newHash)
                        throw new IOException("地图再次发生变化，未覆盖外部修改。请检查 GPU 记录中的备份。");
                    if (oldHash == Empty) File.Move(destination, staging);
                    else if (newHash == Empty) File.Move(saved, destination);
                    else File.Replace(saved, destination, null);
                    if (oldHash == Empty) RemoveOwned(staging);
                    throw;
                }
                if (oldHash != Empty) RemoveOwned(saved);
            }
            finally { if (created) RemoveOwned(staging); }
        }

        private static void PublishPair(string prtSource, string prtPath, string before, string after,
            string sceneSource, string scenePath, string oldScene, string newScene, Action complete)
        {
            AssertSame(Hash(scenePath), oldScene);
            Action activate = () =>
            {
                if (sceneSource == null) { AssertSame(Hash(scenePath), oldScene); complete(); }
                else Replace(sceneSource, scenePath, oldScene, newScene, complete);
            };
            if (before != after) Replace(prtSource, prtPath, before, after, activate);
            else { AssertSame(Hash(prtPath), before); activate(); }
        }

        private static void RemoveOwned(string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                NoLinks(path);
                File.Delete(path);
            }
            catch (Exception ex) { Log.FileOnly("GPU 临时文件保留 " + path + " " + ex.Message); }
        }

        // Called with the scene write gate held, after the editor thread confirms
        // the live scene still matches. A cache error does not undo a valid bake.
        internal void Commit()
        {
            ValidateMap();
            AssertSame(Stamp(), initialStamp);
            // A same-length season change can survive a timestamp-preserving save.
            AssertSame(Hash(Path.Combine(Folder, AtmosphereFile)), hashes[AtmosphereFile]);
            VerifyProbeSource();
            AssertSame(Hash(Path.Combine(Job, Prt)), OldHash);
            AssertSame(Hash(Path.Combine(Job, SceneFile)), hashes[SceneFile]);
            if (Changed)
            {
                string pointer = Path.Combine(History, "last.txt");
                if (File.Exists(pointer))
                {
                    NoLinks(pointer);
                    string prior = File.ReadLines(pointer).FirstOrDefault();
                    if (prior != null && IsJobId(prior) && prior != Id) superseded = prior;
                }
                string marker = Id + "\n" + OldHash + "\n" + NewHash;
                if (ActivationChanged) marker += "\n" + hashes[SceneFile] + "\n" + enabledHash;
                if (ProbeChanged) AtomicText(Path.Combine(Job, ProbeUndo), beforeEdit + "\n" + afterEdit);
                AtomicText(Path.Combine(Job, Rollback), "FL-UNDO-1\n" + OldHash + "\n" +
                    (ProbeChanged ? beforeEdit : Empty) + "\n" + (ActivationChanged ? hashes[SceneFile] : Empty));
                // The pointer moves last. A failed probe replacement or a locked
                // pointer must roll the XML and runtime back, too.
                PublishPair(Path.Combine(Job, "result.bin"), Destination, OldHash, NewHash,
                    ActivationChanged ? Path.Combine(Job, EnabledFile) : null, Path.Combine(Folder, SceneFile), hashes[SceneFile], enabledHash,
                    () => PublishProbes(() => AtomicText(pointer, marker)));
            }
            RecordProbes(NewHash);
            try
            {
                NoLinks(Cache);
                foreach (string file in CacheNames())
                {
                    string from = Path.Combine(Job, file), to = Path.Combine(Cache, file);
                    if (!File.Exists(from)) continue;
                    NoLinks(from);
                    if (File.Exists(to)) { NoLinks(to); File.Replace(from, to, null); }
                    else File.Move(from, to);
                }
            }
            catch (Exception e) { Log.FileOnly("GPU 增量缓存不可用 " + e.Message); }
        }

        private static IEnumerable<string> CacheNames()
        {
            yield return "world.bin";
            yield return "world.txt";
            for (int i = 0; i < 8; i++) yield return "cache-" + i + ".bin";
        }
        internal static bool CanUndo(string history) =>
            !string.IsNullOrEmpty(history) && File.Exists(Path.Combine(history, "last.txt"));

        internal static string CheckReload(string directory, string scene, bool expectData)
        {
            string parent = Path.Combine(directory, "SceneObj"), folder = Path.Combine(parent, scene);
            NoLinks(directory);
            NoLinks(parent);
            NoLinks(folder);
            NoLinks(Path.Combine(folder, SceneFile));
            string path = Path.Combine(folder, Prt);
            if (expectData != File.Exists(path)) throw new IOException("光照文件已改变，请检查地图后重试。");
            if (expectData)
            {
                NoLinks(path);
                using (var input = File.OpenRead(path)) PrtEntry.ReadDirectory(input);
            }
            return Hash(path);
        }

        // Publish a verified copy only to an empty slot. The source is never
        // linked into a writable engine directory. A failed receipt rolls the
        // move back without displacing another writer's file.
        internal static void CopyPreview(string source, string target, string hash, string receipt)
        {
            Replace(source, target, Empty, hash, () =>
                AtomicText(receipt, PreviewIdentity(target, hash)));
        }

        private static string PreviewIdentity(string path, string hash)
        {
            NoLinks(path);
            return string.Join("\n", "FL-EDITOR-PRT-1", hash,
                File.GetCreationTimeUtc(path).Ticks, File.GetLastWriteTimeUtc(path).Ticks);
        }

        internal static void RemovePreview(string target, string receipt)
        {
            if (!File.Exists(receipt)) return;
            NoLinks(receipt);
            if (File.Exists(target))
            {
                var identity = File.ReadAllText(receipt);
                string hash = Hash(target);
                if (identity == PreviewIdentity(target, hash))
                    Replace(null, target, hash, Empty);
                else Log.FileOnly("任务临时文件 " + Path.GetFileName(target) + " 已被其他操作改动，已保留。");
            }
            File.Delete(receipt);
        }

        // A portable copy of the compressed runtime file. The native "Save
        // To Local" action is a separate operation on the editable PRT5 data.
        internal static void SaveLightingCopy(string moduleDir, string scene, string expected, string destination)
        {
            using (var gate = SceneWriteGate.TryEnter(moduleDir, scene))
            {
                if (gate == null) throw new IOException("地图正在保存或传输，请稍后再试。");
                AssertSame(CheckReload(moduleDir, scene, true), expected);
                string source = Path.GetFullPath(Path.Combine(moduleDir, "SceneObj", scene, Prt));
                string target = Path.GetFullPath(destination);
                if (source.Equals(target, StringComparison.OrdinalIgnoreCase)) return;
                if (!Path.GetExtension(target).Equals(".bin", StringComparison.OrdinalIgnoreCase) ||
                    Path.GetFileName(target).Equals(EditorFile, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("请另存为 .bin 光照文件，不能覆盖原版探针工作文件。");
                string folder = Path.GetDirectoryName(target);
                NoLinks(folder);
                if (File.Exists(Path.Combine(folder, SceneFile)) ||
                    target.StartsWith(HistoryFor(moduleDir, scene) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("请选择地图和撤销备份以外的目录。当前地图的光照已由烘焙自动保存。");
                var before = Hash(target);
                if (before == expected) return;
                if (before != Empty)
                {
                    using (var stream = File.OpenRead(target)) PrtEntry.ReadDirectory(stream);
                }
                Replace(source, target, before, expected, () => AssertSame(Hash(source), expected));
            }
        }

        internal static void Undo(string moduleDir, string scene)
        {
            string history = HistoryFor(moduleDir, scene);
            using (var gate = SceneWriteGate.TryEnter(moduleDir, scene))
            {
                if (gate == null) throw new IOException("地图正在保存或传输，请稍后再试。");
                string folder = Path.Combine(moduleDir, "SceneObj", scene);
                NoLinks(moduleDir);
                NoLinks(Path.GetDirectoryName(folder));
                NoLinks(folder);
                NoLinks(history);
                string pointer = Path.Combine(history, "last.txt");
                NoLinks(pointer);
                var record = File.ReadAllLines(pointer);
                if ((record.Length != 3 && record.Length != 5) || !IsJobId(record[0]) || record[2].Length != 64 ||
                    (record.Length == 5 && (record[3].Length != 64 || record[4].Length != 64)))
                    throw new InvalidDataException("GPU 撤销记录无效。");
                string job = Path.Combine(history, record[0]);
                NoLinks(job);
                string before = Path.Combine(job, Prt);
                string target = Path.Combine(folder, Prt);
                if (Hash(target) != record[2]) throw new IOException("当前 PRT 已被其他操作修改，无法直接撤销。");
                if (Hash(before) != record[1]) throw new IOException("烘焙前的备份不完整，未执行撤销。");
                string scenePath = Path.Combine(folder, SceneFile);
                string current = Hash(scenePath), restore = null, restoreHash = null, temporary = null;
                if (current == Empty) throw new IOException("地图文件不存在，未执行撤销。");
                try
                {
                    // Restore identical XML only if nothing else has changed.
                    // A subsequent save can contain new objects or terrain.
                    if (record.Length == 5 && current == record[4])
                    {
                        restore = Path.Combine(job, SceneFile);
                        restoreHash = record[3];
                        if (Hash(restore) != restoreHash || PrtSceneFlag.Enabled(restore) ||
                            Digest(PrtSceneFlag.Set(File.ReadAllBytes(restore), true)) != current)
                            throw new IOException("地图开关备份不完整，未执行撤销。");
                    }
                    else if ((record.Length == 5 || record[1] == Empty) && PrtSceneFlag.Enabled(scenePath))
                    {
                        byte[] disabled = PrtSceneFlag.Set(File.ReadAllBytes(scenePath), false);
                        restore = Path.Combine(job, Guid.NewGuid().ToString("N") + ".tmp");
                        using (var file = new FileStream(restore, FileMode.CreateNew, FileAccess.Write))
                        {
                            temporary = restore;
                            file.Write(disabled, 0, disabled.Length);
                        }
                        restoreHash = Digest(disabled);
                    }
                    var finish = PrepareProbeUndo(scene, history, job, () => File.Delete(pointer));
                    PublishPair(record[1] == Empty ? null : before, target, record[2], record[1],
                        restore, scenePath, current, restoreHash, finish);
                }
                finally { if (temporary != null) RemoveOwned(temporary); }
                RetireUndo(history, record[0]);
            }
        }

        private static bool IsJobId(string name) =>
            System.Text.RegularExpressions.Regex.IsMatch(name, @"^[0-9]{8}-[0-9]{6}-[0-9a-f]{12}\z");

        private const string Rollback = "rolling-undo.txt";

        private static void DeleteEmpty(string folder)
        {
            NoLinks(folder);
            if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder, false);
        }

        private static void RetireUndo(string history, string id)
        {
            // Only our single rolling slot may be retired. Older releases'
            // user-visible history and unrelated files are intentionally left alone.
            if (string.IsNullOrEmpty(id) || !IsJobId(id)) return;
            try
            {
                var dir = Path.Combine(history, id);
                string manifest = Path.Combine(dir, Rollback);
                if (!File.Exists(manifest)) return;
                NoLinks(history); NoLinks(dir); NoLinks(manifest);
                var fields = File.ReadAllLines(manifest);
                if (fields.Length != 4 || fields[0] != "FL-UNDO-1") return;
                var files = new[] { Prt, PriorProbes, SceneFile };
                for (int i = 0; i < files.Length; i++)
                    if (Hash(Path.Combine(dir, files[i])) != fields[i + 1]) return;
                foreach (string file in files) RemoveOwned(Path.Combine(dir, file));
                RemoveOwned(Path.Combine(dir, ProbeUndo));
                RemoveOwned(manifest);
                DeleteEmpty(dir);
            }
            catch (Exception e) { Log.FileOnly("未清理过期撤销备份 " + e.Message); }
        }

        private void UpdateLog(string name)
        {
            var source = Path.Combine(Job, name);
            if (!File.Exists(source)) return;
            NoLinks(source);
            string dest = Path.Combine(History, name);
            if (File.Exists(dest)) { NoLinks(dest); File.Replace(source, dest, null); }
            else File.Move(source, dest);
        }

        internal void Finish(bool published, bool extractOnly = false)
        {
            try
            {
                NoLinks(History); NoLinks(Job);
                bool keep = published && !extractOnly && Changed;
                foreach (string input in Inputs)
                    if (!keep || !(input == Prt || input == SceneFile && ActivationChanged))
                        RemoveOwned(Path.Combine(Job, input));
                foreach (string name in CacheNames().Concat(new[] { "result.bin", "request.json", "cancel", EnabledFile,
                    LocalInput, EditorFile, "probes.sha256", "probes.error", "external-probes" }))
                    RemoveOwned(Path.Combine(Job, name));
                if (!keep || !ProbeChanged)
                {
                    RemoveOwned(Path.Combine(Job, PriorProbes));
                    RemoveOwned(Path.Combine(Job, ProbeUndo));
                }
                for (int i = 0; i < 8; i++) RemoveOwned(Path.Combine(Job, "layer-" + i + ".bin"));
                if (!keep) RemoveOwned(Path.Combine(Job, Rollback));
                if (keep) RetireUndo(History, superseded);
                if (published && !extractOnly) UpdateLog("result.txt");
                else RemoveOwned(Path.Combine(Job, "result.txt"));
                UpdateLog("bake.log");
                if (!keep) DeleteEmpty(Job);
            }
            catch (Exception e) { Log.FileOnly("GPU 工作区清理 " + e.Message); }
        }
    }
}
