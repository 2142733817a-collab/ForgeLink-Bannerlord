using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using FilePath = System.IO.Path;
using HarmonyLib;
using TaleWorlds.Engine;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace ForgeLink.EditorProbe
{
    // Read-only proof of editor access. It never modifies a scene or opens a network connection.
    public sealed class SubModule : MBSubModuleBase
    {
        protected override void OnSubModuleLoad()
        {
            base.OnSubModuleLoad();
            try
            {
                new Harmony("ForgeLink.EditorProbe").CreateClassProcessor(typeof(EditorTick)).Patch();
                ProbeLog.Write("Loaded. Select an entity or open a terrain scene and press F10 for a read-only capture.");
            }
            catch (Exception e) { ProbeLog.Write("Patch failed: " + e); }
        }
    }

    [HarmonyPatch(typeof(MBEditor), nameof(MBEditor.TickSceneEditorPresentation))]
    public static class EditorTick
    {
        public static void Postfix()
        {
            if (!MBEditor.IsEditModeOn || !Input.IsKeyPressed(InputKey.F10)) return;
            try
            {
                var scene = MBEditor._editorScene;
                if (scene == null || scene.Pointer == UIntPtr.Zero) { ProbeLog.Write("No scene is open."); return; }
                try { TerrainProbe.Capture(scene); }
                catch (Exception terrainError) { ProbeLog.Write("Terrain capture failed: " + terrainError); }
                var selected = new List<GameEntity>();
                Utilities.GetSelectedEntities(ref selected);
                ProbeLog.Write("Scene=" + scene.GetName() + "; selected=" + selected.Count);
                foreach (var entity in selected)
                {
                    if (entity == null || entity.Pointer == UIntPtr.Zero) continue;
                    var frame = entity.GetGlobalFrame();
                    ProbeLog.Write("Prefab=" + entity.GetPrefabName() + "; frame=" +
                        Vector(frame.rotation.s) + ";" + Vector(frame.rotation.f) + ";" +
                        Vector(frame.rotation.u) + ";" + Vector(frame.origin));
                }
            }
            catch (Exception e) { ProbeLog.Write("Capture failed: " + e); }
        }

        private static string Vector(Vec3 v) => string.Format(CultureInfo.InvariantCulture,
            "{0:R},{1:R},{2:R}", v.x, v.y, v.z);
    }

    // A manual, bounded probe: no native offsets, terrain mutation, saves, or network.
    // Hash collision heights to determine whether the public read API observes a
    // brush edit before saving. This does not establish that those heights can
    // safely be written back into the editor's separate editable terrain data.
    internal static class TerrainProbe
    {
        private const int MaxNodes = 256;
        private const int MaxSamples = 8 * 1024 * 1024;
        private static UIntPtr previousScene;
        private static Dictionary<string, string> previous;

        public static void Capture(Scene scene)
        {
            if (!scene.ContainsTerrain)
            {
                previous = null;
                previousScene = UIntPtr.Zero;
                ProbeLog.Write("Terrain capture: this scene has no terrain.");
                return;
            }

            Vec2i nodes; float nodeSize; int layers; int version;
            scene.GetTerrainData(out nodes, out nodeSize, out layers, out version);
            if (nodes.X < 1 || nodes.Y < 1 || (long)nodes.X * nodes.Y > MaxNodes ||
                float.IsNaN(nodeSize) || float.IsInfinity(nodeSize) || nodeSize <= 0)
                throw new InvalidOperationException("Terrain dimensions exceed the read-only probe limit.");

            var current = new Dictionary<string, string>();
            int totalSamples = 0;
            using (var sha = SHA256.Create())
            {
                for (int x = 0; x < nodes.X; x++) for (int y = 0; y < nodes.Y; y++)
                {
                    int vertices; float step; float minimum; float maximum;
                    scene.GetTerrainNodeData(x, y, out vertices, out step, out minimum, out maximum);
                    long expected = (long)vertices * vertices;
                    if (vertices < 2 || vertices > 1025 || expected > MaxSamples - totalSamples)
                        throw new InvalidOperationException("Terrain sample count exceeds the read-only probe limit.");
                    float[] heights = scene.GetTerrainHeightData(x, y);
                    if (heights == null || heights.Length != expected)
                        throw new InvalidOperationException("Unexpected terrain sample count.");
                    foreach (float height in heights)
                        if (float.IsNaN(height) || float.IsInfinity(height))
                            throw new InvalidOperationException("Terrain contains a non-finite sample.");
                    totalSamples += heights.Length;
                    var bytes = new byte[heights.Length * sizeof(float)];
                    Buffer.BlockCopy(heights, 0, bytes, 0, bytes.Length);
                    current.Add(x.ToString(CultureInfo.InvariantCulture) + "," + y.ToString(CultureInfo.InvariantCulture),
                        BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", ""));
                }
            }

            var changed = new List<string>();
            if (previous != null && previousScene == scene.Pointer)
            {
                foreach (var node in current)
                    if (!previous.TryGetValue(node.Key, out string oldHash) || oldHash != node.Value)
                        changed.Add(node.Key);
                foreach (string key in previous.Keys)
                    if (!current.ContainsKey(key)) changed.Add(key);
                ProbeLog.Write("Terrain capture: changedNodes=" + changed.Count +
                    (changed.Count == 0 ? "" : "; nodes=" + string.Join(" ", changed)));
            }
            else ProbeLog.Write("Terrain capture: baseline recorded; press F10 again after a brush edit, before saving.");
            ProbeLog.Write(string.Format(CultureInfo.InvariantCulture,
                "Terrain capture: nodes={0}x{1}; nodeSize={2}; layers={3}; version={4}; samples={5}",
                nodes.X, nodes.Y, nodeSize, layers, version, totalSamples));
            previous = current;
            previousScene = scene.Pointer;
        }
    }

    internal static class ProbeLog
    {
        private static readonly string PathName = FilePath.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "Mount and Blade II Bannerlord", "ForgeLink", "probe.log");
        public static void Write(string message)
        {
            try
            {
                Directory.CreateDirectory(FilePath.GetDirectoryName(PathName));
                File.AppendAllText(PathName, DateTime.Now.ToString("s") + " " + message + Environment.NewLine);
            }
            catch { /* Never interrupt the editor over diagnostics. */ }
        }
    }
}
