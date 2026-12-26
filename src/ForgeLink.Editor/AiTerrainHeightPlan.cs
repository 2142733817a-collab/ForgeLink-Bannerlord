using System;

namespace ForgeLink.Editor
{
    internal sealed class AiHeightFrame
    {
        public int X, Y, Width, Height;
        public float[] Values;
    }

    internal sealed class AiHeightSnapshot
    {
        public int NodesX, NodesY;
        public float NodeSize, GlobalMin, GlobalMax;
        public AiHeightFrame[] Frames;
    }

    // A proposal is checked against the complete live height snapshot before
    // the editor brush runs. Native arrays are X-major, not image row-major.
    internal sealed class AiTerrainHeightPlan
    {
        public AiHeightSnapshot Before { get; private set; }
        public AiBounds Box { get; private set; }
        public AiBounds Affected { get; private set; }
        public double X { get; private set; }
        public double Y { get; private set; }
        public double Radius { get; private set; }
        public double Amount { get; private set; }
        public double Margin { get; private set; }
        public bool Lower { get; private set; }
        private double maxDelta;

        public static AiTerrainHeightPlan Create(AiHeightSnapshot before, double x, double y, double radius, double amount, AiBounds box, bool lower = false)
        {
            ValidateSnapshot(before);
            if (!Finite(x) || !Finite(y) || !Finite(radius) || !Finite(amount) || radius < 1 || radius > 20 || amount < 0.049999 || amount > 0.400001 ||
                x - radius < 0 || y - radius < 0 || x + radius > before.NodesX * before.NodeSize || y + radius > before.NodesY * before.NodeSize)
                throw new ArgumentException("地形笔刷的位置、半径或高度增量无效。");
            amount = Math.Max(0.05, Math.Min(0.4, amount));
            double margin = 0;
            foreach (var frame in before.Frames)
                margin = Math.Max(margin, 2 * Math.Max(before.NodeSize / (frame.Width - 1), before.NodeSize / (frame.Height - 1)));
            if (!box.ContainsFootprint(x, y, radius, margin)) throw new InvalidOperationException("地形笔刷及采样边缘必须完全位于 Box 内。");
            double minZ = double.PositiveInfinity, maxZ = double.NegativeInfinity;
            double limit = amount * 2 + 0.02; // Conservative allowance beyond the measured two-stroke raise.
            int candidates = 0;
            foreach (var frame in before.Frames)
            {
                double left = frame.X * before.NodeSize, bottom = frame.Y * before.NodeSize;
                if (x + radius + margin < left || x - radius - margin > left + before.NodeSize ||
                    y + radius + margin < bottom || y - radius - margin > bottom + before.NodeSize) continue;
                for (int row = 0; row < frame.Height; row++) for (int col = 0; col < frame.Width; col++)
                {
                    double value = frame.Values[row * frame.Width + col];
                    // Saving a touched node must not re-encode any of its old
                    // heights outside the map's existing global range.
                    if (value < before.GlobalMin || value > before.GlobalMax)
                        throw new InvalidOperationException("该地形块已有高度超出全局编码范围；为保护范围外地形，已停止塑形。");
                    double px = left + row * (double)before.NodeSize / (frame.Height - 1);
                    double py = bottom + col * (double)before.NodeSize / (frame.Width - 1);
                    if (Math.Abs(px - x) > radius + margin || Math.Abs(py - y) > radius + margin) continue;
                    double projected = value + (lower ? -limit : limit);
                    if (!box.ContainsPoint(px, py, value) || !box.ContainsPoint(px, py, projected))
                        throw new InvalidOperationException("地形高度或塑形后的安全余量超出 Box。");
                    if (projected >= before.GlobalMax || projected <= before.GlobalMin)
                        throw new InvalidOperationException("地形塑形可能超出当前全局高度范围；请缩小增量或调整场景高度范围。");
                    minZ = Math.Min(minZ, Math.Min(value, projected)); maxZ = Math.Max(maxZ, Math.Max(value, projected)); candidates++;
                }
            }
            if (candidates == 0) throw new InvalidOperationException("地形笔刷没有可用采样点。");
            return new AiTerrainHeightPlan { Before = before, Box = box, X = x, Y = y, Radius = radius, Amount = amount,
                Margin = margin, Lower = lower, maxDelta = limit, Affected = new AiBounds(x - radius - margin, y - radius - margin, minZ,
                    x + radius + margin, y + radius + margin, maxZ) };
        }

        public int Verify(AiHeightSnapshot after)
        {
            ValidateSnapshot(after);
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
                    double delta = now.Values[i] - old.Values[i];
                    if (Math.Abs(delta) < 0.000001) continue;
                    double px = old.X * Before.NodeSize + (i / old.Width) * (double)Before.NodeSize / (old.Height - 1);
                    double py = old.Y * Before.NodeSize + (i % old.Width) * (double)Before.NodeSize / (old.Width - 1);
                    if (Math.Abs(px - X) > Radius + Margin || Math.Abs(py - Y) > Radius + Margin ||
                        !Box.ContainsPoint(px, py, old.Values[i]) || !Box.ContainsPoint(px, py, now.Values[i]) ||
                        (Lower ? delta > 0.000001 || delta < -maxDelta : delta < -0.000001 || delta > maxDelta) ||
                        now.Values[i] > after.GlobalMax || now.Values[i] < after.GlobalMin)
                        throw new InvalidOperationException("地形笔刷产生了预期范围外的变化。");
                    changed++;
                }
            }
            if (changed == 0) throw new InvalidOperationException("地形笔刷没有产生变化。");
            return changed;
        }

        internal static void ValidateSnapshot(AiHeightSnapshot snapshot)
        {
            if (snapshot == null || snapshot.NodesX < 1 || snapshot.NodesY < 1 || snapshot.NodesX > 16 || snapshot.NodesY > 16 ||
                !Finite(snapshot.NodeSize) || snapshot.NodeSize <= 0 || snapshot.NodeSize > 1000 ||
                !Finite(snapshot.GlobalMin) || !Finite(snapshot.GlobalMax) || snapshot.GlobalMin >= snapshot.GlobalMax ||
                snapshot.Frames == null || snapshot.Frames.Length != snapshot.NodesX * snapshot.NodesY)
                throw new InvalidOperationException("地形高度数据格式不受支持。");
            long total = 0;
            for (int n = 0; n < snapshot.Frames.Length; n++)
            {
                var frame = snapshot.Frames[n];
                if (frame == null || frame.X != n / snapshot.NodesY || frame.Y != n % snapshot.NodesY ||
                    frame.Width < 2 || frame.Height < 2 || frame.Width > 1025 || frame.Height > 1025 ||
                    frame.Values == null || frame.Values.Length != frame.Width * frame.Height)
                    throw new InvalidOperationException("地形高度采样布局不受支持。");
                total += frame.Values.Length;
                if (total > 16L * 1024 * 1024) throw new InvalidOperationException("地形高度数据超过安全上限。");
                foreach (float value in frame.Values) if (!Finite(value) || Math.Abs(value) > 10000)
                    throw new InvalidOperationException("地形高度数据无效。");
            }
        }
        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value) && Math.Abs(value) <= 1000000;
    }
}
