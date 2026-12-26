using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using TaleWorlds.Engine;
using Path = System.IO.Path;

namespace ForgeLink.TerrainEditorTrial
{
    // Separate the AI operations in time so the visible editor status can be
    // inspected after each checkpoint. Only a copied scene is used.
    internal sealed class AiAssertionTrialDriver
    {
        private const BindingFlags Flags = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private readonly string root;
        private readonly Action<string> log;
        private readonly Stopwatch wait = Stopwatch.StartNew();
        private Type bridge;
        private object model, ticket;
        private JObject item;
        private float x, y, z;
        private int stage;
        public AiAssertionTrialDriver(string root, Action<string> log) { this.root = root; this.log = log; }
        public bool Tick(Scene scene)
        {
            if (scene == null) throw new InvalidOperationException("Copied scene changed.");
            if (stage > 0 && wait.ElapsedMilliseconds < (stage == 1 ? 18000 : 8000)) return false;
            wait.Restart();
            if (stage == 0)
            {
                var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
                TrialQtInspector.Dump(assembly, log);
                bridge = assembly.GetType("ForgeLink.Editor.AiEditorBridge", true);
                Call(bridge, null, "Open"); Call(bridge, null, "Tick");
                model = bridge.GetField("model", Flags).GetValue(null);
                model.GetType().GetProperty("BoxMin", Flags).SetValue(model, "-10000,-10000,-10000");
                model.GetType().GetProperty("BoxMax", Flags).SetValue(model, "10000,10000,10000");
                Call(model.GetType(), model, "SetBox"); Call(model.GetType(), model, "Resume");
                var journalType = assembly.GetType("ForgeLink.Editor.AiTaskJournal", true);
                model.GetType().GetField("journal", Flags).SetValue(model, Activator.CreateInstance(journalType, Path.Combine(root, "ai-journal"), scene.GetName(), "assertion investigation", "trial"));
                var policy = bridge.GetField("Policy", Flags).GetValue(null);
                ticket = Call(policy.GetType(), policy, "Ticket");
                stage = 1; log("assertion checkpoint: dock and box ready"); return false;
            }
            if (stage == 1)
            {
                var list = Execute("forgelink_list_objects", new JObject());
                item = ((JArray)list["objects"]).OfType<JObject>().FirstOrDefault(value => (string)value["prefab"] == "merchandise_gold")
                    ?? ((JArray)list["objects"]).OfType<JObject>().FirstOrDefault() ?? throw new InvalidOperationException("No prefab found.");
                var position = (JArray)item["position"]; x = (float)position[0]; y = (float)position[1]; z = (float)position[2];
                stage = 2; log("assertion checkpoint: object list read"); return false;
            }
            JObject Args(float target) => new JObject { ["id"] = item["id"], ["expectedRevision"] = item["revision"], ["x"] = target, ["y"] = y, ["z"] = z };
            if (stage == 2)
            {
                var move = Execute("forgelink_move_object", Args(x + 2));
                if ((bool?)move["ok"] != true) throw new InvalidOperationException("Move failed: " + move);
                item["revision"] = move["revision"];
                stage = 3; log("assertion checkpoint: object moved"); return false;
            }
            if (stage == 3)
            {
                string id = (string)item["id"];
                var fresh = Execute("forgelink_list_objects", new JObject());
                item = ((JArray)fresh["objects"]).OfType<JObject>().First(value => (string)value["id"] == id);
                var copy = Execute("forgelink_duplicate_object", Args(x + 4));
                if ((bool?)copy["ok"] != true) throw new InvalidOperationException("Prefab create failed: " + copy);
                stage = 4; log("assertion checkpoint: prefab created"); return false;
            }
            Call(bridge, null, "Close"); return true;
        }
        private JObject Execute(string name, JObject args) => (JObject)Call(bridge, null, "Execute", name, args, ticket);
        private static object Call(Type type, object target, string name, params object[] args)
        {
            try { return type.GetMethod(name, Flags).Invoke(target, args); }
            catch (TargetInvocationException ex) { throw new InvalidOperationException(name + " failed", ex.InnerException); }
        }
    }
}
