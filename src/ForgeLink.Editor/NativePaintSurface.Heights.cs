using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using ForgeLink.Protocol;
using TaleWorlds.Engine;

namespace ForgeLink.Editor
{
    internal static partial class NativePaintSurface
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void CopyHeightTerrain(IntPtr terrain, IntPtr sceneTerrain, [MarshalAs(UnmanagedType.I1)] bool heights,
            [MarshalAs(UnmanagedType.I1)] bool includeLayers);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void RebuildHeightNormals(IntPtr terrain, [MarshalAs(UnmanagedType.I1)] bool allNodes,
            [MarshalAs(UnmanagedType.I1)] bool notify);
        [StructLayout(LayoutKind.Sequential)]
        private struct HeightArea { public int Left, Right, Top, Bottom; }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void IncludeHeightArea(IntPtr bounds, ref HeightArea area);

        private static IntPtr HeightDestination(Context c, IntPtr target, Layer layer, int x, int y)
        {
            int size = Integer(layer.Node, 0x70);
            if (size != layer.Width || layer.Height != size || Integer(target, 0xc) != c.NodesX || Integer(target, 0x10) != c.NodesY ||
                !Writable(IntPtr.Add(layer.Node, 0xb10), 0x30) ||
                Integer(layer.Node, 0xb10) != 0 || Integer(layer.Node, 0xb14) != size - 1 ||
                Integer(layer.Node, 0xb18) != 0 || Integer(layer.Node, 0xb1c) != size - 1)
                throw new InvalidOperationException("Scene terrain bounds do not match the editable grid.");
            IntPtr rows = Pointer(target, 0x40);
            IntPtr destination = IntPtr.Add(Pointer(rows, checked(x * IntPtr.Size)), checked(y * 0x78));
            IntPtr data = Pointer(destination, 0);
            if (Integer(destination, 0xc) != size || !Writable(data, checked(size * size * sizeof(float))))
                throw new InvalidOperationException("Runtime height destination is unavailable.");
            return data;
        }

