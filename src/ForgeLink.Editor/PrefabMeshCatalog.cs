using System;
using System.Collections.Generic;
using System.Linq;
using ForgeLink.Protocol;
using TaleWorlds.Engine;

namespace ForgeLink.Editor
{
    internal static class PrefabMeshCatalog
    {
        public static bool Exists(string name)
        {
            if (!ManagedScriptCatalogWire.ValidName(name)) throw new InvalidOperationException("模型资源名称无效。");
            var mesh = MetaMesh.GetCopy(name, false, true);
            return mesh != null && mesh.IsValid;
        }
        public static string[] Requirements(GameEntity entity)
        {
            if (entity == null || entity.Pointer == UIntPtr.Zero) return Array.Empty<string>();
            var all = new List<GameEntity> { entity }; var children = new List<GameEntity>();
            entity.GetChildrenRecursive(ref children);
            if (children.Count > 512) throw new InvalidOperationException("预制体子物件过多，无法安全检查模型。");
            all.AddRange(children);
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in all.Where(value => value != null && value.Pointer != UIntPtr.Zero))
                for (int i = 0; i < item.MultiMeshComponentCount; i++)
                {
                    var mesh = item.GetMetaMesh(i);
                    if (mesh == null || !mesh.IsValid) continue;
                    string name = mesh.GetName();
                    // Some temporary or generated meshes have no loadable
                    // resource name; do not assume those names are assets.
                    if (!ManagedScriptCatalogWire.ValidName(name) || names.Contains(name) || !Exists(name)) continue;
                    names.Add(name);
                    if (names.Count > 64) throw new InvalidOperationException("预制体模型过多，无法安全同步。");
                }
            return names.OrderBy(value => value, StringComparer.Ordinal).ToArray();
        }
    }
}
