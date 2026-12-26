using System.Numerics;

// A native PRT volume has a rectangular address space, but active probes
// can occupy an arbitrary set of cells. Both masks and actual XYZs matter.
internal sealed class StoneOutline
{
    readonly Vector2[] ring;
    StoneOutline(Vector2[] points) => ring = points;
    public int Count => ring.Length;

    static double Cross(Vector2 a, Vector2 b, Vector2 p) =>
        ((double)b.X - a.X) * (p.Y - (double)a.Y) - ((double)b.Y - a.Y) * (p.X - (double)a.X);

    static bool Intersects(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
    {
        if (Math.Max(a.X, b.X) < Math.Min(c.X, d.X) || Math.Max(c.X, d.X) < Math.Min(a.X, b.X) ||
            Math.Max(a.Y, b.Y) < Math.Min(c.Y, d.Y) || Math.Max(c.Y, d.Y) < Math.Min(a.Y, b.Y)) return false;
        return Cross(a, b, c) * Cross(a, b, d) <= 0 && Cross(c, d, a) * Cross(c, d, b) <= 0;
    }

    static bool Simple(Vector2[] points)
    {
        int n = points.Length;
        double twiceArea = 0;
        for (int i = 0; i < n; i++)
        {
            var a = points[i];
            var b = points[(i + 1) % n];
            var c = points[(i + 2) % n];
            if (Cross(a, b, c) == 0 && Vector2.Dot(b - a, c - b) < 0) return false;
            twiceArea += Cross(points[0], a, b);
            for (int j = i + 2; j < n; j++)
            {
                if (i == 0 && j == n - 1) continue;
                if (Intersects(a, b, points[j], points[(j + 1) % n])) return false;
            }
        }
        return Math.Abs(twiceArea) > .001;
    }

    public static StoneOutline? Create(float[][] stones, bool ordered)
    {
        if (stones.Length > 4096) throw new InvalidDataException("边界石超过 4096 块，请检查地图。");
        var points = stones.Select(p => new Vector2(p[0], p[1])).Distinct().ToArray();
        if (points.Length < 3) return null;
        if (!ordered || !Simple(points))
        {
            // Do not take a convex hull: it would fill in bays and notches.
            // Use the same radial convention as the engine for unordered vertices.
            Array.Sort(points, Compare);
            double x = points.Average(p => (double)p.X), y = points.Average(p => (double)p.Y);
            points = points.OrderBy(p => Math.Atan2(p.Y - y, p.X - x))
                .ThenBy(p => (p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y)).ToArray();
            if (!Simple(points)) return null;
        }
        // Canonical start and direction keep a re-enumerated ring cacheable.
        int start = 0, n = points.Length;
        for (int i = 1; i < n; i++) if (Compare(points[i], points[start]) < 0) start = i;
        int direction = Compare(points[(start + 1) % n], points[(start + n - 1) % n]) < 0 ? 1 : -1;
        return new StoneOutline(Enumerable.Range(0, n).Select(i => points[(start + n + direction * i) % n]).ToArray());
    }

    static int Compare(Vector2 a, Vector2 b) => a.X == b.X ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X);

    public void Fingerprint(BinaryWriter output)
    {
        output.Write("stone-outline-v1");
        output.Write(Count);
        foreach (var p in ring) { output.Write(p.X); output.Write(p.Y); }
    }

    // Half-open crossings count a vertex once. Include the polygon edge itself.
    public bool Contains(float x, float y)
    {
        var point = new Vector2(x, y);
        bool inside = false;
        var a = ring[^1];
        foreach (var b in ring)
        {
            if (y >= Math.Min(a.Y, b.Y) && y <= Math.Max(a.Y, b.Y))
            {
                double cross = Cross(a, b, point);
                if (cross == 0 && x >= Math.Min(a.X, b.X) && x <= Math.Max(a.X, b.X)) return true;
                if ((a.Y > y) != (b.Y > y) && (cross > 0) == (b.Y > a.Y)) inside = !inside;
            }
            a = b;
        }
        return inside;
    }

    public bool Overlaps(NavTriangle triangle)
    {
        var a = new Vector2(triangle.A.X, triangle.A.Y);
        var b = new Vector2(triangle.B.X, triangle.B.Y);
        var c = new Vector2(triangle.C.X, triangle.C.Y);
        if (Contains(a.X, a.Y) || Contains(b.X, b.Y) || Contains(c.X, c.Y)) return true;
        // A large face can enclose the whole loop with no vertex inside.
        double sign = Cross(a, b, c);
        if (sign != 0 && Cross(a, b, ring[0]) * sign >= 0 && Cross(b, c, ring[0]) * sign >= 0 &&
            Cross(c, a, ring[0]) * sign >= 0) return true;
        var p = ring[^1];
        foreach (var q in ring)
        {
            if (Intersects(a, b, p, q) || Intersects(b, c, p, q) || Intersects(c, a, p, q)) return true;
            p = q;
        }
        return false;
    }

    public uint[] ColumnMask(Grid grid)
    {
        var bits = new uint[(grid.Area + 31) / 32];
        for (int y = 0; y < grid.Y; y++)
            for (int x = 0; x < grid.X; x++)
            {
                if (!Contains(grid.Low.X + (x + .5f) * grid.Step.X, grid.Low.Y + (y + .5f) * grid.Step.Y)) continue;
                int index = y * grid.X + x;
                bits[index >> 5] |= 1u << (index & 31);
            }
        return bits;
    }
}
