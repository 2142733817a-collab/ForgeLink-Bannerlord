#nullable disable
using System;
using System.Globalization;
using System.Text;

namespace ForgeLink.Protocol
{
    // Restrict control characters and length before a persona name reaches a
    // room message or the editor's native text widgets. Preserve valid emoji.
    internal static class PlayerNames
    {
        public const int MaxLength = 64;
        public const string Fallback = "Steam 玩家";
        public static string Clean(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return Fallback;
            var result = new StringBuilder();
            for (int i = 0; i < value.Length && result.Length < MaxLength; i++)
            {
                char ch = value[i];
                if (char.IsHighSurrogate(ch))
                {
                    if (i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]) && result.Length + 2 <= MaxLength)
                    { result.Append(ch); result.Append(value[++i]); }
                    continue;
                }
                if (char.IsLowSurrogate(ch) || char.IsControl(ch) ||
                    char.GetUnicodeCategory(ch) == UnicodeCategory.Format ||
                    char.GetUnicodeCategory(ch) == UnicodeCategory.LineSeparator ||
                    char.GetUnicodeCategory(ch) == UnicodeCategory.ParagraphSeparator) continue;
                result.Append(ch);
            }
            string cleaned = result.ToString().Trim();
            return cleaned.Length == 0 ? Fallback : cleaned;
        }
    }
}
