using System;

namespace ForgeLink.Editor
{
    // Coordinates are world-space metres.  Bounds are conservative: the entire
    // affected object or brush footprint must fit inside the approved box.
    internal readonly struct AiBounds
    {
        public readonly double MinX, MinY, MinZ, MaxX, MaxY, MaxZ;
        internal readonly double CenterX, CenterY, CenterZ;
        internal readonly double SX, SY, SZ, FX, FY, FZ, UX, UY, UZ;
        private readonly double i00, i01, i02, i10, i11, i12, i20, i21, i22;
        internal readonly bool IsTransformed;

        public AiBounds(double minX, double minY, double minZ, double maxX, double maxY, double maxZ)
        {
            if (!ValidNumber(minX) || !ValidNumber(minY) || !ValidNumber(minZ) ||
                !ValidNumber(maxX) || !ValidNumber(maxY) || !ValidNumber(maxZ) ||
                minX > maxX || minY > maxY || minZ > maxZ)
                throw new ArgumentException("Invalid world-space bounds.");
            MinX = minX; MinY = minY; MinZ = minZ;
            MaxX = maxX; MaxY = maxY; MaxZ = maxZ;
            CenterX = (minX + maxX) / 2; CenterY = (minY + maxY) / 2; CenterZ = (minZ + maxZ) / 2;
            SX = maxX - minX; SY = SZ = 0; FY = maxY - minY; FX = FZ = 0; UZ = maxZ - minZ; UX = UY = 0;
            i00 = i01 = i02 = i10 = i11 = i12 = i20 = i21 = i22 = 0;
            IsTransformed = false;
        }

        // The three vectors are the full scaled local axes of the visible Box.
        // Inverting the frame keeps checks inside its actual rotated volume,
        // instead of silently authorizing the larger world-axis envelope.
        internal static AiBounds FromFrame(double cx, double cy, double cz,
            double sx, double sy, double sz, double fx, double fy, double fz, double ux, double uy, double uz)
            => new AiBounds(cx, cy, cz, sx, sy, sz, fx, fy, fz, ux, uy, uz);

        private AiBounds(double cx, double cy, double cz,
            double sx, double sy, double sz, double fx, double fy, double fz, double ux, double uy, double uz)
        {
            if (!ValidNumber(cx) || !ValidNumber(cy) || !ValidNumber(cz) ||
                !ValidNumber(sx) || !ValidNumber(sy) || !ValidNumber(sz) || !ValidNumber(fx) || !ValidNumber(fy) ||
                !ValidNumber(fz) || !ValidNumber(ux) || !ValidNumber(uy) || !ValidNumber(uz))
                throw new ArgumentException("Box 的位置或方向无效。");
            double sl = Math.Sqrt(sx * sx + sy * sy + sz * sz), fl = Math.Sqrt(fx * fx + fy * fy + fz * fz),
                ul = Math.Sqrt(ux * ux + uy * uy + uz * uz);
            double c0 = fy * uz - fz * uy, c1 = fz * ux - fx * uz, c2 = fx * uy - fy * ux;
            double det = sx * c0 + sy * c1 + sz * c2;
            if (sl < 0.05 || fl < 0.05 || ul < 0.05 || Math.Abs(det) < sl * fl * ul * 0.000001)
                throw new ArgumentException("Box 尺寸过小或形状无效，请调整后重试。");
            double ex = (Math.Abs(sx) + Math.Abs(fx) + Math.Abs(ux)) / 2;
            double ey = (Math.Abs(sy) + Math.Abs(fy) + Math.Abs(uy)) / 2;
            double ez = (Math.Abs(sz) + Math.Abs(fz) + Math.Abs(uz)) / 2;
            if (!ValidNumber(cx - ex) || !ValidNumber(cx + ex) || !ValidNumber(cy - ey) || !ValidNumber(cy + ey) ||
                !ValidNumber(cz - ez) || !ValidNumber(cz + ez)) throw new ArgumentException("Box 范围超出允许的坐标。");
            MinX = cx - ex; MaxX = cx + ex; MinY = cy - ey; MaxY = cy + ey; MinZ = cz - ez; MaxZ = cz + ez;
            CenterX = cx; CenterY = cy; CenterZ = cz;
            SX = sx; SY = sy; SZ = sz; FX = fx; FY = fy; FZ = fz; UX = ux; UY = uy; UZ = uz;
            i00 = c0 / det; i01 = c1 / det; i02 = c2 / det;
            i10 = (uy * sz - uz * sy) / det; i11 = (uz * sx - ux * sz) / det; i12 = (ux * sy - uy * sx) / det;
            i20 = (sy * fz - sz * fy) / det; i21 = (sz * fx - sx * fz) / det; i22 = (sx * fy - sy * fx) / det;
            IsTransformed = true;
        }

        public bool Contains(AiBounds bounds)
        {
            if (!IsTransformed) return bounds.MinX >= MinX && bounds.MaxX <= MaxX &&
                bounds.MinY >= MinY && bounds.MaxY <= MaxY && bounds.MinZ >= MinZ && bounds.MaxZ <= MaxZ;
            for (int i = 0; i < 8; i++)
            {
                bounds.Corner(i, out double x, out double y, out double z);
                if (!ContainsPoint(x, y, z)) return false;
            }
            return true;
        }

        public bool ContainsPoint(double x, double y, double z)
        {
            if (!ValidNumber(x) || !ValidNumber(y) || !ValidNumber(z)) return false;
            if (!IsTransformed) return x >= MinX && x <= MaxX && y >= MinY && y <= MaxY && z >= MinZ && z <= MaxZ;
            double dx = x - CenterX, dy = y - CenterY, dz = z - CenterZ;
            const double limit = 0.500000000001;
            return Math.Abs(i00 * dx + i01 * dy + i02 * dz) <= limit &&
                Math.Abs(i10 * dx + i11 * dy + i12 * dz) <= limit && Math.Abs(i20 * dx + i21 * dy + i22 * dz) <= limit;
        }

        internal void Corner(int index, out double x, out double y, out double z)
        {
            if (index < 0 || index > 7) throw new ArgumentOutOfRangeException(nameof(index));
            double s = index % 4 == 1 || index % 4 == 2 ? 0.5 : -0.5;
            double f = index % 4 >= 2 ? 0.5 : -0.5, u = index >= 4 ? 0.5 : -0.5;
            x = CenterX + s * SX + f * FX + u * UX;
            y = CenterY + s * SY + f * FY + u * UY;
            z = CenterZ + s * SZ + f * FZ + u * UZ;
        }

        internal bool SameShape(AiBounds other, double tolerance) =>
            Math.Abs(CenterX - other.CenterX) < tolerance && Math.Abs(CenterY - other.CenterY) < tolerance && Math.Abs(CenterZ - other.CenterZ) < tolerance &&
            Math.Abs(SX - other.SX) < tolerance && Math.Abs(SY - other.SY) < tolerance && Math.Abs(SZ - other.SZ) < tolerance &&
            Math.Abs(FX - other.FX) < tolerance && Math.Abs(FY - other.FY) < tolerance && Math.Abs(FZ - other.FZ) < tolerance &&
            Math.Abs(UX - other.UX) < tolerance && Math.Abs(UY - other.UY) < tolerance && Math.Abs(UZ - other.UZ) < tolerance;

        // The projected footprint is a convex sum of the three projected axes.
        // A separating-axis test permits disjoint rotated chats without ever
        // allowing overlapping terrain footprints, even at different heights.
        internal bool OverlapsGround(AiBounds other)
        {
            if (MinX >= other.MaxX || MaxX <= other.MinX || MinY >= other.MaxY || MaxY <= other.MinY) return false;
            return !Separated(other, -SY, SX) && !Separated(other, -FY, FX) && !Separated(other, -UY, UX) &&
                !Separated(other, -other.SY, other.SX) && !Separated(other, -other.FY, other.FX) && !Separated(other, -other.UY, other.UX);
        }
        private bool Separated(AiBounds other, double nx, double ny)
        {
            if (nx == 0 && ny == 0) return false;
            double distance = Math.Abs((other.CenterX - CenterX) * nx + (other.CenterY - CenterY) * ny);
            double radius = (Math.Abs(SX * nx + SY * ny) + Math.Abs(FX * nx + FY * ny) + Math.Abs(UX * nx + UY * ny) +
                Math.Abs(other.SX * nx + other.SY * ny) + Math.Abs(other.FX * nx + other.FY * ny) + Math.Abs(other.UX * nx + other.UY * ny)) / 2;
            return distance >= radius;
        }

        public bool ContainsFootprint(double x, double y, double radius, double margin)
        {
            if (!ValidNumber(x) || !ValidNumber(y) || !ValidNumber(radius) || !ValidNumber(margin) || radius < 0 || margin < 0)
                return false;
            double extent = radius + margin;
            return ValidNumber(extent) && x - extent >= MinX && x + extent <= MaxX &&
                y - extent >= MinY && y + extent <= MaxY;
        }

        private static bool ValidNumber(double value) => !double.IsNaN(value) && !double.IsInfinity(value) && Math.Abs(value) <= 1000000;
    }

