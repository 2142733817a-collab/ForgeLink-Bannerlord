using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ForgeLink.Editor
{
    // Per-chat editor helpers are stored outside scene files, keyed by the
    // stable module/scene identity. Loading never grants a running task.
    internal sealed class AiBoxStore
    {
        private readonly string chatDirectory;
        internal AiBoxStore(string chatDirectory) { this.chatDirectory = Path.GetFullPath(chatDirectory); }

        internal static bool AnyForScene(string chatsDirectory, string scene)
        {
            if (string.IsNullOrWhiteSpace(scene) || !Directory.Exists(chatsDirectory)) return false;
            foreach (string directory in Directory.GetDirectories(chatsDirectory))
            {
                if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out _)) continue;
                try
                {
                    string path = new AiBoxStore(directory).PathFor(scene, false);
                    if (path != null && File.Exists(path)) return true;
                }
                catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            return false;
        }

        internal AiBounds? Load(string scene)
        {
            string path = PathFor(scene, false);
            if (path == null || !File.Exists(path)) return null;
            var file = new FileInfo(path);
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0 || file.Length > 16384)
                throw new InvalidDataException("保存的 Box 数据无效。");
            var value = JObject.Parse(File.ReadAllText(path, Encoding.UTF8));
            if ((int?)value["version"] != 1 || !string.Equals((string)value["scene"], scene, StringComparison.Ordinal))
                throw new InvalidDataException("保存的 Box 不属于当前地图。");
            var center = value["center"] as JArray; var axes = value["axes"] as JArray;
            if (center == null || center.Count != 3 || axes == null || axes.Count != 3 ||
                !(axes[0] is JArray s) || !(axes[1] is JArray f) || !(axes[2] is JArray u) || s.Count != 3 || f.Count != 3 || u.Count != 3)
                throw new InvalidDataException("保存的 Box 位置或方向无效。");
            return AiBounds.FromFrame(Number(center[0]), Number(center[1]), Number(center[2]),
                Number(s[0]), Number(s[1]), Number(s[2]), Number(f[0]), Number(f[1]), Number(f[2]), Number(u[0]), Number(u[1]), Number(u[2]));
        }

        internal void Save(string scene, AiBounds box)
        {
            string path = PathFor(scene, true);
            var value = new JObject { ["version"] = 1, ["scene"] = scene,
                ["center"] = new JArray(box.CenterX, box.CenterY, box.CenterZ),
                ["axes"] = new JArray(new JArray(box.SX, box.SY, box.SZ), new JArray(box.FX, box.FY, box.FZ), new JArray(box.UX, box.UY, box.UZ)) };
            string temporary = Path.Combine(Path.GetDirectoryName(path), ".box-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(temporary, value.ToString(Formatting.None), new UTF8Encoding(false));
                if (File.Exists(path))
                {
                    if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("Box 数据文件不能是链接。");
                    File.Replace(temporary, path, null);
                }
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        internal void Delete(string scene)
        {
            string path = PathFor(scene, false);
            if (path == null || !File.Exists(path)) return;
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("Box 数据文件不能是链接。");
            File.Delete(path);
        }

        private string PathFor(string scene, bool create)
        {
            if (string.IsNullOrWhiteSpace(scene) || scene.Length > 2048) throw new ArgumentException("地图标识无效。", nameof(scene));
            if (!Directory.Exists(chatDirectory)) { if (!create) return null; Directory.CreateDirectory(chatDirectory); }
            if ((File.GetAttributes(chatDirectory) & FileAttributes.ReparsePoint) != 0) throw new IOException("对话目录不能是链接。");
            string directory = Path.Combine(chatDirectory, "boxes");
            if (!Directory.Exists(directory)) { if (!create) return null; Directory.CreateDirectory(directory); }
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) throw new IOException("Box 数据目录不能是链接。");
            byte[] hash; using (var sha = SHA256.Create()) hash = sha.ComputeHash(Encoding.UTF8.GetBytes(scene));
            return Path.Combine(directory, BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant() + ".json");
        }

        private static double Number(JToken value)
        {
            if (value == null || (value.Type != JTokenType.Integer && value.Type != JTokenType.Float))
                throw new InvalidDataException("保存的 Box 坐标无效。");
            double number = (double)value;
            if (double.IsNaN(number) || double.IsInfinity(number)) throw new InvalidDataException("保存的 Box 坐标无效。");
            return number;
        }
    }
}
