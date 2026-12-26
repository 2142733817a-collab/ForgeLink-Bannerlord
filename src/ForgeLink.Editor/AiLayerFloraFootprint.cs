using System;
using System.IO;
using ForgeLink.Protocol;

namespace ForgeLink.Editor
{
    // A flora configuration belongs to the complete material layer, so its
    // existing positive paint weights—not just the requested brush—must fit
    // in the conversation Box before changing that layer's configuration.
    internal static class AiLayerFloraFootprint
    {
        internal static AiBounds? RequireInside(TerrainPaintSnapshot paint, AiHeightSnapshot heights, int layerId,
            double resourceRadius, AiBounds box)
        {
            if (paint == null) throw new ArgumentNullException(nameof(paint));
            AiTerrainHeightPlan.ValidateSnapshot(heights);
            if (paint.NodesX != heights.NodesX || paint.NodesY != heights.NodesY || paint.NodeSize != heights.NodeSize ||
                layerId < 1 || double.IsNaN(resourceRadius) || double.IsInfinity(resourceRadius) || resourceRadius < 0 || resourceRadius > 100)
                throw new InvalidOperationException("地表或植被模型范围无效。");
            double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
            double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, spacing = 0;
            for (int nx = 0; nx < paint.NodesX; nx++) for (int ny = 0; ny < paint.NodesY; ny++)
            {
                var frame = paint.BorrowNode(nx, ny); int index = Array.IndexOf(frame.LayerIds(), layerId);
                if (index < 0 || frame.Width < 2 || frame.Height < 2) throw new InvalidDataException("地表图层采样布局无效。");
                spacing = Math.Max(spacing, Math.Max(paint.NodeSize / (frame.Width - 1), paint.NodeSize / (frame.Height - 1)));
                for (int row = 0; row < frame.Height; row++) for (int col = 0; col < frame.Width; col++)
                {
                    float value = frame.At(index, row * frame.Width + col);
                    if (float.IsNaN(value) || float.IsInfinity(value) || value < 0 || value > 1)
                        throw new InvalidDataException("地表图层权重无效。");
                    if (value == 0) continue;
                    double x = nx * (double)paint.NodeSize + row * (double)paint.NodeSize / (frame.Height - 1);
                    double y = ny * (double)paint.NodeSize + col * (double)paint.NodeSize / (frame.Width - 1);
                    minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                }
            }
            if (double.IsPositiveInfinity(minX)) return null;
            double halo = resourceRadius + 2 * spacing + 1;
            minX -= halo; minY -= halo; maxX += halo; maxY += halo;
            double minZ = double.PositiveInfinity, maxZ = double.NegativeInfinity;
            foreach (var frame in heights.Frames)
            {
                double left = frame.X * (double)heights.NodeSize, bottom = frame.Y * (double)heights.NodeSize;
                if (maxX < left || minX > left + heights.NodeSize || maxY < bottom || minY > bottom + heights.NodeSize) continue;
                // Use the whole intersecting height node. This is deliberately
                // conservative where a Box lies near a height boundary.
                foreach (float value in frame.Values) { minZ = Math.Min(minZ, value); maxZ = Math.Max(maxZ, value); }
            }
            if (double.IsPositiveInfinity(minZ)) throw new InvalidOperationException("无法确认已绘制图层的地形高度。");
            var affected = new AiBounds(minX, minY, minZ - resourceRadius - 1, maxX, maxY, maxZ + resourceRadius + 1);
            if (!box.Contains(affected))
                throw new InvalidOperationException("该图层在 Box 外已有绘制或植被可能越界；修改图层植物会影响所有绘制位置，请另建仅用于本区域的图层。");
            return affected;
        }
    }
}