    internal readonly struct AiEditTicket
    {
        public readonly string Scene;
        public readonly long Generation;
        public AiEditTicket(string scene, long generation) { Scene = scene; Generation = generation; }
    }

    // This gate is the final check immediately before an editor mutation.  A
    // new scene, box, pause, or resume invalidates previously queued requests.
    internal sealed class AiEditPolicy
    {
        private readonly object gate = new object();
        private readonly AiRegionCoordinator regions;
        private readonly string owner;
        private string scene;
        private AiBounds box;
        private bool hasBox, wholeTerrain, paused = true;
        private long generation;
        private int inFlight;

        public AiEditPolicy(AiRegionCoordinator regions = null, string owner = null)
        {
            if (regions != null && string.IsNullOrWhiteSpace(owner)) throw new ArgumentException("区域所属对话无效。", nameof(owner));
            this.regions = regions; this.owner = owner;
        }

        public void SetBox(string sceneName, AiBounds bounds) => SetRange(sceneName, bounds, false);

        internal void SetWholeTerrain(string sceneName, AiBounds bounds) => SetRange(sceneName, bounds, true);

        private void SetRange(string sceneName, AiBounds bounds, bool whole)
        {
            if (string.IsNullOrWhiteSpace(sceneName)) throw new ArgumentException("Scene is required.", nameof(sceneName));
            if (bounds.MinX == bounds.MaxX || bounds.MinY == bounds.MaxY || bounds.MinZ == bounds.MaxZ)
                throw new ArgumentException("The editing box must have nonzero volume.", nameof(bounds));
            lock (gate)
            {
                if (regions != null && !regions.TryClaim(owner, sceneName, bounds))
                    throw new InvalidOperationException("该范围与另一个对话的编辑区域重叠，请调整 Box。");
                scene = sceneName; box = bounds; hasBox = true; wholeTerrain = whole; paused = true; generation++;
            }
        }

