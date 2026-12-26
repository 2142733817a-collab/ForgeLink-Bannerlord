using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using TaleWorlds.Engine;
using Path = System.IO.Path;

namespace ForgeLink.TerrainEditorTrial
{
    // Exercises the real product bridge with two local chats, on a newly
    // generated throwaway scene. No Codex account or user map is involved.
    internal static class AiFreshMultiChatTrialDriver
    {
        private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        internal static void Run(Scene scene, string root, Action<string> log)
        {
            var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
            var bridge = assembly.GetType("ForgeLink.Editor.AiEditorBridge", true);
            bridge.GetMethod("Open", Flags).Invoke(null, null);
            bridge.GetMethod("Tick", Flags).Invoke(null, null);
            var hub = bridge.GetField("hub", Flags).GetValue(null);
            var hubType = hub.GetType(); var modelProperty = hubType.GetProperty("ActiveModel", Flags);
            object first = modelProperty.GetValue(hub), policyA = bridge.GetField("Policy", Flags).GetValue(null);
            var modelType = first.GetType(); var policyType = policyA.GetType();
            void Box(object target, string min, string max)
            {
                modelType.GetProperty("BoxMin", Flags).SetValue(target, min);
                modelType.GetProperty("BoxMax", Flags).SetValue(target, max);
                modelType.GetMethod("SetBox", Flags).Invoke(target, null);
            }
            Box(first, "0,40,-20", "40,100,90");
            modelType.GetMethod("Resume", Flags).Invoke(first, null);
            if ((bool)policyType.GetProperty("Paused", Flags).GetValue(policyA)) throw new InvalidOperationException("First chat Box did not activate.");
            hubType.GetMethod("NewChat", Flags).Invoke(hub, null);
            object second = modelProperty.GetValue(hub), policyB = bridge.GetField("Policy", Flags).GetValue(null);
            if (ReferenceEquals(first, second) || ReferenceEquals(policyA, policyB)) throw new InvalidOperationException("Chats share a model or policy.");
            Box(second, "20,50,-20", "60,100,90");
            if ((bool)policyType.GetProperty("HasBox", Flags).GetValue(policyB)) throw new InvalidOperationException("Overlapping chat Boxes were accepted.");
            Box(second, "60,40,-20", "100,100,90"); modelType.GetMethod("Resume", Flags).Invoke(second, null);
            if ((bool)policyType.GetProperty("Paused", Flags).GetValue(policyB)) throw new InvalidOperationException("Second chat Box did not activate.");
            var journalType = assembly.GetType("ForgeLink.Editor.AiTaskJournal", true);
            for (int i = 0; i < 2; i++)
                modelType.GetField("journal", Flags).SetValue(i == 0 ? first : second,
                    Activator.CreateInstance(journalType, Path.Combine(root, "multi-chat-journal-" + i), scene.GetName(), "isolated multichat trial", "trial"));
            var queue = modelType.GetMethod("QueueTool", Flags);
            Task<JObject> Raise(object target, int x) => (Task<JObject>)queue.Invoke(target, new object[] {
                "forgelink_raise_terrain", new JObject { ["x"] = x, ["y"] = 75, ["radius"] = 4, ["amount"] = 0.2 } });
            var before = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
            var a = Raise(first, 20); var b = Raise(second, 80);
            bridge.GetMethod("Tick", Flags).Invoke(null, null);
            if (!a.IsCompleted || b.IsCompleted || !(bool)a.Result["success"]) throw new InvalidOperationException("The first frame did not execute exactly the first chat's edit: " + (a.IsCompleted ? a.Result.ToString() : "pending"));
            bridge.GetMethod("Tick", Flags).Invoke(null, null);
            if (!b.IsCompleted || !(bool)b.Result["success"]) throw new InvalidOperationException("The second chat's edit did not execute: " + (b.IsCompleted ? b.Result.ToString() : "pending"));
            var after = NativeTerrainTrial.CaptureEditableHeights(scene, _ => { });
            int side = (int)Math.Round(Math.Sqrt(after[0].Length)); bool left = false, right = false;
            for (int i = 0; i < after[0].Length; i++)
                if (Math.Abs(after[0][i] - before[0][i]) > 0.0001)
                {
                    double x = (i / side) * 100d / (side - 1), y = (i % side) * 100d / (side - 1);
                    if (Math.Abs(x - 20) <= 4.1 && Math.Abs(y - 75) <= 4.1) left = true;
                    else if (Math.Abs(x - 80) <= 4.1 && Math.Abs(y - 75) <= 4.1) right = true;
                    else throw new InvalidOperationException("An edit changed heights outside both requested brushes.");
                }
            if (!left || !right) throw new InvalidOperationException("Both chat edits were not reflected in terrain samples.");
            var cross = Raise(second, 20); bridge.GetMethod("Tick", Flags).Invoke(null, null);
            if (!cross.IsCompleted || (bool)cross.Result["success"]) throw new InvalidOperationException("A chat edited the other chat's region.");
            var pending = Raise(second, 80); bridge.GetMethod("PauseAll", Flags).Invoke(null, null); bridge.GetMethod("Tick", Flags).Invoke(null, null);
            if (!pending.IsCompleted || (bool)pending.Result["success"] || !(bool)policyType.GetProperty("Paused", Flags).GetValue(policyA) ||
                !(bool)policyType.GetProperty("Paused", Flags).GetValue(policyB)) throw new InvalidOperationException("Pause all did not reject the queued edit.");
            log("PASS: two independent chats edited separate boxes on the new terrain, respected overlap and pause-all, and serialized writes");
        }
    }
}
