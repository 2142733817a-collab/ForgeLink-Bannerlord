using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;

internal static class Program
{
    private static void Main()
    {
        string root = Path.Combine(Path.GetTempPath(), "ForgeLinkKeyFramework_" + Guid.NewGuid().ToString("N"));
        string chat = Guid.NewGuid().ToString("N"), directory = Path.Combine(root, chat);
        const string endpoint = "https://example.invalid/v1", secret = "framework-test-secret-52013";
        Directory.CreateDirectory(directory);
        try
        {
            var profile = Assembly.Load("ForgeTools.Editor").GetType("ForgeLink.Editor.Config", true)
                .GetMethod("ProfileDirectory", BindingFlags.Static | BindingFlags.NonPublic);
            var documents = Path.Combine(root, "Documents");
            var parent = Path.Combine(documents, "Mount and Blade II Bannerlord");
            string previous = Path.Combine(parent, "ForgeLink"), current = Path.Combine(parent, "ForgeTools");
            string Active() => (string)profile.Invoke(null, new object[] { documents });
            if (Active() != current || Directory.Exists(parent)) throw new Exception("Unexpected new profile");
            Directory.CreateDirectory(previous);
            if (Active() != previous || Directory.Exists(current)) throw new Exception("Previous records were hidden");
            Directory.CreateDirectory(current);
            if (Active() != current || !Directory.Exists(previous)) throw new Exception("Ambiguous profile choice");
            Console.WriteLine("PASS: new, existing and coexisting local profile folders");
            var type = Assembly.Load("ForgeTools.Editor").GetType("ForgeLink.Editor.AiApiKeyStore", true);
            var save = type.GetMethod("Save", BindingFlags.Static | BindingFlags.NonPublic);
            var load = type.GetMethod("Load", BindingFlags.Static | BindingFlags.NonPublic);
            save.Invoke(null, new object[] { directory, chat, endpoint, secret });
            string encrypted = File.ReadAllText(Path.Combine(directory, "api-key.dpapi"));
            if (encrypted.Contains(secret)) throw new Exception("Key was saved in plaintext.");
            byte[] entropy = Encoding.UTF8.GetBytes("ForgeLink API key v1\0" + chat + "\0" + endpoint);
            byte[] clear = ProtectedData.Unprotect(Convert.FromBase64String(encrypted), entropy, DataProtectionScope.CurrentUser);
            if (Encoding.UTF8.GetString(clear) != secret) throw new Exception("Actual editor assembly did not use current-user DPAPI.");
            Array.Clear(clear, 0, clear.Length);
            if ((string)load.Invoke(null, new object[] { directory, chat, endpoint }) != secret)
                throw new Exception("Actual editor assembly failed to reload its credential.");
            var shared = Assembly.Load("ForgeTools.Editor").GetType("ForgeLink.Editor.AiSharedApiStore", true);
            shared.GetMethod("Save", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { root, endpoint, secret, "model", true });
            string sharedPath = Array.Find(Directory.GetFiles(Path.Combine(root, "api-services"), "*.json"), value => Path.GetFileName(value) != "default.json");
            var sharedData = JObject.Parse(File.ReadAllText(sharedPath));
            if (sharedData.ToString().Contains(secret)) throw new Exception("Shared API key was saved in plaintext.");
            byte[] sharedEntropy = Encoding.UTF8.GetBytes("ForgeLink shared API key v1\0" + endpoint);
            byte[] sharedClear = ProtectedData.Unprotect(Convert.FromBase64String((string)sharedData["ProtectedKey"]), sharedEntropy, DataProtectionScope.CurrentUser);
            if (Encoding.UTF8.GetString(sharedClear) != secret) throw new Exception("Shared credential is not protected for the current Windows user.");
            Array.Clear(sharedClear, 0, sharedClear.Length);
            var loaded = shared.GetMethod("LoadDefault", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { root });
            if ((string)loaded.GetType().GetProperty("Key").GetValue(loaded) != secret) throw new Exception("Shared default could not be reloaded.");
            Console.WriteLine("PASS: released .NET Framework editor assembly stores and reloads per-chat and shared current-user DPAPI credentials");
        }
        finally
        {
            string full = Path.GetFullPath(root), parent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
            if (Directory.Exists(full) && string.Equals(Path.GetDirectoryName(full), parent, StringComparison.OrdinalIgnoreCase) &&
                Path.GetFileName(full).StartsWith("ForgeLinkKeyFramework_", StringComparison.Ordinal)) Directory.Delete(full, true);
        }
    }
}
