using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ForgeLink.Editor
{
    // The room code is a bearer credential. Never log it or transmit it to third-party services.
    internal sealed class SteamRoomCode
    {
        public ulong HostId { get; private set; }
        public string Secret { get; private set; }
        public string Value { get; private set; }
        public static SteamRoomCode Create(ulong hostId)
        {
            if (hostId == 0) throw new ArgumentException("Steam 账号不可用");
            var bytes = new byte[24];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            string secret = Url(bytes);
            string payload = "FL4-" + hostId.ToString(CultureInfo.InvariantCulture) + "-" + secret;
            return new SteamRoomCode { HostId = hostId, Secret = secret, Value = payload + "-" + Checksum(payload) };
        }
        public static SteamRoomCode Parse(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > 128) throw new ArgumentException("房间码无效");
            value = value.Trim();
            // Base64url itself permits '-', so split using fixed prefix and the last checksum delimiter.
            int first = value.IndexOf('-', 4), last = value.LastIndexOf('-');
            if (!value.StartsWith("FL4-", StringComparison.Ordinal) || first < 5 || last <= first + 1)
                throw new ArgumentException("房间码格式无效");
            var hostText = value.Substring(4, first - 4);
            var secret = value.Substring(first + 1, last - first - 1);
            var payload = value.Substring(0, last);
            if (!ulong.TryParse(hostText, NumberStyles.None, CultureInfo.InvariantCulture, out var hostId) || hostId == 0 ||
                hostText != hostId.ToString(CultureInfo.InvariantCulture) || secret.Length != 32 ||
                !IsUrl(secret) || value.Substring(last + 1) != Checksum(payload))
                throw new ArgumentException("房间码无效或输入有误");
            return new SteamRoomCode { HostId = hostId, Secret = secret, Value = value };
        }
        private static bool IsUrl(string s)
        {
            foreach (char c in s) if (!(c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9' || c == '-' || c == '_')) return false;
            return true;
        }
        private static string Checksum(string payload)
        {
            using (var hash = SHA256.Create())
            {
                var digest = hash.ComputeHash(Encoding.UTF8.GetBytes(payload));
                return BitConverter.ToString(digest, 0, 3).Replace("-", "").ToLowerInvariant();
            }
        }
        private static string Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
