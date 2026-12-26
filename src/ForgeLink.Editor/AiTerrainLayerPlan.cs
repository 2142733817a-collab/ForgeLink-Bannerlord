using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ForgeLink.Protocol;

namespace ForgeLink.Editor
{
    // Preflight for appending an initially empty scene-wide material layer
    // followed by a brush confined to the user's Box. No native mutation here.
    internal sealed class AiTerrainLayerPlan
    {
        public TerrainPaintSnapshot Before { get; private set; }
        public string[] Names { get; private set; }
        public string NewName { get; private set; }
        public TerrainPaintSnapshot Empty { get; private set; }
        public AiTerrainPaintPlan Brush { get; private set; }
        private double X, Y, Radius;
        private AiBounds Box;

        public static AiTerrainLayerPlan Create(TerrainPaintSnapshot before, string[] names, string newName,
            double x, double y, double radius, double strength, AiBounds box, Func<double, double, double> terrainHeight)
        {
            if (before == null || names == null || names.Length < 1 || names.Length >= 15 ||
                names.Any(string.IsNullOrWhiteSpace) || names.Distinct(StringComparer.Ordinal).Count() != names.Length ||
                string.IsNullOrWhiteSpace(newName) || names.Contains(newName, StringComparer.Ordinal))
                throw new InvalidOperationException("场景图层数量、名称或目标模板不受支持。");
            var frames = new List<TerrainPaintFrame>(); long total = 0;
            for (int nx = 0; nx < before.NodesX; nx++) for (int ny = 0; ny < before.NodesY; ny++)
            {
                var frame = before.BorrowNode(nx, ny); int[] ids = frame.LayerIds();
                if (ids.Length != names.Length || ids.Where((id, index) => id != index + 1).Any())
                    throw new InvalidDataException("当前地表图层顺序不受支持。");
                total += (long)frame.Samples * (names.Length + 1);
                if (total > 16L * 1024 * 1024) throw new InvalidOperationException("新增图层会超过安全采样上限。");
                frames.Add(TerrainPaintFrame.TakeOwnership(nx, ny, frame.Width, frame.Height, before.Schema,
                    new[] { names.Length + 1 }, new[] { new float[frame.Samples] }));
            }
            var empty = TerrainPaintSnapshot.ShareOwned(before.NodesX, before.NodesY, before.NodeSize, frames);
            var brush = AiTerrainPaintPlan.Create(empty, names.Length + 1, x, y, radius, strength, box, terrainHeight);
            return new AiTerrainLayerPlan { Before = before, Names = (string[])names.Clone(), NewName = newName, Empty = empty, Brush = brush,
                X = x, Y = y, Radius = radius, Box = box };
        }

        public void VerifyAdded(TerrainPaintSnapshot after, string[] names)
        {
            if (after == null || names == null || names.Length != Names.Length + 1 ||
                !Names.SequenceEqual(names.Take(Names.Length), StringComparer.Ordinal) || names[Names.Length] != NewName ||
                Before.NodesX != after.NodesX || Before.NodesY != after.NodesY || Before.NodeSize != after.NodeSize)
                throw new InvalidOperationException("新增地表层后图层顺序或地形结构发生了意外变化。");
            for (int x = 0; x < Before.NodesX; x++) for (int y = 0; y < Before.NodesY; y++)
            {
                var old = Before.BorrowNode(x, y); var current = after.BorrowNode(x, y); int[] ids = current.LayerIds();
                if (old.Width != current.Width || old.Height != current.Height || ids.Length != Names.Length + 1 ||
                    ids.Where((id, index) => id != index + 1).Any())
                    throw new InvalidOperationException("新增地表层后采样布局发生了意外变化。");
                for (int i = 0; i < old.Samples; i++)
                {
                    for (int layer = 0; layer < Names.Length; layer++)
                        if (old.At(layer, i) != current.At(layer, i))
                            throw new InvalidOperationException("新增地表层改变了原有图层权重。");
                    if (current.At(Names.Length, i) != 0)
                        throw new InvalidOperationException("新地表层在范围外可能已有权重。");
                }
            }
        }

        public int VerifyPainted(TerrainPaintSnapshot after, string[] names, Func<double, double, double> terrainHeight)
        {
            if (after == null || terrainHeight == null || names == null || names.Length != Names.Length + 1 ||
                !Names.SequenceEqual(names.Take(Names.Length), StringComparer.Ordinal) || names[Names.Length] != NewName ||
                Before.NodesX != after.NodesX || Before.NodesY != after.NodesY || Before.NodeSize != after.NodeSize)
                throw new InvalidOperationException("绘制后地表层顺序或地形结构发生了意外变化。");
            int changed = 0;
            for (int x = 0; x < Before.NodesX; x++) for (int y = 0; y < Before.NodesY; y++)
            {
                var old = Before.BorrowNode(x, y); var current = after.BorrowNode(x, y); int[] ids = current.LayerIds();
                if (old.Width != current.Width || old.Height != current.Height || ids.Length != Names.Length + 1 ||
                    ids.Where((id, index) => id != index + 1).Any())
                    throw new InvalidOperationException("绘制后地表采样布局发生了意外变化。");
                for (int i = 0; i < old.Samples; i++)
                {
                    for (int layer = 0; layer < Names.Length; layer++)
                        if (old.At(layer, i) != current.At(layer, i))
                            throw new InvalidOperationException("原生地表笔刷改变了其他图层。");
                    float value = current.At(Names.Length, i);
                    if (value == 0) continue;
                    double px = x * (double)Before.NodeSize + (i / old.Width) * (double)Before.NodeSize / (old.Height - 1);
                    double py = y * (double)Before.NodeSize + (i % old.Width) * (double)Before.NodeSize / (old.Width - 1);
                    double dx = px - X, dy = py - Y;
                    if (Math.Sqrt(dx * dx + dy * dy) > Radius + 0.00001 || !Box.ContainsPoint(px, py, terrainHeight(px, py)))
                        throw new InvalidOperationException("原生地表笔刷改变了范围外的采样。");
                    changed++;
                }
            }
            if (changed == 0) throw new InvalidOperationException("原生地表笔刷没有产生变化。");
            return changed;
        }
    }
}
