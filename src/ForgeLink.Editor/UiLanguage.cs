using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace ForgeLink.Editor
{
    // Only translate UI captions. Protocol strings, object names, commands,
    // chat messages and the values in editable fields stay in their original form.
    internal static class UiLanguage
    {
        internal static readonly string[] Codes = { "auto", "zh-CN", "en", "ru", "ja", "ko", "fr", "de", "es" };
        internal static readonly string[] Names = { "Auto", "简体中文", "English", "Русский", "日本語", "한국어", "Français", "Deutsch", "Español" };
        internal static int Selection { get; private set; }
        internal static string Active { get; private set; } = "zh-CN";
        internal static string DictionaryPath { get; private set; }
        private static string preference;
        private static readonly Dictionary<string, string> captions = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> native = new Dictionary<string, string>(StringComparer.Ordinal);

        internal static int Index(string code)
        {
            string language = (code ?? "").Trim().Replace('_', '-').Split('-')[0];
            if (language.Equals("zh", StringComparison.OrdinalIgnoreCase)) return 1;
            return Math.Max(0, Array.FindIndex(Codes, c => c.Equals(language, StringComparison.OrdinalIgnoreCase)));
        }

        internal static void Load(string root, string culture, Action<string> log)
        {
            preference = Path.Combine(root, "AutoSave", "Language.txt");
            Selection = 0;
            captions.Clear();
            native.Clear();
            DictionaryPath = null;
            try { if (File.Exists(preference)) Selection = Index(File.ReadAllText(preference)); }
            catch (Exception ex) { log("Language preference: " + ex.Message); }
            int index = Selection == 0 ? Index(culture) : Selection;
            if (index == 0) index = 2;
            string data = Path.Combine(root, "ModuleData");
            if (index != 1)
            {
                try
                {
                    foreach (string line in File.ReadLines(Path.Combine(data, "ForgeTools.tsv"), Encoding.UTF8))
                    {
                        if (line.StartsWith("#", StringComparison.Ordinal)) continue;
                        var fields = line.Split('\t');
                        if (fields.Length != Codes.Length - 1 || fields[0].Length == 0) continue;
                        var value = fields[index - 1];
                        if (string.IsNullOrWhiteSpace(value)) value = fields[1];
                        if (!string.IsNullOrWhiteSpace(value)) captions[fields[0]] = value;
                    }
                    if (captions.Count == 0) throw new InvalidDataException("Empty UI catalog");
                }
                catch (Exception ex)
                {
                    log("Language catalog: " + ex.Message);
                    captions.Clear();
                    index = 1; // Backward compatibility with older Chinese packages.
                }
            }
            Active = Codes[index];
            if (Active == "en") return;
            string path = Path.Combine(data, Active + ".tsv");
            try
            {
                foreach (string line in File.ReadLines(path, Encoding.UTF8))
                {
                    var fields = line.Split('\t');
                    if (fields.Length == 3 && fields[0] == "*") native[fields[1]] = fields[2];
                }
                if (native.Count != 0) DictionaryPath = path;
            }
            catch (Exception ex) { log("Editor language: " + ex.Message); native.Clear(); }
        }

        internal static void Save(int index)
        {
            if (index < 0 || index >= Codes.Length || index == Selection || preference == null) return;
            Directory.CreateDirectory(Path.GetDirectoryName(preference));
            if ((File.GetAttributes(Path.GetDirectoryName(preference)) & FileAttributes.ReparsePoint) != 0 ||
                (File.Exists(preference) && (File.GetAttributes(preference) & FileAttributes.ReparsePoint) != 0))
                throw new IOException("Cannot save language to a linked path.");
            File.WriteAllText(preference, Codes[index] + Environment.NewLine, new UTF8Encoding(false));
            Selection = index; // Qt translator is process-wide. Apply only at next startup.
        }

        internal static bool Matches(string actual, string english, string chinese) =>
            actual == english || actual == chinese || (native.TryGetValue(english, out var value) && actual == value);

        internal static string T(string source)
        {
            if (string.IsNullOrEmpty(source) || captions.Count == 0) return source;
            if (captions.TryGetValue(source, out var translated)) return translated;
            if (source.IndexOf('\n') >= 0) return string.Join("\n", Array.ConvertAll(source.Split('\n'), T));
            // Download progress and reconnect notices already contain numbers.
            // Match the entire template before substituting the original values.
            if (source.Length <= 192 && source.IndexOf('{') < 0 && Digits.IsMatch(source))
            {
                var values = new List<string>();
                string key = Digits.Replace(source, m =>
                {
                    values.Add(m.Value);
                    return "{" + (values.Count - 1) + "}";
                });
                if (captions.TryGetValue(key, out translated))
                {
                    for (int i = 0; i < values.Count; i++)
                        translated = translated.Replace("{" + i + "}", values[i]);
                    return translated;
                }
            }
            if (source.StartsWith("已连接协作者：", StringComparison.Ordinal))
                source = source.Replace("（不含房主）", " " + T("（不含房主）"));
            if (source.StartsWith("Steam ", StringComparison.Ordinal))
                source = source.Replace("（延迟较高）", " " + T("（延迟较高）"));
            foreach (string prefix in Prefixes)
                if (source.StartsWith(prefix, StringComparison.Ordinal) && captions.TryGetValue(prefix, out var label))
                    return label + " " + source.Substring(prefix.Length).TrimStart();
            foreach (string prefix in WithDetail)
            {
                if (!source.StartsWith(prefix, StringComparison.Ordinal) || !captions.TryGetValue(prefix, out var message)) continue;
                string detail = source.Substring(prefix.Length).TrimStart();
                return message + " " + (captions.TryGetValue(detail, out var reason) ? reason : detail);
            }
            return source;
        }

        internal static string Native(string english) => native.TryGetValue(english, out var text) ? text : english;

        // Keep full instructions in the tooltip for narrowly grouped controls.
        internal static string Compact(string source)
        {
            if (Active != "zh-CN") return T(source);
            switch (source)
            {
                case "自动 · 边界石多边形": return "自动边界";
                case "应用光照 · 保存并重开地图": return "应用并重开…";
                case "选择 Box（Y 缩放）": return "选择 (Y)";
                default: return source;
            }
        }

        private static readonly Regex Digits = new Regex("[0-9]+");
        private static readonly string[] Prefixes = { "场景：", "已保存原版光照 ·", "未另存光照 ·", "未写回 ·", "Steam 最高延迟", "Steam 延迟", "上次自动保存", "结束记录", "图片：", "速度：", "推理：",
            "已连接。共享物件数：", "已连接协作者：" };
        private static readonly string[] WithDetail = {
            "复制失败：", "粘贴失败：", "无法打开下载的地图：", "Steam 联机发生错误：", "当前编辑器无法访问 Steam 联网接口：",
            "断开前同步未完成：", "断开前保存未完成：", "断开前同步无法启动：", "连接面板加载失败：", "加入房间失败：",
            "连接房主房间失败：", "地图核对或下载失败：", "已连接房间并打开下载的地图。",
            "无法禁用运行与 GI 按钮，请检查编辑器布局：", "无法禁用保存、运行、GI 或导航网格按钮，请检查编辑器布局："
        };
    }
}
