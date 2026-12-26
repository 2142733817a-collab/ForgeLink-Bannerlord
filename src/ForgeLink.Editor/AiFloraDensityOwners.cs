using System;

namespace ForgeLink.Editor
{
    // A season with no local flora records can inherit another material owned
    // by this same layer. Never write a material outside the target layer.
    internal static class AiFloraDensityOwners
    {
        // -1 means no parent; -2 means a parent outside this layer. When a
        // nonempty owned ancestor supplies flora, the child must first copy
        // its inherited entries before adding a local list; otherwise the new
        // list would hide the inherited species in that season.
        internal static bool[] AddTargets(int[] counts, int[] parents)
        {
            if (counts == null || parents == null || counts.Length != 4 || parents.Length != 4)
                throw new ArgumentException("季节植被继承信息无效。");
            var targets = new[] { true, true, true, true };
            bool any = false;
            foreach (int count in counts)
            {
                if (count < 0 || count > 8) throw new InvalidOperationException("季节植被数量不受支持。");
                if (count > 0) any = true;
            }
            if (!any) return targets;
            for (int season = 0; season < 4; season++)
            {
                if (counts[season] != 0) continue;
                int owner = season, visited = 0;
                while (true)
                {
                    if (owner < 0 || owner >= 4 || (visited & (1 << owner)) != 0)
                        throw new InvalidOperationException("季节植被继承关系无效。");
                    visited |= 1 << owner;
                    int parent = parents[owner];
                    if (parent == -1) break;
                    if (parent < 0 || parent >= 4)
                        throw new InvalidOperationException("季节植被继承到图层外的材质，暂不能安全添加植物。");
                    if (counts[parent] != 0) { targets[season] = false; break; }
                    owner = parent;
                }
            }
            return targets;
        }

        internal static int[,] Resolve(int[] counts, int[] parents, bool[,] present)
        {
            if (counts == null || parents == null || present == null || counts.Length != 4 || parents.Length != 4 ||
                present.GetLength(0) != 4 || present.GetLength(1) < 1 || present.GetLength(1) > 8)
                throw new ArgumentException("季节植被继承信息无效。");
            var owners = new int[4, present.GetLength(1)];
            for (int season = 0; season < 4; season++)
            {
                int owner = season, visited = 0;
                while (true)
                {
                    if (owner < 0 || owner >= 4 || (visited & (1 << owner)) != 0 || counts[owner] < 0 || counts[owner] > 32)
                        throw new InvalidOperationException("植物继承到图层外的材质或继承关系无效，暂不能安全调整密度。");
                    visited |= 1 << owner;
                    if (counts[owner] != 0) break;
                    owner = parents[owner];
                }
                for (int kind = 0; kind < present.GetLength(1); kind++)
                {
                    if (!present[owner, kind]) throw new InvalidOperationException("该植物并未在所有季节配置，请先检查图层设置。");
                    owners[season, kind] = owner;
                }
            }
            return owners;
        }
    }
}
