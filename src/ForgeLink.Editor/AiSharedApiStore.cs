using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;

namespace ForgeLink.Editor
{
    internal sealed class AiSharedApiSettings
    {
        public string Endpoint { get; set; }
        public string Model { get; set; }
        public string ProtectedKey { get; set; }
        [JsonIgnore] public string Key { get; set; }
    }

    // The service settings are shared across conversations; the secret remains
    // encrypted for the current Windows user and bound to the exact API URL.
    internal static class AiSharedApiStore
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static string Folder(string root, bool create)
        {
            string folder = Path.Combine(root, "api-services");
            if (create) Directory.CreateDirectory(folder);
            if (Directory.Exists(folder) && (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("API 配置目录不能是链接。");
            return folder;
        }
        private static string EndpointFile(string root, string endpoint, bool create)
        {
            string normalized = AiApiKeyStore.NormalizeEndpoint(endpoint);
            byte[] hash;
            using (var sha = SHA256.Create()) hash = sha.ComputeHash(Utf8.GetBytes(normalized));
            string name = BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant() + ".json";
            return Path.Combine(Folder(root, create), name);
        }
        private static byte[] Entropy(string endpoint) => Utf8.GetBytes("ForgeLink shared API key v1\0" + AiApiKeyStore.NormalizeEndpoint(endpoint));
        private static string Read(string path)
        {
            if (!File.Exists(path)) return null;
            var info = new FileInfo(path);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || info.Length > 128 * 1024)
                throw new InvalidDataException("API 配置文件无效。");
            return File.ReadAllText(path, Utf8);
        }
        private static void Write(string path, string content)
        {
            if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("API 配置文件不能是链接。");
            AiChatStore.AtomicWrite(path, content);
        }
        internal static AiSharedApiSettings Load(string root, string endpoint)
        {
            string normalized = AiApiKeyStore.NormalizeEndpoint(endpoint);
            string json = Read(EndpointFile(root, normalized, false));
            if (json == null) return null;
            var settings = JsonConvert.DeserializeObject<AiSharedApiSettings>(json);
            if (settings == null || !AiApiKeyStore.SameEndpoint(settings.Endpoint, normalized) || settings.ProtectedKey == null ||
                (settings.Model ?? "").Length > 1000) throw new InvalidDataException("API 配置内容无效。");
            if (settings.ProtectedKey.Length == 0) settings.Key = "";
            else
            {
                byte[] clear = ProtectedData.Unprotect(Convert.FromBase64String(settings.ProtectedKey), Entropy(normalized), DataProtectionScope.CurrentUser);
                try { settings.Key = Utf8.GetString(clear); }
                finally { Array.Clear(clear, 0, clear.Length); }
            }
            return settings;
        }
        internal static AiSharedApiSettings LoadDefault(string root)
        {
            string json = Read(Path.Combine(Folder(root, false), "default.json"));
            if (json == null) return null;
            string endpoint = JsonConvert.DeserializeObject<string>(json);
            return Load(root, endpoint);
        }
        internal static void SetDefault(string root, string endpoint)
        {
            string normalized = AiApiKeyStore.NormalizeEndpoint(endpoint);
            Write(Path.Combine(Folder(root, true), "default.json"), JsonConvert.SerializeObject(normalized));
        }
        internal static void Save(string root, string endpoint, string key, string model, bool makeDefault)
        {
            string normalized = AiApiKeyStore.NormalizeEndpoint(endpoint);
            key = key ?? ""; model = model ?? "";
            if (key.Length > 8192 || key.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0 || model.Length > 1000)
                throw new ArgumentException("API 配置无效。");
            string encrypted = "";
            if (!string.IsNullOrWhiteSpace(key))
            {
                byte[] clear = Utf8.GetBytes(key);
                try { encrypted = Convert.ToBase64String(ProtectedData.Protect(clear, Entropy(normalized), DataProtectionScope.CurrentUser)); }
                finally { Array.Clear(clear, 0, clear.Length); }
            }
            string path = EndpointFile(root, normalized, true);
            Write(path, JsonConvert.SerializeObject(new AiSharedApiSettings { Endpoint = normalized, Model = model, ProtectedKey = encrypted }));
            if (makeDefault) SetDefault(root, normalized);
        }
    }
}
