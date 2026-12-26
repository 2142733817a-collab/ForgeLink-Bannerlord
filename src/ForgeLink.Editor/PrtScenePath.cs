using System;
using System.IO;
using System.Xml;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;
using Path = System.IO.Path;

namespace ForgeLink.Editor
{
    // All paths used by a bake, its undo and mission preview are based on
    // the same <module directory>/SceneObj/<name>/scene.xscene identity.
    internal sealed class PrtScenePath
    {
        internal const string Preview = "temp_mission_scene";
        internal readonly string Name, Module, Folder, Xml;
        internal static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;
        internal static string Bin { get;
#if FORGELINK_PRT_TESTS
            set;
#endif
        } = AppDomain.CurrentDomain.BaseDirectory;
        internal static string Modules => Path.GetFullPath(Path.Combine(Bin, "..", "..", "Modules"));

        private PrtScenePath(string directory, string name)
        {
            Module = directory;
            Name = name;
            Folder = Path.Combine(directory, "SceneObj", name);
            Xml = Path.Combine(Folder, "scene.xscene");
        }

        internal static bool Valid(string part) =>
            !string.IsNullOrWhiteSpace(part) && part != "." && part != ".." &&
            part == part.TrimEnd(' ', '.') && part.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
            !Same.Equals(part, "__default_new_editor_scene_");

        internal static string Full(string raw, string bin)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string value = raw.Replace('/', Path.DirectorySeparatorChar);
            if (value.StartsWith(@"$BASE\", StringComparison.OrdinalIgnoreCase))
                value = Path.Combine(bin, "..", "..", value.Substring(6));
            else if (value.StartsWith(@"Modules\", StringComparison.OrdinalIgnoreCase))
                value = Path.Combine(bin, "..", "..", value);
            else if (!Path.IsPathRooted(value))
                value = Path.Combine(bin, value);
            return Path.GetFullPath(value).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        internal static PrtScenePath FromModule(string name, string raw)
        {
            if (!Valid(name) || string.IsNullOrWhiteSpace(raw)) return null;
            var module = Full(raw, Bin);
            if (!Same.Equals(Path.GetDirectoryName(module), Modules) && !PrtModules.Registered(module)) return null;
            return Open(module, name);
        }

        internal static PrtScenePath FromIndex(string name, string raw)
        {
            if (!Valid(name) || string.IsNullOrWhiteSpace(raw)) return null;
            string folder = Full(raw, Bin);
            if (Same.Equals(Path.GetFileName(folder), "scene.xscene")) folder = Path.GetDirectoryName(folder);
            if (!Same.Equals(Path.GetFileName(folder), name)) return null;
            string parent = Path.GetDirectoryName(folder);
            if (!Same.Equals(Path.GetFileName(parent), "SceneObj")) return null;
            return FromModule(name, Path.GetDirectoryName(parent));
        }

        internal static PrtScenePath Indexed(string name)
        {
            return Valid(name) && Utilities.TryGetFullFilePathOfScene(name, out var raw)
                ? FromIndex(name, raw) : null;
        }

        internal static PrtScenePath Direct(string name, string raw)
        {
            if (Same.Equals(name, Preview)) return null;
            if (Valid(raw))
            {
                // Accept a bare ID only when it resolves to the same scene
                // as the engine. Do not guess from similarly named folders.
                var directory = PrtModules.ById(raw);
                var map = directory == null ? null : Indexed(name);
                return map != null && map.Is(directory, name) ? map : null;
            }
            return FromModule(name, raw) ?? FromIndex(name, raw);
        }

        // After "Start Mission", MBEditor._editorScene can still refer to
        // the old Native object. The view owns the newly opened editable
        // scene, including its current entities, lights and terrain.
        internal static Scene Visible()
        {
            if (!MBEditor.IsEditModeOn || MBEditor.IsEditorMissionOn()) return null;
            var view = MBEditor.GetEditorSceneView();
            if (view == null || view.Pointer == UIntPtr.Zero) return null;
            var scene = view.GetScene();
            return scene != null && scene.Pointer != UIntPtr.Zero ? scene : null;
        }

        internal static PrtScenePath Resolve(Scene scene)
        {
            if (scene == null || scene.Pointer == UIntPtr.Zero) return null;
            var name = scene.GetName();
            var map = Direct(name, scene.GetModulePath());
            if (map == null) return null;
            var old = MBEditor._editorScene;
            if (old == null || old.Pointer != scene.Pointer)
            {
                var indexed = Indexed(name);
                if (indexed == null || !map.Is(indexed.Module, indexed.Name))
                    throw new InvalidOperationException("视口和地图索引指向不同文件，请检查同名地图。");
            }
            return map;
        }

        internal static PrtScenePath Require(Scene scene)
        {
            if (MBEditor.IsEditorMissionOn()) throw new InvalidOperationException("请先退出任务，返回编辑模式。");
            if (scene == null || scene.Pointer == UIntPtr.Zero)
                throw new InvalidOperationException("编辑视口正在切换，请等地图显示后再试。");
            var map = Resolve(scene);
            if (map != null) return map;
            string name = scene.GetName();
            if (!Valid(name)) throw new InvalidOperationException("新地图请先用编辑器「文件 → 另存为」保存到本地模组。");
            Log.FileOnly("GPU 未绑定地图 " + name + " module=" + scene.GetModulePath());
            throw new InvalidOperationException("无法确认当前地图的模组目录，未写入光照。请检查地图文件。");
        }

        private static PrtScenePath Open(string directory, string name)
        {
            if (!Valid(Path.GetFileName(directory))) return null;
            var map = new PrtScenePath(directory, name);
            if (!File.Exists(map.Xml)) return null;
            // A registered workshop module can live outside the game's
            // Modules directory. Check its actual parents for redirection.
            for (var parent = Path.GetDirectoryName(directory); parent != null; parent = Path.GetDirectoryName(parent))
                if ((File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("不能通过目录联接或文件链接写入光照。");
            foreach (var path in new[] { directory, Path.GetDirectoryName(map.Folder), map.Folder, map.Xml })
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("不能通过目录联接或文件链接写入光照。");
            return map;
        }

        internal Guid Token()
        {
            using (var file = File.OpenRead(Xml))
            using (var r = XmlReader.Create(file, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
            {
                if (r.MoveToContent() != XmlNodeType.Element || r.Name != "scene" ||
                    !Same.Equals(r.GetAttribute("name"), Name)) return Guid.Empty;
                return Guid.TryParse(r.GetAttribute("unique_token"), out var token) ? token : Guid.Empty;
            }
        }

        internal bool Is(string directory, string name) => Same.Equals(Module, directory) && Same.Equals(Name, name);
    }
}
