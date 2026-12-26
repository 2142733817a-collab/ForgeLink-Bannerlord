using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace ForgeLink.Editor
{
    // The secret is separate from chat metadata, transcripts and task journals.
    // DPAPI ties it to this Windows user, chat and configured API endpoint.
    internal static class AiApiKeyStore
    {
        private const string FileName = "api-key.dpapi";
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        internal static string NormalizeEndpoint(string endpoint)
        {
            if (!Uri.TryCreate((endpoint ?? "").Trim(), UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)) ||
                !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
                throw new ArgumentException("API 服务地址无效。");
            return uri.AbsoluteUri.TrimEnd('/');
        }

        internal static bool SameEndpoint(string first, string second)
        {
            try { return string.Equals(NormalizeEndpoint(first), NormalizeEndpoint(second), StringComparison.Ordinal); }
            catch (ArgumentException) { return false; }
        }

        private static string PathFor(string directory, string chatId)
        {
            if (!Guid.TryParseExact(chatId, "N", out _) || Path.GetFileName(Path.GetFullPath(directory)) != chatId)
                throw new InvalidDataException("对话密钥目录无效。");
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("对话密钥目录不能是链接。");
            string path = Path.Combine(directory, FileName);
            if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("对话密钥文件不能是链接。");
            return path;
        }

        private static byte[] Entropy(string chatId, string endpoint) =>
            Utf8.GetBytes("ForgeLink API key v1\0" + chatId + "\0" + NormalizeEndpoint(endpoint));

        internal static void Save(string directory, string chatId, string endpoint, string secret)
        {
            string path = PathFor(directory, chatId);
            if (string.IsNullOrWhiteSpace(secret)) { if (File.Exists(path)) File.Delete(path); return; }
            if (secret.Length > 8192 || secret.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
                throw new ArgumentException("API 密钥格式无效。");
            byte[] clear = Utf8.GetBytes(secret);
            try
            {
                byte[] encrypted = ProtectedData.Protect(clear, Entropy(chatId, endpoint), DataProtectionScope.CurrentUser);
                AiChatStore.AtomicWrite(path, Convert.ToBase64String(encrypted));
            }
            finally { Array.Clear(clear, 0, clear.Length); }
        }

        internal static string Load(string directory, string chatId, string endpoint)
        {
            string path = PathFor(directory, chatId);
            if (!File.Exists(path)) return null;
            if (new FileInfo(path).Length > 128 * 1024) throw new InvalidDataException("对话密钥文件过大。");
            byte[] encrypted = Convert.FromBase64String(File.ReadAllText(path, Utf8));
            byte[] clear = ProtectedData.Unprotect(encrypted, Entropy(chatId, endpoint), DataProtectionScope.CurrentUser);
            try { return Utf8.GetString(clear); }
            finally { Array.Clear(clear, 0, clear.Length); }
        }

        internal static void Clear(string directory, string chatId)
        {
            string path = PathFor(directory, chatId);
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
