using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using TaleWorlds.Engine;
using TaleWorlds.Library;

namespace ForgeLink.Editor
{
    // Version-pinned adapter for the editor's native height brush. The shared
    // terrain profile verifies the loaded binaries, scene ownership and Qt
    // thread before this class reads or writes editor-owned memory.
    internal static class NativeTerrainHeight
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void GroundBrush(IntPtr terrain, int layer, ref Vec3 position, IntPtr unused4, IntPtr unused5,
            float radius, IntPtr unused7, IntPtr unused8, IntPtr unused9, IntPtr unused10, IntPtr unused11,
            ref int mode, [MarshalAs(UnmanagedType.I1)] bool allLayers);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void FinishBrush(IntPtr controller, int layer);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void CopyEditableTerrain(IntPtr terrain, IntPtr sceneTerrain, [MarshalAs(UnmanagedType.I1)] bool includeLayers);

        public static AiHeightSnapshot Capture(Scene scene)
        {
            var c = NativePaintSurface.Open(scene);
            var result = new AiHeightSnapshot { NodesX = c.NodesX, NodesY = c.NodesY, NodeSize = c.NodeSize,
                GlobalMin = ReadFloat(c.Terrain, 0x154), GlobalMax = ReadFloat(c.Terrain, 0x158),
                Frames = new AiHeightFrame[checked(c.NodesX * c.NodesY)] };
            long total = 0;
            for (int x = 0; x < c.NodesX; x++) for (int y = 0; y < c.NodesY; y++)
            {
                IntPtr node = c.Get(c.Terrain, x, y);
                if (!NativePaintSurface.Readable(node, 0x950) || NativePaintSurface.Pointer(node, 0x10) != c.Terrain)
                    throw new InvalidOperationException("地形高度块的所属场景无法确认。");
                int width = NativePaintSurface.Integer(node, 0x8b8), height = NativePaintSurface.Integer(node, 0x8bc);
                if (width < 2 || height < 2 || width > 1025 || height > 1025) throw new InvalidOperationException("地形高度采样尺寸不受支持。");
                int count = checked(width * height); total += count;
                if (total > 16L * 1024 * 1024) throw new InvalidOperationException("地形高度数据超过安全上限。");
                IntPtr data = NativePaintSurface.Pointer(node, 0x948);
                if (!NativePaintSurface.Readable(data, checked(count * sizeof(float)))) throw new InvalidOperationException("地形高度数据不可读取。");
                var values = new float[count]; Marshal.Copy(data, values, 0, count);
                result.Frames[x * c.NodesY + y] = new AiHeightFrame { X = x, Y = y, Width = width, Height = height, Values = values };
            }
            return result;
        }

