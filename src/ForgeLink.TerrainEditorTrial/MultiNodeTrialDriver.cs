using System;
using System.Collections.Generic;
using System.IO;
using ForgeLink.Protocol;
using TaleWorlds.Engine;

namespace ForgeLink.TerrainEditorTrial
{
    // One-way, sequential, isolated-scene test. Production synchronization,
    // simultaneous edits and arbitrary brush/cache behavior remain unverified.
    internal sealed class MultiNodeTrialDriver
    {
        private readonly TerrainPaintSnapshot baseline, source;
        private TerrainPaintSnapshot current;
        private readonly Queue<Tuple<int, int>> nodes = new Queue<Tuple<int, int>>();
        private readonly Action<string> log;
        public int AppliedNodes { get; private set; }
        public MultiNodeTrialDriver(TerrainPaintSnapshot baseline, TerrainPaintSnapshot source, Action<string> log)
        {
            baseline.RequireSameLayout(source); this.baseline = baseline; this.source = source; this.current = baseline; this.log = log;
            for (int x = 0; x < baseline.NodesX; x++) for (int y = 0; y < baseline.NodesY; y++) nodes.Enqueue(Tuple.Create(x, y));
        }
        public bool Tick(Scene scene)
        {
            while (nodes.Count > 0)
            {
                var coordinate = nodes.Dequeue();
                var before = baseline.Get(coordinate.Item1, coordinate.Item2); var desired = source.Get(coordinate.Item1, coordinate.Item2);
                var patch = TerrainPaintPatch.FromDifference(before, desired);
                if (patch.Count == 0) continue;
                using (var room = new TrialRoomTransfer(patch, before, log))
                {
                    var received = room.Received;
                    if (!received.IsSubsetOf(patch) || !patch.IsSubsetOf(received)) throw new InvalidDataException("Multi-node trial wire patch changed.");
                    var plan = received.Analyze(before);
                    if (plan.Conflicts.Count != 0 || plan.Applied != patch.Count) throw new InvalidDataException("Multi-node trial merge failed.");
                    var proposal = plan.Proposed(); int[] ids = proposal.LayerIds(); int changedLayers = 0;
                    for (int layer = 0; layer < ids.Length; layer++)
                        if (!Same(before.CopyLayer(layer), proposal.CopyLayer(layer))) changedLayers++;
                    if (changedLayers == 0) throw new InvalidOperationException("Multi-node patch did not modify a layer.");
                    var next = current.WithNode(proposal);
                    ForgeLink.Editor.NativePaintSurface.ApplySnapshot(scene, current, next);
                    current = next;
                    room.ConfirmApplied(); AppliedNodes++;
                    log("multi-node trial applied node (" + coordinate.Item1 + "," + coordinate.Item2 + "); changed layers=" + changedLayers);
                }
                return false;
            }
            return true;
        }
        private static bool Same(float[] a, float[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
    }
}
