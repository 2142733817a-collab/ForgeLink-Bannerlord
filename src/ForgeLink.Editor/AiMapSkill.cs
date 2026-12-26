using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;

namespace ForgeLink.Editor
{
    // The skill is read from the installed module for each submitted message.
    // Reference files are data only; callers cannot choose arbitrary paths.
    internal static class AiMapSkill
    {
        internal sealed class Snapshot { public string Root, Text, Hash; }
        private const int MaxSkillBytes = 32 * 1024;
        private const int MaxReferenceBytes = 2 * 1024 * 1024;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly Dictionary<string, string> Files = new Dictionary<string, string>(StringComparer.Ordinal) {
            ["assets"] = "assets.tsv", ["terrain"] = "terrain.tsv", ["flora"] = "flora.tsv", ["scenes"] = "scenes.tsv", ["guide"] = "native-guide.md" };
        private static readonly Dictionary<string, string> Aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            ["阿塞莱"]="aserai", ["巴旦尼亚"]="battania", ["帝国"]="empire", ["库赛特"]="khuzait", ["斯特吉亚"]="sturgia", ["瓦兰迪亚"]="vlandia",
            ["树"]="tree", ["树木"]="tree", ["石头"]="rock", ["岩石"]="rock", ["房屋"]="house", ["城堡"]="castle",
            ["家具"]="furniture", ["食物"]="foods", ["货物"]="merchandise", ["杂物"]="clutter", ["植被"]="flora", ["草"]="grass", ["道路"]="road" };

        public static Snapshot LoadInstalled()
        {
            string assembly = typeof(AiMapSkill).Assembly.Location;
            if (string.IsNullOrWhiteSpace(assembly)) throw new InvalidOperationException("无法定位已安装的地图技能。");
            string directory = Path.GetDirectoryName(assembly);
            return Load(Path.Combine(directory, "..", "..", "Skills", "bannerlord-map-making"));
        }

        public static Snapshot Load(string skillDirectory)
        {
            string root = Path.GetFullPath(skillDirectory ?? "");
            RequireDirectory(root); string references = Path.Combine(root, "references"); RequireDirectory(references);
            foreach (string file in Files.Values) RequireFile(Path.Combine(references, file), MaxReferenceBytes);
            byte[] bytes = ReadFile(Path.Combine(root, "SKILL.md"), MaxSkillBytes);
            string text = Utf8.GetString(bytes);
            if (string.IsNullOrWhiteSpace(text) || !text.TrimStart('\ufeff').StartsWith("---", StringComparison.Ordinal) ||
                text.IndexOf("name: bannerlord-map-making", StringComparison.Ordinal) < 0)
                throw new InvalidDataException("地图制作技能格式无效。");
            string hash; using (var sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
            return new Snapshot { Root = root, Text = text, Hash = hash };
        }

        public static JObject Search(string skillDirectory, string topic, string query, int offset)
        {
            if (string.IsNullOrEmpty(topic) || !Files.TryGetValue(topic, out var file)) throw new ArgumentException("未知地图资料类别。");
            query = (query ?? "").Trim();
            if (query.Length > 80 || query.Any(char.IsControl) || offset < 0 || offset > 100000)
                throw new ArgumentException("地图资料查询参数无效。");
            string root = Path.GetFullPath(skillDirectory ?? ""); RequireDirectory(root);
            string references = Path.Combine(root, "references"); RequireDirectory(references);
            string text = Utf8.GetString(ReadFile(Path.Combine(references, file), MaxReferenceBytes));
            if (topic == "guide")
                return new JObject { ["ok"] = true, ["topic"] = topic, ["source"] = "原版资料摘要；不代表当前场景和资源已验证", ["text"] = text };
            string[] terms = query.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(value => Aliases.TryGetValue(value, out var replacement) ? replacement : value).ToArray();
            if (terms.Length > 6) throw new ArgumentException("地图资料查询词过多。");
            var lines = text.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var entries = new JArray(); int total = 0; const int limit = 25;
            for (int i = 1; i < lines.Length; i++)
            {
                string line = lines[i].TrimEnd('\r');
                if (line.Length > 4096) throw new InvalidDataException("地图资料行超过安全上限。");
                if (!terms.All(term => line.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                if (total >= offset && entries.Count < limit) entries.Add(line);
                total++;
            }
            return new JObject { ["ok"] = true, ["topic"] = topic, ["header"] = lines.Length == 0 ? "" : lines[0].TrimEnd('\r'),
                ["source"] = "Native 资料索引，仅供参考；实际可用性和编辑权限以当前场景与工具为准。",
                ["query"] = query, ["offset"] = offset, ["total"] = total, ["nextOffset"] = offset + entries.Count < total ? (JToken)(offset + entries.Count) : JValue.CreateNull(),
                ["entries"] = entries };
        }

        private static void RequireDirectory(string path)
        {
            if (!Directory.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("地图技能目录缺失或不是普通目录。");
        }
        private static void RequireFile(string path, int maximum)
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length < 1 || file.Length > maximum || (file.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("地图技能文件缺失、过大或不是普通文件：" + Path.GetFileName(path));
        }
        private static byte[] ReadFile(string path, int maximum)
        {
            RequireFile(path, maximum);
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (file.Length < 1 || file.Length > maximum) throw new InvalidDataException("地图技能文件长度异常。");
                byte[] bytes = new byte[checked((int)file.Length)]; int offset = 0;
                while (offset < bytes.Length)
                {
                    int count = file.Read(bytes, offset, bytes.Length - offset);
                    if (count == 0) throw new EndOfStreamException("地图技能文件读取不完整。");
                    offset += count;
                }
                return bytes;
            }
        }
    }
}
