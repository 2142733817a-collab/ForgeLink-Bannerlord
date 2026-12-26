using System;
using System.IO;

namespace ForgeLink.Editor
{
    internal sealed partial class PrtFiles
    {
        private const string EditorFile = "prt_edit_data.bin", LocalInput = "local-probes.bin",
            PriorProbes = "prior-probes.bin", ProbeUndo = "probe-undo.txt", ProbeOwner = "probe-owner.txt";
        private string editPath, beforeEdit, afterEdit;
        private bool useSavedLayout, managedEdit;
        internal string ProbeMessage { get; private set; }

        // Save To Local is shared between modules by scene name. Only a receipt
        // matching BOTH files permits skipping an unchanged local export.
        private static string ProbePath(string scene, bool create)
        {
            if (string.IsNullOrWhiteSpace(scene) || scene == "." || scene == ".." ||
                scene.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || scene.TrimEnd(' ', '.') != scene)
                throw new IOException("本地探针需要有效的地图名称。");
#if FORGELINK_PRT_TESTS
            string parent = Path.Combine(Config.DirectoryName, "ProgramData");
            if (create) CreateFolder(parent);
#else
            string parent = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
#endif
            if (string.IsNullOrEmpty(parent) || !Path.IsPathRooted(parent)) throw new IOException("无法确定原版探针目录。");
            foreach (var part in new[] { "Mount and Blade II Bannerlord", "PrtEditData", scene })
            {
                parent = Path.Combine(parent, part);
                if (create) CreateFolder(parent);
                else if (Directory.Exists(parent)) NoLinks(parent);
            }
            string path = Path.Combine(parent, EditorFile);
            if (File.Exists(path)) NoLinks(path);
            return path;
        }

        internal static bool HasLocalProbes(string scene)
        {
            try { return scene != null && File.Exists(ProbePath(scene, false)); }
            catch (Exception) { return false; }
        }

        internal static void CheckLocalProbes(string scene) => CheckProbeFile(ProbePath(scene, false));

        private static void CheckProbeFile(string path)
        {
            NoLinks(path);
            using (var r = new BinaryReader(File.OpenRead(path)))
            {
                long size = r.BaseStream.Length;
                if (size < 80 || size > 1024L * 1024 * 1024 || r.ReadUInt32() != 0x35545250 ||
                    r.ReadInt32() != size - 12 || r.ReadInt32() != 0)
                    throw new IOException("文件不是完整的原版 PRT5 探针数据。");
                int x = r.ReadInt32(), y = r.ReadInt32(), z = r.ReadInt32();
                r.BaseStream.Position = 60;
                if (x < 1 || y < 1 || z < 1 || x > 4096 || y > 4096 || z > 4096 ||
                    (long)x * y * z > ForgeLink.Prt.BakeRequest.MaxGridCells || r.ReadInt32() != 32 || r.ReadInt32() != 32)
                    throw new IOException("原版探针网格超出支持范围。");
                int count = r.ReadInt32();
                if (count < 1 || count > 8 || size < 72L + count * (8L + (long)x * y * z * 18 + 408))
                    throw new IOException("原版探针层级不完整。");
            }
        }

        private bool ProbeChanged => afterEdit != null && beforeEdit != afterEdit;

        internal void CaptureProbes(bool reuseLayout, bool extractOnly)
        {
            useSavedLayout = reuseLayout;
            editPath = ProbePath(Scene, false);
            if (extractOnly && (OldHash == Empty || File.Exists(editPath)))
                throw new IOException("仅在地图已有光照且没有本地探针时可提取。已保留现有数据。");
            if (File.Exists(editPath)) CheckProbeFile(editPath);
            beforeEdit = Hash(editPath);
            if (beforeEdit == Empty)
            {
                if (reuseLayout) throw new IOException("请先在原版 Save-Load 中保存探针到本地。");
                return;
            }
            // Preserve the pre-bake working file even when a native edit
            // changed it. Only use it for placement when explicitly requested.
            string receipt = Path.Combine(History, ProbeOwner);
            if (OldHash != Empty && File.Exists(receipt))
            {
                NoLinks(receipt);
                managedEdit = new FileInfo(receipt).Length <= 256 &&
                    File.ReadAllText(receipt) == OldHash + "\n" + beforeEdit;
            }
            var copy = Path.Combine(Job, reuseLayout ? LocalInput : PriorProbes);
            File.Copy(editPath, copy);
            AssertSame(Hash(copy), beforeEdit);
            if (!managedEdit) AtomicText(Path.Combine(Job, "external-probes"), "1");
        }

