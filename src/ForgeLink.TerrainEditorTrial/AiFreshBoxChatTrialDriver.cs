using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using Path = System.IO.Path;

namespace ForgeLink.TerrainEditorTrial
{
    // Exercises the actual bridge, temporary native Box, task model and Codex
    // protocol on the isolated blank scene. The placement coordinate is passed
    // into the same implementation used after a viewport click; no input is
    // sent to the user's desktop.
    internal sealed class AiFreshBoxChatTrialDriver
    {
        private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        private readonly Action<string> log;
        private readonly string root;
        private readonly bool reopenMap;
        private readonly bool restoreOnly;
        private readonly Stopwatch timer = Stopwatch.StartNew();
        private Type bridge;
        private object model;
        private int stage;
        private bool completed;

        internal AiFreshBoxChatTrialDriver(string root, Action<string> log)
        {
            this.root = root; this.log = log;
            reopenMap = File.Exists(Path.Combine(root, "new-blank-box-reopen"));
            restoreOnly = File.Exists(Path.Combine(root, "new-blank-box-restore-only"));
        }
        private static object Get(object target, string name) => target.GetType().GetProperty(name, Flags).GetValue(target);
        private static void Set(object target, string name, object value) => target.GetType().GetProperty(name, Flags).SetValue(target, value);
        private static object Call(object target, string name) => target.GetType().GetMethod(name, Flags).Invoke(target, null);

        internal bool Tick(Scene scene)
        {
            if (completed) return false; // The isolated launcher stops only its own test process after evidence is written.
            if (timer.Elapsed > TimeSpan.FromSeconds(65)) throw new TimeoutException("The isolated Box/chat test timed out.");
            if (stage == 0)
            {
                var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
                bridge = assembly.GetType("ForgeLink.Editor.AiEditorBridge", true);
                if (restoreOnly)
                {
                    bridge.GetMethod("Tick", Flags).Invoke(null, null);
                    var restoredHub = bridge.GetField("hub", Flags).GetValue(null);
                    if (restoredHub == null) throw new InvalidOperationException("The saved Box did not load when the editor reopened the test map.");
                    model = Get(restoredHub, "ActiveModel");
                    var loaded = ReadScope();
                    if ((string)loaded["scope"] != "box" || (bool?)loaded["paused"] != true ||
                        !(loaded["box"]?["axes"] is JArray loadedAxes) || Math.Abs((double)loadedAxes[0][1]) < 1)
                        throw new InvalidOperationException("The saved rotated Box did not restore safely on editor startup: " + loaded);
                    var dock = assembly.GetType("ForgeLink.Editor.NativeAiDock", true);
                    if ((bool)dock.GetProperty("IsActive", Flags).GetValue(null))
                        throw new InvalidOperationException("Loading a saved Box unexpectedly opened the AI panel.");
                    log("PASS: saved rotated Box loaded automatically after an independent editor restart");
                    completed = true; return false;
                }
                bridge.GetMethod("Open", Flags).Invoke(null, null);
                bridge.GetMethod("Tick", Flags).Invoke(null, null);
                var hub = bridge.GetField("hub", Flags).GetValue(null);
                Call(hub, "NewChat");
                model = Get(hub, "ActiveModel");
                Set(model, "EphemeralThread", true);
                Call(model, "PickBox");
                if (!(bool)bridge.GetField("picking", Flags).GetValue(null))
                    throw new InvalidOperationException("The new chat did not enter Box placement mode.");
                float height = scene.GetTerrainHeight(new Vec2(50, 50));
                if (float.IsNaN(height) || float.IsInfinity(height)) throw new InvalidDataException("The isolated test ground is invalid.");
                bridge.GetMethod("PlaceBoxAt", Flags).Invoke(null, new object[] { scene, new Vec3(50, 50, height) });
                var handle = bridge.GetField("boxHandle", Flags).GetValue(null);
                var entity = (GameEntity)handle.GetType().GetField("entity", Flags).GetValue(handle);
                var frame = entity.GetGlobalFrame(); float cosine = (float)Math.Cos(Math.PI / 6), sine = (float)Math.Sin(Math.PI / 6);
                frame.rotation.s = new Vec3(30 * cosine, 30 * sine, 0);
                frame.rotation.f = new Vec3(-20 * sine, 20 * cosine, 0);
                frame.rotation.u = new Vec3(0, 0, 20);
                entity.SetGlobalFrame(frame, true);
                bridge.GetMethod("SyncBox", Flags).Invoke(null, new object[] { scene });
                if (!((string)Get(model, "Scene")).Contains("Box：已生效"))
                    throw new InvalidOperationException("The new chat did not retain its rotated and scaled Box: " + Get(model, "Status"));
                var before = ReadScope();
                if ((string)before["scope"] != "box" || (bool?)before["paused"] != true ||
                    !(before["box"]?["axes"] is JArray axes) || Math.Abs((double)axes[0][1]) < 1)
                    throw new InvalidOperationException("The rotated Box was not registered before the first message: " + before);
                bridge.GetMethod("Close", Flags).Invoke(null, null);
                stage = 1;
                log("generated, rotated and scaled a native Box, then closed the AI bridge to test local restoration");
                return false;
            }
            if (stage == 1)
            {
                bridge.GetMethod("Open", Flags).Invoke(null, null);
                bridge.GetMethod("Tick", Flags).Invoke(null, null);
                var hub = bridge.GetField("hub", Flags).GetValue(null);
                model = Get(hub, "ActiveModel");
                Set(model, "EphemeralThread", true);
                var restored = ReadScope();
                if ((string)restored["scope"] != "box" || (bool?)restored["paused"] != true ||
                    !(restored["box"]?["axes"] is JArray axes) || Math.Abs((double)axes[0][1]) < 1)
                    throw new InvalidOperationException("The rotated Box did not restore without starting a task: " + restored);
                Call(model, "Connect");
                stage = 2;
                log("restored the same chat's rotated Box from its local map record without starting edits");
                return false;
            }
            bridge.GetMethod("Tick", Flags).Invoke(null, null);
            string status = (string)Get(model, "Status");
            if (status.Contains("失败")) throw new InvalidOperationException("The isolated Box/chat failed: " + status);
            if (stage == 2)
            {
                if (!(bool)Get(model, "IsConnected") || ((Array)Get(model, "Models")).Length == 0) return false;
                Set(model, "Message", "box-before-chat");
                Call(model, "Send");
                stage = 3;
                return false;
            }
            string conversation = (string)Get(model, "Conversation");
            if (!conversation.Contains("BOX_TEST ")) return false;
            if (!conversation.Contains("BOX_TEST scope=box paused=false bounds=present axes=present"))
                throw new InvalidOperationException("The mock Codex received an incorrect scene scope: " + conversation);
            if ((bool)Get(model, "Working") || model.GetType().GetField("journal", Flags).GetValue(model) != null) return false;

            var runningPolicy = bridge.GetField("Policy", Flags).GetValue(null);
            string sceneId = (string)bridge.GetMethod("SceneIdentity", Flags).Invoke(null, null);
            object currentTicket = Call(runningPolicy, "Ticket");
            Type boundsType = bridge.Assembly.GetType("ForgeLink.Editor.AiBounds", true);
            object inside = Activator.CreateInstance(boundsType, new object[] { 49d, 49d, 39d, 51d, 51d, 41d });
            object outside = Activator.CreateInstance(boundsType, new object[] { 65d, 63d, 39d, 66d, 64d, 41d });
            var begin = runningPolicy.GetType().GetMethod("TryBeginObject", Flags);
            object[] insideArgs = { currentTicket, sceneId, inside, null, null };
            if (!(bool)begin.Invoke(runningPolicy, insideArgs)) throw new InvalidOperationException("An object inside the rotated Box was rejected.");
            ((IDisposable)insideArgs[4]).Dispose();
            object[] outsideArgs = { currentTicket, sceneId, outside, null, null };
            if ((bool)begin.Invoke(runningPolicy, outsideArgs))
            { ((IDisposable)outsideArgs[4]).Dispose(); throw new InvalidOperationException("An object outside the rotated Box was incorrectly authorized."); }

            // Exercise the known inconsistent state without changing the
            // native handle: the bridge must re-bind it but leave edits paused.
            var policy = bridge.GetField("Policy", Flags).GetValue(null);
            Call(policy, "Clear");
            var repaired = ReadScope();
            if ((string)repaired["scope"] != "box" || (bool?)repaired["paused"] != true)
                throw new InvalidOperationException("A surviving native Box did not restore its lost policy safely: " + repaired);
            if (reopenMap)
            {
                bridge.GetMethod("Close", Flags).Invoke(null, null);
                // Do not recreate the helper in the still-open old scene;
                // simulate an editor shutdown followed by a map reopen.
                bridge.GetField("autoRestoreScene", Flags).SetValue(null, scene.Pointer);
                bridge.GetField("autoRestoreKey", Flags).SetValue(null,
                    bridge.GetMethod("PersistentSceneKey", Flags).Invoke(null, new object[] { scene }));
                log("rotated Box reached the mock Codex; preparing to save and reopen only the new test map");
                completed = true; return true;
            }
            log("PASS: generated Box was visible to the mock Codex after the first message");
            log("verified that a surviving same-chat Box restores a missing policy without silently resuming edits");
            completed = true;
            return false;
        }

