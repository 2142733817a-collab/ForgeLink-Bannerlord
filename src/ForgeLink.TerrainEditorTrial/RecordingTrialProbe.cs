using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using TaleWorlds.MountAndBlade;

namespace ForgeLink.TerrainEditorTrial
{
    // Drives only the trial editor's own Qt actions; no desktop automation or
    // existing scene is involved. The folder chooser itself is tested by the
    // model contract and left for the user to operate interactively.
    internal sealed class RecordingTrialProbe
    {
        private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        [DllImport("Qt5Widgets.dll", EntryPoint = "?trigger@QAction@@QEAAXXZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern void Trigger(IntPtr action);
        private readonly string root, selected;
        private readonly Action<string> log;
        private readonly Stopwatch wait = Stopwatch.StartNew();
        private readonly Type bridge, menu, dock, observation;
        private object model, recording;
        private int stage;
        private bool terrainTested;

        internal RecordingTrialProbe(string root, Action<string> log)
        {
            this.root = root; this.log = log;
            selected = Path.Combine(root, "training-record-output");
            Directory.CreateDirectory(selected);
            var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
            bridge = assembly.GetType("ForgeLink.Editor.AiEditorBridge", true);
            menu = assembly.GetType("ForgeLink.Editor.NativeMenu", true);
            dock = assembly.GetType("ForgeLink.Editor.NativeAiDock", true);
            observation = assembly.GetType("ForgeLink.Editor.AiEditorObservation", true);
        }

        internal bool Tick()
        {
            if (wait.Elapsed > TimeSpan.FromSeconds(30)) throw new InvalidOperationException("The independent recording trial timed out.");
            IntPtr action = FindRecordAction();
            if (action == IntPtr.Zero) return false;
            if (stage == 0)
            {
                if ((bool)dock.GetProperty("IsActive", Flags).GetValue(null)) throw new InvalidOperationException("The AI chat was unexpectedly open.");
                bridge.GetMethod("EnsureRecorder", Flags).Invoke(null, null);
                model = bridge.GetField("recorderModel", Flags).GetValue(null) ?? throw new InvalidOperationException("The recording model is unavailable.");
                model.GetType().GetMethod("SetObservationDirectory", Flags).Invoke(model, new object[] { selected });
                // Initialize the test renderer before recording so a later
                // placement has an observable before and after baseline.
                PlaceTrialFlora(MBEditor._editorScene, 10, 10);
                Trigger(action); stage = 1; return false;
            }
            if (stage == 1)
            {
                if (!(bool)model.GetType().GetProperty("IsRecording", Flags).GetValue(model)) return false;
                recording = model.GetType().GetProperty("Observation", Flags).GetValue(model);
                if (recording == null || (bool)dock.GetProperty("IsActive", Flags).GetValue(null))
                    throw new InvalidOperationException("Recording did not start independently of the AI panel.");
                log("top-level recording started in the selected test folder without opening AI chat");
                wait.Restart(); stage = 2; return false;
            }
            if (stage == 2)
            {
                if (!terrainTested && wait.ElapsedMilliseconds >= 500)
                {
                    // Invoke the real observation helpers around an editor-native
                    // brush on the disposable terrain; no desktop input is used.
                    var scene = MBEditor._editorScene;
                    var brush = new JObject { ["toolRaw"] = 2, ["radius"] = 8, ["strength"] = 0.2 };
                    var prior = observation.GetMethod("ReadTerrainPoint", Flags).Invoke(null, new object[] { scene, 50d, 80d });
                    observation.GetField("hoverSample", Flags).SetValue(null, prior);
                    observation.GetField("hoverScene", Flags).SetValue(null, scene.Pointer);
                    observation.GetField("hoverAt", Flags).SetValue(null, Stopwatch.GetTimestamp());
                    observation.GetField("hoverUtc", Flags).SetValue(null, DateTime.UtcNow.ToString("O"));
                    observation.GetMethod("BeginTerrainStroke", Flags).Invoke(null, new object[] { scene, new JArray(50.0, 80.0, 30.0), brush });
                    NativeTerrainTrial.RaiseAt(scene, 50f, 80f, _ => { });
                    observation.GetMethod("FinishTerrainStroke", Flags).Invoke(null, new object[] { recording, scene, "trial_simulated_release" });
                    if (NativeTerrainTrial.InvestigateEditorLayerAddition(scene, "rock_cliff", true, log) != 1)
                        throw new InvalidOperationException("The recording trial could not prepare its test material layer.");
                    var materialBrush = new JObject { ["toolRaw"] = 1, ["selectedLayerRaw"] = 1, ["radius"] = 8, ["strength"] = 0.6 };
                    observation.GetMethod("BeginTerrainStroke", Flags).Invoke(null, new object[] { scene, new JArray(65.0, 80.0, 30.0), materialBrush });
                    NativeTerrainTrial.PaintAt(scene, 65f, 80f, 2, _ => { });
                    observation.GetMethod("FinishTerrainStroke", Flags).Invoke(null, new object[] { recording, scene, "trial_material_release" });
                    // Exercise the user-recording reader around a test-only
                    // native placement on this new, disposable terrain.
                    observation.GetMethod("Capture", Flags).Invoke(null, new object[] { recording, scene });
                    PlaceTrialFlora(scene, 30, 50);
                    terrainTested = true;
                }
                if (wait.ElapsedMilliseconds < 2500) return false;
                observation.GetMethod("Capture", Flags).Invoke(null, new object[] { recording, MBEditor._editorScene });
                string label = (string)model.GetType().GetProperty("RecordButtonText", Flags).GetValue(model);
                if (!label.StartsWith("结束记录 00:", StringComparison.Ordinal) || label.EndsWith("00:00", StringComparison.Ordinal))
                    throw new InvalidOperationException("The top recording timer did not advance.");
                Trigger(action); wait.Restart(); stage = 3; return false;
            }
            if ((bool)model.GetType().GetProperty("IsRecording", Flags).GetValue(model)) return false;
            var type = recording.GetType();
            var completion = (Task)type.GetProperty("Completion", Flags).GetValue(recording);
            if (completion == null || !completion.IsCompleted) return false;
            if (completion.IsFaulted || completion.IsCanceled) throw new InvalidOperationException("The recording did not finish writing.", completion.Exception);
            string directory = (string)type.GetProperty("DirectoryPath", Flags).GetValue(recording);
            if (!Path.GetFullPath(directory).StartsWith(Path.GetFullPath(selected).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The recording was not written to the selected folder.");
            string events = File.ReadAllText(Path.Combine(directory, "events.jsonl"));
            if (!events.Contains("recording_started") || !events.Contains("baseline") || !events.Contains("recording_finished") ||
                !File.Exists(Path.Combine(directory, "操作日志.md"))) throw new InvalidOperationException("The independent recording did not contain its expected observations.");
            var interaction = File.ReadLines(Path.Combine(directory, "events.jsonl")).Select(JObject.Parse)
                .Single(value => (string)value["kind"] == "terrain_interaction_samples" && (string)value["detail"]["completion"] == "trial_simulated_release");
            var center = ((JArray)interaction["detail"]["samples"]).Single(value => (double)value["firstObserved"]["x"] == 50 && (double)value["firstObserved"]["y"] == 80);
            if ((string)center["firstPhase"] != "pre_press" || (double)center["endObserved"]["height"] <= (double)center["firstObserved"]["height"] + 0.01 ||
                !(bool)center["firstObserved"]["layersCaptured"] || !(bool)center["endObserved"]["layersCaptured"])
                throw new InvalidOperationException("The recorded terrain interaction did not retain its before/after height and layer samples.");
            var material = File.ReadLines(Path.Combine(directory, "events.jsonl")).Select(JObject.Parse)
                .Single(value => (string)value["kind"] == "terrain_interaction_samples" && (string)value["detail"]["completion"] == "trial_material_release");
            var painted = ((JArray)material["detail"]["samples"]).Single(value => (double)value["firstObserved"]["x"] == 65 && (double)value["firstObserved"]["y"] == 80);
            if ((double)painted["endObserved"]["layers"]["rock_cliff"] <= (double)painted["firstObserved"]["layers"]["rock_cliff"] + 0.01)
                throw new InvalidOperationException("The recorded material interaction did not retain the changed layer weight.");
            var changes = File.ReadLines(Path.Combine(directory, "events.jsonl")).Select(JObject.Parse)
                .Where(value => (string)value["kind"] == "scene_changes").Select(value => value.ToString()).ToArray();
            if (!changes.Any(value => value.Contains("terrain_layer_list_changed")))
                throw new InvalidOperationException("The recording did not capture the test layer list change.");
            var floraChanges = File.ReadLines(Path.Combine(directory, "events.jsonl")).Select(JObject.Parse)
                .Where(value => (string)value["kind"] == "flora_render_changes").ToArray();
            if (!floraChanges.Any(value => value.ToString().Contains("flora_grass_b") && value.ToString().Contains("sample_appeared")))
                throw new InvalidOperationException("The recording did not capture the independently placed test flora as a renderer observation.");
            string readable = File.ReadAllText(Path.Combine(directory, "操作日志.md"));
            if (!readable.Contains("高度 30 →") || !readable.Contains("图层权重 rock_cliff 0 → 1") || !readable.Contains("采样出现 flora_grass_b"))
                throw new InvalidOperationException("The readable log did not explain the observed terrain and flora samples.");
            log("trial-only terrain interactions recorded brush settings and matching before/after height and material samples");
            log("trial-only user recording observed a native standalone flora placement after renderer initialization without assigning authorship");
            if (Directory.GetFiles(directory, "地图制作总结-*.md").Length != 0 || Directory.Exists(Path.Combine(root, "ai-data", "chats")) ||
                (bool)dock.GetProperty("IsActive", Flags).GetValue(null)) throw new InvalidOperationException("Recording unexpectedly opened chat or generated a summary.");
            log("PASS: top-level recording timer, selected folder, local events and stop worked without AI chat or automatic summary");
            return true;
        }

        private IntPtr FindRecordAction()
        {
            IntPtr window = (IntPtr)menu.GetMethod("EditorWindowHandle", Flags).Invoke(null, null);
            if (window == IntPtr.Zero) return IntPtr.Zero;
            IntPtr bar = (IntPtr)menu.GetMethod("FindMenu", Flags).Invoke(null, new object[] { window });
            return bar == IntPtr.Zero ? IntPtr.Zero : (IntPtr)menu.GetMethod("FindActionNamed", Flags).Invoke(null, new object[] { bar, "ForgeLink.NativeMenu.RecordEditor.v1" });
        }

        private static void PlaceTrialFlora(TaleWorlds.Engine.Scene scene, float x, float y)
        {
            var engine = typeof(TaleWorlds.Engine.Scene).Assembly;
            var service = engine.GetType("TaleWorlds.Engine.EngineApplicationInterface", true).GetField("ITerrainEdit", Flags).GetValue(null);
            var contract = engine.GetType("TaleWorlds.Engine.ITerrainEdit", true);
            var frame = TaleWorlds.Library.MatrixFrame.Identity;
            frame.origin = new TaleWorlds.Library.Vec3(x, y, scene.GetTerrainHeight(new TaleWorlds.Library.Vec2(x, y)));
            contract.GetMethod("AddPlacedFlora", Flags).Invoke(service, new object[] { scene, "flora_grass_b", frame });
            contract.GetMethod("FinalizeFlora", Flags).Invoke(service, new object[] { scene });
        }
    }
}