        public static int Apply(Scene scene, AiTerrainHeightPlan plan)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            return ApplyCore(scene, plan.Before, plan.Box, plan.X, plan.Y, plan.Radius, (float)(plan.Amount / 2),
                plan.Lower ? 1 : 0, 2, 0, plan.Verify);
        }

        public static int ApplySmooth(Scene scene, AiTerrainSmoothPlan plan)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            return ApplyCore(scene, plan.Before, plan.Box, plan.X, plan.Y, plan.Radius, (float)plan.Strength, 2, plan.Passes, 0, plan.Verify);
        }

        public static int ApplyFlatten(Scene scene, AiTerrainFlattenPlan plan)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            return ApplyCore(scene, plan.Before, plan.Box, plan.X, plan.Y, plan.Radius, (float)plan.Strength, 3, plan.Passes, (float)plan.Target, plan.Verify);
        }

        private static int ApplyCore(Scene scene, AiHeightSnapshot before, AiBounds box, double centerX, double centerY,
            double brushRadius, float brushStrength, int brushMode, int passes, float target, Func<AiHeightSnapshot, int> verify)
        {
            var c = NativePaintSurface.Open(scene);
            if (!Same(before, Capture(scene))) throw new InvalidOperationException("地形在操作前已改变，请重新读取后重试。");
            IntPtr manager = c.Manager, brush = IntPtr.Add(manager, 0x10d8 + 0x110);
            IntPtr sceneTerrain = NativePaintSurface.Pointer(c.NativeScene, 0x2c60);
            if (!NativePaintSurface.Readable(sceneTerrain, 0x18) || !NativePaintSurface.Readable(brush, 0x68) ||
                !NativePaintSurface.Writable(brush, 0x68) || !NativePaintSurface.Writable(IntPtr.Add(manager, 0x1130), 4) ||
                !NativePaintSurface.Writable(IntPtr.Add(manager, 0x2d4), 4) || !NativePaintSurface.Writable(IntPtr.Add(manager, 0x1459), 1) ||
                !NativePaintSurface.Writable(IntPtr.Add(c.NativeScene, 0x2c0c), 4))
                throw new InvalidOperationException("地形笔刷的原生状态不可用。");
            int dirty = NativePaintSurface.Integer(c.NativeScene, 0x2c0c);
            if (dirty == int.MaxValue) throw new InvalidOperationException("地图变更计数已达到上限。");
            int previousTool = NativePaintSurface.Integer(manager, 0x1130), previousDelta = NativePaintSurface.Integer(manager, 0x2d4);
            byte previousAffectUpper = Marshal.ReadByte(manager, 0x1459);
            byte[] previousBrush = new byte[0x68]; Marshal.Copy(brush, previousBrush, 0, previousBrush.Length);
            var paint = (GroundBrush)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0x590070), typeof(GroundBrush));
            var finish = (FinishBrush)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0x47e2a0), typeof(FinishBrush));
            var copy = (CopyEditableTerrain)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0x597510), typeof(CopyEditableTerrain));
            float x = (float)centerX, y = (float)centerY, radius = (float)brushRadius;
            float z = scene.GetTerrainHeight(new Vec2(x, y));
            if (float.IsNaN(z) || float.IsInfinity(z) || !box.ContainsPoint(x, y, z))
                throw new InvalidOperationException("地形笔刷中心不在 Box 内。");
            var position = new Vec3(x, y, z); int mode = brushMode;
            try
            {
                Marshal.WriteInt32(manager, 0x1130, 2); WriteFloat(manager, 0x2d4, 0.1f);
                Marshal.WriteInt32(brush, 0, mode); WriteFloat(brush, 4, 0); WriteFloat(brush, 8, radius);
                WriteFloat(brush, 0xc, brushStrength); WriteFloat(brush, 0x10, 0.5f);
                WriteFloat(brush, 0x14, target); WriteFloat(brush, 0x18, 0); Marshal.WriteInt32(brush, 0x1c, -1);
                Marshal.WriteByte(brush, 0x3c, 0); Marshal.WriteByte(brush, 0x48, 0); Marshal.WriteByte(brush, 0x54, 0);
                Marshal.WriteByte(manager, 0x1459, 0);
                for (int pass = 0; pass < passes; pass++)
                    paint(c.Terrain, 0, ref position, IntPtr.Zero, IntPtr.Zero, radius, IntPtr.Zero, IntPtr.Zero,
                        IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ref mode, false);
                finish(IntPtr.Add(manager, 0x460), 0);
                Marshal.WriteInt32(c.NativeScene, 0x2c0c, dirty + 1);
                copy(c.Terrain, sceneTerrain, false);
            }
            finally
            {
                Marshal.Copy(previousBrush, 0, brush, previousBrush.Length);
                Marshal.WriteInt32(manager, 0x1130, previousTool); Marshal.WriteInt32(manager, 0x2d4, previousDelta);
                Marshal.WriteByte(manager, 0x1459, previousAffectUpper);
            }
            return verify(Capture(scene));
        }

        internal static bool Same(AiHeightSnapshot a, AiHeightSnapshot b)
        {
            if (a.NodesX != b.NodesX || a.NodesY != b.NodesY || a.NodeSize != b.NodeSize || a.GlobalMin != b.GlobalMin ||
                a.GlobalMax != b.GlobalMax || a.Frames.Length != b.Frames.Length) return false;
            for (int n = 0; n < a.Frames.Length; n++)
            {
                var old = a.Frames[n]; var now = b.Frames[n];
                if (old.X != now.X || old.Y != now.Y || old.Width != now.Width || old.Height != now.Height || old.Values.Length != now.Values.Length) return false;
                for (int i = 0; i < old.Values.Length; i++) if (old.Values[i] != now.Values[i]) return false;
            }
            return true;
        }
        private static float ReadFloat(IntPtr owner, int offset) => BitConverter.ToSingle(BitConverter.GetBytes(NativePaintSurface.Integer(owner, offset)), 0);
        private static void WriteFloat(IntPtr owner, int offset, float value) => Marshal.WriteInt32(owner, offset, BitConverter.ToInt32(BitConverter.GetBytes(value), 0));
    }
}
