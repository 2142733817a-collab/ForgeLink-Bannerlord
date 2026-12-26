using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using TaleWorlds.Engine;
using TaleWorlds.Library;

namespace ForgeLink.TerrainEditorTrial
{
    // Renderer investigation with test-only placements in a disposable scene.
    // Renderer records are not yet exposed to the user recording feature.
    internal sealed class FloraObservationTrial
    {
        private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        private readonly Action<string> log; private readonly bool guard; private readonly Stopwatch wait = Stopwatch.StartNew(); private int stage, initialCount, placed;
        internal FloraObservationTrial(Action<string> log, bool guard = false) { this.log = log; this.guard = guard; }
        internal bool Tick(Scene scene)
        {
            if (stage == 0)
            {
                var oldGuard = guard ? Guard(scene) : null;
                Place(scene, new[] { Tuple.Create("flora_grass_b", 10f, 10f) });
                if (guard)
                {
                    var newGuard = Guard(scene);
                    log("trial-only unrelated scatter records before/after first placed-flora finalization: " + oldGuard.Length + "/" + newGuard.Length);
                    if (!oldGuard.SequenceEqual(newGuard)) throw new InvalidOperationException("First placed-flora finalization changed unrelated scatter records.");
                }
                wait.Restart(); stage = 1; return false;
            }
            if (stage == 1)
            {
                if (wait.ElapsedMilliseconds < 5000) return false;
                LogRecords(scene, "before placement");
                var oldGuard = guard ? Guard(scene) : null;
                if (guard && oldGuard.Length == 0) throw new InvalidOperationException("The unrelated flora guard is empty.");
                Place(scene, new[] { Tuple.Create("flora_grass_b", 20f, 20f), Tuple.Create("flora_grass_b", 30f, 20f),
                    Tuple.Create("tree_high_a", 40f, 20f), Tuple.Create("tree_high_a", 20f, 20f),
                    Tuple.Create("tree_high_a", 50f, 20f), Tuple.Create("tree_high_a", 60f, 20f) });
                if (guard)
                {
                    var newGuard = Guard(scene);
                    log("trial-only unrelated scatter records before/after placed-flora finalization: " + oldGuard.Length + "/" + newGuard.Length);
                    if (!oldGuard.SequenceEqual(newGuard)) throw new InvalidOperationException("Placed-flora finalization changed unrelated scatter records.");
                }
                LogRecords(scene, "immediately after placement");
                wait.Restart(); stage = 2; return false;
            }
            if (stage == 2)
            {
                if (wait.ElapsedMilliseconds < 3000) return false;
                LogRecords(scene, "after editor ticks");
                initialCount = VerifyInitial(scene); stage = 3; return false;
            }
            if (placed < 64)
            {
                var oldGuard = guard ? Guard(scene) : null;
                Place(scene, new[] { Tuple.Create("flora_grass_b", 5f + placed % 16 * 5f, 45f + placed / 16 * 5f) });
                if (guard && !oldGuard.SequenceEqual(Guard(scene)))
                    throw new InvalidOperationException("A repeated placed-flora finalization changed unrelated scatter records.");
                placed++;
                var now = Current(scene);
                var compact = FloraSnapshotTrial.Capture(scene);
                var safe = SafeRead(scene);
                if (now.Length != initialCount + placed || compact.Length != now.Length || safe.Length != now.Length || now.Count(item => Name(item) == "tree_high_a") != 4 ||
                    compact.Count(item => item.Kind == "tree_high_a") != 4)
                    throw new InvalidOperationException("The live renderer sample lost or duplicated placed flora during repeated changes.");
                return false;
            }
            log("trial-only flora observation distinguished colocated kinds, separate rotation/scale bytes and 64 successive editor ticks; deletion is not verified");
            log("PASS: isolated live flora observation diagnostics were collected");
            return true;
        }
        private static string[] Guard(Scene scene) => NativeTerrainTrial.CaptureFloraDraw(scene).Where(item => item.Layer == 1)
            .Select(item => Convert.ToBase64String(item.Bytes, 0, 40) + "/" + BitConverter.ToInt32(item.Bytes, 48) + "/" + BitConverter.ToInt32(item.Bytes, 52))
            .OrderBy(value => value, StringComparer.Ordinal).ToArray();
        private static NativeTerrainTrial.FloraDrawRecord[] Current(Scene scene) => NativeTerrainTrial.CaptureFloraDraw(scene)
            .Where(item => item.Layer == -1 && BitConverter.ToInt32(item.Bytes, 48) == 0 && BitConverter.ToInt32(item.Bytes, 52) == 128).ToArray();
        private static object[] SafeRead(Scene scene)
        {
            var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
            var reader = assembly.GetType("ForgeLink.Editor.NativeFloraObservation", true);
            return (object[])reader.GetMethod("Capture", Flags).Invoke(null, new object[] { scene }) ??
                throw new InvalidOperationException("The safe trial flora reader was unavailable.");
        }
        private static string Name(NativeTerrainTrial.FloraDrawRecord item)
        {
            IntPtr kind = new IntPtr(BitConverter.ToInt64(item.Bytes, 40));
            if (!ForgeLink.Editor.NativePaintSurface.Readable(kind, 0x20)) throw new InvalidOperationException("Flora kind is not readable.");
            IntPtr name = Marshal.ReadIntPtr(kind, 0x18);
            if (!ForgeLink.Editor.NativePaintSurface.Readable(name, 128)) throw new InvalidOperationException("Flora name is not readable.");
            var bytes = new byte[128]; Marshal.Copy(name, bytes, 0, bytes.Length);
            int length = Array.IndexOf(bytes, (byte)0);
            if (length < 1) throw new InvalidOperationException("Flora name is not terminated within its bound.");
            return Encoding.ASCII.GetString(bytes, 0, length);
        }
        private static int VerifyInitial(Scene scene)
        {
            var initial = Current(scene);
            var colocated = initial.Where(item => Math.Abs(item.X - 20) < 0.01f && Math.Abs(item.Y - 20) < 0.01f).Select(Name).OrderBy(value => value).ToArray();
            if (!colocated.SequenceEqual(new[] { "flora_grass_b", "tree_high_a" }))
                throw new InvalidOperationException("Different placed flora at the same position were not distinguished.");
            NativeTerrainTrial.FloraDrawRecord Tree(float x) => initial.Single(item => Math.Abs(item.X - x) < 0.01f && Name(item) == "tree_high_a");
            var normal = Tree(20); var rotated = Tree(60); var scaled = Tree(50);
            if (normal.Bytes.Skip(16).Take(8).SequenceEqual(rotated.Bytes.Skip(16).Take(8)) ||
                !normal.Bytes.Skip(16).Take(8).SequenceEqual(scaled.Bytes.Skip(16).Take(8)) ||
                Math.Abs(BitConverter.ToSingle(scaled.Bytes, 24) - 1.5f) > 0.001f || Math.Abs(BitConverter.ToSingle(normal.Bytes, 24) - 1f) > 0.001f)
                throw new InvalidOperationException("Separate rotation and scale diagnostics did not yield the expected distinct observations.");
            var compact = FloraSnapshotTrial.Capture(scene);
            if (compact.Length != initial.Length || compact.Count(item => item.Kind == "tree_high_a" && Math.Abs(item.X - 20) < 0.01f) != 1 ||
                Math.Abs(compact.Single(item => item.Kind == "tree_high_a" && Math.Abs(item.X - 50) < 0.01f).Scale - 1.5f) > 0.001f ||
                compact.Single(item => item.Kind == "tree_high_a" && Math.Abs(item.X - 60) < 0.01f).RotationRaw ==
                    compact.Single(item => item.Kind == "tree_high_a" && Math.Abs(item.X - 20) < 0.01f).RotationRaw)
                throw new InvalidOperationException("The bounded test reader did not preserve kind, position and distinct transform data.");
            var safe = SafeRead(scene); var safeType = safe[0].GetType();
            string Kind(object item) => (string)safeType.GetField("Kind", Flags).GetValue(item);
            float X(object item) => (float)safeType.GetField("X", Flags).GetValue(item);
            if (safe.Length != initial.Length || safe.Count(item => Kind(item) == "tree_high_a" && Math.Abs(X(item) - 20) < 0.01f) != 1 ||
                Math.Abs((float)safeType.GetField("SizeHint", Flags).GetValue(safe.Single(item => Kind(item) == "tree_high_a" && Math.Abs(X(item) - 50) < 0.01f)) - 1.5f) > 0.001f)
                throw new InvalidOperationException("The safe trial reader did not match the known flora observations.");
            var reader = safeType.Assembly.GetType("ForgeLink.Editor.NativeFloraObservation", true);
            bool badReadRejected = false;
            try { reader.GetMethod("Read", Flags).Invoke(null, new object[] { new IntPtr(1), 8 }); }
            catch (TargetInvocationException ex) when (ex.InnerException is InvalidOperationException) { badReadRejected = true; }
            if (!badReadRejected) throw new InvalidOperationException("The safe flora reader did not reject an unreadable address.");
            return initial.Length;
        }
        private static void Place(Scene scene, Tuple<string, float, float>[] items)
        {
                var engine = typeof(Scene).Assembly;
                var service = engine.GetType("TaleWorlds.Engine.EngineApplicationInterface", true).GetField("ITerrainEdit", Flags).GetValue(null);
                var contract = engine.GetType("TaleWorlds.Engine.ITerrainEdit", true);
                var add = contract.GetMethod("AddPlacedFlora", Flags); var finish = contract.GetMethod("FinalizeFlora", Flags);
                foreach (var item in items)
                {
                    var frame = MatrixFrame.Identity; frame.origin = new Vec3(item.Item2, item.Item3, scene.GetTerrainHeight(new Vec2(item.Item2, item.Item3)));
                    if (item.Item1 == "tree_high_a" && (item.Item2 == 40f || item.Item2 == 60f))
                    {
                        float factor = item.Item2 == 40f ? 1.5f : 1f;
                        frame.rotation.s = new Vec3(0, factor, 0); frame.rotation.f = new Vec3(-factor, 0, 0); frame.rotation.u = new Vec3(0, 0, factor);
                    }
                    else if (item.Item1 == "tree_high_a" && item.Item2 == 50f)
                    { frame.rotation.s = new Vec3(1.5f, 0, 0); frame.rotation.f = new Vec3(0, 1.5f, 0); frame.rotation.u = new Vec3(0, 0, 1.5f); }
                    add.Invoke(service, new object[] { scene, item.Item1, frame });
                }
                finish.Invoke(service, new object[] { scene });
        }
        private void LogRecords(Scene scene, string label)
        {
            var records = NativeTerrainTrial.CaptureFloraDraw(scene).Where(item => item.Layer == -1).ToArray();
            var groups = records.GroupBy(item => BitConverter.ToInt32(item.Bytes, 48) + "/" + BitConverter.ToInt32(item.Bytes, 52))
                .Select(group => group.Key + ":" + group.Count());
            var sample = records.Take(16).Select(item => item.X.ToString("F2") + "," + item.Y.ToString("F2") + "," + item.Z.ToString("F2") +
                "/S" + BitConverter.ToInt32(item.Bytes, 48) + "/V" + BitConverter.ToInt32(item.Bytes, 52));
            log("trial-only flora " + label + ": sceneCount=" + scene.GetFloraInstanceCount() + "; rendererCount=" + records.Length +
                "; season/vector=" + string.Join(",", groups) + "; samples=" + string.Join(" | ", sample));
            if (label != "immediately after placement") return;
            foreach (var group in records.Where(item => BitConverter.ToInt32(item.Bytes, 48) == 0 && BitConverter.ToInt32(item.Bytes, 52) == 128)
                .GroupBy(item => BitConverter.ToInt64(item.Bytes, 40)))
            {
                IntPtr kind = new IntPtr(group.Key); var candidates = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (ForgeLink.Editor.NativePaintSurface.Readable(kind, 0x100))
                    for (int offset = 0; offset < 0x100; offset += IntPtr.Size)
                    {
                        IntPtr candidate = Marshal.ReadIntPtr(kind, offset);
                        if (!ForgeLink.Editor.NativePaintSurface.Readable(candidate, 128)) continue;
                        var bytes = new byte[128]; Marshal.Copy(candidate, bytes, 0, bytes.Length);
                        foreach (Match match in Regex.Matches(Encoding.ASCII.GetString(bytes), "[A-Za-z_][A-Za-z0-9_]{3,80}"))
                            if (match.Value.IndexOf("flora", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                match.Value.IndexOf("grass", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                match.Value.IndexOf("tree", StringComparison.OrdinalIgnoreCase) >= 0) candidates.Add("0x" + offset.ToString("X") + "+" + match.Index + "=" + match.Value);
                    }
                log("trial-only flora kind group count=" + group.Count() + "; possible names=" + string.Join(",", candidates) + "; values=" +
                    string.Join(" | ", group.Select(item => item.X.ToString("F2") + "," + item.Y.ToString("F2") + "/" + BitConverter.ToString(item.Bytes, 12, 20))));
            }
        }
    }
}