        // Native height brushes register their own edit rectangles. Both the
        // normal brush path and the network path must copy heights before the
        // full normals pass, which consumes and clears the rectangles.
        internal static void FinishHeights(Context c, IntPtr target)
        {
            if (target == IntPtr.Zero || target != Pointer(c.NativeScene, 0x2c60) ||
                Integer(target, 0xc) != c.NodesX || Integer(target, 0x10) != c.NodesY)
                throw new InvalidOperationException("Scene terrain changed before the height update.");
            var commit = (CopyHeightTerrain)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0x597510), typeof(CopyHeightTerrain));
            var rebuild = (RebuildHeightNormals)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0x597960), typeof(RebuildHeightNormals));
            commit(c.Terrain, target, true, false);
            rebuild(c.Terrain, true, true);
        }

        private static void PublishHeights(Context c, IntPtr target, List<LayerEdit> edits, TerrainPaintSnapshot expected,
            IncludeHeightArea mark, float[] scratch)
        {
            // The native scene copy skips any node without an update rectangle.
            foreach (var edit in edits)
            {
                var layer = LocateGrid(c, edit.X, edit.Y, 0);
                HeightDestination(c, target, layer, edit.X, edit.Y);
                var area = new HeightArea { Right = layer.Width - 1, Bottom = layer.Height - 1 };
                mark(IntPtr.Add(layer.Node, 0xb10), ref area);
            }
            FinishHeights(c, target);
            foreach (var edit in edits)
            {
                var frame = expected.BorrowNode(edit.X, edit.Y);
                var layer = LocateGrid(c, edit.X, edit.Y, 0);
                IntPtr destination = HeightDestination(c, target, layer, edit.X, edit.Y);
                Marshal.Copy(destination, scratch, 0, frame.Samples);
                if (!frame.MatchesLayer(0, TerrainPaintFrame.HeightId, scratch))
                    throw new InvalidOperationException("Runtime terrain did not receive the requested heights.");
            }
        }

        internal static TerrainPaintSnapshot CaptureHeights(Scene scene, string schema, TerrainPaintSnapshot baseline, ref float[] buffer)
        {
            var c = Open(scene);
            if (baseline != null && (!baseline.IsHeight || baseline.NodesX != c.NodesX || baseline.NodesY != c.NodesY ||
                baseline.NodeSize != c.NodeSize || baseline.Schema != schema))
                throw new InvalidOperationException("Terrain height layout changed.");
            var frames = new List<TerrainPaintFrame>();
            bool unchanged = baseline != null;
            long total = 0;
            for (int x = 0; x < c.NodesX; x++) for (int y = 0; y < c.NodesY; y++)
            {
                var slot = LocateGrid(c, x, y, 0);
                int side = Integer(slot.Node, 0x70);
                if (slot.Width != slot.Height || side < 2 || side > 2049)
                    throw new InvalidOperationException("Unsupported terrain height grid.");
                int length = checked(slot.Width * slot.Height);
                if ((total += length) > MaxValues) throw new InvalidOperationException("Height capture exceeds the memory bound.");
                var known = baseline?.BorrowNode(x, y);
                if (known != null && (known.Width != slot.Width || known.Height != slot.Height))
                    throw new InvalidOperationException("Terrain height resolution changed.");
                if (buffer == null || buffer.Length < length) buffer = new float[length];
                Marshal.Copy(slot.Values, buffer, 0, length);
                if (known != null && known.MatchesLayer(0, TerrainPaintFrame.HeightId, buffer)) frames.Add(known);
                else
                {
                    var data = new float[length]; Array.Copy(buffer, data, length);
                    frames.Add(TerrainPaintFrame.TakeHeights(x, y, slot.Width, slot.Height, schema, data));
                    unchanged = false;
                }
            }
            return unchanged ? baseline : TerrainPaintSnapshot.ShareOwned(c.NodesX, c.NodesY, c.NodeSize, frames);
        }

        internal static void ApplyHeights(Scene scene, TerrainPaintSnapshot before, TerrainPaintSnapshot proposed)
        {
            before.ValidateHeightUpdate(proposed);
            float[] scratch = null;
            if (!ReferenceEquals(before, CaptureHeights(scene, before.Schema, before, ref scratch)))
                throw new InvalidOperationException("地形已在传输期间修改，已停止写入。");
            var c = Open(scene);
            var target = Pointer(c.NativeScene, 0x2c60);
            int dirty = Integer(c.NativeScene, 0x2c0c);
            if (!Readable(target, 0x18) || !Writable(IntPtr.Add(c.NativeScene, 0x2c0c), 4) || dirty == int.MaxValue)
                throw new InvalidOperationException("Native scene terrain is not writable.");
            var edits = new List<LayerEdit>();
            for (int x = 0; x < c.NodesX; x++) for (int y = 0; y < c.NodesY; y++)
            {
                var from = before.BorrowNode(x, y); var to = proposed.BorrowNode(x, y);
                if (ReferenceEquals(from, to) || from.LayerEquals(to, 0)) continue;
                var slot = LocateGrid(c, x, y, 0);
                if (slot.Width != from.Width || slot.Height != from.Height || !Writable(slot.Values, checked(from.Samples * sizeof(float))))
                    throw new InvalidOperationException("Height grid is not writable.");
                HeightDestination(c, target, slot, x, y);
                edits.Add(new LayerEdit { X = x, Y = y, Slot = 0, Before = from.CopyLayer(0), After = to.CopyLayer(0) });
            }
            if (edits.Count == 0) return;
            var mark = (IncludeHeightArea)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0x6d3740), typeof(IncludeHeightArea));
            try
            {
                foreach (var edit in edits)
                {
                    var layer = LocateGrid(c, edit.X, edit.Y, 0);
                    Marshal.Copy(edit.After, 0, layer.Values, edit.After.Length);
                }
                PublishHeights(c, target, edits, proposed, mark, scratch);
                if (!ReferenceEquals(proposed, CaptureHeights(scene, before.Schema, proposed, ref scratch)))
                    throw new InvalidOperationException("Native terrain readback differs from the proposed heights.");
                Marshal.WriteInt32(c.NativeScene, 0x2c0c, dirty + 1);
            }
            catch
            {
                var live = Open(scene);
                if (live.NativeScene != c.NativeScene || live.Terrain != c.Terrain || Pointer(live.NativeScene, 0x2c60) != target)
                    throw new InvalidOperationException("Terrain owner changed during height rollback.");
                foreach (var edit in edits)
                {
                    var layer = LocateGrid(live, edit.X, edit.Y, 0);
                    var old = before.BorrowNode(edit.X, edit.Y);
                    if (old.Width != layer.Width || old.Height != layer.Height || !Writable(layer.Values, checked(old.Samples * sizeof(float))))
                        throw new InvalidOperationException("Height rollback target changed.");
                    Marshal.Copy(edit.Before, 0, layer.Values, edit.Before.Length);
                }
                PublishHeights(live, target, edits, before, mark, scratch);
                if (!ReferenceEquals(before, CaptureHeights(scene, before.Schema, before, ref scratch)))
                    throw new InvalidOperationException("Native height rollback could not be verified.");
                throw;
            }
        }
    }
}
