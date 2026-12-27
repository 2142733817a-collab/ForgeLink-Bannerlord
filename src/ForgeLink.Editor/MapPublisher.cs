using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Xml;
using ForgeLink.Protocol;
using Newtonsoft.Json;

namespace ForgeLink.Editor
{
    internal sealed class PublishedMap
    {
        public string LocalScene;
        public string RoomScene;
        public string SceneFile;
        public string OriginalSceneFile;
        public string OriginalSceneSha256;
        public MissingPrefabReport MissingPrefabs = null;
        public string[] ManagedScripts;
        public PrefabResourceInfo[] PrefabResources;
    }

    // Publish a verified download under a unique local scene name. This never
    // replaces an existing scene or mutates the sender's original files.
    internal static class MapPublisher
    {
        public static PublishedMap Publish(DownloadedMap download, string moduleDirectory)
        {
            if (download == null || download.Manifest == null) throw new InvalidDataException("地图下载不完整");
            MapTransfer.ValidateManifest(download.Manifest);
            string stage = Path.GetFullPath(download.StagingDirectory).TrimEnd(Path.DirectorySeparatorChar);
            string module = Path.GetFullPath(moduleDirectory).TrimEnd(Path.DirectorySeparatorChar);
            EnsureDirectory(stage); EnsureDirectory(module);
            if (!File.Exists(Path.Combine(stage, ".forgelink-incoming"))) throw new InvalidDataException("地图下载标记不存在");
            EnsureToolModule(module);

            // Recheck every downloaded file before it can become an editor scene.
            foreach (var item in download.Manifest.Files)
            {
                string path = MapTransfer.SourcePath(stage, item, download.Manifest.Scene);
                var info = new FileInfo(path);
                if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0 || info.Length != item.Size)
                    throw new InvalidDataException("下载的地图文件不完整");
                using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    if (MapTransfer.Hash(input) != item.Sha256) throw new InvalidDataException("下载的地图文件校验失败");
            }

            string name = "forgelink_" + Guid.NewGuid().ToString("N");
            string original = download.Manifest.Scene;
            string sourceScene = Under(stage, "SceneObj", original);
            string sourceEdit = Under(stage, "SceneEditData", original);
            EnsureDirectory(sourceScene);
            MapTransfer.CheckFloraFile(sourceScene);
            if (Directory.Exists(sourceEdit)) EnsureDirectory(sourceEdit);
            string sceneParent = Under(module, "SceneObj"), editParent = Under(module, "SceneEditData");
            Directory.CreateDirectory(sceneParent); EnsureDirectory(sceneParent);
            if (Directory.Exists(sourceEdit)) { Directory.CreateDirectory(editParent); EnsureDirectory(editParent); }
            string destinationScene = Under(sceneParent, name), destinationEdit = Under(editParent, name);
            if (Directory.Exists(destinationScene) || File.Exists(destinationScene) || Directory.Exists(destinationEdit) || File.Exists(destinationEdit))
                throw new IOException("下载的地图名称冲突，请重试");

            // The editor indexes by scene name; use a fresh local identity so an
            // existing host-named map on this machine is never shadowed.
            string sceneXml = Under(sourceScene, "scene.xscene");
            var doc = new XmlDocument { XmlResolver = null };
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 64L * 1024 * 1024 };
            using (var reader = XmlReader.Create(sceneXml, settings)) doc.Load(reader);
            if (doc.DocumentElement == null || doc.DocumentElement.Name != "scene" || doc.DocumentElement.GetAttribute("name") != original)
                throw new InvalidDataException("下载的场景文件名称不匹配");
            doc.DocumentElement.SetAttribute("name", name);
            if (doc.DocumentElement.HasAttribute("unique_token")) doc.DocumentElement.SetAttribute("unique_token", "{" + Guid.NewGuid().ToString("D").ToUpperInvariant() + "}");
            doc.Save(sceneXml);

