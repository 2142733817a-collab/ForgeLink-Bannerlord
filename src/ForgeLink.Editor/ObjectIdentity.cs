using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace ForgeLink.Editor
{
    // The saved scene copies contain the same prefab and full transform but
    // generally have no persistent engine GUID. Restrict this key to exact,
    // unique roots; ambiguous keys must never identify a particular object.
    internal static class ObjectIdentity
    {
        public static string ForExisting(string roomScene, string prefab, float[] frame)
        {
            if (string.IsNullOrEmpty(roomScene) || string.IsNullOrEmpty(prefab) || frame == null || frame.Length != 12)
                throw new InvalidDataException("Existing object identity is incomplete.");
            using (var data = new MemoryStream())
            using (var writer = new BinaryWriter(data, new UTF8Encoding(false), true))
            using (var hash = SHA256.Create())
            {
                writer.Write("ForgeLink existing object v1"); writer.Write(roomScene); writer.Write(prefab);
                foreach (float value in frame)
                {
                    if (float.IsNaN(value) || float.IsInfinity(value) || Math.Abs(value) > 1000000)
                        throw new InvalidDataException("Existing object transform is invalid.");
                    writer.Write(value == 0 ? 0f : value);
                }
                writer.Flush();
                var digest = hash.ComputeHash(data.ToArray());
                var bytes = new byte[16]; Array.Copy(digest, bytes, bytes.Length);
                return new Guid(bytes).ToString("D");
            }
        }
    }
}
