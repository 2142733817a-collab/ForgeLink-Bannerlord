using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using Path = System.IO.Path;

namespace ForgeLink.TerrainEditorTrial
{
    // Exercises the installed product session against copied Native scenes only.
    internal sealed class PairedObjectDriver : IDisposable
    {
        private const string Prefab = "merchandise_gold";
        private readonly string role, pairDirectory;
        private readonly bool resourceTrial;
        private readonly Type session;
        private readonly Action<string> log;
        private readonly float startX;
        private readonly Vec3 rotatedForward;
        private int phase;
        public string TargetId { get; private set; }
        public int InitialCount { get; private set; }

        public PairedObjectDriver(Scene scene, string root, Action<string> log, object skippedReport = null)
        {
            this.log = log; role = Environment.GetEnvironmentVariable("FORGELINK_TRIAL_PAIR_ROLE");
            resourceTrial = File.Exists(Path.Combine(root, "resource-paired-trial"));
            if (role != "guest" && role != "owner") throw new InvalidOperationException("Invalid object trial role.");
            pairDirectory = Path.GetFullPath(Environment.GetEnvironmentVariable("FORGELINK_TRIAL_PAIR_DIR") ?? "");
            string baseDirectory = Path.GetDirectoryName(root.TrimEnd('\\', '/'));
            string pairRoot = Path.GetDirectoryName(pairDirectory);
            if (Path.GetFileName(pairDirectory) != "pair-control" || Path.GetDirectoryName(pairRoot) != baseDirectory ||
                !Path.GetFileName(pairRoot).StartsWith("trial-", StringComparison.Ordinal) || !Directory.Exists(pairDirectory) ||
                (File.GetAttributes(pairDirectory) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Invalid isolated object-trial directory.");
            var objects = All(scene).Where(e => e.GetPrefabName() == Prefab).ToArray(); InitialCount = objects.Length;
            var target = objects.Where(e => Math.Abs(e.GetGlobalFrame().origin.x - 243.773f) < .05f &&
                Math.Abs(e.GetGlobalFrame().origin.y - 264.312f) < .05f).ToArray();
            if (target.Length != 1) throw new InvalidOperationException("The copied scene does not have exactly one object-trial target.");
            var frame = target[0].GetGlobalFrame(); startX = frame.origin.x; rotatedForward = frame.rotation.s;
            var assembly = AppDomain.CurrentDomain.GetAssemblies().SingleOrDefault(a => a.GetName().Name == "ForgeLink.Editor");
            session = assembly?.GetType("ForgeLink.Editor.Session", true) ?? throw new InvalidOperationException("Product module not loaded.");
            int port;
            if (!int.TryParse(Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOM_PORT"), out port) || port < 1 || port > 65535)
                throw new InvalidOperationException("Missing object trial room.");
            string key = Environment.GetEnvironmentVariable("FORGELINK_ROOM_KEY");
            string token = role == "owner" ? Environment.GetEnvironmentVariable("FORGELINK_OWNER_TOKEN") : null;
            session.GetMethod("Connect", BindingFlags.Static | BindingFlags.Public).Invoke(null,
                new object[] { "127.0.0.1", port, key, "forgelink_trial_scene", token });
            if (resourceTrial && role == "guest")
            {
                if (skippedReport == null) throw new InvalidOperationException("Filtered object report is missing.");
                var skipped = skippedReport.GetType().GetField("SkippedEntities").GetValue(skippedReport);
                session.GetMethod("SetDownloadedSkips", BindingFlags.Static | BindingFlags.Public).Invoke(null, new[] { skipped });
            }
        }

        public bool Tick(Scene scene)
        {
            if (!Flag("IsActive")) throw new InvalidOperationException("The object test session disconnected.");
            if (phase == 0)
            {
                if (!Flag("IsReady")) return false;
                var target = All(scene).Single(e => e.GetPrefabName() == Prefab && Math.Abs(e.GetGlobalFrame().origin.x - startX) < .01f &&
                    Math.Abs(e.GetGlobalFrame().origin.y - 264.312f) < .05f);
                string[] tags = target.Tags.Where(t => t != null && t.StartsWith("forgelink_", StringComparison.Ordinal)).ToArray();
                if (tags.Length != 1 || !Guid.TryParseExact(tags[0].Substring("forgelink_".Length), "D", out _))
                    throw new InvalidOperationException("The original object did not receive exactly one identity.");
                TargetId = tags[0]; File.WriteAllText(Path.Combine(pairDirectory, role + "-object-id"), TargetId);
                Ready(role == "guest" ? "guest-product-ready" : "owner-product-ready"); phase = 1; return false;
            }
            if (phase == 1)
            {
                if (!File.Exists(Path.Combine(pairDirectory, "guest-product-ready")) || !File.Exists(Path.Combine(pairDirectory, "owner-product-ready"))) return false;
                string other = File.ReadAllText(Path.Combine(pairDirectory, (role == "guest" ? "owner" : "guest") + "-object-id"));
                if (other != TargetId) throw new InvalidOperationException("The same original object received different identities.");
                if (resourceTrial && !VerifySkippedRound(scene)) return false;
                if (role == "guest")
                {
                    var entity = RequireTarget(scene); var frame = entity.GetGlobalFrame(); frame.origin.x = startX + 3;
                    entity.SetGlobalFrame(in frame, true); entity.UpdateTriadFrameForEditor();
                    Ready("guest-moved-object"); log("guest moved an original prefab"); phase = 2;
                }
                else phase = 10;
                return false;
            }
            if (role == "owner" && phase == 10 && File.Exists(Path.Combine(pairDirectory, "guest-moved-object")))
            {
                var entity = RequireTarget(scene); var frame = entity.GetGlobalFrame();
                if (Math.Abs(frame.origin.x - (startX + 3)) > .001f) return false;
                RequireCount(scene, InitialCount);
                var s = frame.rotation.s; var f = frame.rotation.f;
                frame.rotation.s = new Vec3(-f.x, -f.y, -f.z); frame.rotation.f = s; frame.origin.x = startX + 5;
                entity.SetGlobalFrame(in frame, true); entity.UpdateTriadFrameForEditor();
                Ready("owner-moved-object"); log("owner received original prefab and moved/rotated it"); phase = 11; return false;
            }
            if (role == "guest" && phase == 2 && File.Exists(Path.Combine(pairDirectory, "owner-moved-object")))
            {
                var entity = RequireTarget(scene); var frame = entity.GetGlobalFrame();
                if (Math.Abs(frame.origin.x - (startX + 5)) > .001f || Difference(frame.rotation.f, rotatedForward) > .001f) return false;
                RequireCount(scene, InitialCount);
                entity.Remove(0); Ready("guest-deleted-object"); log("guest received owner transform and deleted original prefab"); phase = 3; return false;
            }
            if (role == "owner" && phase == 11 && File.Exists(Path.Combine(pairDirectory, "guest-deleted-object")))
            {
                if (Find(scene, TargetId) != null) return false;
                RequireCount(scene, InitialCount - 1); Ready("owner-saw-object-delete");
                log("owner received original prefab deletion"); phase = 12; return true;
            }
            if (role == "guest" && phase == 3 && File.Exists(Path.Combine(pairDirectory, "owner-saw-object-delete")))
            { RequireCount(scene, InitialCount - 1); phase = 4; return true; }
            return phase == 4 || phase == 12;
        }
        public void VerifySaved(Scene scene)
        {
            if (Find(scene, TargetId) != null) throw new InvalidOperationException("Deleted original prefab reappeared after reopening.");
            RequireCount(scene, InitialCount - 1);
            if (resourceTrial && role == "owner")
            {
                string missingTag = File.ReadAllText(Path.Combine(pairDirectory, "owner-missing-id"));
                if (Find(scene, missingTag) == null) throw new InvalidOperationException("The host's unavailable-to-guest prefab was lost after saving.");
                log("PASS: skipped original remained in the host scene after save and reopen");
            }
            log("PASS: original prefab remained deleted after save and reopen");
        }
        private bool VerifySkippedRound(Scene scene)
        {
            string moved = Path.Combine(pairDirectory, "owner-missing-moved");
            string ignored = Path.Combine(pairDirectory, "guest-missing-ignored");
            string idFile = Path.Combine(pairDirectory, "owner-missing-id");
            if (role == "owner" && !File.Exists(moved))
            {
                var target = All(scene).Single(e => e.GetPrefabName() == "wooden_platform_c" &&
                    Math.Abs(e.GetGlobalFrame().origin.x - 302.448f) < .01f && Math.Abs(e.GetGlobalFrame().origin.y - 195.196f) < .01f);
                string tag = target.Tags.Single(t => t != null && t.StartsWith("forgelink_", StringComparison.Ordinal));
                var frame = target.GetGlobalFrame(); frame.origin.x += 2; target.SetGlobalFrame(in frame, true); target.UpdateTriadFrameForEditor();
                File.WriteAllText(idFile, tag); Ready("owner-missing-moved"); log("owner moved prefab filtered from guest copy"); return false;
            }
            if (role == "guest" && !File.Exists(ignored))
            {
                if (!File.Exists(moved) || !File.Exists(idFile)) return false;
                string tag = File.ReadAllText(idFile);
                var skipped = (System.Collections.IDictionary)session.GetField("skippedObjects", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
                if (!skipped.Contains(tag.Substring("forgelink_".Length))) return false;
                if (Find(scene, tag) != null) throw new InvalidOperationException("Filtered prefab appeared in guest scene.");
                Ready("guest-missing-ignored"); log("guest ignored the host prefab without publishing a deletion");
            }
            if (!File.Exists(ignored)) return false;
            if (role == "owner" && Find(scene, File.ReadAllText(idFile)) == null)
                throw new InvalidOperationException("Filtered guest copy caused deletion of the host prefab.");
            return true;
        }
        private static float Difference(Vec3 a, Vec3 b) => Math.Abs(a.x - b.x) + Math.Abs(a.y - b.y) + Math.Abs(a.z - b.z);
        private static List<GameEntity> All(Scene scene) { var all = new List<GameEntity>(); scene.GetEntities(ref all); return all.Where(e => e != null && e.Pointer != UIntPtr.Zero).ToList(); }
        private static GameEntity Find(Scene scene, string tag) => All(scene).SingleOrDefault(e => e.Tags.Contains(tag));
        private GameEntity RequireTarget(Scene scene) => Find(scene, TargetId) ?? throw new InvalidOperationException("Original prefab target is missing.");
        private static void RequireCount(Scene scene, int expected)
        { if (All(scene).Count(e => e.GetPrefabName() == Prefab) != expected) throw new InvalidOperationException("Original prefab count changed unexpectedly."); }
        private bool Flag(string name) => (bool)session.GetProperty(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).GetValue(null);
        private void Ready(string name) => File.WriteAllText(Path.Combine(pairDirectory, name), "ready");
        public void Dispose() { try { session.GetMethod("Stop", BindingFlags.Static | BindingFlags.Public).Invoke(null, new object[] { "Isolated object trial finished" }); } catch { } }
    }
}
