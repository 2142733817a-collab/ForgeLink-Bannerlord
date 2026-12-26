using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using ForgeLink.Protocol;
using Newtonsoft.Json;

namespace ForgeLink.Editor
{
    // These records contain only supported object transforms, not room codes.
    // They supplement, and never replace, the pinned full temporary map.
    internal sealed class RecoveryOperation
    {
        public string Id, Prefab;
        public float[] Before, Sent, After;
        public bool Created, Deleted, NeverSent, Attempted;
    }

    internal sealed class RecoveryJournalData
    {
        public int Version;
        public string SourceScene, RoomScene, HostId, CapturedUtc;
        public List<RecoveryOperation> Operations;
    }

    internal sealed class RecoveryOperationRef
    {
        public string Module, SourceScene, RoomScene, Path, Fingerprint;
        public int Index;
        public DateTime Captured;
        public RecoveryOperation Operation;
    }

    internal static class GuestRecoveryJournal
    {
        private const int MaxBytes = 8 * 1024 * 1024;
        private const int MaxOperations = 5000;
        private const int MaxJournals = 128;

        internal static void Write(string module, string sourceScene, string roomScene, ulong hostId, List<RecoveryOperation> operations)
        {
            if (hostId == 0 || operations == null || operations.Count == 0) return;
            string folder = TemporaryMaps.RecoveryFolder(module, sourceScene, roomScene);
            var journal = new RecoveryJournalData { Version = 1, SourceScene = sourceScene, RoomScene = roomScene,
                HostId = hostId.ToString(CultureInfo.InvariantCulture), CapturedUtc = DateTime.UtcNow.ToString("O"), Operations = operations };
            Validate(journal, sourceScene, roomScene, hostId);
            byte[] bytes = Encode(journal);
            string path = System.IO.Path.Combine(folder, sourceScene + ".recovery-" + Guid.NewGuid().ToString("N") + ".json");
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
            { stream.Write(bytes, 0, bytes.Length); stream.Flush(true); }
            Log.FileOnly("已记录掉线时待恢复的物件：" + operations.Count);
        }

        internal static List<RecoveryOperationRef> Load(string module, string currentScene, string roomScene, ulong hostId)
        {
            var found = new List<RecoveryOperationRef>();
            if (module == null || hostId == 0) return found;
            int journals = 0;
            foreach (string name in TemporaryMaps.RecoveryNames(module, roomScene).OrderBy(value => value, StringComparer.Ordinal))
            {
                if (name == currentScene) continue; // Same-scene resume already handles this case.
                string folder;
                try { folder = TemporaryMaps.RecoveryFolder(module, name, roomScene); }
                catch (Exception ex) { Log.FileOnly("恢复记录目录不可用：" + ex.GetType().Name); continue; }
                foreach (string path in Directory.EnumerateFiles(folder, name + ".recovery-*.json").OrderBy(value => value, StringComparer.Ordinal))
                {
                    if (++journals > MaxJournals)
                    {
                        Log.FileOnly("恢复记录数量超过上限；其余副本继续保留。");
                        return found.OrderBy(item => item.Captured).ThenBy(item => item.Path, StringComparer.Ordinal).ThenBy(item => item.Index).ToList();
                    }
                    try
                    {
                        if (!ValidJournalName(path, name)) continue;
                        var data = Read(path); Validate(data, name, roomScene, hostId);
                        for (int i = 0; i < data.Operations.Count; i++)
                        {
                            var operation = data.Operations[i];
                            if (operation.Attempted) continue;
                            found.Add(new RecoveryOperationRef { Module = module, SourceScene = name, RoomScene = roomScene,
                                Path = path, Index = i, Operation = operation, Fingerprint = Fingerprint(operation),
                                Captured = DateTime.Parse(data.CapturedUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind) });
                        }
                    }
                    catch (Exception ex) { Log.FileOnly("恢复记录暂不使用：" + ex.GetType().Name); }
                }
            }
            return found.OrderBy(item => item.Captured).ThenBy(item => item.Path, StringComparer.Ordinal).ThenBy(item => item.Index).ToList();
        }

