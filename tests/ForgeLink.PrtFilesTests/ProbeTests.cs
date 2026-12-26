using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace ForgeLink.Editor
{
    internal static partial class Program
    {
        private static string Local => Path.Combine(Config.DirectoryName, "ProgramData", "Mount and Blade II Bannerlord",
            "PrtEditData", scene, "prt_edit_data.bin");
        private static byte[] Example(byte value)
        {
            using (var bytes = new MemoryStream())
            using (var w = new BinaryWriter(bytes))
            {
                w.Write(Bytes("PRT5")); w.Write(494); w.Write(0);
                w.Write(1); w.Write(1); w.Write(1);
                foreach (float v in new float[] { 1, 1, 1, 0, 0, 0, 1, 1, 1 }) w.Write(v);
                w.Write(32); w.Write(32); w.Write(1); w.Write(0); w.Write(1);
                w.Write(true); w.Write(true);
                w.Write(.5f); w.Write(.5f); w.Write(.5f); w.Write(1f);
                for (int i = 0; i < 102; i++) w.Write(value / 255f);
                return bytes.ToArray();
            }
        }
        private static void Fixture(PrtFiles job, byte value)
        {
            var data = Example(value);
            File.WriteAllBytes(Path.Combine(job.Job, "prt_edit_data.bin"), data);
            File.WriteAllText(Path.Combine(job.Job, "probes.sha256"), PrtFiles.Digest(data));
        }
        private static PrtFiles WithProbes(byte value, bool manual = false)
        {
            var job = Prepare(value);
            job.CaptureProbes(manual, false);
            Fixture(job, value);
            job.CheckProbes(false);
            return job;
        }
        private static bool IsLocal(byte value) => File.ReadAllBytes(Local).SequenceEqual(Example(value));
        private static void VerifyProbes()
        {
            Init(Off);
            Check(!PrtFiles.HasLocalProbes(scene) && !PrtFiles.HasLocalProbes(".."), "Probe path");
            Commit(WithProbes(1));
            Check(PrtFiles.HasLocalProbes(scene) && IsLocal(1), "First export");
            Commit(WithProbes(2));
            Check(IsLocal(2), "Unedited working copy not updated");
            Undo();
            Check(IsLocal(1) && File.ReadAllBytes(prt).SequenceEqual(Data(1)), "Probe undo");
            var inFlight = WithProbes(3);
            File.WriteAllBytes(Local, Example(7));
            Refuse(() => Commit(inFlight), "Concurrent local edit");
            inFlight.Finish(false);
            Check(IsLocal(7) && File.ReadAllBytes(prt).SequenceEqual(Data(1)), "Edits made while baking overwritten");
            var manual = WithProbes(4, true);
            Check(File.ReadAllBytes(Path.Combine(manual.Job, "local-probes.bin")).SequenceEqual(Example(7)), "Probe input snapshot");
            File.WriteAllBytes(Local, Example(8));
            Refuse(() => Commit(manual), "Stale manual input");
            manual.Finish(false);
            Check(IsLocal(8) && File.ReadAllBytes(prt).SequenceEqual(Data(1)), "Stale changes written");
            Commit(WithProbes(5, true));
            Check(IsLocal(5), "Relight did not publish the latest lighting to the local copy");
            Undo();
            Check(IsLocal(8) && File.ReadAllBytes(prt).SequenceEqual(Data(1)), "Hand-edited original was not restored");
            Commit(WithProbes(6));
            Check(IsLocal(6), "Auto layout did not replace the old result");
            var second = WithProbes(7);
            Commit(second);
            VerifySingleUndo(second);
            var next = WithProbes(8);
            Commit(next);
            VerifySingleUndo(next);
            Commit(WithProbes(8));
            VerifySingleUndo(next);
            var failed = WithProbes(11);
            using (File.Open(Local, FileMode.Open, FileAccess.Read, FileShare.Read))
                Refuse(() => Commit(failed), "Probe save lock");
            failed.Finish(false);
            Check(IsLocal(8) && File.ReadAllBytes(prt).SequenceEqual(Data(8)), "Locked probe did not roll back lighting");
            VerifySingleUndo(next);
            var marker = Path.Combine(next.History, "last.txt");
            var blocked = WithProbes(10);
            using (File.Open(marker, FileMode.Open, FileAccess.Read, FileShare.Read))
                Refuse(() => Commit(blocked), "Undo marker save lock");
            blocked.Finish(false);
            Check(IsLocal(8) && File.ReadAllBytes(prt).SequenceEqual(Data(8)), "Failed marker did not roll back both files");
            VerifySingleUndo(next);
            using (File.Open(Local, FileMode.Open, FileAccess.Read, FileShare.Read))
                Refuse(Undo, "Probe locked at undo");
            Check(IsLocal(8) && File.ReadAllBytes(prt).SequenceEqual(Data(8)), "Failed probe undo changed the map");
            Undo();
            Check(!File.Exists(marker) && IsLocal(7) && File.ReadAllBytes(prt).SequenceEqual(Data(7)), "One-step restore");
            Check(!Directory.Exists(next.Job), "Spent undo folder retained");

            Init(Off, 2);
            var extract = new PrtFiles(module, scene);
            extract.Snapshot(new byte[0], CancellationToken.None);
            extract.CaptureProbes(false, true);
            Fixture(extract, 3);
            extract.CheckProbes(true);
            using (extract.Lock()) extract.CommitExtracted();
            extract.Finish(true, true);
            Check(!File.Exists(Path.Combine(extract.Job, "prt_data.bin")) &&
                !File.Exists(Path.Combine(extract.Job, "backup.txt")), "Extraction rotated undo history");
            Check(IsLocal(3) && File.ReadAllText(xml)==Off && File.ReadAllBytes(prt).SequenceEqual(Data(2)), "Extract changed live files");
            var collision = Prepare(4);
            Refuse(() => collision.CaptureProbes(false, true), "Repeated extraction");
            File.WriteAllText(Local, "bad");
            Refuse(() => collision.CaptureProbes(true, false), "Malformed input");
            Fixture(collision, 4);
            File.WriteAllText(Path.Combine(collision.Job, "probes.sha256"), new string('0', 64));
            Refuse(() => collision.CheckProbes(false), "Unverified probes");
            collision.Finish(false);
            Init(Off);
            Commit(WithProbes(9));
            Undo();
            Check(!File.Exists(Local) && !File.Exists(prt), "First export undo");
            Init(Off);
            Commit(WithProbes(9));
            File.WriteAllBytes(Local, Example(10));
            Undo();
            Check(IsLocal(10) && !File.Exists(prt), "Manual file lost on undo");
        }

        private static void VerifySingleUndo(PrtFiles expected)
        {
            var jobs = Directory.EnumerateDirectories(expected.History).Where(x=>Path.GetFileName(x)!="cache").ToArray();
            Check(jobs.Length == 1 && jobs[0] == expected.Job, "Repeated bakes accumulated history");
            Check(File.ReadLines(Path.Combine(expected.History,"last.txt")).First() == expected.Id,
                "Unexpected undo target after no-op or failure");
            Check(!File.Exists(Path.Combine(expected.Job,"prt_edit_data.bin")), "New working copy stayed in the history folder");
        }
    }
}
