using System;
using System.Collections.Generic;
using System.Diagnostics;
using TaleWorlds.Engine;
using TaleWorlds.Library;

namespace ForgeLink.Editor
{
    // These are local-only scene entities, never room objects. Do not retain them after the
    // scene is unloaded; all calls run on the editor thread.
    internal sealed class PeerAvatars
    {
        private readonly Scene scene;
        private readonly Dictionary<string, GameEntity> avatars = new Dictionary<string, GameEntity>();
        private readonly Dictionary<string, long> lastSeen = new Dictionary<string, long>();
        private readonly Dictionary<string, List<object>> appearanceResources = new Dictionary<string, List<object>>();
        private static readonly HashSet<string> Allowed = new HashSet<string> { "crowd_man_a", "crowd_man_b", "crowd_man_c", "crowd_woman_a", "crowd_woman_b", "crowd_woman_c" };
        public PeerAvatars(Scene scene) { this.scene = scene; }

        public void Set(string peerId, string prefab, float[] pose)
        {
            if (!Guid.TryParseExact(peerId, "D", out _) || !Allowed.Contains(prefab) || pose == null || pose.Length != 12)
                throw new InvalidOperationException("Invalid remote avatar data");
            if (!avatars.TryGetValue(peerId, out var entity))
            {
                var frame = ToFrame(pose);
                Trace("instantiate");
                entity = GameEntity.Instantiate(scene, prefab, frame, false);
                Trace("instantiated");
                if (entity == null || entity.Pointer == UIntPtr.Zero) throw new InvalidOperationException("Could not create remote person prefab: " + prefab);
                try
                {
                    var resources = new List<object>();
                    var all = new List<GameEntity> { entity };
                    var children = new List<GameEntity>();
                    entity.GetChildrenRecursive(ref children);
                    all.AddRange(children);
                    foreach (var child in all)
                    {
                        Trace("flags");
                        child.EntityFlags = (child.EntityFlags | EntityFlags.DontSaveToScene | EntityFlags.NonModifiableFromEditor | EntityFlags.PhysicsDisabled) & ~EntityFlags.IsHelper;
                        Trace("visibility flags");
                        child.SetDoNotCheckVisibility(true);
                        child.SetVisibilityExcludeParents(true);
                        // Outline is per temporary entity. Never mutate a shared prefab
                        // material: only apply self-illumination to independently copied
                        // meshes and independently copied materials.
                        Trace("contour");
                        try { child.SetContourColor(0xff80e8ffu, true); }
                        catch (Exception ex) { Log.FileOnly("Avatar outline unavailable: " + ex.Message); }
                        Trace("material copy");
                        try { AddSelfIllumination(child, resources); }
                        catch (Exception ex) { Log.FileOnly("Avatar self-illumination unavailable: " + ex.Message); }
                        Trace("material copied");
                    }
                    Trace("disable body");
                    entity.AddBodyFlags(BodyFlags.Disabled, true);
                    avatars.Add(peerId, entity);
                    appearanceResources.Add(peerId, resources);
                }
                catch { try { entity.Remove(0); } catch { } throw; }
            }
            var target = ToFrame(pose);
            Trace("move");
            entity.SetGlobalFrame(in target, true);
            Trace("moved");
            entity.SetVisibilityExcludeParents(true);
            lastSeen[peerId] = Stopwatch.GetTimestamp();
        }
        private static void Trace(string stage)
        { if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOT"))) Log.FileOnly("Avatar trial step: " + stage); }
        public void RefreshVisibility()
        {
            foreach (var avatar in avatars.Values)
            {
                if (avatar == null || avatar.Pointer == UIntPtr.Zero) continue;
                avatar.SetVisibilityExcludeParents(true);
                var children = new List<GameEntity>();
                avatar.GetChildrenRecursive(ref children);
                foreach (var child in children)
                    if (child != null && child.Pointer != UIntPtr.Zero) child.SetVisibilityExcludeParents(true);
            }
            var now = Stopwatch.GetTimestamp();
            var expired = new List<string>();
            foreach (var item in lastSeen)
                if (now - item.Value > 8L * Stopwatch.Frequency) expired.Add(item.Key);
            foreach (var id in expired) Remove(id);
        }
        public void Remove(string peerId)
        {
            if (!avatars.TryGetValue(peerId, out var entity)) return;
            avatars.Remove(peerId);
            lastSeen.Remove(peerId);
            if (entity != null && entity.Pointer != UIntPtr.Zero) entity.Remove(0);
            appearanceResources.Remove(peerId);
        }
        public void Clear(bool sceneStillOpen)
        {
            if (sceneStillOpen)
                foreach (var entity in avatars.Values)
                    try { if (entity != null && entity.Pointer != UIntPtr.Zero) entity.Remove(0); } catch { }
            avatars.Clear();
            lastSeen.Clear();
            appearanceResources.Clear();
        }

        private static void AddSelfIllumination(GameEntity entity, List<object> resources)
        {
            int changed = 0;
            for (int componentIndex = entity.MultiMeshComponentCount - 1; componentIndex >= 0; componentIndex--)
            {
                var original = entity.GetMetaMesh(componentIndex);
                if (original == null || original.Pointer == UIntPtr.Zero) continue;
                var copy = original.CreateCopy();
                if (copy == null || copy.Pointer == UIntPtr.Zero || copy.Pointer == original.Pointer || copy.MeshCount != original.MeshCount) continue;

                // Some native builds may share individual mesh objects even when
                // the containing MetaMesh was copied; in that case leave the prefab
                // untouched and use the per-entity outline instead.
                bool independent = true;
                for (int i = 0; i < original.MeshCount; i++)
                {
                    var before = original.GetMeshAtIndex(i);
                    var after = copy.GetMeshAtIndex(i);
                    if (before == null || after == null || before.Pointer == UIntPtr.Zero || after.Pointer == UIntPtr.Zero || before.Pointer == after.Pointer)
                    { independent = false; break; }
                }
                if (!independent) continue;

                var copiedMaterials = new List<Material>();
                for (int i = 0; i < copy.MeshCount; i++)
                {
                    var mesh = copy.GetMeshAtIndex(i);
                    var material = mesh.GetMaterial();
                    if (material == null || !material.IsValid) continue;
                    var shader = material.GetShader();
                    if (shader == null || !shader.IsValid) continue;
                    ulong mask = shader.GetMaterialShaderFlagMask("use_self_illumination", false);
                    if (mask == 0) mask = shader.GetMaterialShaderFlagMask("self_illumination", false);
                    // A named flag is a single bit. Treat missing or malformed masks
                    // as unsupported instead of enabling unrelated shader options.
                    if (mask == 0 || (mask & (mask - 1)) != 0) continue;
                    var unique = material.CreateCopy();
                    if (unique == null || !unique.IsValid || unique.Pointer == material.Pointer) continue;
                    unique.SetShaderFlags(unique.GetShaderFlags() | mask);
                    mesh.SetMaterial(unique);
                    copiedMaterials.Add(unique);
                }
                if (copiedMaterials.Count == 0) continue;

                // Attach the copy before removing the original, so a failed add
                // cannot make the person disappear. Both are temporary entities.
                Trace("detach temporary prefab link");
                entity.BreakPrefab();
                Trace("temporary prefab link detached");
                Trace("attach copied mesh");
                entity.AddMultiMesh(copy);
                Trace("copied mesh attached");
                bool removed = false;
                try { Trace("remove old mesh"); removed = entity.RemoveMultiMesh(original); Trace("old mesh removed"); }
                finally { if (!removed) entity.RemoveMultiMesh(copy); }
                if (!removed) continue;
                changed += copiedMaterials.Count;
                resources.Add(copy);
                foreach (var material in copiedMaterials) resources.Add(material);
            }
            Log.FileOnly("Avatar appearance: private self-illuminated materials=" + changed + "; entity outline requested.");
        }
        private static MatrixFrame ToFrame(float[] f) => new MatrixFrame(new Mat3(
            new Vec3(f[0], f[1], f[2]), new Vec3(f[3], f[4], f[5]), new Vec3(f[6], f[7], f[8])),
            new Vec3(f[9], f[10], f[11]));
    }
}
