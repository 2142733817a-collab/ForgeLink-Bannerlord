using ForgeLink.Protocol;
using System;
using System.IO;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;
using Path = System.IO.Path;

namespace ForgeLink.Editor
{
    internal static class PrtReload
    {
        internal static bool CanApplyBake(bool pending, bool hasData, string expected) =>
            pending && hasData && expected != null && expected.Length == 64;

        // OpenScene takes only a name. Two installed modules can contain the
        // same scene, so check the engine's index as well as the live module.
        private static void CheckScene(string module, string name, UIntPtr pointer, string file)
        {
            var scene = PrtScenePath.Visible();
            if (scene == null || (pointer != UIntPtr.Zero && scene.Pointer != pointer) ||
                scene.GetName() != name || PrtScenePath.Resolve(scene)?.Is(module, name) != true)
                throw new InvalidOperationException("当前地图已改变或正在运行，请返回编辑模式。");
            if (!Utilities.TryGetFullFilePathOfScene(name, out var raw) || string.IsNullOrWhiteSpace(raw) ||
                !Matches(raw, file, PrtScenePath.Bin))
                throw new InvalidOperationException("地图索引未指向当前文件。请检查同名地图，手动打开当前模组中的地图。");
        }

        internal static bool Matches(string raw, string file, string bin)
        {
            string path = PrtScenePath.Full(raw, bin);
            return string.Equals(path, file, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(path, Path.GetDirectoryName(file), StringComparison.OrdinalIgnoreCase);
        }

        // Only reached from an explicit save-and-reopen action. Never reopen
        // from a background continuation or wait across frames for a queued save:
        // edits made after such a save could be silently discarded.
        internal static void Apply(string module, string name, UIntPtr pointer, bool hasPrt,
            string expected, Func<bool> busy)
        {
            string file = Path.Combine(module, "SceneObj", name, "scene.xscene");
            using (var ticket = SceneWriteGate.TryEnter(module, name))
            {
                if (ticket == null || busy()) throw new IOException("地图正在保存或传输，请稍后重试。");
                CheckScene(module, name, pointer, file);
                string hash = PrtFiles.CheckReload(module, name, hasPrt);
                if (expected != null && hash != expected)
                    throw new IOException("烘焙文件已被其他操作改动。未重开地图。");
                var previous = File.GetLastWriteTimeUtc(file);
                if (!MBTestRun.SaveScene()) throw new IOException("编辑器未接受保存，已保留当前地图。");
                CheckScene(module, name, pointer, file);
                if (File.GetLastWriteTimeUtc(file) == previous || PrtSceneFlag.Enabled(file, true) != hasPrt ||
                    PrtFiles.CheckReload(module, name, hasPrt) != hash || busy())
                    throw new IOException("无法确认已保存当前地图和光照，未重开。请手动检查并保存。");
                if (!MBTestRun.OpenScene(name))
                    throw new IOException("地图已保存，编辑器未接受重开请求。请手动重开当前地图。");
                CheckScene(module, name, UIntPtr.Zero, file);
            }
        }
    }
}
