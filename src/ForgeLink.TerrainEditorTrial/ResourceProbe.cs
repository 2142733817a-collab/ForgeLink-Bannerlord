using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Xml;
using TaleWorlds.Engine;
using Path = System.IO.Path;

namespace ForgeLink.TerrainEditorTrial
{
    // Development-only: exercise the shipped filter with the real editor's
    // registered resources against a separate, disposable scene-file copy.
    internal static class ResourceProbe
    {
        public static object PrepareSkippedOriginal(string root, Action<string> log)
        {
            var assembly = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "ForgeLink.Editor");
            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            string source = Path.Combine(root, "Modules", "ForgeLinkTerrainTrial", "SceneObj", "forgelink_trial_scene", "scene.xscene");
            string original = Path.Combine(root, "resource-pair.original.xscene");
            var doc = new XmlDocument { XmlResolver = null }; doc.Load(source);
            var target = doc.SelectSingleNode("/scene/entities/game_entity[@prefab='wooden_platform_c' and transform/@position='302.448, 195.196, -0.270']") as XmlElement;
            if (target == null) throw new InvalidOperationException("Expected test prefab does not exist.");
            const string missingScript = "ForgeLinkMissingScriptTest759812";
            var scriptsNode = doc.CreateElement("scripts"); var scriptNode = doc.CreateElement("script");
            scriptNode.SetAttribute("name", missingScript); scriptsNode.AppendChild(scriptNode); target.AppendChild(scriptsNode);
            doc.Save(source); File.Copy(source, original);
            var mapType = assembly.GetType("ForgeLink.Editor.PublishedMap", true); var map = Activator.CreateInstance(mapType, true);
            void Set(string name, object value) => mapType.GetField(name).SetValue(map, value);
            Set("LocalScene", "forgelink_trial_scene"); Set("SceneFile", source); Set("OriginalSceneFile", original);
            using (var sha = SHA256.Create()) Set("OriginalSceneSha256", BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(original))).Replace("-", "").ToLowerInvariant());
            Set("ManagedScripts", new[] { missingScript });
            var knownScripts = (HashSet<string>)assembly.GetType("ForgeLink.Editor.ManagedScriptCatalog", true).GetMethod("Capture", flags).Invoke(null, null);
            var meshExists = (Func<string, bool>)Delegate.CreateDelegate(typeof(Func<string, bool>),
                assembly.GetType("ForgeLink.Editor.PrefabMeshCatalog", true).GetMethod("Exists", flags));
            var report = assembly.GetType("ForgeLink.Editor.DownloadedSceneFilter", true).GetMethod("Prepare", flags).Invoke(null,
                new object[] { map, new Func<string, bool>(GameEntity.PrefabExists), true, new Func<string, bool>(knownScripts.Contains), meshExists });
            int count = (int)report.GetType().GetField("SkippedObjects").GetValue(report);
            if (count != 1) throw new InvalidOperationException("Expected exactly one unavailable prefab in paired copy; got " + count);
            log("guest filtered one original prefab with an unavailable test script");
            return report;
        }

        public static void Run(Scene scene, string root, Action<string> log)
        {
            var assembly = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "ForgeLink.Editor");
            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            var meshCatalog = assembly.GetType("ForgeLink.Editor.PrefabMeshCatalog", true);
            var scripts = assembly.GetType("ForgeLink.Editor.ManagedScriptCatalog", true);
            var meshesExist = (Func<string, bool>)Delegate.CreateDelegate(typeof(Func<string, bool>), meshCatalog.GetMethod("Exists", flags));
            var knownScripts = (HashSet<string>)scripts.GetMethod("Capture", flags).Invoke(null, null);
            const string missingPrefab = "forgelink_missing_prefab_test_759812";
            const string missingMesh = "forgelink_missing_mesh_test_759812";
            const string missingScript = "ForgeLinkMissingScriptTest759812";
            if (!GameEntity.PrefabExists("merchandise_gold") || GameEntity.PrefabExists(missingPrefab))
                throw new InvalidOperationException("Real prefab registry returned an unexpected result.");
            if (!meshesExist("merchandise_gold") || meshesExist(missingMesh))
                throw new InvalidOperationException("Real mesh registry returned an unexpected result.");
            if (knownScripts.Count == 0 || knownScripts.Contains(missingScript))
                throw new InvalidOperationException("Real script registry returned an unexpected result.");
            var entities = new List<GameEntity>(); scene.GetEntities(ref entities);
            var gold = entities.FirstOrDefault(x => x != null && x.Pointer != UIntPtr.Zero && x.GetPrefabName() == "merchandise_gold");
            if (gold == null) throw new InvalidOperationException("Native probe entity was not found.");
            var required = (string[])meshCatalog.GetMethod("Requirements", flags).Invoke(null, new object[] { gold });
            if (!required.Contains("merchandise_gold")) throw new InvalidOperationException("Loaded prefab did not report its actual model.");
            log("real resource registry: scripts=" + knownScripts.Count + "; model=" + string.Join(",", required));

            string source = Path.Combine(root, "Modules", "ForgeLinkTerrainTrial", "SceneObj", "forgelink_trial_scene", "scene.xscene");
            string original = Path.Combine(root, "resource-probe.original.xscene");
            string destination = Path.Combine(root, "resource-probe.filtered.xscene");
            var doc = new XmlDocument { XmlResolver = null }; doc.Load(source);
            var parent = doc.SelectSingleNode("/scene/entities") ?? throw new InvalidOperationException("No scene entities.");
            var add = doc.CreateDocumentFragment();
            add.InnerXml = "<game_entity prefab='" + missingPrefab + "'><transform position='900, 900, 1'/></game_entity>" +
                "<game_entity prefab='merchandise_gold'><transform position='901, 900, 1'/><scripts><script name='" + missingScript + "'/></scripts></game_entity>" +
                "<game_entity prefab='merchandise_gold'><transform position='902, 900, 1'/><components><meta_mesh_component name='" + missingMesh + "'/></components></game_entity>";
            parent.AppendChild(add); doc.Save(original); File.Copy(original, destination);
            var publishedType = assembly.GetType("ForgeLink.Editor.PublishedMap", true);
            var map = Activator.CreateInstance(publishedType, true);
            void Set(string name, object value) => publishedType.GetField(name).SetValue(map, value);
            Set("LocalScene", "forgelink_trial_scene"); Set("SceneFile", destination); Set("OriginalSceneFile", original);
            byte[] initial = File.ReadAllBytes(original);
            using (var sha = SHA256.Create()) Set("OriginalSceneSha256", BitConverter.ToString(sha.ComputeHash(initial)).Replace("-", "").ToLowerInvariant());
            Set("ManagedScripts", new[] { missingScript });
            var filter = assembly.GetType("ForgeLink.Editor.DownloadedSceneFilter", true).GetMethod("Prepare", flags);
            var report = filter.Invoke(null, new object[] { map, new Func<string, bool>(GameEntity.PrefabExists), true,
                new Func<string, bool>(knownScripts.Contains), meshesExist });
            var reportType = report.GetType();
            int count = (int)reportType.GetField("SkippedObjects").GetValue(report);
            string[] badPrefabs = (string[])reportType.GetField("MissingPrefabs").GetValue(report);
            string[] badScripts = (string[])reportType.GetField("MissingScripts").GetValue(report);
            string[] badMeshes = (string[])reportType.GetField("MissingMeshes").GetValue(report);
            log("filtered=" + count + "; prefabs=" + string.Join(",", badPrefabs) + "; scripts=" + string.Join(",", badScripts) + "; meshes=" + string.Join(",", badMeshes));
            if (count != 3 || !badPrefabs.SequenceEqual(new[] { missingPrefab }) ||
                !badScripts.SequenceEqual(new[] { missingScript }) || !badMeshes.SequenceEqual(new[] { missingMesh }))
                throw new InvalidOperationException("Filtering excluded unexpected scene content or missed a test resource.");
            if (!initial.SequenceEqual(File.ReadAllBytes(original))) throw new InvalidOperationException("Original scene copy changed.");
            var filtered = new XmlDocument { XmlResolver = null }; filtered.Load(destination);
            if (filtered.SelectNodes("/scene/entities/game_entity").Count != doc.SelectNodes("/scene/entities/game_entity").Count - 3)
                throw new InvalidOperationException("The number of filtered root entities is incorrect.");
        }
    }
}
