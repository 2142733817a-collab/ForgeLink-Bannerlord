#nullable disable
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace ForgeLink.Protocol
{
    // Cross-process coordination between the local room's map download and
    // the editor's automatic save. A held ticket never crosses machines.
    internal static class SceneWriteGate
    {
        public static IDisposable TryEnter(string moduleDirectory, string scene)
        {
            if (string.IsNullOrWhiteSpace(moduleDirectory) || string.IsNullOrWhiteSpace(scene) ||
                scene == "." || scene == ".." || scene.IndexOfAny(new[] { '/', '\\' }) >= 0)
                throw new ArgumentException("Invalid scene gate identity.");
            string identity = Path.GetFullPath(moduleDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToUpperInvariant() + "|" + scene.ToUpperInvariant();
            string name;
            using (var hash = SHA256.Create())
                name = "ForgeLinkSceneWrite_" + BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(identity))).Replace("-", "");
            var semaphore = new Semaphore(1, 1, name);
            try
            {
                if (!semaphore.WaitOne(0)) { semaphore.Dispose(); return null; }
                return new Ticket(semaphore);
            }
            catch { semaphore.Dispose(); throw; }
        }
        private sealed class Ticket : IDisposable
        {
            private Semaphore semaphore;
            public Ticket(Semaphore value) { semaphore = value; }
            public void Dispose()
            {
                var value = Interlocked.Exchange(ref semaphore, null);
                if (value == null) return;
                try { value.Release(); }
                finally { value.Dispose(); }
            }
        }
    }
}
