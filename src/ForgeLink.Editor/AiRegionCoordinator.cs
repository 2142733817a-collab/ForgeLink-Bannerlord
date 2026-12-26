using System;
using System.Collections.Generic;

namespace ForgeLink.Editor
{
    // Every chat reserves its own XY footprint. Height edits and flora may
    // affect the same ground even when two boxes have different Z ranges.
    internal sealed class AiRegionCoordinator
    {
        private sealed class Claim { public string Scene; public AiBounds Bounds; }
        private readonly object gate = new object();
        private readonly Dictionary<string, Claim> claims = new Dictionary<string, Claim>(StringComparer.Ordinal);

        internal bool TryClaim(string owner, string scene, AiBounds bounds)
        {
            if (string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(scene)) throw new ArgumentException("区域所属对话或场景无效。");
            lock (gate)
            {
                foreach (var pair in claims)
                {
                    if (pair.Key == owner || !string.Equals(pair.Value.Scene, scene, StringComparison.Ordinal)) continue;
                    var other = pair.Value.Bounds;
                    if (bounds.OverlapsGround(other))
                        return false;
                }
                claims[owner] = new Claim { Scene = scene, Bounds = bounds };
                return true;
            }
        }

        internal void Release(string owner)
        {
            if (owner == null) return;
            lock (gate) claims.Remove(owner);
        }
    }
}
