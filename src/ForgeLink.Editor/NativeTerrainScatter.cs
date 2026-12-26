using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using TaleWorlds.Engine;

namespace ForgeLink.Editor
{
    // Pinned editor-native scatter path. The bridge must preflight the entire
    // affected target layer before using it. The aggregate path re-adds
    // pending records from other layers, so only selected target records are
    // committed after the original engine's spatial filter runs.
    internal static class NativeTerrainScatter
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Generate(IntPtr renderer, IntPtr terrain, int layer, [MarshalAs(UnmanagedType.I1)] bool allSeasons);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Queue(IntPtr collection, IntPtr flora, IntPtr placement, int layer, float size);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Filter(IntPtr collection, IntPtr selected);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Append(IntPtr destination, IntPtr insertAt, IntPtr first, IntPtr end);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Reset(IntPtr collection);

        public static void AssertReady(Scene scene)
        {
            var c = NativePaintSurface.Open(scene);
            IntPtr renderer = NativePaintSurface.Pointer(c.NativeScene, 0x780), draw = IntPtr.Add(renderer, 0x88);
            if (!NativePaintSurface.Readable(renderer, 0x2390) || NativePaintSurface.Pointer(renderer, 0x2168) != c.NativeScene ||
                !NativePaintSurface.Readable(IntPtr.Add(c.NativeScene, 0x3504), 4) ||
                !NativePaintSurface.Readable(IntPtr.Add(c.NativeScene, 0x2cbc), 1) || Marshal.ReadByte(c.NativeScene, 0x2cbc) != 1 ||
                !NativePaintSurface.Writable(draw, 24) || NativePaintSurface.Pointer(draw, 0) != NativePaintSurface.Pointer(draw, 8))
                throw new InvalidOperationException("当前编辑器的植被散射状态不受支持或正忙，请稍后再试。");
            int season = NativePaintSurface.Integer(c.NativeScene, 0x3504);
            if (season < 0 || season >= 4) throw new InvalidOperationException("当前场景季节状态无效。");
        }

        public static int GenerateNewLayer(Scene scene, int layer, AiBounds box, double radius) =>
            GenerateNewLayerCore(scene, layer, box, radius, false);

        // The isolated trial also exposes this path for comparisons with the
        // product's four-season initialization and save/reopen checks.
        internal static int GenerateNewLayerAllSeasonsForTrial(Scene scene, int layer, AiBounds box, double radius) =>
            GenerateNewLayerCore(scene, layer, box, radius, true);

        internal static int GenerateNewLayerAllSeasons(Scene scene, int layer, AiBounds box, double radius) =>
            GenerateNewLayerCore(scene, layer, box, radius, true);

        internal static int GenerateExistingLayerAllSeasons(Scene scene, int layer, AiBounds box, double radius) =>
            GenerateNewLayerCore(scene, layer, box, radius, true, false);

        internal static void AssertTargetPositions(Scene scene, int layer, AiBounds box, double radius)
        {
            AssertReady(scene);
            var c = NativePaintSurface.Open(scene);
            if (layer < 1 || layer >= c.Layers) throw new InvalidOperationException("植被图层已变化。");
            IntPtr renderer = NativePaintSurface.Pointer(c.NativeScene, 0x780);
            CaptureOther(renderer, layer);
            ValidateDistinctLayers(renderer, layer, false, false);
            ValidateTargetPositions(renderer, layer, box, radius);
        }

        // Called before appending the new layer, to reject an unavailable or
        // still-initializing unrelated layer before modifying the scene.
        internal static void CheckOtherLayersReady(Scene scene, int prospectiveLayer)
        {
            AssertReady(scene);
            var c = NativePaintSurface.Open(scene);
            if (prospectiveLayer != c.Layers) throw new InvalidOperationException("地表图层已变化，请重试。");
            CaptureOther(NativePaintSurface.Pointer(c.NativeScene, 0x780), prospectiveLayer);
        }

        internal static void CheckOtherLayersReadyForExisting(Scene scene, int layer)
        {
            AssertReady(scene);
            var c = NativePaintSurface.Open(scene);
            if (layer < 1 || layer >= c.Layers) throw new InvalidOperationException("地表图层已变化，请重试。");
            IntPtr renderer = NativePaintSurface.Pointer(c.NativeScene, 0x780);
            CaptureOther(renderer, layer);
            Visit(renderer, (kind, owner, data) => {
                if (owner == layer) throw new InvalidOperationException("该空图层仍有未清理的植被渲染数据，请重新打开图层后重试。");
            });
        }