        public void Clear()
        {
            lock (gate) { regions?.Release(owner); scene = null; hasBox = false; wholeTerrain = false; paused = true; generation++; }
        }

        public void Pause() { lock (gate) { paused = true; generation++; } }

        public bool Resume(string currentScene)
        {
            lock (gate)
            {
                if (!hasBox || !string.Equals(scene, currentScene, StringComparison.Ordinal)) return false;
                paused = false; generation++; return true;
            }
        }

        public bool Paused { get { lock (gate) return paused; } }
        public bool IsSettled { get { lock (gate) return paused && inFlight == 0; } }
        public bool HasBox { get { lock (gate) return hasBox; } }
        internal bool IsWholeTerrain { get { lock (gate) return hasBox && wholeTerrain; } }

        public bool TryGetBox(string currentScene, out AiBounds result)
        {
            lock (gate)
            {
                result = box;
                return hasBox && string.Equals(scene, currentScene, StringComparison.Ordinal);
            }
        }

        public AiEditTicket Ticket()
        {
            lock (gate) return new AiEditTicket(scene, generation);
        }

        public bool TryBeginObject(AiEditTicket ticket, string currentScene, AiBounds target, AiBounds? original, out IDisposable lease)
        {
            lock (gate)
            {
                lease = null;
                if (!Allowed(ticket, currentScene) || !box.Contains(target) || (original.HasValue && !box.Contains(original.Value)))
                    return false;
                inFlight++; lease = new Lease(this); return true;
            }
        }

        public bool TryBeginBrush(AiEditTicket ticket, string currentScene, double x, double y, double radius, double margin,
            AiBounds affectedBounds, out IDisposable lease)
        {
            lock (gate)
            {
                lease = null;
                if (!Allowed(ticket, currentScene) || !box.Contains(affectedBounds) || !box.ContainsFootprint(x, y, radius, margin)) return false;
                double extent = radius + margin;
                var footprint = new AiBounds(x - extent, y - extent, affectedBounds.MinZ, x + extent, y + extent, affectedBounds.MaxZ);
                if (!box.Contains(footprint)) return false;
                inFlight++; lease = new Lease(this); return true;
            }
        }

        private bool Allowed(AiEditTicket ticket, string currentScene) => hasBox && !paused &&
            ticket.Generation == generation && string.Equals(ticket.Scene, scene, StringComparison.Ordinal) &&
            string.Equals(currentScene, scene, StringComparison.Ordinal);

        private sealed class Lease : IDisposable
        {
            private AiEditPolicy owner;
            public Lease(AiEditPolicy owner) { this.owner = owner; }
            public void Dispose()
            {
                var current = System.Threading.Interlocked.Exchange(ref owner, null);
                if (current != null) lock (current.gate) current.inFlight--;
            }
        }
    }
}
