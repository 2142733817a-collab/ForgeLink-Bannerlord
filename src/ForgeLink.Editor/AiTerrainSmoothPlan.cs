using System;

namespace ForgeLink.Editor
{
    // Bounds both the smoothing footprint and the source heights which can
    // contribute to it. Native rows advance X; columns advance Y.
    internal sealed class AiTerrainSmoothPlan
    {
        public AiHeightSnapshot Before { get; private set; }
        public AiBounds Box { get; private set; }
        public AiBounds Affected { get; private set; }
        public double X { get; private set; }
        public double Y { get; private set; }
        public double Radius { get; private set; }
        public double Strength { get; private set; }
        public double Margin { get; private set; }
        public int Passes { get; private set; }
        private double minimum, maximum;
        private const double HeightTolerance = 0.02;

        public static AiTerrainSmoothPlan Create(AiHeightSnapshot before, double x, double y, double radius,
            double strength, int passes, AiBounds box)
        {
            AiTerrainHeightPlan.ValidateSnapshot(before);
            if (!Finite(x) || !Finite(y) || !Finite(radius) || !Finite(strength) || radius < 1 || radius > 8 ||
                strength < 0.009999 || strength > 0.250001 || passes < 1 || passes > 4 ||
                x - radius < 0 || y - radius < 0 || x + radius > before.NodesX * before.NodeSize || y + radius > before.NodesY * before.NodeSize)
                throw new ArgumentException("平滑笔刷的位置、半径、强度或次数无效。");
            strength = Math.Max(0.01, Math.Min(0.25, strength));
            double margin = 0;
            foreach (var frame in before.Frames)
                margin = Math.Max(margin, 2 * Math.Max(before.NodeSize / (frame.Width - 1), before.NodeSize / (frame.Height - 1)));
            if (!box.ContainsFootprint(x, y, radius, margin)) throw new InvalidOperationException("平滑笔刷及其采样边缘必须完全位于 Box 内。");
            double low = double.PositiveInfinity, high = double.NegativeInfinity; int count = 0;
            foreach (var frame in before.Frames)
            {
                double left = frame.X * before.NodeSize, bottom = frame.Y * before.NodeSize;
                if (x + radius + margin < left || x - radius - margin > left + before.NodeSize ||
                    y + radius + margin < bottom || y - radius - margin > bottom + before.NodeSize) continue;
                for (int row = 0; row < frame.Height; row++) for (int col = 0; col < frame.Width; col++)
                {
                    double value = frame.Values[row * frame.Width + col];
                    if (value < before.GlobalMin || value > before.GlobalMax)
                        throw new InvalidOperationException("该地形块已有高度超出全局编码范围，已停止平滑。");
                    double px = left + row * (double)before.NodeSize / (frame.Height - 1);
                    double py = bottom + col * (double)before.NodeSize / (frame.Width - 1);
                    if (Math.Abs(px - x) > radius + margin || Math.Abs(py - y) > radius + margin) continue;
                    if (!box.ContainsPoint(px, py, value)) throw new InvalidOperationException("平滑采样的地面高度超出 Box。");
                    low = Math.Min(low, value); high = Math.Max(high, value); count++;
                }
            }
            if (count == 0) throw new InvalidOperationException("平滑笔刷没有可用采样点。");
            if (low - HeightTolerance < box.MinZ || high + HeightTolerance > box.MaxZ ||
                low - HeightTolerance <= before.GlobalMin || high + HeightTolerance >= before.GlobalMax)
                throw new InvalidOperationException("平滑范围太靠近 Box 或场景的高度边界。");
            return new AiTerrainSmoothPlan { Before = before, Box = box, X = x, Y = y, Radius = radius, Strength = strength,
                Passes = passes, Margin = margin, minimum = low - HeightTolerance, maximum = high + HeightTolerance,
                Affected = new AiBounds(x - radius - margin, y - radius - margin, low - HeightTolerance,
                    x + radius + margin, y + radius + margin, high + HeightTolerance) };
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
                    if (Math.Abs(now.Values[i] - old.Values[i]) < 0.000001) continue;
                    double px = old.X * Before.NodeSize + (i / old.Width) * (double)Before.NodeSize / (old.Height - 1);
                    double py = old.Y * Before.NodeSize + (i % old.Width) * (double)Before.NodeSize / (old.Width - 1);
                    if (Math.Abs(px - X) > Radius + Margin || Math.Abs(py - Y) > Radius + Margin ||
                        !Box.ContainsPoint(px, py, old.Values[i]) || !Box.ContainsPoint(px, py, now.Values[i]) ||
                        now.Values[i] < minimum || now.Values[i] > maximum || now.Values[i] < after.GlobalMin || now.Values[i] > after.GlobalMax)
                        throw new InvalidOperationException("地形平滑产生了预期范围外的变化。");
                    changed++;
                }
            }
            return changed;
        }
        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value) && Math.Abs(value) <= 1000000;
    }
}
