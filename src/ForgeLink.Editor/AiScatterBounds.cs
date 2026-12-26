using System;

namespace ForgeLink.Editor
{
    // Reserve the brush, sampling halo, terrain height and full seasonal
    // plant geometry inside the user's Box before creating a scatter layer.
    internal static class AiScatterBounds
    {
        public static AiBounds ForBrush(AiHeightSnapshot heights, double resourceRadius, AiBounds box,
            double x, double y, double brushRadius, double paintSampleSpacing)
        {
            AiTerrainHeightPlan.ValidateSnapshot(heights);
            if (!Finite(resourceRadius) || resourceRadius <= 0 || resourceRadius > 100 || !Finite(x) || !Finite(y) ||
                !Finite(brushRadius) || brushRadius < 1 || brushRadius > 20 || !Finite(paintSampleSpacing) || paintSampleSpacing <= 0 || paintSampleSpacing > 1000)
                throw new InvalidOperationException("植被散射的位置或模型边界无效。");
            double heightSpacing = 0;
            foreach (var frame in heights.Frames)
                heightSpacing = Math.Max(heightSpacing, Math.Max(heights.NodeSize / (frame.Width - 1), heights.NodeSize / (frame.Height - 1)));
            double sampleHalo = 2 * Math.Max(heightSpacing, paintSampleSpacing) + 1;
            double groundExtent = brushRadius + sampleHalo;
            // Height interpolation can read samples just beyond a generated
            // origin, including across a node seam.
            double heightExtent = groundExtent + 2 * heightSpacing;
            double min = double.PositiveInfinity, max = double.NegativeInfinity;
            foreach (var frame in heights.Frames)
            {
                double left = frame.X * (double)heights.NodeSize, bottom = frame.Y * (double)heights.NodeSize;
                if (x + heightExtent < left || x - heightExtent > left + heights.NodeSize ||
                    y + heightExtent < bottom || y - heightExtent > bottom + heights.NodeSize) continue;
                for (int row = 0; row < frame.Height; row++) for (int col = 0; col < frame.Width; col++)
                {
                    double px = left + row * (double)heights.NodeSize / (frame.Height - 1);
                    double py = bottom + col * (double)heights.NodeSize / (frame.Width - 1);
                    if (Math.Abs(px - x) > heightExtent || Math.Abs(py - y) > heightExtent) continue;
                    float value = frame.Values[row * frame.Width + col]; min = Math.Min(min, value); max = Math.Max(max, value);
                }
            }
            if (double.IsPositiveInfinity(min) || double.IsNegativeInfinity(max)) throw new InvalidOperationException("散射范围内没有可确认的地形高度。");
            double extent = groundExtent + resourceRadius, vertical = resourceRadius + 1;
            var affected = new AiBounds(x - extent, y - extent, min - vertical, x + extent, y + extent, max + vertical);
            if (!box.Contains(affected))
                throw new InvalidOperationException("散射笔刷、采样边缘和完整植被模型必须位于 Box 内；请调整范围或使用较小的素材。");
            return affected;
        }
        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value) && Math.Abs(value) <= 1000000;
    }
}
