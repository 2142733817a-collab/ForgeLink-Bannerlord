using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using TaleWorlds.Engine;
using Path = System.IO.Path;

namespace ForgeLink.TerrainEditorTrial
{
    // Two separate mock app-server processes use the real Codex client,
    // chat models and editor bridge. Only the freshly generated scene changes.
    internal sealed class AiFreshMockAgentTrialDriver
    {
        private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        private readonly string root; private readonly Action<string> log; private readonly Stopwatch timer = Stopwatch.StartNew();
        private Type bridge, modelType; private object first, second, recording; private float[][] before; private int stage; private bool assertionsComplete;
        internal AiFreshMockAgentTrialDriver(string root, Action<string> log) { this.root = root; this.log = log; }
        private object Get(object target, string name) => target.GetType().GetProperty(name, Flags).GetValue(target);
        private void Set(object target, string name, object value) => target.GetType().GetProperty(name, Flags).SetValue(target, value);
        private object Call(object target, string name) => target.GetType().GetMethod(name, Flags).Invoke(target, null);
        internal bool Tick(Scene scene)
        {
            if (assertionsComplete) return false; // The isolated launcher ends this process after seeing the evidence.
            if (timer.Elapsed > TimeSpan.FromSeconds(55)) throw new TimeoutException("Mock Codex concurrency trial timed out.");
            if (stage == 0)
            {
                var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
                bridge = assembly.GetType("ForgeLink.Editor.AiEditorBridge", true);
                bridge.GetMethod("Open", Flags).Invoke(null, null); bridge.GetMethod("Tick", Flags).Invoke(null, null);
                if (File.Exists(Path.Combine(root, "new-blank-multi-record")))
                {
                    bridge.GetMethod("EnsureRecorder", Flags).Invoke(null, null);
                    var recorder = bridge.GetField("recorderModel", Flags).GetValue(null);
                    string output = Path.Combine(root, "training-record-output"); Directory.CreateDirectory(output);
                    recorder.GetType().GetMethod("SetObservationDirectory", Flags).Invoke(recorder, new object[] { output });
                    bridge.GetMethod("ToggleRecording", Flags).Invoke(null, null);
                    recording = Get(recorder, "Observation") ?? throw new InvalidOperationException("The independent recording did not start.");
                }
                var hub = bridge.GetField("hub", Flags).GetValue(null); var hubType = hub.GetType();
                first = hubType.GetProperty("ActiveModel", Flags).GetValue(hub); modelType = first.GetType();
                Set(first, "EphemeralThread", true); Set(first, "BoxMin", "0,40,-20"); Set(first, "BoxMax", "40,100,90"); Call(first, "SetBox");
                hubType.GetMethod("NewChat", Flags).Invoke(hub, null);
                second = hubType.GetProperty("ActiveModel", Flags).GetValue(hub);
                Set(second, "EphemeralThread", true); Set(second, "BoxMin", "60,40,-20"); Set(second, "BoxMax", "100,100,90"); Call(second, "SetBox");
                if (File.Exists(Path.Combine(root, "new-blank-mock-observe-box")))
                {
                    foreach (float x in new[] { 20f, 80f })
                    {
                        var frame = TaleWorlds.Library.MatrixFrame.Identity;
                        frame.origin = new TaleWorlds.Library.Vec3(x, 75, scene.GetTerrainHeight(new TaleWorlds.Library.Vec2(x, 75)));
                        if (GameEntity.Instantiate(scene, "bd_barrel_f", frame, true) == null)
                            throw new InvalidOperationException("The isolated observation object could not be created.");
                    }
                }
                before = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
                Call(first, "Connect"); Call(second, "Connect"); stage = 1;
                log("started two independent mock Codex app-server processes"); return false;
            }
            bridge.GetMethod("Tick", Flags).Invoke(null, null);
            foreach (var item in new[] { first, second })
            {
                string status = (string)Get(item, "Status");
                if (status.Contains("失败")) throw new InvalidOperationException("Mock chat failed: " + status);
            }
            if (stage == 4)
            {
                var completion = (Task)recording.GetType().GetProperty("Completion", Flags).GetValue(recording);
                if (completion == null || !completion.IsCompleted) return false;
                if (completion.IsCanceled || completion.IsFaulted) throw new InvalidOperationException("The concurrent recording did not finish.", completion.Exception);
                string path = Path.Combine((string)recording.GetType().GetProperty("DirectoryPath", Flags).GetValue(recording), "events.jsonl");
                var operations = File.ReadLines(path).Select(JObject.Parse).Where(value => (string)value["kind"] == "ai_operation" &&
                    (string)value["detail"]["status"] == "applied" && (string)value["detail"]["operation"] == "raise_terrain").ToArray();
                if (operations.Length != 2 || operations.Select(value => (string)value["detail"]["chatId"]).Distinct().Count() != 2)
                    throw new InvalidOperationException("The independent recording did not distinguish both AI chats' applied edits.");
                log("independent recording retained both AI edits with distinct chat IDs");
                log("PASS: two mock Codex processes concurrently drove independent chats and edited their own boxes"); assertionsComplete = true; return false;
            }
            if (stage == 1)
            {
                if (!(bool)Get(first, "IsConnected") || !(bool)Get(second, "IsConnected") ||
                    ((Array)Get(first, "Models")).Length < 2 || ((Array)Get(second, "Models")).Length < 2) return false;
                bool observe = File.Exists(Path.Combine(root, "new-blank-mock-observe-box"));
                if (observe) { Set(first, "SelectedModel", 1); Set(second, "SelectedModel", 1); }
                Set(first, "Message", observe ? "observe-left" : "raise-first"); Set(second, "Message", observe ? "observe-right" : "raise-second");
                Call(first, "Send"); Call(second, "Send"); stage = 2; return false;
            }
            if (stage == 2)
            {
                if (!(bool)Get(first, "Working") || !(bool)Get(second, "Working")) return false;
                log("both independent mock Codex turns were running simultaneously"); stage = 3; return false;
            }
            if ((bool)Get(first, "Working") || (bool)Get(second, "Working") ||
                modelType.GetField("journal", Flags).GetValue(first) != null || modelType.GetField("journal", Flags).GetValue(second) != null) return false;
            if (File.Exists(Path.Combine(root, "new-blank-mock-observe-box")))
            {
                string firstText = (string)Get(first, "Conversation"), secondText = (string)Get(second, "Conversation");
                if (!firstText.Contains("BOX_VIEW data=true images=4 success=true edit=true") || !secondText.Contains("BOX_VIEW data=true images=4 success=true edit=true"))
                    throw new InvalidOperationException("A mock Codex did not receive its own Box data, all four images and an applied object edit: first=" + firstText + "; second=" + secondText);
                var actual = new System.Collections.Generic.List<GameEntity>(); scene.GetEntities(ref actual);
                var barrelPositions = actual.Where(value => value != null && value.Pointer != UIntPtr.Zero && value.GetPrefabName() == "bd_barrel_f")
                    .Select(value => value.GetGlobalFrame().origin.x).ToArray();
                if (!barrelPositions.Any(value => Math.Abs(value - 20.5f) < .01f) || !barrelPositions.Any(value => Math.Abs(value - 80.5f) < .01f))
                    throw new InvalidOperationException("The two mock chats did not each move their own Box object.");
                log("PASS: two mock Codex chats independently received Box data and four images through the real tool protocol");
                assertionsComplete = true; return false;
            }
            string[] summaries = Directory.GetFiles(Path.Combine(root, "ai-data", "chats"), "summary.md", SearchOption.AllDirectories);
            if (summaries.Length != 2 || summaries.Any(path => !File.ReadAllText(path).Contains("已应用：1")))
                throw new InvalidOperationException("Both mock agent operations were not recorded as applied.");
            var after = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
            int side = (int)Math.Round(Math.Sqrt(after[0].Length)); bool left = false, right = false;
            for (int i = 0; i < after[0].Length; i++)
                if (Math.Abs(after[0][i] - before[0][i]) > 0.0001)
                {
                    double x = (i / side) * 100d / (side - 1), y = (i % side) * 100d / (side - 1);
                    if (Math.Abs(x - 20) <= 4.1 && Math.Abs(y - 75) <= 4.1) left = true;
                    else if (Math.Abs(x - 80) <= 4.1 && Math.Abs(y - 75) <= 4.1) right = true;
                    else throw new InvalidOperationException("A mock agent changed terrain outside both requested brushes.");
                }
            if (!left || !right) throw new InvalidOperationException("Both mock agent edits were not visible in terrain samples.");
            if (recording != null)
            {
                bridge.GetMethod("ToggleRecording", Flags).Invoke(null, null); stage = 4; return false;
            }
            log("PASS: two mock Codex processes concurrently drove independent chats and edited their own boxes"); assertionsComplete = true; return false;
        }
    }
}
