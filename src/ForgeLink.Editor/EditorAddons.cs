using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using ForgeLink.Editor.SoloSave;
using TaleWorlds.ModuleManager;
using TaleWorlds.ScreenSystem;

namespace ForgeLink.Editor
{
    internal sealed class EditorAddons : IDisposable
    {
        private EditorChineseBridge chinese;
        private SoloSaveController autosave;

        internal void Start()
        {
            try
            {
                string bin = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
                if (!string.Equals(Path.GetFileName(bin), "Win64_Shipping_wEditor", StringComparison.OrdinalIgnoreCase)) return;
                if ((string)XDocument.Load(Path.Combine(bin, "Version.xml")).Root?.Element("Singleplayer")?.Attribute("Value")
                    != Protocol.VersionInfo.GameVersion) return;
                string root = TemporaryMaps.ModuleDirectory;
                // Inspect the selected submodules, including ones scheduled to load
                // after us. A disabled copy on disk is not a reason to opt out.
                var modules = ModuleHelper.GetActiveModules();
                bool Has(string dll) => modules.Any(m => m.SubModules != null && m.SubModules.Any(s =>
                    string.Equals(Path.GetFileName(s.DLLName), dll, StringComparison.OrdinalIgnoreCase)));
                bool translateElsewhere = Has("EditorChinese.dll");
                bool saveElsewhere = Has("EditorChinese.AutoSave.dll");
                if (modules.Count == 0)
                {
                    var ids = TaleWorlds.Engine.Utilities.GetCommandLineModuleNames() ?? Array.Empty<string>();
                    translateElsewhere = saveElsewhere = ids.Contains("EditorChinese", StringComparer.OrdinalIgnoreCase);
                }
                if (translateElsewhere) Log.FileOnly("已启用独立 EditorChinese，跳过内置汉化以避免重复加载。");
                else
                {
                    chinese = new EditorChineseBridge(root);
                    ScreenLayer.OnLayerActiveStateChanged += LayerChanged;
                    chinese.Tick(0);
                }
                if (saveElsewhere) Log.FileOnly("已启用独立 EditorChinese.AutoSave，跳过单机保存组件。建议只勾选 ForgeTools。");
                else
                {
                    autosave = new SoloSaveController();
                    autosave.Start(bin, root);
                }
            }
            catch (Exception e) { Log.FileOnly("编辑器扩展启动异常 " + e.Message); }
        }

        private void LayerChanged(ScreenLayer layer)
        {
            var type = layer?.GetType();
            if (type?.FullName == "TaleWorlds.MountAndBlade.View.Screens.SceneEditorLayer" &&
                type.Assembly.GetName().Name == "TaleWorlds.MountAndBlade.View")
                chinese?.SetEditorActive(layer.IsActive);
        }

        internal void Tick(float dt)
        {
            chinese?.Tick(dt);
            autosave?.Tick();
        }

        public void Dispose()
        {
            if (chinese != null) ScreenLayer.OnLayerActiveStateChanged -= LayerChanged;
            autosave?.Dispose();
            chinese?.Dispose();
            autosave = null;
            chinese = null;
        }
    }
}
