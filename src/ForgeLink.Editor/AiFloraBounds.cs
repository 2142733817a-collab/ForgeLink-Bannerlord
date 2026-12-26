using System;
using System.Collections.Generic;

namespace ForgeLink.Editor
{
    internal readonly struct AiFloraExtent
    {
        public readonly double MinX, MinY, MinZ, MaxX, MaxY, MaxZ, Radius;
        public AiFloraExtent(double minX, double minY, double minZ, double maxX, double maxY, double maxZ, double radius)
        { MinX = minX; MinY = minY; MinZ = minZ; MaxX = maxX; MaxY = maxY; MaxZ = maxZ; Radius = radius; }
    }

    internal static class AiFloraBounds
    {
        // A sphere about the placement origin encloses every corner even if
        // the engine rotates a seasonal variant or aligns it to a slope.
        public static AiBounds ForPlacement(double x, double y, double z, IEnumerable<AiFloraExtent> variants, double scale = 1)
        {
            if (!Finite(x) || !Finite(y) || !Finite(z) || !Finite(scale) || scale < 0.5 || scale > 2 || variants == null)
                throw new ArgumentException("植被位置或缩放无效。");
            double radius = 0; int count = 0;
            foreach (var item in variants)
            {
                if (++count > 1024 || !Finite(item.MinX) || !Finite(item.MinY) || !Finite(item.MinZ) ||
                    !Finite(item.MaxX) || !Finite(item.MaxY) || !Finite(item.MaxZ) || !Finite(item.Radius) ||
                    item.MinX > item.MaxX || item.MinY > item.MaxY || item.MinZ > item.MaxZ || item.Radius < 0 || item.Radius > 1000)
                    throw new InvalidOperationException("植被模型的完整边界无效。");
                double dx = Math.Max(Math.Abs(item.MinX), Math.Abs(item.MaxX));
                double dy = Math.Max(Math.Abs(item.MinY), Math.Abs(item.MaxY));
                double dz = Math.Max(Math.Abs(item.MinZ), Math.Abs(item.MaxZ));
                radius = Math.Max(radius, Math.Max(item.Radius, Math.Sqrt(dx * dx + dy * dy + dz * dz)));
            }
            if (count == 0 || radius <= 0.0001 || radius > 1000) throw new InvalidOperationException("植被模型的完整边界不可确认。");
            radius *= scale;
            return new AiBounds(x - radius, y - radius, z - radius, x + radius, y + radius, z + radius);
        }

        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value) && Math.Abs(value) <= 1000000;
    }
}
