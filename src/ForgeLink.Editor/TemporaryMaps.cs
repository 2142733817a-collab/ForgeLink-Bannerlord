#nullable disable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using ForgeLink.Protocol;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ForgeLink.Editor
{
    // Only directories created and marked by this version may be removed.
    // Open editor scenes and maps used by another live process are skipped.
    internal static class TemporaryMaps
    {
        internal const string Marker = ".forgelink-temporary";
        private static readonly object Gate = new object();
        private static readonly Regex Name = new Regex("^forgelink_[0-9a-f]{32}$", RegexOptions.CultureInvariant);
        private static readonly Regex IncomingName = new Regex("^incoming_[0-9a-f]{32}$", RegexOptions.CultureInvariant);
        private static readonly Regex Token = new Regex("^[0-9a-f]{32}$", RegexOptions.CultureInvariant);
        private static readonly HashSet<string> Helpers = new HashSet<string>(StringComparer.Ordinal);
        private static long nextSweep;

#if FORGELINK_ROOM
        // The single-file cleanup helper always receives its module path explicitly.
        internal static string ModuleDirectory => throw new NotSupportedException("The cleanup helper needs an explicit module directory.");
#else
        internal static string ModuleDirectory => Directory.GetParent(Directory.GetParent(
            Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)).FullName).FullName;
#endif

        internal static void MarkFinished(string module, string name) => SetFinished(module, name, true);
        internal static void MarkActive(string module, string name) => SetFinished(module, name, false);

        // Return only metadata belonging to marked ForgeLink recovery maps;
        // never search or modify unrelated player maps.
        internal static string[] RecoveryNames(string module, string roomScene)
        {
            lock (Gate)
            {
                string root = ModuleRoot(module);
                if (!string.Equals(root, ModuleRoot(ModuleDirectory), StringComparison.OrdinalIgnoreCase)) return Array.Empty<string>();
                string folder = Path.Combine(root, "ModuleData", "ForgeLinkDownloaded");
                if (!Directory.Exists(folder)) return Array.Empty<string>();
                EnsureDirectory(Path.Combine(root, "ModuleData")); EnsureDirectory(folder);
                var names = new List<string>();
                foreach (string metadata in Directory.EnumerateFiles(folder, "forgelink_*.json"))
                {
                    string name = Path.GetFileNameWithoutExtension(metadata);
                    if (!Name.IsMatch(name)) continue;
                    try
                    {
                        var data = ReadMetadata(metadata, name);
                        if (data == null || (bool?)data["recoveryPending"] != true || (string)data["roomScene"] != roomScene) continue;
                        string parent = Path.Combine(root, "SceneObj"); EnsureDirectory(parent);
                        VerifyOwnedTree(DirectChild(parent, name), (string)data["cleanupToken"]);
                        names.Add(name);
                    }
                    catch (Exception ex) { Log.FileOnly("恢复地图索引跳过：" + ex.GetType().Name); }
                }
                return names.ToArray();
            }
        }

        internal static string RecoveryFolder(string module, string name, string roomScene)
        {
            if (module == null || !Name.IsMatch(name ?? "")) throw new IOException("Invalid recovery map name.");
            lock (Gate)
            {
                string root = ModuleRoot(module);
                if (!string.Equals(root, ModuleRoot(ModuleDirectory), StringComparison.OrdinalIgnoreCase)) throw new IOException("Invalid recovery module.");
                string metadata = MetadataPath(root, name);
                var data = ReadMetadata(metadata, name);
                if (data == null || (bool?)data["recoveryPending"] != true || (string)data["roomScene"] != roomScene)
                    throw new IOException("Recovery map metadata is not valid.");
                string parent = Path.Combine(root, "SceneObj"); EnsureDirectory(parent);
                VerifyOwnedTree(DirectChild(parent, name), (string)data["cleanupToken"]);
                return Path.GetDirectoryName(metadata);
            }
        }

        internal static bool IsOwnedTemporaryScene(string module, string name, string roomScene)
        {
            if (module == null || !Name.IsMatch(name ?? "")) return false;
            try
            {
                lock (Gate)
                {
                    string root = ModuleRoot(module);
                    if (!string.Equals(root, ModuleRoot(ModuleDirectory), StringComparison.OrdinalIgnoreCase)) return false;
                    var data = ReadMetadata(MetadataPath(root, name), name);
                    if (data == null || (string)data["roomScene"] != roomScene) return false;
                    string parent = Path.Combine(root, "SceneObj"); EnsureDirectory(parent);
                    VerifyOwnedTree(DirectChild(parent, name), (string)data["cleanupToken"]);
                    return true;
                }
            }
            catch { return false; }
        }


        // Recovery maps are still temporary, but must survive scene switches,
        // process exit and later cleanup until their contents are reconciled.
        internal static bool PinRecovery(string module, string name)
        {
            if (module == null || !Name.IsMatch(name ?? "")) return false;
            try
            {
                lock (Gate)
                {
                    string root = ModuleRoot(module);
                    if (!string.Equals(root, ModuleRoot(ModuleDirectory), StringComparison.OrdinalIgnoreCase)) return false;
                    string metadata = MetadataPath(root, name);
                    var data = ReadMetadata(metadata, name);
                    if (data == null) return false;
                    string token = (string)data["cleanupToken"];
                    string sceneParent = Path.Combine(root, "SceneObj"), editParent = Path.Combine(root, "SceneEditData");
                    EnsureDirectory(sceneParent);
                    VerifyOwnedTree(DirectChild(sceneParent, name), token);
                    if (Directory.Exists(editParent))
                    {
                        EnsureDirectory(editParent);
                        string edit = DirectChild(editParent, name);
                        if (Directory.Exists(edit)) VerifyOwnedTree(edit, token);
                    }
                    data["recoveryPending"] = true;
                    data["cleanupRequested"] = false;
                    data["recoveryCreatedUtc"] = DateTime.UtcNow.ToString("O");
                    WriteMetadata(metadata, data);
                    return true;
                }
            }
            catch (Exception ex) { Log.FileOnly("无法保护临时恢复地图：" + ex.GetType().Name + " " + ex.Message); return false; }
        }

        private static void WriteMetadata(string metadata, JObject data)
        {
            string temp = Path.Combine(Path.GetDirectoryName(metadata), ".forgelink-state-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(file, new UTF8Encoding(false))) writer.Write(data.ToString(Formatting.None));
                File.Replace(temp, metadata, null);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        internal static void CleanupIncoming(string module, string staging)
        {
            try
            {
                string root = ModuleRoot(module);
                string data = Path.Combine(root, "ModuleData"), downloads = Path.Combine(data, "ForgeLinkDownloaded");
                string incoming = Path.Combine(downloads, "Incoming");
                EnsureDirectory(data); EnsureDirectory(downloads); EnsureDirectory(incoming);
                string full = Path.GetFullPath(staging).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!IncomingName.IsMatch(Path.GetFileName(full)) ||
                    !string.Equals(Path.GetDirectoryName(full), Path.GetFullPath(incoming), StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Invalid temporary download path.");
                EnsureDirectory(full); EnsurePlainFile(DirectChild(full, ".forgelink-incoming"));
                VerifyNoLinks(full);
                Directory.Delete(full, true);
            }
            catch (Exception ex) { Log.FileOnly("临时下载目录清理延后：" + ex.GetType().Name); }
        }

        private static void SetFinished(string module, string name, bool value)
        {
            if (module == null || !Name.IsMatch(name ?? "")) return;
            try
            {
                lock (Gate)
                {
                    string root = ModuleRoot(module), metadata = MetadataPath(root, name);
                    var data = ReadMetadata(metadata, name);
                    if (data == null) return;
                    bool changed = (bool?)data["cleanupRequested"] != value;
                    data["cleanupRequested"] = value;
                    if (!value)
                    {
                        using (var process = Process.GetCurrentProcess())
                        {
                            int pid = process.Id; long started = process.StartTime.ToUniversalTime().Ticks;
                            if ((int?)data["ownerPid"] != pid || (long?)data["ownerStartTicks"] != started) changed = true;
                            data["ownerPid"] = pid; data["ownerStartTicks"] = started;
                        }
                    }
                    if (changed)
                    {
                        WriteMetadata(metadata, data);
                    }
                    LaunchHelper(root, name, data);
                }
            }
            catch (Exception ex) { Log.FileOnly("临时地图状态记录失败：" + ex.GetType().Name); }
        }

        private static void LaunchHelper(string root, string name, JObject data)
        {
            int pid = (int?)data["ownerPid"] ?? 0;
            long started = (long?)data["ownerStartTicks"] ?? 0;
            if (pid != Process.GetCurrentProcess().Id || started <= 0 || Helpers.Contains(name)) return;
            string server = Path.Combine(root, "Server"); EnsureDirectory(server);
            string executable = DirectChild(server, "ForgeTools.Room.exe"); EnsurePlainFile(executable);
            var args = "--cleanup-temporary \"" + root + "\" " + name + " " +
                pid.ToString(CultureInfo.InvariantCulture) + " " + started.ToString(CultureInfo.InvariantCulture);
            var start = new ProcessStartInfo(executable, args) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
            using (var helper = Process.Start(start))
            {
                if (helper == null) throw new IOException("Temporary cleanup helper could not start.");
                Helpers.Add(name);
            }
        }

        internal static void CleanupAfterOwnerExit(string module, string name, int ownerPid, long ownerStartTicks)
        {
            if (!Name.IsMatch(name ?? "") || ownerPid <= 0 || ownerStartTicks <= 0) return;
            try
            {
                try
                {
                    using (var process = Process.GetProcessById(ownerPid))
                        if (!process.HasExited && process.StartTime.ToUniversalTime().Ticks == ownerStartTicks) process.WaitForExit();
                }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { return; }
                // A new editor instance might have opened the same temporary
                // scene. Leave cleanup for its next safe opportunity instead.
                foreach (var process in Process.GetProcesses())
                {
                    try
                    {
                        string processName = process.ProcessName;
                        if (!process.HasExited && (processName.StartsWith("Bannerlord", StringComparison.OrdinalIgnoreCase) ||
                            processName.StartsWith("TaleWorlds.MountAndBlade.Launcher", StringComparison.OrdinalIgnoreCase))) return;
                    }
                    catch (InvalidOperationException) { }
                    catch (Win32Exception) { return; }
                    finally { process.Dispose(); }
                }
                lock (Gate)
                {
                    string root = ModuleRoot(module), metadata = MetadataPath(root, name);
                    var data = ReadMetadata(metadata, name);
                    if (data == null || (int?)data["ownerPid"] != ownerPid || (long?)data["ownerStartTicks"] != ownerStartTicks) return;
                    if ((bool?)data["recoveryPending"] == true) return;
                    string pending = DirectChild(Path.GetDirectoryName(metadata), "pending-map.json");
                    if (File.Exists(pending))
                    {
                        EnsurePlainFile(pending);
                        if (new FileInfo(pending).Length > 16384) return;
                        var record = JObject.Parse(File.ReadAllText(pending));
                        if ((string)record["LocalScene"] == name) return;
                    }
                    CleanupOne(root, name, metadata, data);
                }
            }
            catch (Exception ex) { Log.FileOnly("临时地图退出清理延后：" + ex.GetType().Name); }
        }

        internal static void Tick(string activeScene)
        {
            long now = Stopwatch.GetTimestamp();
            if (now < nextSweep) return;
            nextSweep = now + 10L * Stopwatch.Frequency;
            CleanupFinished(ModuleDirectory, activeScene);
        }

        internal static void CleanupFinished(string module, string activeScene)
        {
            try
            {
                lock (Gate)
                {
                    string root = ModuleRoot(module);
                    string folder = Path.Combine(root, "ModuleData", "ForgeLinkDownloaded");
                    if (!Directory.Exists(folder)) return;
                    EnsureDirectory(Path.Combine(root, "ModuleData")); EnsureDirectory(folder);
                    string pendingName = null; bool pendingUnknown = false;
                    string pending = DirectChild(folder, "pending-map.json");
                    if (File.Exists(pending))
                    {
                        try
                        {
                            EnsurePlainFile(pending);
                            if (new FileInfo(pending).Length > 16384) pendingUnknown = true;
                            else pendingName = (string)JObject.Parse(File.ReadAllText(pending))["LocalScene"];
                        }
                        catch { pendingUnknown = true; }
                    }
                    foreach (string metadata in Directory.EnumerateFiles(folder, "forgelink_*.json"))
                    {
                        string name = Path.GetFileNameWithoutExtension(metadata);
                        if (!Name.IsMatch(name) || name == activeScene || name == pendingName || pendingUnknown) continue;
                        try
                        {
                            var data = ReadMetadata(metadata, name);
                            if (data == null || (bool?)data["recoveryPending"] == true || ((bool?)data["cleanupRequested"] != true && !OwnerExited(data)) ||
                                ForeignOwnerAlive(data) || OtherEditorAlive()) continue;
                            CleanupOne(root, name, metadata, data);
                        }
                        catch (Exception ex) { Log.FileOnly("临时地图清理延后：" + ex.GetType().Name); }
                    }
                }
            }
            catch (Exception ex) { Log.FileOnly("临时地图清理暂不可用：" + ex.GetType().Name); }
        }

        private static void CleanupOne(string root, string name, string metadata, JObject data)
        {
            if ((bool?)data["recoveryPending"] == true) return;
            string token = (string)data["cleanupToken"];
            string sceneParent = Path.Combine(root, "SceneObj"), editParent = Path.Combine(root, "SceneEditData");
            string scene = DirectChild(sceneParent, name), edit = DirectChild(editParent, name);
            if (Directory.Exists(scene)) { EnsureDirectory(sceneParent); VerifyOwnedTree(scene, token); }
            if (Directory.Exists(edit)) { EnsureDirectory(editParent); VerifyOwnedTree(edit, token); }
            string original = Path.Combine(Path.GetDirectoryName(metadata), name + ".original.xscene");
            if (File.Exists(original))
            {
                EnsurePlainFile(original);
                using (var input = new FileStream(original, FileMode.Open, FileAccess.Read, FileShare.Read))
                    if (MapTransfer.Hash(input) != (string)data["originalSceneSha256"]) throw new IOException("Temporary original was modified.");
            }
            // Both targets have been checked, including every descendant, before
            // either recursive deletion starts. No links are followed.
            if (Directory.Exists(edit)) Directory.Delete(edit, true);
            if (Directory.Exists(scene)) Directory.Delete(scene, true);
            if (File.Exists(original)) File.Delete(original);
            EnsurePlainFile(metadata); File.Delete(metadata);
            Log.FileOnly("已清理结束的临时地图：" + name);
        }

        private static JObject ReadMetadata(string path, string name)
        {
            if (!File.Exists(path)) return null;
            EnsurePlainFile(path);
            var info = new FileInfo(path);
            if (info.Length < 1 || info.Length > 8L * 1024 * 1024) throw new InvalidDataException("Invalid temporary metadata.");
            var data = JObject.Parse(File.ReadAllText(path));
            if ((int?)data["version"] != 2 || (bool?)data["temporary"] != true ||
                (string)data["localScene"] != name || !Token.IsMatch((string)data["cleanupToken"] ?? "")) return null;
            return data;
        }

        private static bool ForeignOwnerAlive(JObject data)
        {
            int pid = (int?)data["ownerPid"] ?? 0;
            long started = (long?)data["ownerStartTicks"] ?? 0;
            if (pid <= 0 || started <= 0) return true;
            if (pid == Process.GetCurrentProcess().Id) return false;
            try
            {
                using (var process = Process.GetProcessById(pid))
                    return !process.HasExited && process.StartTime.ToUniversalTime().Ticks == started;
            }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
            catch (Win32Exception) { return true; }
        }

        private static bool OwnerExited(JObject data)
        {
            int pid = (int?)data["ownerPid"] ?? 0;
            long started = (long?)data["ownerStartTicks"] ?? 0;
            if (pid <= 0 || started <= 0 || pid == Process.GetCurrentProcess().Id) return false;
            try
            {
                using (var process = Process.GetProcessById(pid))
                    return process.HasExited || process.StartTime.ToUniversalTime().Ticks != started;
            }
            catch (ArgumentException) { return true; }
            catch (InvalidOperationException) { return true; }
            catch (Win32Exception) { return false; }
        }

        private static bool OtherEditorAlive()
        {
            int current = Process.GetCurrentProcess().Id;
            var processes = Process.GetProcesses();
            try
            {
                foreach (var process in processes)
                {
                    try
                    {
                        if (process.Id == current || process.HasExited) continue;
                        string name = process.ProcessName;
                        if (name.StartsWith("Bannerlord", StringComparison.OrdinalIgnoreCase) ||
                            name.StartsWith("TaleWorlds.MountAndBlade.Launcher", StringComparison.OrdinalIgnoreCase)) return true;
                    }
                    catch (InvalidOperationException) { }
                    catch (Win32Exception) { return true; }
                }
                return false;
            }
            finally { foreach (var process in processes) process.Dispose(); }
        }

        private static string ModuleRoot(string module)
        {
            string root = Path.GetFullPath(module).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!string.Equals(Path.GetFileName(root), "ForgeTools", StringComparison.OrdinalIgnoreCase)) throw new IOException("Invalid module directory.");
            EnsureDirectory(root); return root;
        }
        private static string MetadataPath(string root, string name)
        {
            string parent = Path.Combine(root, "ModuleData", "ForgeLinkDownloaded");
            EnsureDirectory(Path.Combine(root, "ModuleData")); EnsureDirectory(parent);
            return DirectChild(parent, name + ".json");
        }
        private static string DirectChild(string parent, string child)
        {
            string root = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string path = Path.GetFullPath(Path.Combine(root, child));
            if (!string.Equals(Path.GetDirectoryName(path), root, StringComparison.OrdinalIgnoreCase)) throw new IOException("Temporary path escaped its directory.");
            return path;
        }
        private static void EnsureDirectory(string path)
        {
            if (!Directory.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Temporary directory is missing or linked.");
        }
        private static void EnsurePlainFile(string path)
        {
            if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Temporary file is missing or linked.");
        }
        private static void VerifyOwnedTree(string path, string token)
        {
            EnsureDirectory(path);
            string marker = DirectChild(path, Marker); EnsurePlainFile(marker);
            if (new FileInfo(marker).Length > 128 || File.ReadAllText(marker) != token) throw new IOException("Temporary map marker mismatch.");
            VerifyNoLinks(path);
        }
        private static void VerifyNoLinks(string path)
        {
            EnsureDirectory(path);
            foreach (string item in Directory.EnumerateFileSystemEntries(path))
            {
                var attributes = File.GetAttributes(item);
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Temporary map contains a link.");
                if ((attributes & FileAttributes.Directory) != 0) VerifyNoLinks(item);
            }
        }
    }
}
