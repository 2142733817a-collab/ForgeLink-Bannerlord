using System;
using System.Runtime.InteropServices;
using TaleWorlds.Engine;
using TaleWorlds.Library;

namespace ForgeLink.Editor
{
    // The editor's own material brush initializes the render caches needed by
    // a newly added layer. The caller preflights and audits the complete map.
    internal static class NativeTerrainMaterialBrush
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void GroundBrush(IntPtr terrain, int layer, ref Vec3 position, IntPtr unused4, IntPtr unused5,
            float radius, IntPtr unused7, IntPtr unused8, IntPtr unused9, IntPtr unused10, IntPtr unused11,
            ref int mode, [MarshalAs(UnmanagedType.I1)] bool allLayers);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void FinishBrush(IntPtr controller, int layer);

        public static void PaintNewLayer(Scene scene, int slot, float x, float y, float radius, float strength)
        {
            var c = NativePaintSurface.Open(scene);
            if (slot != c.Layers || radius < 1 || radius > 20 || strength <= 0 || strength > 1)
                throw new InvalidOperationException("新增地表层的笔刷参数无效。");
            IntPtr manager = c.Manager, brush = IntPtr.Add(manager, 0x10d8 + 0x178);
            if (!NativePaintSurface.Readable(brush, 0x68) || !NativePaintSurface.Writable(brush, 0x68) ||
                !NativePaintSurface.Writable(IntPtr.Add(manager, 0x1130), 4) || !NativePaintSurface.Writable(IntPtr.Add(manager, 0x2d4), 4) ||
                !NativePaintSurface.Writable(IntPtr.Add(manager, 0x1459), 1) || !NativePaintSurface.Writable(IntPtr.Add(c.NativeScene, 0x2c0c), 4))
                throw new InvalidOperationException("地表笔刷的原生状态不可用。");
            int dirty = NativePaintSurface.Integer(c.NativeScene, 0x2c0c);
            if (dirty >= int.MaxValue - 1) throw new InvalidOperationException("地图变更计数已达到上限。");
            int previousTool = NativePaintSurface.Integer(manager, 0x1130), previousDelta = NativePaintSurface.Integer(manager, 0x2d4);
            byte previousAffectUpper = Marshal.ReadByte(manager, 0x1459);
            byte[] previousBrush = new byte[0x68]; Marshal.Copy(brush, previousBrush, 0, previousBrush.Length);
            var paint = (GroundBrush)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0x590070), typeof(GroundBrush));
            var finish = (FinishBrush)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0x47e2a0), typeof(FinishBrush));
            float z = scene.GetTerrainHeight(new Vec2(x, y));
            if (float.IsNaN(z) || float.IsInfinity(z)) throw new InvalidOperationException("地表笔刷中心高度无效。");
            var position = new Vec3(x, y, z); int mode = 0;
            try
            {
                Marshal.WriteInt32(manager, 0x1130, 1); WriteFloat(manager, 0x2d4, 0.1f);
                Marshal.WriteInt32(brush, 0, mode); WriteFloat(brush, 4, 0); WriteFloat(brush, 8, radius);
                WriteFloat(brush, 0xc, strength); WriteFloat(brush, 0x10, 0.5f);
                WriteFloat(brush, 0x14, 0); WriteFloat(brush, 0x18, 0); Marshal.WriteInt32(brush, 0x1c, -1);
                Marshal.WriteByte(brush, 0x3c, 0); Marshal.WriteByte(brush, 0x48, 0); Marshal.WriteByte(brush, 0x54, 0);
                Marshal.WriteByte(manager, 0x1459, 0);
                for (int pass = 0; pass < 8; pass++)
                    paint(c.Terrain, slot, ref position, IntPtr.Zero, IntPtr.Zero, radius, IntPtr.Zero, IntPtr.Zero,
                        IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ref mode, false);
                finish(IntPtr.Add(manager, 0x460), slot);
                int currentDirty = NativePaintSurface.Integer(c.NativeScene, 0x2c0c);
                if (currentDirty == int.MaxValue) throw new InvalidOperationException("地图变更计数已达到上限。");
                Marshal.WriteInt32(c.NativeScene, 0x2c0c, currentDirty + 1);
            }
            finally
            {
                Marshal.Copy(previousBrush, 0, brush, previousBrush.Length);
                Marshal.WriteInt32(manager, 0x1130, previousTool); Marshal.WriteInt32(manager, 0x2d4, previousDelta);
                Marshal.WriteByte(manager, 0x1459, previousAffectUpper);
            }
        }
        private static void WriteFloat(IntPtr owner, int offset, float value) => Marshal.WriteInt32(owner, offset, BitConverter.ToInt32(BitConverter.GetBytes(value), 0));
    }
}
