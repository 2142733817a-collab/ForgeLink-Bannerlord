using System;

namespace ForgeLink.Editor
{
    // Native flattening converges toward a target instead of setting the whole
    // disk exactly. Preflight both source and destination before any writes.
    internal sealed class AiTerrainFlattenPlan
    {
        public AiHeightSnapshot Before { get; private set; }
        public AiBounds Box { get; private set; }
        public AiBounds Affected { get; private set; }
        public double X { get; private set; }
        public double Y { get; private set; }
        public double Radius { get; private set; }
        public double Strength { get; private set; }
        public double Target { get; private set; }
        public double Margin { get; private set; }
        public int Passes { get; private set; }
        private const double Tolerance = 0.02;

        public static AiTerrainFlattenPlan Create(AiHeightSnapshot before, double x, double y, double radius,
            double strength, int passes, double target, AiBounds box)
        {
            var footprint = AiTerrainSmoothPlan.Create(before, x, y, radius, strength, passes, box);
            if (double.IsNaN(target) || double.IsInfinity(target) || Math.Abs(target) > 10000 ||
                target - Tolerance < box.MinZ || target + Tolerance > box.MaxZ ||
                target - Tolerance <= before.GlobalMin || target + Tolerance >= before.GlobalMax)
                throw new InvalidOperationException("平整目标高度超出 Box 或场景的现有高度范围。");
            var original = footprint.Affected;
            var affected = new AiBounds(original.MinX, original.MinY, Math.Min(original.MinZ, target - Tolerance),
                original.MaxX, original.MaxY, Math.Max(original.MaxZ, target + Tolerance));
            if (!box.Contains(affected)) throw new InvalidOperationException("平整的完整高度范围必须位于 Box 内。");
            return new AiTerrainFlattenPlan { Before = before, Box = box, Affected = affected, X = x, Y = y,
                Radius = radius, Strength = footprint.Strength, Margin = footprint.Margin, Passes = passes, Target = target };
        }

        public int Verify(AiHeightSnapshot after)
        {
            AiTerrainHeightPlan.ValidateSnapshot(after);
            if (Before.NodesX != after.NodesX || Before.NodesY != after.NodesY || Before.NodeSize != after.NodeSize ||
                Before.GlobalMin != after.GlobalMin || Before.GlobalMax != after.GlobalMax)
                throw new InvalidOperationException("地形结构或全局高度范围发生变化。");
            int changed = 0;
            for (int n = 0; n < Before.Frames.Length; n++)
            {
                var old = Before.Frames[n]; var now = after.Frames[n];
                if (old.X != now.X || old.Y != now.Y || old.Width != now.Width || old.Height != now.Height)
                    throw new InvalidOperationException("地形采样布局发生变化。");
                for (int i = 0; i < old.Values.Length; i++)
                {
                    double oldHeight = old.Values[i], height = now.Values[i];
                    if (Math.Abs(height - oldHeight) < 0.000001) continue;
                    double px = old.X * Before.NodeSize + (i / old.Width) * (double)Before.NodeSize / (old.Height - 1);
                    double py = old.Y * Before.NodeSize + (i % old.Width) * (double)Before.NodeSize / (old.Width - 1);
                    if (Math.Abs(px - X) > Radius + Margin || Math.Abs(py - Y) > Radius + Margin ||
                        !Box.ContainsPoint(px, py, oldHeight) || !Box.ContainsPoint(px, py, height) ||
                        height < after.GlobalMin || height > after.GlobalMax ||
                        height < Math.Min(oldHeight, Target) - Tolerance || height > Math.Max(oldHeight, Target) + Tolerance ||
                        Math.Abs(height - Target) > Math.Abs(oldHeight - Target) + 0.00001)
                        throw new InvalidOperationException("地形平整产生了预期范围外的变化。");
                    changed++;
                }
            }
            return changed;
        }
    }
}
