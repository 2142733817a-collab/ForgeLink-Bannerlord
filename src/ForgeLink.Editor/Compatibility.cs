using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Xml;
using ForgeLink.Protocol;

namespace ForgeLink.Editor
{
    internal static class Compatibility
    {
        public static void Check()
        {
            var gameRoot = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", ".."));
            CheckAt(gameRoot);
        }
        public static void CheckAt(string gameRoot)
        {
            string manifest = Path.Combine(gameRoot, "Modules", "Native", "SubModule.xml");
            var document = new XmlDocument { XmlResolver = null };
            using (var reader = XmlReader.Create(manifest, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                document.Load(reader);
            string actual = document.SelectSingleNode("/Module/Version")?.Attributes?["value"]?.Value;
            if (!string.Equals(actual, VersionInfo.GameVersion, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("需要 Bannerlord " + VersionInfo.GameVersion + "；当前版本：" + (actual ?? "未知"));
            string steamApps = Path.GetFullPath(Path.Combine(gameRoot, "..", ".."));
            string kitManifest = Path.Combine(steamApps, "appmanifest_1393600.acf");
            if (!File.Exists(kitManifest)) throw new InvalidOperationException("无法验证 Steam Modding Kit 版本；此版本仅支持已验证的 Steam Modding Kit。");
            var match = Regex.Match(File.ReadAllText(kitManifest), "\"buildid\"\\s*\"([0-9]+)\"", RegexOptions.IgnoreCase);
            if (!match.Success || match.Groups[1].Value != VersionInfo.SteamKitBuild)
                throw new InvalidOperationException("Modding Kit 构建版本不匹配；需要已验证的构建 " + VersionInfo.SteamKitBuild + "。");
        }
    }
}