        private void VerifyProbeSource()
        {
            if (editPath == null) return;
            if (Hash(ProbePath(Scene, false)) != beforeEdit)
                throw new IOException("烘焙期间原版探针发生变化。已取消写回，请重新烘焙。");
            if (beforeEdit != Empty && ProbeChanged)
            {
                string copy = Path.Combine(Job, PriorProbes);
                if (useSavedLayout) File.Move(Path.Combine(Job, LocalInput), copy);
                AssertSame(Hash(copy), beforeEdit);
            }
        }

        internal void CheckProbes(bool extractOnly)
        {
            var output = Path.Combine(Job, EditorFile);
            if (!File.Exists(output))
            {
                if (!extractOnly && Traced == 0 && managedEdit &&
                    beforeEdit != Empty && !File.Exists(Path.Combine(Job, "probes.error"))) return;
                string detail = Path.Combine(Job, "probes.error");
                string reason = File.Exists(detail) ? File.ReadAllText(detail) : "未生成原版探针文件。";
                throw new IOException("未替换光照和探针。" + reason);
            }
            CheckProbeFile(output);
            string proof = Path.Combine(Job, "probes.sha256");
            NoLinks(proof);
            var sum = Hash(output);
            if (new FileInfo(proof).Length != 64 || File.ReadAllText(proof) != sum)
                throw new IOException("原版探针输出校验失败。");
            afterEdit = sum;
        }

        internal void CommitExtracted()
        {
            ValidateMap();
            AssertSame(Stamp(), initialStamp);
            AssertSame(Hash(Destination), OldHash);
            AssertSame(Hash(Path.Combine(Job, Prt)), OldHash);
            VerifyProbeSource();
            PublishProbes(() => { });
            RecordProbes(OldHash);
        }

        private void PublishProbes(Action complete)
        {
            if (!ProbeChanged)
            {
                if (editPath != null) AssertSame(Hash(ProbePath(Scene, false)), beforeEdit);
                complete();
                return;
            }
            string file = ProbePath(Scene, true);
            Replace(Path.Combine(Job, EditorFile), file, beforeEdit, afterEdit, complete);
        }

        private void RecordProbes(string runtime)
        {
            if (afterEdit == null) return;
            ProbeMessage = useSavedLayout ? "已沿用原布点并更新本地探针" :
                beforeEdit == Empty ? "原版探针已就绪" : "本地探针已更新";
            try { AtomicText(Path.Combine(History, ProbeOwner), runtime + "\n" + afterEdit); }
            catch (Exception e) { Log.FileOnly("未记录本地探针校验值 " + e.Message); }
        }

        // If the user edited the working copy after baking, leave their new
        // edits in place. Otherwise restore both files as one operation.
        private static Action PrepareProbeUndo(string scene, string history, string job, Action complete)
        {
            string marker = Path.Combine(job, ProbeUndo);
            if (!File.Exists(marker)) return complete;
            NoLinks(marker);
            var edit = File.ReadAllLines(marker);
            if (edit.Length != 2 || edit[1].Length != 64 || (edit[0].Length != 64 && edit[0] != Empty))
                throw new IOException("原版探针的撤销记录不完整。");
            string file = ProbePath(scene, false), old = Path.Combine(job, PriorProbes);
            if (Hash(file) != edit[1])
            {
                Log.FileOnly("本地探针已另行编辑，撤销时保留最新手动修改。");
                return complete;
            }
            if (Hash(old) != edit[0]) throw new IOException("旧探针备份已改变，取消撤销。");
            return () =>
            {
                Replace(edit[0] == Empty ? null : old, file, edit[1], edit[0], complete);
                // Changing the two files back does not establish that the prior
                // edit data corresponded to the previous runtime (it may have
                // been saved by hand). Invalidate the receipt conservatively.
                RemoveOwned(Path.Combine(history, ProbeOwner));
            };
        }
    }
}
