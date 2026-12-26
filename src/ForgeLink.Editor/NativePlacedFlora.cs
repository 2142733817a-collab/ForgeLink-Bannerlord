using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using TaleWorlds.Engine;
using TaleWorlds.Library;

namespace ForgeLink.Editor
{
    // Native Flora Paint placement, not terrain-layer scatter. The scene and
    // editor build are verified by NativePaintSurface before every operation.
    internal static class NativePlacedFlora
    {
        private const BindingFlags Flags = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        // FinalizeFlora can also change pre-existing procedural scatter outside
        // the requested Box. Keep both the bridge and the native entry point
        // closed until the engine side effect has a verified bounded solution.
        internal static bool AutomaticPlacementEnabled => false;
        internal const string PlacementDisabledReason = "独立植被自动放置暂不可用：编辑器可能同时改变 Box 外已有的散射植被。请先手动放置。";

        public static AiBounds Measure(Scene scene, AiFloraCatalog.Entry entry, float x, float y, float z, float scale)
        {
            NativePaintSurface.AssertSceneAndThread(scene);
            if (entry == null || entry.Variants == null || entry.Variants.Length == 0 || entry.Variants.Length > 512)
                throw new InvalidOperationException("植被的季节模型不完整。");
            var extents = new List<AiFloraExtent>();
            foreach (var variant in entry.Variants)
            {
                var mesh = MetaMesh.GetCopy(variant.Mesh, false, true);
                if (mesh == null || !mesh.IsValid) throw new InvalidOperationException("当前编辑器未加载植被模型：" + variant.Mesh);
                var bounds = mesh.GetBoundingBox();
                extents.Add(Extent(bounds, variant.Radius));
                if (!string.IsNullOrEmpty(variant.Body))
                {
                    var body = PhysicsShape.GetFromResource(variant.Body, false);
                    if (body == null || !body.IsValid) throw new InvalidOperationException("当前编辑器未加载植被碰撞体：" + variant.Body);
                    BoundingBox collision; body.GetBoundingBox(out collision);
                    extents.Add(Extent(collision, 0));
                }
            }
            return AiFloraBounds.ForPlacement(x, y, z, extents, scale);
        }

        public static void Add(Scene scene, string kind, float x, float y, float z, float scale, float degrees)
        {
            if (!AutomaticPlacementEnabled) throw new InvalidOperationException(PlacementDisabledReason);
            var c = NativePaintSurface.Open(scene);
            IntPtr terrain = NativePaintSurface.Pointer(c.NativeScene, 0x99a50);
            if (!NativePaintSurface.Readable(terrain, 0x1ee0) || NativePaintSurface.Pointer(terrain, 0x68) != c.NativeScene ||
                !NativePaintSurface.Writable(IntPtr.Add(c.NativeScene, 0x2c0c), 4))
                throw new InvalidOperationException("植被编辑状态或场景归属不可确认。");
            if (VectorBytes(terrain, 0x1ea8, 0) != 0 || VectorBytes(terrain, 0x1ec8, 96) != 0)
                throw new InvalidOperationException("编辑器已有待处理的植被操作，请稍后重试。");
            int dirty = NativePaintSurface.Integer(c.NativeScene, 0x2c0c);
            if (dirty >= int.MaxValue - 1) throw new InvalidOperationException("地图变更计数已达到上限。");
            var engine = typeof(Scene).Assembly;
            var api = engine.GetType("TaleWorlds.Engine.EngineApplicationInterface", true);
            var service = api.GetField("ITerrainEdit", Flags)?.GetValue(null);
            var contract = engine.GetType("TaleWorlds.Engine.ITerrainEdit", true);
            var add = contract.GetMethod("AddPlacedFlora", Flags); var finish = contract.GetMethod("FinalizeFlora", Flags);
            if (service == null || add == null || finish == null) throw new InvalidOperationException("当前编辑器的植被放置接口不可用。");
            if (float.IsNaN(scale) || float.IsInfinity(scale) || scale < 0.5f || scale > 2f ||
                float.IsNaN(degrees) || float.IsInfinity(degrees) || Math.Abs(degrees) > 360)
                throw new InvalidOperationException("植被旋转或缩放参数无效。");
            double angle = degrees * Math.PI / 180, cosine = Math.Cos(angle), sine = Math.Sin(angle);
            var frame = MatrixFrame.Identity; frame.origin = new Vec3(x, y, z);
            frame.rotation.s = new Vec3((float)(cosine * scale), (float)(sine * scale), 0);
            frame.rotation.f = new Vec3((float)(-sine * scale), (float)(cosine * scale), 0);
            frame.rotation.u = new Vec3(0, 0, scale);
            add.Invoke(service, new object[] { scene, kind, frame });
            if (VectorBytes(terrain, 0x1ec8, 96) != 96 || VectorBytes(terrain, 0x1ea8, 0) != 0)
                throw new InvalidOperationException("编辑器未确认单个植被请求，请检查场景。");
            finish.Invoke(service, new object[] { scene });
            if (VectorBytes(terrain, 0x1ec8, 96) != 0 || VectorBytes(terrain, 0x1ea8, 0) != 0)
                throw new InvalidOperationException("植被操作未完全结束，请检查场景。");
            int updated = NativePaintSurface.Integer(c.NativeScene, 0x2c0c);
            if (updated == int.MaxValue) throw new InvalidOperationException("地图变更计数已达到上限。");
            Marshal.WriteInt32(c.NativeScene, 0x2c0c, updated + 1);
        }

        private static AiFloraExtent Extent(BoundingBox box, double radius) =>
            new AiFloraExtent(box.min.x, box.min.y, box.min.z, box.max.x, box.max.y, box.max.z, radius);

        private static long VectorBytes(IntPtr owner, int offset, int stride)
        {
            IntPtr vector = IntPtr.Add(owner, offset);
            if (!NativePaintSurface.Readable(vector, 24)) throw new InvalidOperationException("植被队列不可读取。");
            long start = Marshal.ReadIntPtr(vector).ToInt64(), end = Marshal.ReadIntPtr(vector, 8).ToInt64(), capacity = Marshal.ReadIntPtr(vector, 16).ToInt64();
            if (start == 0 && end == 0 && capacity == 0) return 0;
            if (start <= 0 || end < start || capacity < end || capacity - start > 16 * 1024 * 1024 ||
                (stride > 0 && (end - start) % stride != 0)) throw new InvalidOperationException("植被队列格式不受支持。");
            return end - start;
        }
    }
}
