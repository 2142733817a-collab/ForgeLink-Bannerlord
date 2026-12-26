using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using TaleWorlds.Engine;

namespace ForgeLink.TerrainEditorTrial
{
    // The driver only observes. The visible UI test clicks and drags the
    // generated box in a copied scene through the normal editor controls.
    internal sealed class AiBoxUiTrialDriver
    {
        private const BindingFlags Flags = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private readonly Action<string> log;
        private readonly Stopwatch timeout = Stopwatch.StartNew();
        private Type bridge;
        private object initial;
        private int stage;
        public AiBoxUiTrialDriver(Action<string> log) { this.log = log; }
        public bool Tick(Scene scene)
        {
            if (scene == null) throw new InvalidOperationException("Copied scene changed.");
            if (timeout.Elapsed > TimeSpan.FromSeconds(120)) throw new TimeoutException("Mouse placement or scaling was not observed.");
            if (stage == 0)
            {
                var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
                bridge = assembly.GetType("ForgeLink.Editor.AiEditorBridge", true);
                Call(bridge, null, "Open"); Call(bridge, null, "Tick");
                log("AI box UI ready; waiting for Generate Box and a ground click"); stage = 1; return false;
            }
            var handle = bridge.GetField("boxHandle", Flags).GetValue(null);
            if (handle == null) return false;
            object current = Call(handle.GetType(), handle, "ReadBounds", scene);
            if (stage == 1)
            {
                initial = current; stage = 2;
                log("ground click generated the temporary AI box; waiting for a gizmo resize"); return false;
            }
            if (stage == 2 && Changed(initial, current))
            {
                var policy = bridge.GetField("Policy", Flags).GetValue(null);
                string sceneId = (string)Call(bridge, null, "SceneIdentity");
                object[] args = { sceneId, null };
                bool available = (bool)policy.GetType().GetMethod("TryGetBox", Flags).Invoke(policy, args);
                if (!available || Changed(args[1], current)) return false;
                if (!(bool)policy.GetType().GetProperty("Paused", Flags).GetValue(policy)) throw new InvalidOperationException("Changing the box did not pause AI editing.");
                log("gizmo change reached the allowed bounds and paused AI editing");
                Call(bridge, null, "Close"); return true;
            }
            return false;
        }
        private static bool Changed(object a, object b)
        {
            var type = a.GetType();
            foreach (string name in new[] { "MinX", "MinY", "MinZ", "MaxX", "MaxY", "MaxZ" })
                if (Math.Abs((double)type.GetField(name, Flags).GetValue(a) - (double)type.GetField(name, Flags).GetValue(b)) > 0.05) return true;
            return false;
        }
        private static object Call(Type type, object target, string name, params object[] args)
        {
            try { return type.GetMethod(name, Flags).Invoke(target, args); }
            catch (TargetInvocationException ex) { throw new InvalidOperationException(name + " failed", ex.InnerException); }
        }
    }
}