        internal void VerifyReopened(Scene scene)
        {
            bridge.GetMethod("Tick", Flags).Invoke(null, null);
            var hub = bridge.GetField("hub", Flags).GetValue(null);
            if (hub == null) throw new InvalidOperationException("The Box did not load automatically when the map reopened.");
            model = Get(hub, "ActiveModel");
            var restored = ReadScope();
            if ((string)restored["scope"] != "box" || (bool?)restored["paused"] != true ||
                !(restored["box"]?["axes"] is JArray axes) || Math.Abs((double)axes[0][1]) < 1)
                throw new InvalidOperationException("The rotated Box did not restore after reopening the same test map: " + restored);
            string path = Path.Combine(root, "Modules", "ForgeLinkTerrainTrial", "SceneObj", "forgelink_trial_scene", "scene.xscene");
            if (File.Exists(path) && File.ReadAllText(path).Contains("ForgeLink_AI_Box"))
                throw new InvalidOperationException("The temporary Box was saved into the test map.");
            log("PASS: rotated and scaled Box reloaded after reopening the same new test map");
        }

        private JObject ReadScope()
        {
            var policy = bridge.GetField("Policy", Flags).GetValue(null);
            object ticket = Call(policy, "Ticket");
            return (JObject)bridge.GetMethod("Execute", Flags).Invoke(null, new[] { (object)"forgelink_scene_status", new JObject(), ticket });
        }
    }
}
