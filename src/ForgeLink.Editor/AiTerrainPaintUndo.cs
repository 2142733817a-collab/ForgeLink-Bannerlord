using System;
using System.Collections.Generic;
using ForgeLink.Protocol;

namespace ForgeLink.Editor
{
    // A sparse inverse plan. This does not write to the editor or expose an
    // undo command; its caller must still validate and apply a live snapshot.
    internal sealed class AiTerrainPaintUndo : IAiUndoRecord
    {
        private sealed class Sample { internal int Index; internal float Before, After; }
        private sealed class Node { internal int X, Y, Width, Height; internal readonly List<Sample> Samples = new List<Sample>(); }
        private readonly int nodesX, nodesY, slot;
        private readonly float nodeSize;
        private readonly string schema;
        private readonly List<Node> nodes;
        internal string Layer { get; }
        internal AiBounds Affected { get; }
        internal int ChangedSamples { get; }
        int IAiUndoRecord.Samples => ChangedSamples;
        internal int Slot => slot;

        private AiTerrainPaintUndo(TerrainPaintSnapshot snapshot, int slot, string layer, AiBounds affected, List<Node> nodes, int changed)
        {
            nodesX = snapshot.NodesX; nodesY = snapshot.NodesY; nodeSize = snapshot.NodeSize; schema = snapshot.Schema;
            this.slot = slot; Layer = layer; Affected = affected; this.nodes = nodes; ChangedSamples = changed;
        }

        internal static AiTerrainPaintUndo Capture(TerrainPaintSnapshot before, TerrainPaintSnapshot after, int slot,
            string layer, AiBounds allowed, AiBounds affected)
        {
            if (before == null || after == null || string.IsNullOrWhiteSpace(layer)) throw new ArgumentException("地表撤回记录无效。");
            before.RequireSameLayout(after);
            if (!allowed.Contains(affected)) throw new InvalidOperationException("地表操作不完全位于当前范围内。");
            var nodes = new List<Node>(); int changed = 0;
            for (int x = 0; x < before.NodesX; x++) for (int y = 0; y < before.NodesY; y++)
            {
                var old = before.BorrowNode(x, y); var next = after.BorrowNode(x, y);
                int[] ids = old.LayerIds(); int selected = Array.IndexOf(ids, slot);
                if (selected < 0) throw new InvalidOperationException("地表撤回记录缺少目标图层。");
                if (ReferenceEquals(old, next)) continue;
                var node = new Node { X = x, Y = y, Width = old.Width, Height = old.Height };
                for (int li = 0; li < ids.Length; li++) for (int i = 0; i < old.Samples; i++)
                {
                    float a = old.At(li, i), b = next.At(li, i);
                    if (a == b) continue;
                    if (li != selected) throw new InvalidOperationException("地表操作改变了目标以外的图层。");
                    double px = (x + (i / old.Width) / (double)(old.Height - 1)) * before.NodeSize;
                    double py = (y + (i % old.Width) / (double)(old.Width - 1)) * before.NodeSize;
                    if (px < allowed.MinX || px > allowed.MaxX || py < allowed.MinY || py > allowed.MaxY ||
                        px < affected.MinX || px > affected.MaxX || py < affected.MinY || py > affected.MaxY)
                        throw new InvalidOperationException("地表撤回记录超出操作或当前范围。");
                    node.Samples.Add(new Sample { Index = i, Before = a, After = b }); changed++;
                }
                if (node.Samples.Count != 0) nodes.Add(node);
            }
            if (changed == 0) throw new InvalidOperationException("这一步没有可撤回的地表变化。");
            return new AiTerrainPaintUndo(before, slot, layer, affected, nodes, changed);
        }

        internal TerrainPaintSnapshot Prepare(TerrainPaintSnapshot current, AiBounds allowed, Func<double, double, double> terrainHeight)
        {
            if (current == null || terrainHeight == null || current.NodesX != nodesX || current.NodesY != nodesY ||
                current.NodeSize != nodeSize || current.Schema != schema) throw new InvalidOperationException("地形或图层布局已变化，不能安全撤回。");
            if (!allowed.Contains(Affected)) throw new InvalidOperationException("当前 Box 不再包含这一步的完整区域。");
            var proposed = current;
            foreach (var node in nodes)
            {
                var frame = current.Get(node.X, node.Y); int selected = Array.IndexOf(frame.LayerIds(), slot);
                if (frame.Width != node.Width || frame.Height != node.Height || selected < 0)
                    throw new InvalidOperationException("地表采样布局已变化，不能安全撤回。");
                foreach (var sample in node.Samples)
                {
                    double x = (node.X + (sample.Index / node.Width) / (double)(node.Height - 1)) * nodeSize;
                    double y = (node.Y + (sample.Index % node.Width) / (double)(node.Width - 1)) * nodeSize;
                    double z = terrainHeight(x, y);
                    if (!allowed.ContainsPoint(x, y, z)) throw new InvalidOperationException("地表当前位置已超出 Box，不能安全撤回。");
                    if (frame.At(selected, sample.Index) != sample.After)
                        throw new InvalidOperationException("目标位置后来又被修改，不能覆盖这些变化。");
                    frame.Set(selected, sample.Index, sample.Before);
                }
                proposed = proposed.WithNode(frame);
            }
            return proposed;
        }
    }
}
