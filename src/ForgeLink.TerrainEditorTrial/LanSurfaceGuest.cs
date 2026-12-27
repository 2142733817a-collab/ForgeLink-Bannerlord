using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using ForgeLink.Editor;
using ForgeLink.Protocol;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using TaleWorlds.MountAndBlade;

namespace ForgeLink.TerrainEditorTrial
{
    // The SSH account need not have access to the user's Steam session.
    // Only terrain events enter the isolated test. Native calls stay on the
    // editor tick, using the same runtime and native scene adapter as the mod.
    internal sealed class LanSurfaceGuest
    {
        private const string Name = "forgelink_trial_scene";
        private readonly string trial, lab;
        private readonly Action<string> log;
        private readonly Stopwatch elapsed = new Stopwatch();
        private int incoming, outgoing;
        private string run;
        private bool admitted;
        private readonly bool height;
        private PaintSessionRuntime runtime, heights;
        internal bool Busy => runtime == null || runtime.Busy || heights?.Busy == true;
        internal int Rounds => runtime?.CompletedRounds ?? 0;
        internal int HeightRounds => heights?.CompletedRounds ?? 0;
        internal bool Ready => admitted;
        internal LanSurfaceGuest(string trial, Action<string> log, bool height)
        {
            this.trial = trial;
            this.height = height;
            this.log = log;
            lab = Path.GetFullPath(Path.Combine(trial, "..", "..", ".."));
            if (!File.Exists(Path.Combine(trial, "lan-surface-trial")) ||
                !File.Exists(Path.Combine(lab, "ForgeLink.SurfaceLabTests.exe")) ||
                !string.Equals(Path.GetDirectoryName(trial), Path.Combine(lab, "work", "s"), StringComparison.OrdinalIgnoreCase))
                throw new IOException("Invalid test mailbox root.");
            using (File.Open(Path.Combine(trial, "surface-ready"), FileMode.CreateNew)) { }
            log("LAN native guest waiting for the test room");
        }
        private bool Send(object value)
        {
            if (outgoing >= 1024 || run == null) throw new IOException("Test reply limit.");
            string path = Path.Combine(trial, run + "-reply-" + outgoing++ + ".json");
            File.WriteAllText(path + ".part", JsonConvert.SerializeObject(value), new UTF8Encoding(false));
            File.Move(path + ".part", path);
            return true;
        }
        internal void Tick()
        {
            if (run == null)
            {
                string link = Path.Combine(trial, "surface-link");
                if (!File.Exists(link)) return;
                if (!Guid.TryParseExact(File.ReadAllText(link), "N", out var id)) throw new IOException("Invalid lab session.");
                run = id.ToString("N"); elapsed.Start();
            }
            for (int budget = 0; budget < 16; budget++)
            {
                var file = new FileInfo(Path.Combine(lab, run + "-" + incoming + ".json"));
                if (!file.Exists) break;
                if (incoming++ >= 1024 || file.Length > 262144 || (file.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Invalid test event.");
                var message = JObject.Parse(File.ReadAllText(file.FullName));
                string type = (string)message["type"] ?? "";
                if (runtime == null)
                {
                    if (type != "lab_start" || (string)message["version"] != VersionInfo.ModVersion ||
                        !Guid.TryParseExact((string)message["id"], "D", out var peer))
                        throw new InvalidDataException("Incompatible test peer.");
                    string module = Path.Combine(trial, "Modules", "ForgeLinkTerrainTrial");
                    string xml = Path.Combine(module, "SceneObj", Name, "scene.xscene");
                    string terrain = Path.Combine(module, "SceneEditData", Name, "terrain_ed.bin");
                    runtime = new PaintSessionRuntime(false, peer.ToString("D"),
                        new EditorPaintScene(() => MBEditor._editorScene, xml), new SavedPaintBaselines(xml, terrain), Send, log);
                    if (height)
                        heights = new PaintSessionRuntime(false, peer.ToString("D"),
                            new EditorPaintScene(() => MBEditor._editorScene, xml, true), new SavedPaintBaselines(xml, terrain), Send, log, height: true);
                }
                else if (!type.StartsWith("terrain_", StringComparison.Ordinal) || (!runtime.Handle(message) && heights?.Handle(message) != true))
                    throw new InvalidDataException("Unexpected lab message.");
            }
            runtime?.Tick();
            heights?.Tick();
            if (!admitted && runtime?.IsReady == true && (!height || heights?.IsReady == true)) admitted = Send(new { type = "lab_ready" });
        }
        internal void Finish(string hash, string heightHash)
        {
            if (!admitted || Busy || Rounds < 2 || (height && (HeightRounds < 2 || heightHash == null)))
                throw new InvalidOperationException("The native guest is still synchronizing.");
            Send(new { type = "lab_result", hash, heightHash, heightRounds = HeightRounds, rounds = Rounds, elapsed = elapsed.ElapsedMilliseconds });
            runtime.Dispose(); heights?.Dispose();
        }
    }
}
