using System;
using System.IO;
using System.Security.Cryptography;
using System.Xml;

namespace ForgeLink.Editor
{
    // This is the exact Native preset used in the isolated editor trials.
    // Any changed or overridden template must be revalidated before use.
    internal static class AiScatterPreset
    {
        public const string Name = "flora_habitat_a";
        private const string TerrainMaterialsHash = "BA8A78693C9DF8FE09F95B6BD17D5A637D611AFFCACA5EBD4697733B4A63A497";
        public static readonly string[] Kinds = { "flora_grass_a_non_shadow", "flora_green__mix", "flora_plant__mix", "tree_high__mix", "flora_green__mix_flower" };
        public const float MaximumScale = 1.75f;

        public static void Verify(string modulesRoot)
        {
            string root = Path.GetFullPath(modulesRoot ?? "");
            string native = Path.Combine(root, "Native", "ModuleData", "terrain_materials.xml");
            var file = new FileInfo(native); file.Refresh();
            if (!file.Exists || file.Length < 1 || file.Length > 4L * 1024 * 1024)
                throw new InvalidOperationException("无法读取已验证的原版散射模板。");
            long length = file.Length, modified = file.LastWriteTimeUtc.Ticks;
            string hash;
            using (var sha = SHA256.Create()) using (var stream = File.OpenRead(native))
                hash = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
            file.Refresh();
            if (!file.Exists || file.Length != length || file.LastWriteTimeUtc.Ticks != modified || hash != TerrainMaterialsHash)
                throw new InvalidOperationException("原版散射模板与已验证版本不同，暂不能创建。");
            int modules = 0;
            foreach (string module in Directory.EnumerateDirectories(root))
            {
                if (++modules > 512) throw new InvalidOperationException("模块过多，无法确认散射模板归属。");
                if (string.Equals(Path.GetFileName(module), "Native", StringComparison.OrdinalIgnoreCase)) continue;
                string path = Path.Combine(module, "ModuleData", "terrain_materials.xml");
                var other = new FileInfo(path); other.Refresh(); if (!other.Exists) continue;
                if (other.Length < 1 || other.Length > 4L * 1024 * 1024) throw new InvalidOperationException("无法确认其他模块是否覆盖散射模板。");
                var doc = new XmlDocument { XmlResolver = null };
                using (var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null, MaxCharactersInDocument = 4L * 1024 * 1024 })) doc.Load(reader);
                var entries = doc.SelectNodes("/terrain_materials/terrain_material");
                if (entries == null) throw new InvalidOperationException("无法确认其他模块是否覆盖散射模板。");
                foreach (XmlElement entry in entries)
                    if (string.Equals(entry.GetAttribute("name"), Name, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("其他模块也定义了同名散射模板，无法确认加载的是哪一份。");
            }
        }
    }
}
