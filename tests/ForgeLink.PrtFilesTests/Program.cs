using ForgeLink.Prt;
using ForgeLink.Protocol;
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml;

namespace ForgeLink.Editor
{
    internal static class Config { internal static string DirectoryName; }
    internal static class Log { internal static void FileOnly(string message) { Console.WriteLine(message); } }
    internal static partial class Program
    {
        private const string Flag = "<property name=\"gi_data_exists\" value=\"false\"/>";
        private const string Start = "<?xml version=\"1.0\"?>\r\n<scene name=\"下雪的村庄\">\r\n\t<environment_properties>\r\n";
        private const string End = "\r\n\t</environment_properties><entities>箱子</entities></scene>";
        private const string Off = Start + Flag + End;
        private static readonly string On = Off.Replace("false", "true");
        private static string module, scene, folder, xml, prt;
        private static int checks;

        private static void Check(bool ok, string reason)
        {
            if (!ok) throw new Exception(reason);
            ++checks;
        }
        private static void Refuse(Action action, string reason)
        {
            try { action(); }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is XmlException)
            { ++checks; return; }
            throw new Exception("Not rejected: " + reason);
        }
        private static byte[] Bytes(string x) => Encoding.UTF8.GetBytes(x);
        private static byte[] Data(byte b)
        {
            using (var buffer = new MemoryStream())
            using (var w = new BinaryWriter(buffer))
            {
                w.Write(16); w.Write(Bytes("PRT4")); w.Write(1); w.Write(0); w.Write(0);
                w.Write(60); w.Write(Enumerable.Repeat(b, 60).ToArray());
                return buffer.ToArray();
            }
        }
        private static void Init(string before, byte old = 0)
        {
            scene = "lab_" + Guid.NewGuid().ToString("N");
            folder = Path.Combine(module, "SceneObj", scene);
            Directory.CreateDirectory(folder);
            xml = Path.Combine(folder, "scene.xscene");
            prt = Path.Combine(folder, "prt_data.bin");
            File.WriteAllBytes(xml, Bytes(before));
            if (old != 0) File.WriteAllBytes(prt, Data(old));
        }
        private static PrtFiles Prepare(byte value, bool reuse = false)
        {
            var files = new PrtFiles(module, scene);
            files.Snapshot(new byte[] { 1 }, CancellationToken.None);
            var result = Data(value);
            File.WriteAllBytes(Path.Combine(files.Job, "result.bin"), result);
            File.WriteAllText(Path.Combine(files.Job, "result.txt"), PrtFiles.Digest(result) +
                (reuse ? "\t0" : "\t8") + "\t8\t1\t0\t0");
            files.CheckOutput(new BakeRequest { Levels = new[] { new BakeLevel { Name = "" } } });
            return files;
        }
        private static void Commit(PrtFiles files)
        {
            using (files.Lock()) files.Commit();
            files.Finish(true);
        }
        private static void Undo() => PrtFiles.Undo(module, scene);
        private static void VerifyXml()
        {
            string weird = "\ufeff" + Start + "<!-- " + Flag + " --><other>" + Flag + "</other>" +
                "\r\n<property  value \r\n= 'false'\t name='gi_data_exists'/>\r\n" + End;
            foreach (string text in new[] { Off, weird, Off.Replace("\r\n", "\n"), Off.Replace("\r\n", "\r"),
                Off.Replace("\r\n", ""), Off.Replace("name=\"gi_data_exists\"", "name=\"gi_data_exists\" info=\"中文\"") })
            {
                string wanted = text == weird ? text.Replace("'false'", "'true'") : text.Replace("false", "true");
                var changed = PrtSceneFlag.Set(Bytes(text), true);
                Check(changed.SequenceEqual(Bytes(wanted)), "Unexpected XML formatting edit");
                Check(ReferenceEquals(changed, PrtSceneFlag.Set(changed, true)), "Already activated");
                Check(PrtSceneFlag.Set(changed, false).SequenceEqual(Bytes(text)), "Toggle failed");
            }
            foreach (string text in new[] { Start + Flag + Flag + End, Start + Flag.Replace("false", "bad") + End,
                Off.Replace("</scene>", ""), "<scene/>", "<!DOCTYPE scene><scene><environment_properties>" + Flag + End })
                Refuse(() => PrtSceneFlag.Set(Bytes(text), true), "Unsafe XML");
        }
        private static void VerifyFiles()
        {
            foreach (string initial in new[] { Off, Start + End })
            {
                Init(initial);
                var first = Prepare(1);
                Check(first.ActivationChanged, "First activation missing");
                Commit(first);
                Check(PrtSceneFlag.Enabled(xml, true) && File.ReadAllBytes(prt).SequenceEqual(Data(1)), "Map not enabled");
                string marker = Path.Combine(first.History, "last.txt");
                string oldMarker = File.ReadAllText(marker);
                Commit(Prepare(1, true));
                Check(oldMarker == File.ReadAllText(marker), "Cache hit lost undo");
                Undo();
                Check(File.ReadAllBytes(xml).SequenceEqual(Bytes(initial)) && !File.Exists(prt), "First undo mismatch");
            }
            Init(Off, 2);
            var repair = Prepare(2, true);
            Check(repair.Traced == 0 && repair.ActivationChanged, "Reuse failed to repair");
            var stamp = File.GetLastWriteTimeUtc(prt);
            Commit(repair);
            Check(File.ReadAllText(xml) == On && File.GetLastWriteTimeUtc(prt) == stamp, "Activation touched PRT");
            Undo();
            Check(File.ReadAllText(xml) == Off && File.ReadAllBytes(prt).SequenceEqual(Data(2)), "Flag-only undo");
            Init(Off);
            Commit(Prepare(3));
            File.WriteAllText(xml, On.Replace("箱子", "新箱子"));
            Undo();
            Check(File.ReadAllText(xml) == Off.Replace("箱子", "新箱子") && !File.Exists(prt), "Undo lost edits");
            Init(On, 4);
            var normal = Prepare(5);
            Commit(normal);
            Check(!normal.ActivationChanged && File.ReadAllText(xml) == On, "Unexpected activation");
            Undo();
            Check(File.ReadAllText(xml) == On && File.ReadAllBytes(prt).SequenceEqual(Data(4)), "Existing PRT undo");
            Init(Off, 1);
            var changed = Prepare(2);
            var date = File.GetLastWriteTimeUtc(xml);
            File.WriteAllText(xml, Off.Replace("箱子", "箱包"));
            File.SetLastWriteTimeUtc(xml, date);
            Refuse(changed.Commit, "Equal timestamps and different scene");
            changed.Finish(false);
            Check(File.ReadAllText(xml).Contains("箱包") && File.ReadAllBytes(prt).SequenceEqual(Data(1)), "Stale files overwritten");
            foreach (byte original in new byte[] { 0, 1 })
            {
                Init(Off, original);
                var locked = Prepare(3);
                using (File.Open(xml, FileMode.Open, FileAccess.Read, FileShare.Read))
                    Refuse(locked.Commit, "Locked XML");
                Check((original == 0 ? !File.Exists(prt) : File.ReadAllBytes(prt).SequenceEqual(Data(original))) &&
                    File.ReadAllText(xml) == Off, "Failed activation left new PRT");
                locked.Finish(false);
                Check(!Directory.EnumerateFiles(folder, ".forgelink-*").Any(), "Unfinished swap");
            }
            Init(Off);
            var held = Prepare(4);
            Commit(held);
            using (SceneWriteGate.TryEnter(module, scene)) Refuse(Undo, "Shared map gate");
            File.WriteAllBytes(prt, Data(9));
            Refuse(Undo, "Modified PRT");
            Check(File.ReadAllText(xml) == On && File.ReadAllBytes(prt).SequenceEqual(Data(9)), "External PRT overwritten");
        }
        private static void VerifyPortableLighting()
        {
            Init(Off);
            var job = WithProbes(3);
            Commit(job);
            string copy = Path.Combine(Config.DirectoryName, "导出 光照.bin");
            string expected = PrtFiles.Digest(Data(3));
            Action save = () => PrtFiles.SaveLightingCopy(module, scene, expected, copy);
            save();
            Check(File.ReadAllBytes(copy).SequenceEqual(Data(3)), "Portable runtime file");
            PrtFiles.SaveLightingCopy(module, scene, expected, prt);
            Check(PrtFiles.CanUndo(job.History) && IsLocal(3), "Export consumed undo or touched probe data");
            File.WriteAllBytes(copy, Data(8));
            using (SceneWriteGate.TryEnter(module, scene)) Refuse(save, "Shared scene lock ignored by export");
            Refuse(() => PrtFiles.SaveLightingCopy(module, scene, PrtFiles.Digest(Data(1)), copy), "Stale source");
            Refuse(() => PrtFiles.SaveLightingCopy(module, scene, expected, Local), "Probe data used as destination");
            Refuse(() => PrtFiles.SaveLightingCopy(module, scene, expected, Path.Combine(job.Job, "prt_data.bin")), "Undo file overwritten");
            Refuse(() => PrtFiles.SaveLightingCopy(module, scene, expected, Path.Combine(folder, "terrain.bin")), "Scene overwritten");
            Refuse(() => PrtFiles.SaveLightingCopy(module, scene, expected, copy + ".txt"), "Wrong file extension");
            Check(File.ReadAllBytes(copy).SequenceEqual(Data(8)), "Existing export overwritten");
            save();
            Check(File.ReadAllBytes(copy).SequenceEqual(Data(3)), "Previous export not updated");
            File.WriteAllBytes(copy, Example(4));
            Refuse(save, "Unrelated file overwritten");
            Check(File.ReadAllBytes(copy).SequenceEqual(Example(4)), "Destroyed existing non-runtime file");
            Undo();
            Check(!File.Exists(prt) && !File.Exists(Local), "Export interfered with first-bake undo");
        }
        public static int Main()
        {
            try
            {
                Config.DirectoryName = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fixtures", Guid.NewGuid().ToString("N"));
                PrtScenePath.Bin = Path.Combine(Config.DirectoryName, "bin", "Win64_Shipping_wEditor");
                module = Path.Combine(Config.DirectoryName, "Modules", "Lab");
                VerifyXml();
                VerifySeasonalInputs();
                VerifyTextureMips();
                VerifyFiles();
                VerifyReload();
                VerifyProbes();
                VerifyPortableLighting();
                VerifyMissionCycle();
                VerifyMissionAtmosphere();
                Console.WriteLine("PASS " + checks + " PRT activation and rollback checks.");
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
    }
}
