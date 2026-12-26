using System;

namespace ForgeLink.Editor
{
    // Monotonic, host-only scheduling. The caller owns the sync state and does
    // not start another round while an earlier one is still active.
    internal sealed class TerrainSyncSchedule
    {
        private readonly long interval;
        private bool active;
        private long due;
        public TerrainSyncSchedule(long ticksPerSecond)
        {
            if (ticksPerSecond <= 0) throw new ArgumentOutOfRangeException(nameof(ticksPerSecond));
            interval = ticksPerSecond;
        }
        public bool Tick(bool connectedHost, bool busy, long now)
        {
            if (!connectedHost) { active = false; due = 0; return false; }
            if (!active) { active = true; due = Add(now, interval); return false; }
            if (busy || now < due) return false;
            due = Add(now, interval);
            return true;
        }
        private static long Add(long left, long right) => left > long.MaxValue - right ? long.MaxValue : left + right;
    }
}
