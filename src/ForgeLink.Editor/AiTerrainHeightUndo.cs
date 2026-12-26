using System;
using System.Collections.Generic;

namespace ForgeLink.Editor
{
    // Planning only; not yet exposed as an editor command. Store just the
    // samples changed by a single stroke so later work elsewhere is retained.
    internal sealed class AiTerrainHeightUndo : IAiUndoRecord
    {
        private sealed class Sample
        {
            public int Index;
            public float Before, After;
        }
        private sealed class Node
        {
            public int X, Y, Width, Height;
            public readonly List<Sample> Samples = new List<Sample>();
        }
        private readonly int nodesX, nodesY;
        private readonly float nodeSize, globalMin, globalMax;
        private readonly List<Node> nodes;
        internal int ChangedSamples { get; }
        int IAiUndoRecord.Samples => ChangedSamples;
        internal AiBounds Affected { get; }

        private AiTerrainHeightUndo(AiHeightSnapshot source, List<Node> nodes, int count, AiBounds affected)
        {
            nodesX = source.NodesX; nodesY = source.NodesY; nodeSize = source.NodeSize;
            globalMin = source.GlobalMin; globalMax = source.GlobalMax; this.nodes = nodes;
            ChangedSamples = count; Affected = affected;
        }

        internal static AiTerrainHeightUndo Capture(AiHeightSnapshot before, AiHeightSnapshot after, AiBounds allowed)
        {
            SameLayout(before, after);
            var nodes = new List<Node>(); int count = 0;
            double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
            double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;
            for (int n = 0; n < before.Frames.Length; n++)
            {
                var old = before.Frames[n]; var next = after.Frames[n];
                var node = new Node { X = old.X, Y = old.Y, Width = old.Width, Height = old.Height };
                for (int i = 0; i < old.Values.Length; i++)
                {
                    float a = old.Values[i], b = next.Values[i]; if (a == b) continue;
                    double x = old.X * (double)before.NodeSize + (i / old.Width) * (double)before.NodeSize / (old.Height - 1);
                    double y = old.Y * (double)before.NodeSize + (i % old.Width) * (double)before.NodeSize / (old.Width - 1);
                    if (!allowed.ContainsPoint(x, y, a) || !allowed.ContainsPoint(x, y, b) ||
                        a < before.GlobalMin || a > before.GlobalMax || b < before.GlobalMin || b > before.GlobalMax)
                        throw new InvalidOperationException("撤回记录包含范围外或不受支持的高度采样。");
                    if (++count > 262144) throw new InvalidOperationException("本次地形操作过大，无法建立安全的逐步撤回记录。");
                    node.Samples.Add(new Sample { Index = i, Before = a, After = b });
                    minX = Math.Min(minX, x); minY = Math.Min(minY, y); minZ = Math.Min(minZ, Math.Min(a, b));
                    maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y); maxZ = Math.Max(maxZ, Math.Max(a, b));
                }
                if (node.Samples.Count != 0) nodes.Add(node);
            }
            if (count == 0) throw new InvalidOperationException("这一步没有可撤回的高度变化。");
            return new AiTerrainHeightUndo(before, nodes, count, new AiBounds(minX, minY, minZ, maxX, maxY, maxZ));
        }

        internal AiHeightSnapshot Prepare(AiHeightSnapshot current, AiBounds allowed)
        {
            AiTerrainHeightPlan.ValidateSnapshot(current);
            if (current.NodesX != nodesX || current.NodesY != nodesY || current.NodeSize != nodeSize ||
                current.GlobalMin != globalMin || current.GlobalMax != globalMax || !allowed.Contains(Affected))
                throw new InvalidOperationException("当前地形结构或对话范围已改变，不能撤回这一步。");
            var frames = new AiHeightFrame[current.Frames.Length];
            for (int n = 0; n < frames.Length; n++)
            {
                var frame = current.Frames[n];
                frames[n] = new AiHeightFrame { X = frame.X, Y = frame.Y, Width = frame.Width, Height = frame.Height, Values = frame.Values };
            }
            // Validate every touched sample before constructing any result.
            foreach (var node in nodes)
            {
                var frame = current.Frames[node.X * nodesY + node.Y];
                if (frame.Width != node.Width || frame.Height != node.Height) throw new InvalidOperationException("地形采样布局已改变，不能撤回。");
                // The editor finalizes complete nodes. Reject even an
                // unrelated out-of-range value that would be re-encoded.
                foreach (float value in frame.Values)
                    if (value < globalMin || value > globalMax)
                        throw new InvalidOperationException("受影响的地形块存在超出编码范围的高度，不能安全撤回。");
                foreach (var sample in node.Samples)
                    if (frame.Values[sample.Index] != sample.After)
                        throw new InvalidOperationException("这一步影响的地形已被后续操作修改，请先检查冲突。");
            }
            foreach (var node in nodes)
            {
                int index = node.X * nodesY + node.Y; var source = current.Frames[index];
                var values = (float[])source.Values.Clone();
                foreach (var sample in node.Samples) values[sample.Index] = sample.Before;
                frames[index].Values = values;
            }
            return new AiHeightSnapshot { NodesX = nodesX, NodesY = nodesY, NodeSize = nodeSize,
                GlobalMin = globalMin, GlobalMax = globalMax, Frames = frames };
        }

        private static void SameLayout(AiHeightSnapshot a, AiHeightSnapshot b)
        {
            AiTerrainHeightPlan.ValidateSnapshot(a); AiTerrainHeightPlan.ValidateSnapshot(b);
            if (a.NodesX != b.NodesX || a.NodesY != b.NodesY || a.NodeSize != b.NodeSize ||
                a.GlobalMin != b.GlobalMin || a.GlobalMax != b.GlobalMax || a.Frames.Length != b.Frames.Length)
                throw new InvalidOperationException("地形结构已改变，不能建立撤回记录。");
            for (int i = 0; i < a.Frames.Length; i++)
                if (a.Frames[i].X != b.Frames[i].X || a.Frames[i].Y != b.Frames[i].Y ||
                    a.Frames[i].Width != b.Frames[i].Width || a.Frames[i].Height != b.Frames[i].Height)
                    throw new InvalidOperationException("地形采样布局已改变，不能建立撤回记录。");
        }
    }
}
