using ForgeLink.Prt;
using System.Numerics;
using System.Xml.Linq;

// Native PRT keeps a rectangular lattice. The walk outline controls which
// columns may be active; terrain and walkable faces set the vertical limits.
internal sealed record BakeBounds(Vector3 Low, Vector3 High, string Label, bool RoundUp)
{
    public StoneOutline? Outline { get; init; }
    static Vector3 Point(float[] xyz)
    {
        if (xyz == null || xyz.Length != 3 || xyz.Any(v => !float.IsFinite(v) || Math.Abs(v) > 100000))
            throw new InvalidDataException("边界坐标无效，请检查地图中的边界石或 PRT 标记。");
        return new Vector3(xyz);
    }

    static bool TryPerimeter(float[][]? points, out Vector3 min, out Vector3 max)
    {
        min = new Vector3(float.MaxValue);
        max = new Vector3(float.MinValue);
        if (points == null || points.Length < 2) return false;
        foreach (var xyz in points)
        {
            var p = Point(xyz);
            min = Vector3.Min(min, p);
            max = Vector3.Max(max, p);
        }
        return max.X - min.X >= .1f && max.Y - min.Y >= .1f;
    }

    public static BakeBounds Select(BakeRequest job, XElement xml, Navigation nav, Vector3 step)
    {
        if (!job.ForceProbeBounds)
        {
            // Soft and hard walk areas are separate loops. Do not span both
            // when the outer (hard) boundary extends far beyond play space.
            bool invalidLoop = false;
            foreach (var (stones, label, ordered) in new[] { (job.SoftStones, "软边界石", job.SoftOrdered),
                (job.HardStones, "硬边界石", job.HardOrdered) }.OrderByDescending(p => p.Item1 is { Length: >= 3 }))
            {
                if (!TryPerimeter(stones, out var min, out var max))
                {
                    invalidLoop |= stones is { Length: >= 3 };
                    continue;
                }
                var outline = StoneOutline.Create(stones, ordered);
                if (outline == null && stones.Length >= 3) { invalidLoop = true; continue; }
                if (invalidLoop && outline == null) continue;
                int count = 0;
                foreach (var t in nav.Triangles)
                {
                    var low = Vector3.Min(t.A, Vector3.Min(t.B, t.C));
                    var high = Vector3.Max(t.A, Vector3.Max(t.B, t.C));
                    if (high.X < min.X || low.X > max.X || high.Y < min.Y || low.Y > max.Y) continue;
                    if (outline != null && !outline.Overlaps(t)) continue;
                    min.Z = Math.Min(min.Z, low.Z);
                    max.Z = Math.Max(max.Z, high.Z);
                    count++;
                }
                if (count == 0 && job.Terrain)
                {
                    var terrain = xml.Element("terrain");
                    min.Z = Math.Min(min.Z, (float?)terrain?.Attribute("min_height") ?? min.Z);
                    max.Z = Math.Max(max.Z, (float?)terrain?.Attribute("max_height") ?? max.Z);
                }
                // A seed can see an overhead hit as far as the placement ray
                // reaches, e.g. roofs over a balcony and the upper side of a keep.
                var top = new Vector3(2 * step.X, 2 * step.Y,
                    job.Terrain ? Grid.OutdoorReach + 2 : Grid.IndoorReach + 2);
                string shape = outline == null ? "2 块 · 对角矩形" : $"{outline.Count} 块 · 多边形";
                return new BakeBounds(min - 2 * step, max + top, label + " " + shape, true) { Outline = outline };
            }
            if (invalidLoop) throw new InvalidDataException("边界石无法围成有效多边形，请检查重复、交叉或共线的点，或选择 PRT 双点。");
        }
        if (job.Borders is { Length: 2 })
        {
            var a = Point(job.Borders[0]);
            var b = Point(job.Borders[1]);
            return new BakeBounds(Vector3.Min(a, b), Vector3.Max(a, b), "PRT 双点", false);
        }
        if (job.ForceProbeBounds || job.Borders is { Length: > 0 })
            throw new InvalidDataException("PRT 双点需要两个 prt_border_probe。已有边界石时请选「自动 · 边界石多边形」。");
        if (nav.Triangles.Count == 0)
            throw new InvalidDataException("请放置边界石、两个 prt_border_probe，或先保存可用的导航网格。");
        var lo = new Vector3(float.MaxValue);
        var hi = new Vector3(float.MinValue);
        foreach (var t in nav.Triangles)
        {
            lo = Vector3.Min(lo, Vector3.Min(t.A, Vector3.Min(t.B, t.C)));
            hi = Vector3.Max(hi, Vector3.Max(t.A, Vector3.Max(t.B, t.C)));
        }
        return new BakeBounds(lo - 2 * step, hi + 2 * step + new Vector3(0, 0, job.Terrain ? 12 : 8), "导航范围", false);
    }

    public Grid Fit(Vector3 step, bool exterior)
    {
        var span = High - Low;
        if (!float.IsFinite(span.LengthSquared()) || span.X < step.X * .9999f ||
            span.Y < step.Y * .9999f || span.Z < step.Z * .9999f)
            throw new InvalidDataException("烘焙范围不足一个网格，请检查边界或间距。");
        Grid Candidate(float width, bool cover)
        {
            int N(float length, float interval)
            {
                double cells = length / (double)interval;
                return checked((int)(cover ? Math.Ceiling(cells) : Math.Floor(cells + .0001)));
            }
            return new Grid(N(span.X, width), N(span.Y, width), N(span.Z, step.Z), Low, new Vector3(width, width, step.Z), exterior);
        }
        bool Fits(Grid g) => g.X is > 0 and <= 4096 && g.Y is > 0 and <= 4096 && g.Z is > 0 and <= 4096 &&
            (long)g.X * g.Y * g.Z <= BakeRequest.MaxGridCells;
        var result = Candidate(step.X, RoundUp);
        bool adjusted = !Fits(result);
        if (adjusted)
        {
            // Keep the vertical spacing, and use the smallest horizontal spacing
            // (in 5 cm steps) that covers the requested box. Never crop the map.
            int left = (int)Math.Ceiling(step.X * 20), right = 2000;
            if (!Fits(Candidate(right / 20f, true)))
                throw new InvalidDataException("范围过大，无法在保留高度精度时覆盖。请检查远处的边界石或改用 PRT 双点。");
            while (left < right)
            {
                int mid = (left + right) / 2;
                if (Fits(Candidate(mid / 20f, true))) right = mid;
                else left = mid + 1;
            }
            result = Candidate(left / 20f, true);
            Console.WriteLine($"Auto fit: horizontal step {step.X} -> {result.Step.X}, keeping height {step.Z}.");
        }
        return Describe(result with { Outline = Outline }, Label, adjusted);
    }

    public static Grid Describe(Grid grid, string label, bool adjusted = false)
    {
        Console.WriteLine($"Grid {grid.X}x{grid.Y}x{grid.Z} step {grid.Step}, min {grid.Low}, max {grid.High}.");
        string info = $"{label} · {grid.X}×{grid.Y}×{grid.Z} · {(adjusted ? "自动调距 " : "")}水平 {grid.Step.X:0.###} m，高 {grid.Step.Z:0.###} m";
        Console.WriteLine("GRID\t" + info);
        Program.Progress(1, info, true);
        return grid;
    }
}
