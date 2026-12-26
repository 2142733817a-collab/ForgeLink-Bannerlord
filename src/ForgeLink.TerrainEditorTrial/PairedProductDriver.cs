using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using TaleWorlds.Engine;
using Path = System.IO.Path;

namespace ForgeLink.TerrainEditorTrial
{
    // Drives the actual ForgeLink Session in two isolated editor processes.
    // No user scene, visible desktop, Steam session or mouse is touched.
    internal sealed class PairedProductDriver : IDisposable
    {
        private readonly string role, pairDirectory, terrainFile, originalHash;
        private readonly Action<string> log;
        private readonly Type session;
        private readonly bool reconnect;
        private readonly float[] initialLayer;
        private float[] firstResult, offlineBefore, offlineAfter;
        private int phase, targetRound;
        private long nextTick;
        public float[] Expected { get; private set; }
        public PairedProductDriver(Scene scene, string root, Action<string> log)
        {
            this.log = log; role = Environment.GetEnvironmentVariable("FORGELINK_TRIAL_PAIR_ROLE");
            reconnect = File.Exists(Path.Combine(root, "paint-reconnect-paired-trial"));
            if (role != "guest" && role != "owner") throw new InvalidOperationException("Invalid product-test role.");
            pairDirectory = Path.GetFullPath(Environment.GetEnvironmentVariable("FORGELINK_TRIAL_PAIR_DIR") ?? "");
            string baseDirectory = Path.GetDirectoryName(root.TrimEnd('\\', '/'));
            string pairRoot = Path.GetDirectoryName(pairDirectory);
            if (Path.GetFileName(pairDirectory) != "pair-control" || Path.GetDirectoryName(pairRoot) != baseDirectory ||
                !Path.GetFileName(pairRoot).StartsWith("trial-", StringComparison.Ordinal) || !Directory.Exists(pairDirectory) ||
                (File.GetAttributes(pairDirectory) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Invalid isolated product-test directory.");
            var assembly = AppDomain.CurrentDomain.GetAssemblies().SingleOrDefault(a => a.GetName().Name == "ForgeLink.Editor");
            session = assembly?.GetType("ForgeLink.Editor.Session", true) ?? throw new InvalidOperationException("The product module is not loaded.");
            if (role == "guest" && File.Exists(Path.Combine(root, "paint-avatar-validation"))) VerifyAvatars(scene, assembly, log);
            terrainFile = Path.Combine(root, "Modules", "ForgeLinkTerrainTrial", "SceneEditData", "forgelink_trial_scene", "terrain_ed.bin");
            originalHash = Hash(terrainFile); initialLayer = NativeTerrainTrial.CaptureTestLayer(scene, log);
            if (role == "guest") { NativeTerrainTrial.PaintOne(scene, log); phase = 1; Pause(2000); log("product guest painted before connection"); }
            else { Connect(true); phase = 10; log("product owner connecting"); }
        }
        public bool Tick(Scene scene)
        {
            if (Stopwatch.GetTimestamp() < nextTick) return false;
            if (phase == 1)
            {
                firstResult = NativeTerrainTrial.CaptureTestLayer(scene, log);
                if (Difference(initialLayer, firstResult) == 0) throw new InvalidOperationException("Product guest paint did not change samples.");
                RequireUnsaved(); Connect(false); phase = 2; return false;
            }
            if (phase == 6)
            {
                if (!File.Exists(Path.Combine(pairDirectory, "host-erased"))) return false;
                Connect(false); phase = 5; log("product guest rejoining its original scene"); return false;
            }
            if (!Flag("IsActive")) throw new InvalidOperationException("The product session disconnected; inspect its isolated editor log.");
            if (role == "guest")
            {
                if (phase == 2 && Flag("IsReady") && Flag("PaintReady")) { Ready("guest-product-ready"); phase = 3; return false; }
                if (reconnect && phase == 3 && File.Exists(Path.Combine(pairDirectory, "host-first-complete")))
                {
                    session.GetMethod("Stop", BindingFlags.Static | BindingFlags.Public).Invoke(null, new object[] { "Isolated reconnect test" });
                    string key = Environment.GetEnvironmentVariable("FORGELINK_ROOM_KEY");
                    if (!(bool)session.GetMethod("CanResume", BindingFlags.Static | BindingFlags.Public).Invoke(null, new object[] { key }))
                        throw new InvalidOperationException("Product guest did not retain a resumable scene.");
                    offlineBefore = NativeTerrainTrial.CaptureNodeLayer(scene, 3, 2, 4, log);
                    NativeTerrainTrial.PaintAt(scene, 350, 250, 4, log);
                    offlineAfter = NativeTerrainTrial.CaptureNodeLayer(scene, 3, 2, 4, log);
                    if (Difference(offlineBefore, offlineAfter) == 0) throw new InvalidOperationException("Offline product paint did not change samples.");
                    RequireUnsaved(); Ready("guest-painted-offline"); phase = 6; log("product guest retained an unsaved offline edit"); return false;
                }
                if (reconnect && phase == 5 && Flag("IsReady") && Flag("PaintReady")) { Ready("guest-rejoined"); phase = 7; return false; }
                if (reconnect && phase == 7 && File.Exists(Path.Combine(pairDirectory, "host-final-complete")))
                {
                    if (Difference(offlineAfter, NativeTerrainTrial.CaptureNodeLayer(scene, 3, 2, 4, log)) != 0)
                        throw new InvalidOperationException("Guest offline edit changed during reconnection.");
                    Expected = NativeTerrainTrial.CaptureTestLayer(scene, log);
                    if (Difference(firstResult, Expected) == 0) throw new InvalidOperationException("Rejoined guest did not receive the host edit.");
                    RequireUnsaved(); Ready("guest-saw-final"); phase = 4; log("product guest received host changes after reconnecting"); return true;
                }
                if (!reconnect && phase == 3 && Number("PaintCompletedRounds") >= 2 && !Flag("PaintBusy"))
                {
                    Expected = NativeTerrainTrial.CaptureTestLayer(scene, log);
                    if (Difference(firstResult, Expected) == 0) throw new InvalidOperationException("Product guest did not receive the reverse edit.");
                    RequireUnsaved(); log("product guest received the owner's unsaved edit"); phase = 4; return true;
                }
                return phase == 4;
            }
            if (phase == 10 && Flag("IsReady") && Flag("PaintReady")) { Ready("owner-product-ready"); phase = 11; return false; }
            if (phase == 11 && File.Exists(Path.Combine(pairDirectory, "guest-product-ready"))) { phase = 12; return false; }
            if (phase == 12 && Number("PaintCompletedRounds") >= 1 && !Flag("PaintBusy"))
            {
                firstResult = NativeTerrainTrial.CaptureTestLayer(scene, log);
                if (Difference(initialLayer, firstResult) == 0) throw new InvalidOperationException("Product owner did not receive the guest edit.");
                RequireUnsaved();
                if (reconnect)
                {
                    offlineBefore = NativeTerrainTrial.CaptureNodeLayer(scene, 3, 2, 4, log);
                    Ready("host-first-complete"); phase = 16; return false;
                }
                NativeTerrainTrial.EraseOne(scene, log); phase = 13; Pause(2000);
                log("product owner received guest paint and erased before saving"); return false;
            }
            if (reconnect && phase == 16)
            {
                if (!File.Exists(Path.Combine(pairDirectory, "guest-painted-offline"))) return false;
                NativeTerrainTrial.EraseOne(scene, log); Ready("host-erased"); phase = 13; Pause(2000);
                log("product owner erased while guest was offline"); return false;
            }
            if (phase == 13)
            {
                var edited = NativeTerrainTrial.CaptureTestLayer(scene, log);
                if (Difference(firstResult, edited) == 0) throw new InvalidOperationException("Product erase did not change samples.");
                RequireUnsaved(); phase = reconnect ? 17 : 14; return false;
            }
            if (reconnect && phase == 17 && File.Exists(Path.Combine(pairDirectory, "guest-rejoined")))
            { targetRound = Number("PaintCompletedRounds") + 1; phase = 14; return false; }
            if (phase == 14 && Number("PaintCompletedRounds") >= (reconnect ? targetRound : 2) && !Flag("PaintBusy"))
            {
                if (reconnect && Difference(offlineBefore, NativeTerrainTrial.CaptureNodeLayer(scene, 3, 2, 4, log)) == 0)
                    throw new InvalidOperationException("The rejoined guest's offline paint did not reach the owner.");
                Expected = NativeTerrainTrial.CaptureTestLayer(scene, log); RequireUnsaved();
                if (reconnect) { Ready("host-final-complete"); phase = 18; return false; }
                phase = 15; log("product owner received reverse confirmation"); return true;
            }
            if (reconnect && phase == 18 && File.Exists(Path.Combine(pairDirectory, "guest-saw-final")))
            { phase = 15; log("product owner received offline paint after guest reconnect"); return true; }
            return phase == 15;
        }
        private void Connect(bool owner)
        {
            int port;
            if (!int.TryParse(Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOM_PORT"), out port) || port < 1 || port > 65535)
                throw new InvalidOperationException("Missing product-test room.");
            string key = Environment.GetEnvironmentVariable("FORGELINK_ROOM_KEY");
            string token = owner ? Environment.GetEnvironmentVariable("FORGELINK_OWNER_TOKEN") : null;
            if (string.IsNullOrEmpty(key) || (owner && string.IsNullOrEmpty(token))) throw new InvalidOperationException("Missing product-test credentials.");
            session.GetMethod("Connect", BindingFlags.Static | BindingFlags.Public).Invoke(null,
                new object[] { "127.0.0.1", port, key, "forgelink_trial_scene", token });
        }
        private bool Flag(string name) => (bool)session.GetProperty(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).GetValue(null);
        private int Number(string name) => (int)session.GetProperty(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).GetValue(null);
        private void Ready(string name) { File.WriteAllText(Path.Combine(pairDirectory, name), "ready"); }
        private void RequireUnsaved() { if (Hash(terrainFile) != originalHash) throw new InvalidOperationException("Product trial scene was saved before both transfers."); }
        private void Pause(int milliseconds) { nextTick = Stopwatch.GetTimestamp() + Stopwatch.Frequency * milliseconds / 1000; }
        private static int Difference(float[] first, float[] second)
        { if (first == null || second == null || first.Length != second.Length) throw new InvalidDataException("Product sample lengths differ."); int n = 0; for (int i = 0; i < first.Length; i++) if (first[i] != second[i]) n++; return n; }
        private static string Hash(string path) { using (var sha = SHA256.Create()) using (var file = File.OpenRead(path)) return BitConverter.ToString(sha.ComputeHash(file)); }
        private static void VerifyAvatars(Scene scene, Assembly assembly, Action<string> log)
        {
            var before = new List<GameEntity>(); scene.GetEntities(ref before);
            var original = new HashSet<UIntPtr>(before.Where(e => e != null && e.Pointer != UIntPtr.Zero).Select(e => e.Pointer));
            Type type = assembly.GetType("ForgeLink.Editor.PeerAvatars", true);
            object group = Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new object[] { scene }, null);
            var set = type.GetMethod("Set", BindingFlags.Instance | BindingFlags.Public);
            var clear = type.GetMethod("Clear", BindingFlags.Instance | BindingFlags.Public);
            var field = type.GetField("avatars", BindingFlags.Instance | BindingFlags.NonPublic);
            string[] models = { "crowd_man_a", "crowd_man_b", "crowd_man_c", "crowd_woman_a", "crowd_woman_b", "crowd_woman_c" };
            try
            {
                foreach (string model in models)
                {
                    string id = Guid.NewGuid().ToString("D");
                    var pose = new float[] { 1, 0, 0, 0, 1, 0, 0, 0, 1, 100, 100, 150 };
                    log("product avatar validation starting " + model);
                    set.Invoke(group, new object[] { id, model, pose });
                    var entity = (GameEntity)((IDictionary)field.GetValue(group))[id];
                    if (entity == null || entity.Pointer == UIntPtr.Zero ||
                        (entity.EntityFlags & (EntityFlags.DontSaveToScene | EntityFlags.NonModifiableFromEditor)) !=
                            (EntityFlags.DontSaveToScene | EntityFlags.NonModifiableFromEditor))
                        throw new InvalidOperationException("Temporary avatar flags are missing: " + model);
                    var all = new List<GameEntity> { entity }; var children = new List<GameEntity>();
                    entity.GetChildrenRecursive(ref children); all.AddRange(children);
                    if (!all.Any(item => item != null && item.Pointer != UIntPtr.Zero && item.MultiMeshComponentCount > 0))
                        throw new InvalidOperationException("Temporary avatar has no visible mesh: " + model);
                    log("product avatar validated " + model);
                }
            }
            finally { clear.Invoke(group, new object[] { true }); }
            var after = new List<GameEntity>(); scene.GetEntities(ref after);
            if (after.Any(e => e != null && e.Pointer != UIntPtr.Zero && !original.Contains(e.Pointer)))
                throw new InvalidOperationException("Temporary avatar entities remained after cleanup.");
            log("PASS: all six temporary avatar models were created and removed");
        }
        public void Dispose() { try { session.GetMethod("Stop", BindingFlags.Static | BindingFlags.Public).Invoke(null, new object[] { "Isolated product trial finished" }); } catch { } }
    }
}