        // Write the attempt marker before touching the editor. If the process
        // dies at any point, another new room cannot replay the same operation
        // a second time. The full recovery map remains available for review.
        internal static bool MarkAttempt(RecoveryOperationRef item, ulong hostId)
        {
            if (item == null) return false;
            string folder = TemporaryMaps.RecoveryFolder(item.Module, item.SourceScene, item.RoomScene);
            string path = System.IO.Path.GetFullPath(item.Path);
            if (!string.Equals(System.IO.Path.GetDirectoryName(path), folder, StringComparison.OrdinalIgnoreCase) ||
                !ValidJournalName(path, item.SourceScene)) return false;
            var data = Read(path); Validate(data, item.SourceScene, item.RoomScene, hostId);
            if (item.Index < 0 || item.Index >= data.Operations.Count) return false;
            var operation = data.Operations[item.Index];
            if (operation.Attempted || Fingerprint(operation) != item.Fingerprint) return false;
            operation.Attempted = true;
            Replace(path, folder, data);
            return true;
        }

        // Same-room resume will replay from the still-open scene and its
        // in-memory identities. Disable a later cross-room replay first, or a
        // successfully resent create could otherwise be duplicated.
        internal static void MarkSourceAttempted(string module, string sourceScene, string roomScene, ulong hostId)
        {
            if (hostId == 0) throw new InvalidDataException("Missing recovery host identity.");
            string folder = TemporaryMaps.RecoveryFolder(module, sourceScene, roomScene);
            foreach (string path in Directory.EnumerateFiles(folder, sourceScene + ".recovery-*.json"))
            {
                if (!ValidJournalName(path, sourceScene)) continue;
                var data = Read(path);
                if (data == null || data.HostId != hostId.ToString(CultureInfo.InvariantCulture)) continue;
                Validate(data, sourceScene, roomScene, hostId);
                if (data.Operations.All(operation => operation.Attempted)) continue;
                foreach (var operation in data.Operations) operation.Attempted = true;
                Replace(path, folder, data);
            }
        }

        private static void Replace(string path, string folder, RecoveryJournalData data)
        {
            byte[] bytes = Encode(data);
            string temporary = System.IO.Path.Combine(folder, ".forgelink-recovery-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { stream.Write(bytes, 0, bytes.Length); stream.Flush(true); }
                EnsurePlainFile(path);
                File.Replace(temporary, path, null);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        private static RecoveryJournalData Read(string path)
        {
            EnsurePlainFile(path);
            var info = new FileInfo(path);
            if (info.Length < 1 || info.Length > MaxBytes) throw new InvalidDataException("Recovery record is too large.");
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var reader = new StreamReader(stream, new UTF8Encoding(false, true)))
                return JsonConvert.DeserializeObject<RecoveryJournalData>(reader.ReadToEnd());
        }
        private static byte[] Encode(RecoveryJournalData data)
        {
            byte[] bytes = new UTF8Encoding(false, true).GetBytes(JsonConvert.SerializeObject(data, Formatting.None));
            if (bytes.Length > MaxBytes) throw new InvalidDataException("Recovery record is too large.");
            return bytes;
        }
        private static string Fingerprint(RecoveryOperation operation)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return Convert.ToBase64String(sha.ComputeHash(new UTF8Encoding(false).GetBytes(JsonConvert.SerializeObject(operation))));
        }
        private static void Validate(RecoveryJournalData data, string source, string scene, ulong hostId)
        {
            if (data == null || data.Version != 1 || data.SourceScene != source || data.RoomScene != scene ||
                data.HostId != hostId.ToString(CultureInfo.InvariantCulture) || data.Operations == null ||
                data.Operations.Count == 0 || data.Operations.Count > MaxOperations ||
                !DateTime.TryParse(data.CapturedUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _))
                throw new InvalidDataException("Recovery record identity is invalid.");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var op in data.Operations)
            {
                if (op == null || !Guid.TryParseExact(op.Id, "D", out var id) || id == Guid.Empty || id.ToString("D") != op.Id ||
                    !ids.Add(op.Id) || !ManagedScriptCatalogWire.ValidPrefabName(op.Prefab) ||
                    !Frame(op.Before, false) || !Frame(op.Sent, true) || !Frame(op.After, op.Deleted) ||
                    (op.Deleted && op.After != null) || (op.NeverSent && !op.Created)) throw new InvalidDataException("Recovery object is invalid.");
            }
        }
        private static bool Frame(float[] frame, bool nullable) => frame == null ? nullable :
            frame.Length == 12 && frame.All(value => !float.IsNaN(value) && !float.IsInfinity(value) && Math.Abs(value) <= 1000000);
        private static bool ValidJournalName(string path, string scene)
        {
            string name = System.IO.Path.GetFileName(path), prefix = scene + ".recovery-";
            return name.StartsWith(prefix, StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal) &&
                Guid.TryParseExact(name.Substring(prefix.Length, name.Length - prefix.Length - 5), "N", out _);
        }
        private static void EnsurePlainFile(string path)
        {
            if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Recovery record is missing or linked.");
        }
    }
}
