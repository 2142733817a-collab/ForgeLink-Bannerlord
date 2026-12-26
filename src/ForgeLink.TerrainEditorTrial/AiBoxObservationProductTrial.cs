using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Path = System.IO.Path;

namespace ForgeLink.TerrainEditorTrial
{
    // Real product renderer and visibility restoration on an isolated blank map.
    internal sealed class AiBoxObservationProductTrial
    {
        private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        private readonly string root;
        private readonly Action<string> log;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private Type observation, visibility;
        private object policyA, policyB, boxA, boxB, plansA;
        private Type policyType, boundsType;
        private GameEntity normal, previouslyEnabled, hidden, other;
        private Task first, second, stale;
        private string identity;
        private Vec2 initialProjection;
        private bool checkedFirst, editedOther, changedBox;
        private int stage, seeded;
        private long slowestObservationTick;

        internal AiBoxObservationProductTrial(string root, Action<string> log) { this.root = root; this.log = log; }
        internal bool Tick(Scene scene)
        {
            if (stage == 3) return false;
            if (clock.Elapsed > TimeSpan.FromSeconds(65)) throw new TimeoutException("The product Box observation test timed out.");
            if (stage == 0)
            {
                GameEntity Create(float x, float y, bool large)
                {
                    var frame = MatrixFrame.Identity;
                    frame.origin = new Vec3(x, y, scene.GetTerrainHeight(new Vec2(x, y)));
                    if (large) frame.rotation.ApplyScaleLocal(new Vec3(4, 4, 4));
                    var item = GameEntity.Instantiate(scene, "bd_barrel_f", frame, true);
                    if (item == null || item.Pointer == UIntPtr.Zero) throw new InvalidOperationException("Test object was not created.");
                    return item;
                }
                if (File.Exists(Path.Combine(root, "new-blank-box-observation-stress")) && seeded < 320)
                {
                    for (int n = 0; n < 8 && seeded < 320; n++, seeded++)
                    {
                        // Most test objects are outside either Box; the rest
                        // exercise restoring many temporary visibility flags.
                        float x = seeded < 256 ? 2 + (seeded % 16) * 1.5f : 42 + ((seeded - 256) % 8) * .6f;
                        float y = seeded < 256 ? 72 + (seeded / 16) * 1.5f : 54 + ((seeded - 256) / 8) * .6f;
                        Create(x, y, false);
                    }
                    if (seeded == 320) log("created 320 fresh-scene stress objects incrementally");
                    return false;
                }
                normal = Create(50, 50, true); previouslyEnabled = Create(43, 44, false);
                hidden = Create(57, 44, false); other = Create(82, 82, true);
                previouslyEnabled.SetDoNotCheckVisibility(true); hidden.SetVisibilityExcludeParents(false);
                var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
                observation = assembly.GetType("ForgeLink.Editor.AiBoxObservation", true);
                visibility = assembly.GetType("ForgeLink.Editor.AiBoxVisibility", true);
                policyType = assembly.GetType("ForgeLink.Editor.AiEditPolicy", true);
                boundsType = assembly.GetType("ForgeLink.Editor.AiBounds", true);
                var planType = assembly.GetType("ForgeLink.Editor.AiBoxCameraPlan", true);
                policyA = Activator.CreateInstance(policyType, new object[] { null, null });
                policyB = Activator.CreateInstance(policyType, new object[] { null, null });
                double c = Math.Cos(Math.PI / 6), s = Math.Sin(Math.PI / 6);
                boxA = boundsType.GetMethod("FromFrame", Flags).Invoke(null,
                    new object[] { 50d, 50d, 40d, 30d*c, 30d*s, 0d, -30d*s, 30d*c, 0d, 0d, 0d, 20d });
                boxB = Activator.CreateInstance(boundsType, new object[] { 70d, 70d, 30d, 95d, 95d, 50d });
                identity = scene.GetName() + "|" + scene.Pointer.ToUInt64().ToString("x", CultureInfo.InvariantCulture);
                policyType.GetMethod("SetBox", Flags).Invoke(policyA, new[] { identity, boxA });
                policyType.GetMethod("SetBox", Flags).Invoke(policyB, new[] { identity, boxB });
                plansA = planType.GetMethod("Overview", Flags).Invoke(null, new object[] { boxA, new JObject(), null });
                var plansB = planType.GetMethod("Overview", Flags).Invoke(null, new object[] { boxB, new JObject(), null });
                initialProjection = MBEditor.GetEditorSceneView().WorldPointToScreenPoint(new Vec3(50, 50, 31));
                var begin = observation.GetMethod("Begin", Flags);
                first = (Task)begin.Invoke(null, new[] { scene, identity, policyA, boxA, plansA, Path.Combine(root, "views-a") });
                second = (Task)begin.Invoke(null, new[] { scene, identity, policyB, boxB, plansB, Path.Combine(root, "views-b") });
                stage = 1; log("queued two independent chats, each with four Box views in one result"); return false;
            }
            var currentRequest = observation.GetField("active", Flags).GetValue(null);
            string currentStage = currentRequest == null ? "dequeue" : currentRequest.GetType().GetField("Stage", Flags).GetValue(currentRequest).ToString();
            long began = Stopwatch.GetTimestamp();
            observation.GetMethod("Tick", Flags).Invoke(null, new object[] { scene, identity });
            long elapsed = Stopwatch.GetTimestamp() - began;
            slowestObservationTick = Math.Max(slowestObservationTick, elapsed);
            if (elapsed > Stopwatch.Frequency / 20)
                log("observation stage " + currentStage + " took " + (1000d * elapsed / Stopwatch.Frequency).ToString("0.0", CultureInfo.InvariantCulture) + " ms");
            bool Flag(GameEntity value) => (bool)visibility.GetMethod("NoVisibilityCheck", Flags).Invoke(null, new object[] { value });
            if (stage == 2)
            {
                if (!changedBox && Flag(normal))
                {
                    var replacement = Activator.CreateInstance(boundsType, new object[] { 5d, 5d, 30d, 25d, 25d, 50d });
                    policyType.GetMethod("SetBox", Flags).Invoke(policyA, new[] { identity, replacement });
                    changedBox = true; return false;
                }
                if (!stale.IsCompleted) return false;
                if (!changedBox || !stale.IsFaulted || Flag(normal) || !Flag(previouslyEnabled) || Flag(hidden) || Flag(other))
                    throw new InvalidOperationException("A Box changed during observation was not canceled or did not restore the original flags.");
                log("slowest product observation Tick: " + (1000d * slowestObservationTick / Stopwatch.Frequency).ToString("0.0", CultureInfo.InvariantCulture) + " ms");
                log("PASS: product returned four Box views per chat, restored visibility and preserved a concurrent edit");
                stage = 3; return false;
            }
            if (stage == 1 && !editedOther && Flag(normal))
            {
                if (!Flag(previouslyEnabled) || Flag(hidden) || Flag(other))
                    throw new InvalidOperationException("Box visibility changes leaked to hidden or other-chat objects.");
                var frame = other.GetGlobalFrame(); frame.origin = new Vec3(84, 82, frame.origin.z); other.SetGlobalFrame(frame, true);
                editedOther = true; log("while chat A was observing, an unrelated scene object was moved independently");
            }
            if (stage == 1 && first.IsCompleted && !checkedFirst)
            {
                first.GetAwaiter().GetResult();
                if (!editedOther || Flag(normal) || !Flag(previouslyEnabled) || Flag(hidden) || Flag(other))
                    throw new InvalidOperationException("Original visibility flags were not restored after the first chat.");
                if (Math.Abs(other.GetGlobalFrame().origin.x - 84) > .01f) throw new InvalidOperationException("The unrelated edit was overwritten.");
                VerifyImages(first, true); checkedFirst = true; log("first chat saw four views; original flags and the concurrent edit were preserved");
            }
            if (stage == 1 && second.IsCompleted)
            {
                second.GetAwaiter().GetResult();
                if (!checkedFirst || Flag(normal) || !Flag(previouslyEnabled) || Flag(hidden) || Flag(other))
                    throw new InvalidOperationException("The second chat did not restore the original flags.");
                VerifyImages(second, false);
                var now = MBEditor.GetEditorSceneView().WorldPointToScreenPoint(new Vec3(50, 50, 31));
                log("main editor projection before=" + initialProjection + "; after=" + now + "; unrelated object x=" + other.GetGlobalFrame().origin.x);
                stale = (Task)observation.GetMethod("Begin", Flags).Invoke(null, new[] { scene, identity, policyA, boxA, plansA, Path.Combine(root, "views-stale") });
                stage = 2; return false;
            }
            return false;
        }
        private static void VerifyImages(Task task, bool checkObject)
        {
            var values = (Array)task.GetType().GetProperty("Result").GetValue(task);
            if (values.Length != 4) throw new InvalidOperationException("The product did not return all four directions.");
            foreach (var value in values)
            {
                var type = value.GetType();
                string path = (string)type.GetField("Path", Flags).GetValue(value);
                var preview = (byte[])type.GetField("Preview", Flags).GetValue(value);
                if (preview == null || preview.Length < 1000 || !File.Exists(path)) throw new InvalidDataException("A Box view has no valid image.");
                if (!checkObject) continue;
                using (var image = new Bitmap(path))
                {
                    int dark = 0;
                    for (int y = image.Height / 4; y < image.Height * 3 / 4; y += 4)
                        for (int x = image.Width / 4; x < image.Width * 3 / 4; x += 4)
                        { var c = image.GetPixel(x, y); if (c.R < 65 && c.G < 65 && c.B < 65) dark++; }
                    if (dark < 25) throw new InvalidDataException("A Box image did not visibly contain the dark test barrel.");
                }
            }
        }
    }
}
