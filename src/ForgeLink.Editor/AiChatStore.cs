using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ForgeLink.Editor
{
    internal sealed class AiChatInfo
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string CreatedUtc { get; set; }
        public int? Provider { get; set; }
        public string CodexThreadId { get; set; }
        public string PreviousCodexThreadId { get; set; }
        public int CodexToolsVersion { get; set; }
        public bool CodexNeedsHistoryReplay { get; set; }
        public string ApiBaseUrl { get; set; }
        public string ApiModel { get; set; }
        public string ApiContextId { get; set; }
        public bool ApiNeedsHistoryReplay { get; set; }
    }

    // Each chat owns its transcript, attachments, provider context and tasks.
    // API keys are kept separately in an encrypted, per-user credential file.
    internal sealed class AiChatStore
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        private readonly object gate = new object();
        private readonly string root;
        private readonly string boundChatId;
        private readonly List<AiChatInfo> chats = new List<AiChatInfo>();
        private int selected;
        public AiChatInfo Active => chats[selected];
        public int Selected => selected;
        public AiChatInfo[] Chats => chats.ToArray();

        public AiChatStore(string root, string boundChatId = null)
        {
            this.root = Path.GetFullPath(root); this.boundChatId = boundChatId; Directory.CreateDirectory(this.root);
            foreach (string directory in Directory.GetDirectories(this.root))
            {
                string id = Path.GetFileName(directory);
                if (!Guid.TryParseExact(id, "N", out _) || (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) continue;
                string metadata = Path.Combine(directory, "chat.json");
                if (!File.Exists(metadata) || new FileInfo(metadata).Length > 64 * 1024 || (File.GetAttributes(metadata) & FileAttributes.ReparsePoint) != 0) continue;
                try
                {
                    var chat = JsonConvert.DeserializeObject<AiChatInfo>(File.ReadAllText(metadata, Utf8));
                    if (chat == null || chat.Id != id || string.IsNullOrWhiteSpace(chat.Title) || chat.Title.Length > 80 ||
                        (chat.Provider.HasValue && chat.Provider != 0 && chat.Provider != 1)) continue;
                    chats.Add(chat);
                }
                catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException) { }
            }
            chats.Sort((a, b) => string.CompareOrdinal(a.CreatedUtc, b.CreatedUtc));
            if (chats.Count == 0 && boundChatId == null) CreateInternal();
            if (boundChatId != null)
            {
                int bound = chats.FindIndex(value => value.Id == boundChatId);
                if (bound < 0) throw new InvalidDataException("对话不存在或无法读取。");
                selected = bound; return;
            }
            string selectedFile = Path.Combine(this.root, "active.txt");
            if (File.Exists(selectedFile))
            {
                string id = File.ReadAllText(selectedFile, Utf8).Trim();
                int index = chats.FindIndex(value => value.Id == id); if (index >= 0) selected = index;
            }
        }

        public string DirectoryFor(AiChatInfo chat) => Path.Combine(root, chat.Id);
        public string CurrentDirectory => DirectoryFor(Active);
        public int Create()
        {
            lock (gate) { if (boundChatId != null) throw new InvalidOperationException("独立对话不能更换所属记录。"); CreateInternal(); selected = chats.Count - 1; WriteActive(); return selected; }
        }
        public void Select(int index)
        {
            lock (gate)
            {
                if (index < 0 || index >= chats.Count) throw new ArgumentOutOfRangeException(nameof(index));
                if (boundChatId != null && chats[index].Id != boundChatId) throw new InvalidOperationException("独立对话不能更换所属记录。");
                selected = index; WriteActive();
            }
        }
        public void Rename(string title)
        {
            title = (title ?? "").Trim().Replace('\r', ' ').Replace('\n', ' ');
            if (title.Length == 0 || title.Length > 64) throw new ArgumentException("对话备注请填写 1 到 64 个字符。");
            lock (gate) { Active.Title = title; SaveMetadata(Active); }
        }
        public void BindProvider(int provider, string endpoint, string model, string apiContextId = null)
        {
            lock (gate)
            {
                if (apiContextId != null && !Guid.TryParseExact(apiContextId, "N", out _)) throw new ArgumentException("API 对话标识无效。");
                var chat = Active;
                int? previousProvider = chat.Provider;
                string previousEndpoint = chat.ApiBaseUrl, previousModel = chat.ApiModel, previousContext = chat.ApiContextId;
                bool previousApiReplay = chat.ApiNeedsHistoryReplay, previousCodexReplay = chat.CodexNeedsHistoryReplay;
                try
                {
                    if (previousProvider.HasValue && previousProvider != provider)
                    {
                        if (provider == 1) chat.ApiNeedsHistoryReplay = true;
                        else chat.CodexNeedsHistoryReplay = true;
                    }
                    chat.Provider = provider;
                    if (provider == 1) { chat.ApiBaseUrl = endpoint; chat.ApiModel = model; if (apiContextId != null) chat.ApiContextId = apiContextId; }
                    SaveMetadata(chat);
                }
                catch
                {
                    chat.Provider = previousProvider; chat.ApiBaseUrl = previousEndpoint; chat.ApiModel = previousModel; chat.ApiContextId = previousContext;
                    chat.ApiNeedsHistoryReplay = previousApiReplay; chat.CodexNeedsHistoryReplay = previousCodexReplay; throw;
                }
            }
        }
        public void SaveCodexThread(string id, int toolsVersion, bool replayHistory)
        {
            if (string.IsNullOrWhiteSpace(id) || id.Length > 200) throw new ArgumentException("Codex 对话标识无效。");
            lock (gate)
            {
                var chat = Active;
                string oldId = chat.CodexThreadId, oldPrevious = chat.PreviousCodexThreadId;
                int oldVersion = chat.CodexToolsVersion; bool oldReplay = chat.CodexNeedsHistoryReplay;
                try
                {
                    if (!string.IsNullOrWhiteSpace(oldId) && oldId != id) chat.PreviousCodexThreadId = oldId;
                    chat.CodexThreadId = id; chat.CodexToolsVersion = toolsVersion;
                    chat.CodexNeedsHistoryReplay = replayHistory; SaveMetadata(chat);
                }
                catch { chat.CodexThreadId = oldId; chat.PreviousCodexThreadId = oldPrevious; chat.CodexToolsVersion = oldVersion; chat.CodexNeedsHistoryReplay = oldReplay; throw; }
            }
        }
        public void MarkCodexHistoryReplayed(AiChatInfo chat)
        {
            lock (gate)
            {
                bool previous = chat.CodexNeedsHistoryReplay;
                try { chat.CodexNeedsHistoryReplay = false; SaveMetadata(chat); }
                catch { chat.CodexNeedsHistoryReplay = previous; throw; }
            }
        }
        public void MarkApiHistoryReplayed(AiChatInfo chat)
        {
            lock (gate)
            {
                bool previous = chat.ApiNeedsHistoryReplay;
                try { chat.ApiNeedsHistoryReplay = false; SaveMetadata(chat); }
                catch { chat.ApiNeedsHistoryReplay = previous; throw; }
            }
        }
        public string AppendUser(AiChatInfo chat, string text, string imagePath)
        {
            lock (gate)
            {
                string saved = null, filename = null;
                if (!string.IsNullOrWhiteSpace(imagePath))
                {
                    string dataUrl = AiImages.DataUrl(imagePath);
                    string extension = Path.GetExtension(imagePath).ToLowerInvariant();
                    string folder = Path.Combine(DirectoryFor(chat), "attachments"); Directory.CreateDirectory(folder);
                    filename = Guid.NewGuid().ToString("N") + extension; saved = Path.Combine(folder, filename);
                    File.WriteAllBytes(saved, Convert.FromBase64String(dataUrl.Substring(dataUrl.IndexOf(',') + 1)));
                }
                Append(chat, "user", text, filename, string.IsNullOrWhiteSpace(imagePath) ? null : Path.GetFileName(imagePath));
                return saved;
            }
        }
        public void AppendAssistant(AiChatInfo chat, string text)
        { lock (gate) { if (!string.IsNullOrWhiteSpace(text)) Append(chat, "assistant", text, null, null); } }
        public string[] DisplayMessages(AiChatInfo chat)
        {
            lock (gate)
            {
                string path = Path.Combine(DirectoryFor(chat), "messages.jsonl");
                if (!File.Exists(path)) return Array.Empty<string>();
                var recent = new Queue<string>();
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var reader = new StreamReader(stream, Utf8, true))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        try
                        {
                            var item = JObject.Parse(line); string role = (string)item["role"], text = (string)item["text"] ?? "";
                            if (role != "user" && role != "assistant") continue;
                            string image = (string)item["imageName"];
                            recent.Enqueue((role == "user" ? "你：" : "AI：") + text + (image == null ? "" : " [图片：" + image + "]"));
                            while (recent.Count > 60) recent.Dequeue();
                        }
                        catch (JsonException) { }
                    }
                }
                return recent.ToArray();
            }
        }

        // Only return recent attachments owned by this chat, with a bounded
        // aggregate size. Missing or replaced files are not fatal to recovery.
        internal AiChatImage[] RecentImageAttachments(AiChatInfo chat)
        {
            lock (gate)
            {
                string directory = DirectoryFor(chat), log = Path.Combine(directory, "messages.jsonl"), folder = Path.Combine(directory, "attachments");
                if (!File.Exists(log) || !Directory.Exists(folder)) return Array.Empty<AiChatImage>();
                try { if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) return Array.Empty<AiChatImage>(); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return Array.Empty<AiChatImage>(); }
                var recent = new Queue<JObject>();
                try
                {
                    using (var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (var reader = new StreamReader(stream, Utf8, true))
                    {
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            try
                            {
                                var item = JObject.Parse(line); string role = (string)item["role"];
                                if (role != "user" && role != "assistant") continue;
                                recent.Enqueue(item); while (recent.Count > 60) recent.Dequeue();
                            }
                            catch (JsonException) { }
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return Array.Empty<AiChatImage>(); }
                var found = new List<AiChatImage>(); long bytes = 0;
                foreach (var item in recent.Reverse())
                {
                    if ((string)item["role"] != "user") continue;
                    string file = (string)item["image"], extension = Path.GetExtension(file ?? "").ToLowerInvariant();
                    if (string.IsNullOrEmpty(file) || Path.GetFileName(file) != file ||
                        !Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out _) ||
                        (extension != ".png" && extension != ".jpg" && extension != ".jpeg" && extension != ".webp")) continue;
                    string path = Path.Combine(folder, file);
                    try
                    {
                        var info = new FileInfo(path); info.Refresh();
                        if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0 || info.Length < 1 ||
                            info.Length > 10L * 1024 * 1024 || bytes + info.Length > 10L * 1024 * 1024) continue;
                        string name = ((string)item["imageName"] ?? file).Replace('\r', ' ').Replace('\n', ' ');
                        if (name.Length > 128) name = name.Substring(0, 128);
                        string utc = ((string)item["utc"] ?? "").Replace('\r', ' ').Replace('\n', ' ');
                        if (utc.Length > 40) utc = utc.Substring(0, 40);
                        string context = ((string)item["text"] ?? "").Replace('\r', ' ').Replace('\n', ' ');
                        if (context.Length > 256) context = context.Substring(0, 256);
                        found.Add(new AiChatImage { Path = path, Name = name, Utc = utc, Context = context }); bytes += info.Length;
                        if (found.Count == 3) break;
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
                }
                found.Reverse(); return found.ToArray();
            }
        }
        public string[] RecentSummaries(int limit = 3)
        {
            lock (gate)
            {
                return AiTaskJournal.RecentSummaries(Path.Combine(CurrentDirectory, "tasks"),
                    Math.Max(1, Math.Min(limit, 5))).ToArray();
            }
        }
        private void CreateInternal()
        {
            var chat = new AiChatInfo { Id = Guid.NewGuid().ToString("N"), Title = "对话 " + (chats.Count + 1), CreatedUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture) };
            Directory.CreateDirectory(DirectoryFor(chat)); SaveMetadata(chat); chats.Add(chat);
        }
        private void Append(AiChatInfo chat, string role, string text, string image, string imageName)
        {
            string line = JsonConvert.SerializeObject(new { utc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture), role, text = text ?? "", image, imageName });
            using (var stream = new FileStream(Path.Combine(DirectoryFor(chat), "messages.jsonl"), FileMode.Append, FileAccess.Write, FileShare.Read))
            using (var writer = new StreamWriter(stream, Utf8)) { writer.WriteLine(line); writer.Flush(); stream.Flush(true); }
        }
        private void SaveMetadata(AiChatInfo chat) => AtomicWrite(Path.Combine(DirectoryFor(chat), "chat.json"), JsonConvert.SerializeObject(chat, Formatting.Indented));
        private void WriteActive() => AtomicWrite(Path.Combine(root, "active.txt"), Active.Id);
        internal static void AtomicWrite(string path, string value)
        {
            string temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temp, value, Utf8);
                if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
