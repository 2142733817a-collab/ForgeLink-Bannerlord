#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace ForgeLink.Protocol
{
    // The list is only an availability catalogue, never executable code.
    internal static class ManagedScriptCatalogWire
    {
        public const int MaxNames = 8192;
        public const int MaxNameLength = 128;
        private const int MaxDecodedBytes = 1024 * 1024;
        private const int MaxEncodedChars = 24000;
        public static bool ValidName(string name) => !string.IsNullOrWhiteSpace(name) && name.Length <= MaxNameLength &&
            name.All(c => c >= 32 && c != 127 && c != '\n' && c != '\r');
        // Prefab names may contain Chinese and other Unicode letters/digits.
        // Both the editor and room validate them using exactly the same rule.
        public static bool ValidPrefabName(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > MaxNameLength) return false;
            foreach (char c in name)
                if (!char.IsLetterOrDigit(c) && c != '_' && c != '-' && c != '.') return false;
            return true;
        }
        public static void Validate(IEnumerable<string> names)
        {
            if (names == null) throw new InvalidDataException("脚本资源清单无效。");
            var unique = new HashSet<string>(StringComparer.Ordinal); int total = 0;
            foreach (string name in names)
            {
                if (!ValidName(name) || !unique.Add(name) || unique.Count > MaxNames) throw new InvalidDataException("脚本资源清单无效。");
                total = checked(total + Encoding.UTF8.GetByteCount(name) + 1);
                if (total > MaxDecodedBytes) throw new InvalidDataException("脚本资源清单过大。");
            }
        }
        public static string Encode(IEnumerable<string> names)
        {
            var ordered = names.Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray();
            Validate(ordered);
            byte[] input = Encoding.UTF8.GetBytes(string.Join("\n", ordered));
            using (var output = new MemoryStream())
            {
                using (var compressed = new GZipStream(output, CompressionLevel.Optimal, true)) compressed.Write(input, 0, input.Length);
                string encoded = Convert.ToBase64String(output.ToArray());
                if (encoded.Length > MaxEncodedChars) throw new InvalidDataException("脚本资源清单过大。");
                return encoded;
            }
        }
        public static string[] Decode(string encoded)
        {
            if (encoded == null) return null;
            if (encoded.Length > MaxEncodedChars) throw new InvalidDataException("脚本资源清单过大。");
            byte[] bytes;
            try { bytes = Convert.FromBase64String(encoded); } catch (FormatException) { throw new InvalidDataException("脚本资源清单格式无效。"); }
            using (var source = new MemoryStream(bytes, false))
            using (var gzip = new GZipStream(source, CompressionMode.Decompress))
            using (var output = new MemoryStream())
            {
                var buffer = new byte[8192]; int count;
                while ((count = gzip.Read(buffer, 0, buffer.Length)) != 0)
                {
                    if (output.Length > MaxDecodedBytes - count) throw new InvalidDataException("脚本资源清单过大。");
                    output.Write(buffer, 0, count);
                }
                string value = new UTF8Encoding(false, true).GetString(output.ToArray());
                var names = value.Length == 0 ? Array.Empty<string>() : value.Split('\n');
                Validate(names); return names;
            }
        }
    }
}