            bool movedEdit = false, movedScene = false, madeOriginal = false, madeMetadata = false;
            bool madeSceneMarker = false, madeEditMarker = false;
            string originalPath = null, metadataPath = null, sceneMarker = null, editMarker = null;
            string cleanupToken = Guid.NewGuid().ToString("N");
            try
            {
                if (Directory.Exists(sourceEdit)) { Directory.Move(sourceEdit, destinationEdit); movedEdit = true; }
                Directory.Move(sourceScene, destinationScene); movedScene = true;
                sceneMarker = Under(destinationScene, TemporaryMaps.Marker);
                using (var file = new FileStream(sceneMarker, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(file)) { writer.Write(cleanupToken); madeSceneMarker = true; }
                if (movedEdit)
                {
                    editMarker = Under(destinationEdit, TemporaryMaps.Marker);
                    using (var file = new FileStream(editMarker, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    using (var writer = new StreamWriter(file)) { writer.Write(cleanupToken); madeEditMarker = true; }
                }
                string metadataParent = Under(module, "ModuleData", "ForgeLinkDownloaded");
                Directory.CreateDirectory(metadataParent); EnsureDirectory(metadataParent);
                metadataPath = Under(metadataParent, name + ".json");
                originalPath = Under(metadataParent, name + ".original.xscene");
                using (var input = File.OpenRead(Under(destinationScene, "scene.xscene")))
                using (var originalCopy = new FileStream(originalPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { madeOriginal = true; input.CopyTo(originalCopy); }
                string originalHash;
                using (var input = File.OpenRead(originalPath)) originalHash = MapTransfer.Hash(input);
                using (var file = new FileStream(metadataPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(file))
                { madeMetadata = true; writer.Write(JsonConvert.SerializeObject(new { version = 2, localScene = name, roomScene = original,
                    temporary = true, cleanupRequested = false, cleanupToken, ownerPid = Process.GetCurrentProcess().Id,
                    ownerStartTicks = Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks,
                    originalSceneSha256 = originalHash, managedScripts = download.Manifest.ManagedScripts,
                    prefabResources = download.Manifest.PrefabResources, files = download.Manifest.Files }, Newtonsoft.Json.Formatting.Indented)); }
                return new PublishedMap { LocalScene = name, RoomScene = original, SceneFile = Under(destinationScene, "scene.xscene"),
                    OriginalSceneFile = originalPath, OriginalSceneSha256 = originalHash, ManagedScripts = download.Manifest.ManagedScripts?.ToArray(),
                    PrefabResources = download.Manifest.PrefabResources?.ToArray() };
            }
            catch
            {
                // Both moves are reversible and restricted to the two fresh,
                // validated directories created by this call.
                if (madeSceneMarker && File.Exists(sceneMarker)) File.Delete(sceneMarker);
                if (madeEditMarker && File.Exists(editMarker)) File.Delete(editMarker);
                if (movedScene && Directory.Exists(destinationScene) && !Directory.Exists(sourceScene)) Directory.Move(destinationScene, sourceScene);
                if (movedEdit && Directory.Exists(destinationEdit) && !Directory.Exists(sourceEdit)) Directory.Move(destinationEdit, sourceEdit);
                if (madeMetadata && File.Exists(metadataPath)) File.Delete(metadataPath);
                if (madeOriginal && File.Exists(originalPath)) File.Delete(originalPath);
                throw;
            }
        }

        private static string Under(string parent, params string[] children)
        {
            string root = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string path = Path.GetFullPath(children.Aggregate(root, Path.Combine));
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("地图路径越界");
            return path;
        }
        private static void EnsureDirectory(string path)
        {
            if (!Directory.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("地图目录不存在或包含链接");
        }
        private static void EnsureToolModule(string module)
        {
            string xml = Path.Combine(module, "SubModule.xml");
            var doc = new XmlDocument { XmlResolver = null };
            using (var reader = XmlReader.Create(xml, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1024 * 1024 })) doc.Load(reader);
            if (doc.SelectSingleNode("/Module/Id")?.Attributes?["value"]?.Value != "ForgeTools")
                throw new IOException("下载目标不是 ForgeTools 模组");
        }
    }
}
