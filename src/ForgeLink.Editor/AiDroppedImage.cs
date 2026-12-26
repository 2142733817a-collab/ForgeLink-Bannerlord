using System;
using System.IO;

namespace ForgeLink.Editor
{
    // QLineEdit accepts local-file drops as file: URLs. Extract only the newly
    // inserted URL; keep any existing message text around it intact.
    internal static class AiDroppedImage
    {
        internal static bool TryExtract(string before, string after, out string message, out string path)
        {
            before = before ?? ""; after = after ?? ""; message = after; path = null;
            if (before == after) return false;
            int start = 0;
            while (start < before.Length && start < after.Length && before[start] == after[start]) start++;
            int oldEnd = before.Length, newEnd = after.Length;
            while (oldEnd > start && newEnd > start && before[oldEnd - 1] == after[newEnd - 1]) { oldEnd--; newEnd--; }
            string inserted = after.Substring(start, newEnd - start).Trim();
            if (!inserted.StartsWith("file://", StringComparison.OrdinalIgnoreCase) ||
                !Uri.TryCreate(inserted, UriKind.Absolute, out var uri) || !uri.IsFile) return false;
            string local = uri.LocalPath;
            string extension = Path.GetExtension(local).ToLowerInvariant();
            if (extension != ".png" && extension != ".jpg" && extension != ".jpeg" && extension != ".webp") return false;
            message = after.Remove(start, newEnd - start); path = local; return true;
        }
    }
}