        // The inspector may fail after adding only some seasonal kinds. If it
        // added any, finish native initialization in the same editor frame so
        // the renderer never sees a newly registered uninitialized kind.
        internal static void InitializeConfiguredNewLayer(Scene scene, int layer, AiBounds box, double radius)
        {
            var c = NativePaintSurface.Open(scene);
            if (layer != c.Layers - 1) throw new InvalidOperationException("新植被图层已变化。");
            bool any = false;
            Visit(NativePaintSurface.Pointer(c.NativeScene, 0x780), (kind, owner, data) => { if (owner == layer) any = true; });
            if (any) GenerateNewLayerCore(scene, layer, box, radius, true);
        }

        internal static void InitializeConfiguredExistingLayer(Scene scene, int layer, AiBounds box, double radius)
        {
            var c = NativePaintSurface.Open(scene);
            if (layer < 1 || layer >= c.Layers) throw new InvalidOperationException("植被图层已变化。");
            bool any = false;
            Visit(NativePaintSurface.Pointer(c.NativeScene, 0x780), (kind, owner, data) => { if (owner == layer) any = true; });
            if (any) GenerateNewLayerCore(scene, layer, box, radius, true, false);
        }

        private static int GenerateNewLayerCore(Scene scene, int layer, AiBounds box, double radius, bool allSeasons, bool requireLast = true)
        {
            AssertReady(scene);
            var c = NativePaintSurface.Open(scene);
            if (layer < 1 || layer >= c.Layers || (requireLast && layer != c.Layers - 1) || double.IsNaN(radius) || double.IsInfinity(radius) || radius <= 0 || radius > 100)
                throw new InvalidOperationException("新散射层或植被边界无效。");
            IntPtr renderer = NativePaintSurface.Pointer(c.NativeScene, 0x780), draw = IntPtr.Add(renderer, 0x88);
            int season = NativePaintSurface.Integer(c.NativeScene, 0x3504);
            byte[] old = CaptureOther(renderer, layer);
            ValidateDistinctLayers(renderer, layer, false, false);
            var generate = Fn<Generate>(c.Image, 0x57f7b0); var queue = Fn<Queue>(c.Image, 0x588e60);
            var filter = Fn<Filter>(c.Image, 0x589140); var append = Fn<Append>(c.Image, 0x58c020); var reset = Fn<Reset>(c.Image, 0x589e80);
            generate(renderer, c.Terrain, layer, allSeasons);
            ValidateDistinctLayers(renderer, layer, true, allSeasons);
            ValidateTargetPositions(renderer, layer, box, radius);
            IntPtr kinds = IntPtr.Add(renderer, 0x2180 + season * 0x20);
            Vector(kinds, 8, 1024 * 1024, out long firstKind, out long endKind);
            IntPtr selection = IntPtr.Zero, indices = IntPtr.Zero; int candidates = 0, accepted = 0;
            try
            {
                for (long slot = firstKind; slot < endKind; slot += 8)
                {
                    IntPtr kind = Marshal.ReadIntPtr(new IntPtr(slot));
                    if (!NativePaintSurface.Readable(kind, 0x34)) throw new InvalidOperationException("散射植被类型不可读取。");
                    int kindLayer = Marshal.ReadInt32(kind, 0x30);
                    if (kindLayer < 0 || kindLayer >= c.Layers) continue;
                    IntPtr data = NativePaintSurface.Pointer(kind, 0);
                    if (!NativePaintSurface.Readable(data, 0xe8)) throw new InvalidOperationException("散射植被数据不可读取。");
                    Vector(IntPtr.Add(data, 0xa8), 40, 32 * 1024 * 1024, out long first, out long end);
                    int count = checked((int)((end - first) / 40)); if (count == 0) continue;
                    IntPtr sizes = NativePaintSurface.Pointer(data, 0xd0), sizeEnd = NativePaintSurface.Pointer(data, 0xd8);
                    if (sizeEnd.ToInt64() - sizes.ToInt64() < count * 4L || !NativePaintSurface.Readable(sizes, checked(count * 4)) ||
                        (long)candidates + count > 200000) throw new InvalidOperationException("散射植被候选数据不受支持或过多。");
                    for (int i = 0; i < count; i++)
                    {
                        float size = BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(sizes, i * 4)), 0);
                        if (float.IsNaN(size) || float.IsInfinity(size)) throw new InvalidOperationException("散射植被大小无效。");
                        queue(draw, data, new IntPtr(first + i * 40L), kindLayer, size); candidates++;
                    }
                }
                if (candidates > 0)
                {
                    selection = Marshal.AllocHGlobal(32); indices = Marshal.AllocHGlobal(checked(candidates * 4));
                    Marshal.Copy(new byte[32], 0, selection, 32);
                    Marshal.WriteIntPtr(selection, 0, indices); Marshal.WriteIntPtr(selection, 8, indices);
                    Marshal.WriteIntPtr(selection, 16, IntPtr.Add(indices, candidates * 4)); Marshal.WriteInt32(selection, 24, 3);
                    filter(draw, selection);
                    long selectedBytes = NativePaintSurface.Pointer(selection, 8).ToInt64() - indices.ToInt64();
                    if (NativePaintSurface.Pointer(selection, 0) != indices || selectedBytes < 0 || selectedBytes > candidates * 4L || selectedBytes % 4 != 0)
                        throw new InvalidOperationException("散射植被筛选结果无效。");
                    Vector(draw, 72, 32 * 1024 * 1024, out long drawStart, out long drawEnd);
                    if (drawEnd - drawStart != candidates * 72L) throw new InvalidOperationException("散射植被筛选列表发生变化。");
                    for (int offset = 0; offset < selectedBytes; offset += 4)
                    {
                        int index = Marshal.ReadInt32(indices, offset);
                        if (index < 0 || index >= candidates) throw new InvalidOperationException("散射植被筛选索引无效。");
                        IntPtr record = new IntPtr(drawStart + index * 72L);
                        if (Marshal.ReadInt32(record, 56) != layer) continue;
                        IntPtr data = NativePaintSurface.Pointer(record, 0), destination = IntPtr.Add(data, 0x80);
                        if (!NativePaintSurface.Readable(destination, 24)) throw new InvalidOperationException("散射植被目标不可读取。");
                        append(destination, NativePaintSurface.Pointer(destination, 8), IntPtr.Add(record, 8), IntPtr.Add(record, 48)); accepted++;
                    }
                }
            }
            finally
            {
                if (indices != IntPtr.Zero) Marshal.FreeHGlobal(indices);
                if (selection != IntPtr.Zero) Marshal.FreeHGlobal(selection);
                reset(draw);
            }
            if (!Equal(old, CaptureOther(renderer, layer))) throw new InvalidOperationException("散射刷新改变了其他图层，请检查场景。");
            ValidateTargetPositions(renderer, layer, box, radius);
            return accepted;
        }

        private static void ValidateDistinctLayers(IntPtr renderer, int layer, bool requireInitialized, bool requireAllInitialized)
        {
            var other = new System.Collections.Generic.HashSet<IntPtr>(); var target = new System.Collections.Generic.HashSet<IntPtr>();
            int targetKinds = 0;
            Visit(renderer, (kind, kindLayer, data) => {
                if (kindLayer == layer) { targetKinds++; if (data != IntPtr.Zero) target.Add(data); else if (requireAllInitialized) throw new InvalidOperationException("新图层的季节植被尚未全部初始化。"); }
                else if (data == IntPtr.Zero) throw new InvalidOperationException("其他图层的植被尚未准备完成。");
                else other.Add(data);
            });
            if (targetKinds == 0 || (requireInitialized && target.Count == 0) || target.Overlaps(other))
                throw new InvalidOperationException("无法确认新散射层与其他图层的数据相互独立。");
        }

        private static byte[] CaptureOther(IntPtr renderer, int layer)
        {
            using (var bytes = new MemoryStream())
            {
                Visit(renderer, (kind, kindLayer, data) =>
                {
                    if (kindLayer == layer) return;
                    if (data == IntPtr.Zero) throw new InvalidOperationException("其他图层的植被尚未准备完成。");
                    Write(bytes, BitConverter.GetBytes(kind.ToInt64())); Write(bytes, BitConverter.GetBytes(data.ToInt64()));
                    foreach (int offset in new[] { 0x80, 0xa8 })
                    {
                        Vector(IntPtr.Add(data, offset), 40, 16 * 1024 * 1024, out long first, out long end);
                        int size = checked((int)(end - first)); Write(bytes, BitConverter.GetBytes(size));
                        if (size > 0) { var block = new byte[size]; Marshal.Copy(new IntPtr(first), block, 0, size); Write(bytes, block); }
                    }
                });
                using (var sha = SHA256.Create()) return sha.ComputeHash(bytes.ToArray());
            }
        }

        private static void ValidateTargetPositions(IntPtr renderer, int layer, AiBounds box, double radius)
        {
            Visit(renderer, (kind, kindLayer, data) =>
            {
                if (kindLayer != layer) return;
                // Native initialization is lazy per season. An uninitialized
                // seasonal kind has no placement vectors to inspect yet.
                if (data == IntPtr.Zero) return;
                foreach (int offset in new[] { 0x80, 0xa8 })
                {
                    Vector(IntPtr.Add(data, offset), 40, 16 * 1024 * 1024, out long first, out long end);
                    for (long pos = first; pos < end; pos += 40)
                    {
                        var value = new byte[12]; Marshal.Copy(new IntPtr(pos), value, 0, 12);
                        double x = BitConverter.ToSingle(value, 0), y = BitConverter.ToSingle(value, 4), z = BitConverter.ToSingle(value, 8);
                        if (double.IsNaN(x) || double.IsInfinity(x) || double.IsNaN(y) || double.IsInfinity(y) || double.IsNaN(z) || double.IsInfinity(z) ||
                            !box.Contains(new AiBounds(x - radius, y - radius, z - radius, x + radius, y + radius, z + radius)))
                            throw new InvalidOperationException("散射植被及其模型边界超出 Box，请检查场景。");
                    }
                }
            });
        }

        private static void Visit(IntPtr renderer, Action<IntPtr, int, IntPtr> action)
        {
            for (int season = 0; season < 4; season++)
            {
                Vector(IntPtr.Add(renderer, 0x2180 + season * 0x20), 8, 1024 * 1024, out long first, out long end);
                for (long slot = first; slot < end; slot += 8)
                {
                    IntPtr kind = Marshal.ReadIntPtr(new IntPtr(slot));
                    if (!NativePaintSurface.Readable(kind, 0x34)) throw new InvalidOperationException("散射植被类型不可读取。");
                    IntPtr data = NativePaintSurface.Pointer(kind, 0);
                    if (data != IntPtr.Zero && !NativePaintSurface.Readable(data, 0xc0)) throw new InvalidOperationException("散射植被数据不可读取。");
                    action(kind, Marshal.ReadInt32(kind, 0x30), data);
                }
            }
        }
        private static void Vector(IntPtr vector, int stride, int limit, out long first, out long end)
        {
            if (!NativePaintSurface.Readable(vector, 24)) throw new InvalidOperationException("植被列表不可读取。");
            first = NativePaintSurface.Pointer(vector, 0).ToInt64(); end = NativePaintSurface.Pointer(vector, 8).ToInt64();
            long capacity = NativePaintSurface.Pointer(vector, 16).ToInt64();
            if (first == 0 && end == 0 && capacity == 0) return;
            if (first <= 0 || end < first || capacity < end || capacity - first > limit || (end - first) % stride != 0 ||
                (end > first && !NativePaintSurface.Readable(new IntPtr(first), checked((int)(end - first)))))
                throw new InvalidOperationException("植被列表格式不受支持或超出安全上限。");
        }
        private static void Write(MemoryStream output, byte[] value)
        {
            if (output.Length + value.Length > 16L * 1024 * 1024) throw new InvalidOperationException("已有植被过多，无法安全核对散射刷新。");
            output.Write(value, 0, value.Length);
        }
        private static bool Equal(byte[] a, byte[] b)
        { if (a.Length != b.Length) return false; for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false; return true; }
        private static T Fn<T>(IntPtr image, int rva) where T : class => (T)(object)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(image, rva), typeof(T));
    }
}
