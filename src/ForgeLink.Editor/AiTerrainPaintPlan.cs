using System;
using System.IO;
using ForgeLink.Protocol;

namespace ForgeLink.Editor
{
    // Pure proposal: never mutates the supplied snapshot. The engine adapter
    // must compare the live snapshot again before applying this proposal.
    internal sealed class AiTerrainPaintPlan
    {
        public TerrainPaintSnapshot Proposed { get; private set; }
        public int ChangedSamples { get; private set; }
        public AiBounds Affected { get; private set; }
        public double Margin { get; private set; }

        public static AiTerrainPaintPlan Create(TerrainPaintSnapshot source, int layerId, double x, double y, double radius,
            double strength, AiBounds box, Func<double, double, double> terrainHeight, bool erase = false)
        {
            if (source == null || terrainHeight == null) throw new ArgumentNullException();
            if (!Finite(x) || !Finite(y) || !Finite(radius) || !Finite(strength) || radius < 1 || radius > 20 || strength <= 0 || strength > 1 ||
                x - radius < 0 || y - radius < 0 || x + radius > source.NodesX * source.NodeSize || y + radius > source.NodesY * source.NodeSize)
                throw new ArgumentException("地表笔刷的位置、半径或强度无效。");
            double margin = 0;
            for (int nx = 0; nx < source.NodesX; nx++) for (int ny = 0; ny < source.NodesY; ny++)
            {
                var frame = source.BorrowNode(nx, ny);
                margin = Math.Max(margin, Math.Max(source.NodeSize / (frame.Width - 1), source.NodeSize / (frame.Height - 1)));
            }
            if (!box.ContainsFootprint(x, y, radius, margin)) throw new InvalidOperationException("地表笔刷及其采样边缘必须完全位于 Box 内。");
            var proposed = source; int changed = 0; double minZ = double.PositiveInfinity, maxZ = double.NegativeInfinity;
            bool foundLayer = false;
            for (int nx = 0; nx < source.NodesX; nx++) for (int ny = 0; ny < source.NodesY; ny++)
            {
                double left = nx * source.NodeSize, bottom = ny * source.NodeSize;
                if (x + radius < left || x - radius > left + source.NodeSize || y + radius < bottom || y - radius > bottom + source.NodeSize) continue;
                var original = source.BorrowNode(nx, ny); int layer = Array.IndexOf(original.LayerIds(), layerId);
                if (layer < 0) throw new InvalidDataException("地表材质层不存在。");
                foundLayer = true;
                var frame = original.Clone(); bool nodeChanged = false;
                for (int row = 0; row < frame.Height; row++) for (int col = 0; col < frame.Width; col++)
                {
                    // The editor's native terrain arrays are X-major: the
                    // row advances world X and the column advances world Y.
                    double px = left + row * (double)source.NodeSize / (frame.Height - 1);
                    double py = bottom + col * (double)source.NodeSize / (frame.Width - 1);
                    double dx = px - x, dy = py - y, distance = Math.Sqrt(dx * dx + dy * dy);
                    if (distance > radius) continue;
                    double height = terrainHeight(px, py);
                    if (!Finite(height) || !box.ContainsPoint(px, py, height))
                        throw new InvalidOperationException("地表高度超出 Box；未应用任何笔刷。");
                    minZ = Math.Min(minZ, height); maxZ = Math.Max(maxZ, height);
                    int sample = checked(row * frame.Width + col);
                    float oldValue = frame.At(layer, sample);
                    double falloff = 1 - distance / radius;
                    float next = erase ? (float)Math.Max(0, oldValue * (1 - strength * falloff)) :
                        (float)Math.Min(1, oldValue + (1 - oldValue) * strength * falloff);
                    if (next == oldValue) continue;
                    frame.Set(layer, sample, next); changed++; nodeChanged = true;
                }
                if (nodeChanged) proposed = proposed.WithNode(frame);
            }
            if (!foundLayer) throw new InvalidDataException("没有找到笔刷对应的地表区域。");
            if (changed == 0) throw new InvalidOperationException("地表笔刷没有产生变化。");
            return new AiTerrainPaintPlan { Proposed = proposed, ChangedSamples = changed, Margin = margin,
                Affected = new AiBounds(x - radius, y - radius, minZ, x + radius, y + radius, maxZ) };
        }
        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value) && Math.Abs(value) <= 1000000;
    }
}
