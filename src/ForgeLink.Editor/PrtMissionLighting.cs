using System;
using System.IO;
using ForgeLink.Protocol;

namespace ForgeLink.Editor
{
    // Start Mission can put temp_mission_scene in any active module.
    // Several copies can even have the same unique_token.
    // The global index does not always follow the most recent editor save.
    internal static class PrtMissionLighting
    {
        private static PrtScenePath editorMap;
        private static Guid editorToken;
        private static PrtMissionTarget targets;
        private static IDisposable previewGate;
        private static string activeModule;
        internal static bool AwaitingScene { get; private set; }
        // Keep the original receipt name for Native PRTs from older versions.
        private static string Receipt(string module, bool atmosphere = false) =>
            Path.Combine(Config.DirectoryName, (atmosphere ? "preview-atmosphere-" : "preview-") +
            PrtFiles.Digest(System.Text.Encoding.UTF8.GetBytes(module.ToUpperInvariant())).Substring(0, 16) + ".txt");

        internal static void Remember(PrtScenePath map)
        {
            editorMap = null;
            targets = null;
            editorToken = Guid.Empty;
            if (map == null || PrtScenePath.Same.Equals(map.Name, PrtScenePath.Preview)) return;
            try
            {
                editorToken = map.Token();
                if (editorToken != Guid.Empty)
                {
                    targets = new PrtMissionTarget(map);
                    editorMap = map;
                }
            }
            catch (Exception ex) { Log.FileOnly("未能读取任务预览地图标识 " + ex.Message); }
        }

        internal static void Observe(TaleWorlds.Engine.Scene scene)
        {
            if (!AwaitingScene || scene == null || scene.Pointer == UIntPtr.Zero) return;
            try
            {
                if (!PrtScenePath.Same.Equals(scene.GetName(), PrtScenePath.Preview)) return;
                var raw = scene.GetModulePath();
                if (string.IsNullOrWhiteSpace(raw)) return;
                AwaitingScene = false;
                var actual = PrtScenePath.Valid(raw) ? PrtModules.ById(raw) : PrtScenePath.Full(raw, PrtScenePath.Bin);
                Log.FileOnly(PrtScenePath.Same.Equals(activeModule, actual) ?
                    "任务实机场景目录已核对 " + actual :
                    "任务实机场景与预览目录不同，未向其他目录补写。实际 " + raw + " 预览 " + activeModule);
            }
            catch (Exception e) { AwaitingScene = false; Log.FileOnly("核对任务实机场景失败 " + e.Message); }
        }

        private static void RemoveOwnedCopies(PrtScenePath preview)
        {
            // One locked file must not prevent the other from being released.
            void Remove(string file, bool atmosphere)
            {
                try { PrtFiles.RemovePreview(Path.Combine(preview.Folder, file), Receipt(preview.Module, atmosphere)); }
                catch (Exception ex) { Log.FileOnly("清理任务临时文件失败 " + file + " " + ex.Message); }
            }
            Remove("prt_data.bin", false);
            Remove("atmosphere.xml", true);
        }

        internal static void Release()
        {
            AwaitingScene = false;
            if (previewGate == null) return;
            try
            {
                // The index may already refer to another task on return.
                var preview = PrtScenePath.FromModule(PrtScenePath.Preview, activeModule);
                if (preview != null) RemoveOwnedCopies(preview);
            }
            catch (Exception ex) { Log.FileOnly("清理任务临时光照失败 " + ex.Message); }
            finally { previewGate.Dispose(); previewGate = null; activeModule = null; }
        }

        internal static void Prepare(string sceneName, bool replay)
        {
            if (replay || !PrtScenePath.Same.Equals(sceneName, PrtScenePath.Preview)) return;
            Release();
            var source = editorMap;
            IDisposable lease = null;
            string ownedModule = null;
            try
            {
                if (source == null || targets == null) { Log.FileOnly("任务预览未绑定源地图，未写入。"); return; }
                var preview = targets.Select(source, editorToken);
                if (preview == null)
                {
                    Log.FileOnly("任务预览无法唯一确定本次临时地图，请检查同名场景和地图标识。未写入。");
                    return;
                }
                lease = SceneWriteGate.TryEnter(preview.Module, preview.Name);
                if (lease == null) { Log.FileOnly("任务预览目录正在使用，未覆盖。"); return; }
                string target = Path.Combine(preview.Folder, "prt_data.bin");
                using (var gate = SceneWriteGate.TryEnter(source.Module, source.Name))
                {
                    if (gate == null) { Log.FileOnly("任务预览保持原场景，地图正在写入。"); return; }
                    var registered = PrtScenePath.Indexed(source.Name);
                    var current = targets.Select(source, editorToken, false);
                    if (registered == null || !source.Is(registered.Module, registered.Name) ||
                        current == null || !preview.Is(current.Module, current.Name) ||
                        source.Token() != editorToken || preview.Token() != editorToken)
                    {
                        Log.FileOnly("任务预览未替换，地图索引或标识不匹配 " + source.Name);
                        return;
                    }
                    // Recover an interrupted session only after re-checking
                    // both identities. Never delete a different scene's data.
                    RemoveOwnedCopies(preview);
                    var address = Path.GetFileName(preview.Module) + "/" + preview.Name;
                    Log.FileOnly("任务预览 " + source.Name + " → " + address);
                    if (PrtAtmosphere.PreparePreview(source, preview, Receipt(preview.Module, true)))
                        ownedModule = preview.Module;
                    if (!File.Exists(Path.Combine(source.Folder, "prt_data.bin"))) return;
                    if (!PrtSceneFlag.Enabled(source.Xml) || !PrtSceneFlag.Enabled(preview.Xml))
                    {
                        Log.FileOnly("任务预览保持原场景，地图尚未启用光照。");
                        return;
                    }
                    var hash = PrtFiles.CheckReload(source.Module, source.Name, true);
                    if (File.Exists(target))
                    {
                        Log.FileOnly(PrtFiles.CheckReload(preview.Module, preview.Name, true) == hash ?
                            "任务预览已有相同光照。" : "任务临时目录已有其他光照，未覆盖。");
                        return;
                    }
                    Directory.CreateDirectory(Config.DirectoryName);
                    PrtFiles.CopyPreview(Path.Combine(source.Folder, "prt_data.bin"), target, hash, Receipt(preview.Module));
                    ownedModule = preview.Module;
                    Log.FileOnly("任务预览已准备临时光照 " + source.Name + " · PRT " + hash);
                }
            }
            catch (Exception ex) { Log.FileOnly("任务预览保持原场景，光照核对失败 " + ex.Message); }
            finally
            {
                if (ownedModule == null) lease?.Dispose();
                else { activeModule = ownedModule; previewGate = lease; AwaitingScene = true; }
                // Returning to an unchanged viewport can skip a fresh BindMap.
                // The following mission must start with its own baseline.
                if (source != null && source == editorMap)
                {
                    try { targets = new PrtMissionTarget(source); }
                    catch (Exception e) { targets = null; Log.FileOnly("刷新任务目录失败 " + e.Message); }
                }
            }
        }
    }
}
