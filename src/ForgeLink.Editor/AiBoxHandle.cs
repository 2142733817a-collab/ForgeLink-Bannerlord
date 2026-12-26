using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace ForgeLink.Editor
{
    // The handle uses the game's own editor-only volume_box mesh. It is never
    // saved to the scene and has no detection script or physics attached.
    internal sealed class AiBoxHandle
    {
        private readonly Scene scene;
        private readonly UIntPtr scenePointer, entityPointer;
        private GameEntity entity;
        private MetaMesh visual;
        private bool? helpersVisible;

        private AiBoxHandle(Scene scene, GameEntity entity, MetaMesh visual)
        { this.scene = scene; scenePointer = scene.Pointer; this.entity = entity; entityPointer = entity.Pointer; this.visual = visual; }

        public static AiBoxHandle Create(Scene scene, Vec3 ground) => CreateCore(scene, ground, true);
        private static AiBoxHandle CreateCore(Scene scene, Vec3 ground, bool select)
        {
            if (scene == null || scene.Pointer == UIntPtr.Zero) throw new InvalidOperationException("请先打开地图。");
            GameEntity entity = null;
            try
            {
                entity = GameEntity.CreateEmpty(scene, true, false, false);
                if (entity == null || entity.Pointer == UIntPtr.Zero) throw new InvalidOperationException("无法创建 Box 控制柄。");
                entity.Name = "ForgeLink_AI_Box";
                entity.EntityFlags |= EntityFlags.DontSaveToScene;
                entity.EntityVisibilityFlags |= EntityVisibilityFlags.VisibleOnlyWhenEditing | EntityVisibilityFlags.NoShadow;
                var mesh = MetaMesh.GetCopy("volume_box", false, true);
                if (mesh == null || !mesh.IsValid) throw new InvalidOperationException("当前编辑器没有加载原版 volume_box 模型。");
                var meshBounds = mesh.GetBoundingBox();
                float sx = meshBounds.max.x - meshBounds.min.x, sy = meshBounds.max.y - meshBounds.min.y, sz = meshBounds.max.z - meshBounds.min.z;
                if (!ValidSize(sx) || !ValidSize(sy) || !ValidSize(sz))
                    throw new InvalidDataException("原版 volume_box 模型的边界无效。");
                // Normalize only the resource transform, so its original mesh
                // and material exactly fill the unit-sized editable handle.
                var meshFrame = MatrixFrame.Identity;
                var meshScale = new Vec3(1 / sx, 1 / sy, 1 / sz);
                meshFrame.rotation.ApplyScaleLocal(meshScale);
                meshFrame.origin = new Vec3(-(meshBounds.min.x + meshBounds.max.x) / (2 * sx),
                    -(meshBounds.min.y + meshBounds.max.y) / (2 * sy), -(meshBounds.min.z + meshBounds.max.z) / (2 * sz));
                mesh.Frame = meshFrame;
                entity.AddMultiMesh(mesh);
                var local = new BoundingBox { min = new Vec3(-0.5f, -0.5f, -0.5f), max = new Vec3(0.5f, 0.5f, 0.5f),
                    center = new Vec3(0, 0, 0), radius = 0.8661f };
                entity.SetManualLocalBoundingBox(local);
                var frame = MatrixFrame.Identity;
                frame.origin = new Vec3(ground.x, ground.y, ground.z + 10);
                var scale = new Vec3(20, 20, 20); frame.rotation.ApplyScaleLocal(scale);
                entity.SetGlobalFrame(frame, true);
                if (select) SelectOnly(entity);
                return new AiBoxHandle(scene, entity, mesh);
            }
            catch
            {
                if (entity != null && entity.Pointer != UIntPtr.Zero) try { entity.Remove(0); } catch (Exception) { }
                throw;
            }
        }
        internal static AiBoxHandle Restore(Scene scene, AiBounds bounds)
        {
            var restored = CreateCore(scene, new Vec3((float)bounds.CenterX, (float)bounds.CenterY, (float)(bounds.CenterZ - 10)), false);
            try
            {
                var frame = MatrixFrame.Identity;
                frame.origin = new Vec3((float)bounds.CenterX, (float)bounds.CenterY, (float)bounds.CenterZ);
                frame.rotation.s = new Vec3((float)bounds.SX, (float)bounds.SY, (float)bounds.SZ);
                frame.rotation.f = new Vec3((float)bounds.FX, (float)bounds.FY, (float)bounds.FZ);
                frame.rotation.u = new Vec3((float)bounds.UX, (float)bounds.UY, (float)bounds.UZ);
                restored.entity.SetGlobalFrame(frame, true);
                return restored;
            }
            catch { restored.Remove(scene); throw; }
        }
        private static bool ValidSize(float value) => value > 0.0001f && !float.IsNaN(value) && !float.IsInfinity(value);

        public bool Exists(Scene current)
        {
            if (entity == null || visual == null || current == null || current.Pointer != scenePointer) return false;
            // The managed entity keeps its native reference alive. Check its
            // scene directly instead of rebuilding the entire scene list on
            // every Box poll (ten times per second on large maps).
            return entity.Pointer == entityPointer && entity.HasScene() && entity.GetScenePointer() == scenePointer;
        }

        // A detached native entity in its original, still open scene is the
        // editor's Delete operation. A different scene or an invalid transform
        // must never erase the saved range.
        internal bool RemovedFrom(Scene current) =>
            current != null && current.Pointer == scenePointer && entity != null && visual != null &&
            (entity.Pointer == UIntPtr.Zero || (entity.Pointer == entityPointer && !entity.HasScene()));

        public AiBounds ReadBounds(Scene current)
        {
            if (!Exists(current)) throw new InvalidOperationException("Box 控制柄已被删除或场景已切换。");
            var frame = entity.GetGlobalFrame(); var r = frame.rotation;
            return AiBounds.FromFrame(frame.origin.x, frame.origin.y, frame.origin.z,
                r.s.x, r.s.y, r.s.z, r.f.x, r.f.y, r.f.z, r.u.x, r.u.y, r.u.z);
        }

        public void SyncHelperVisibility(Scene current, bool enabled)
        {
            if (helpersVisible == enabled || !Exists(current)) return;
            // Only this temporary model follows the editor's H-key helper
            // setting. The separately rendered boundary remains visible.
            entity.SetVisibilityExcludeParents(enabled);
            helpersVisible = enabled;
        }

        public void Select(Scene current)
        {
            if (!Exists(current)) throw new InvalidOperationException("Box 不存在，请重新生成。");
            SelectOnly(entity);
            // Focus on the current center, keeping the existing view angle and
            // enough distance to frame the Box rather than moving inside it.
            var frame = entity.GetGlobalFrame();
            var backward = current.LastFinalRenderCameraFrame.rotation.u;
            double length = Math.Sqrt(backward.x * backward.x + backward.y * backward.y + backward.z * backward.z);
            double sx = AxisLength(frame.rotation.s), sy = AxisLength(frame.rotation.f), sz = AxisLength(frame.rotation.u);
            double distance = Math.Max(12, Math.Sqrt(sx * sx + sy * sy + sz * sz) * 1.35);
            if (length > 0.001 && !double.IsNaN(length) && !double.IsInfinity(length) &&
                !double.IsNaN(distance) && !double.IsInfinity(distance))
            {
                var offset = new Vec3((float)(backward.x / length * distance), (float)(backward.y / length * distance), (float)(backward.z / length * distance));
                // A camera looking upwards can otherwise be moved below the
                // terrain when it backs away. Keep its requested position above
                // valid terrain, even if the old viewing angle is unsuitable.
                if (current.ContainsTerrain)
                {
                    Vec2i nodes; float size; int layers, version;
                    current.GetTerrainData(out nodes, out size, out layers, out version);
                    float x = frame.origin.x + offset.x, y = frame.origin.y + offset.y;
                    if (nodes.X > 0 && nodes.Y > 0 && size > 0 && x >= 0 && y >= 0 && x < nodes.X * (double)size && y < nodes.Y * (double)size)
                    {
                        float ground = current.GetTerrainHeight(new Vec2(x, y));
                        if (!float.IsNaN(ground) && !float.IsInfinity(ground)) offset.z = Math.Max(offset.z, ground + 4 - frame.origin.z);
                    }
                }
                var target = frame.origin + offset;
                MBEditor.ApplyDeltaToEditorCamera(target - current.LastFinalRenderCameraPosition);
            }
            else MBEditor.ZoomToPosition(frame.origin);
        }
        private static void SelectOnly(GameEntity entity)
        {
            // SelectEntityOnEditor adds to the existing selection. Replace the
            // selection so a later scale or move cannot also affect another object.
            Utilities.SelectEntities(new List<GameEntity> { entity });
            entity.UpdateTriadFrameForEditor();
        }
        private static double AxisLength(Vec3 axis) => Math.Sqrt((double)axis.x * axis.x + (double)axis.y * axis.y + (double)axis.z * axis.z);
        public void Remove(Scene current)
        {
            if (Exists(current))
            {
                try { if (entity.IsSelectedOnEditor()) entity.DeselectEntityOnEditor(); } catch (Exception) { }
                entity.Remove(0);
            }
            entity = null; visual = null;
        }
    }
}
