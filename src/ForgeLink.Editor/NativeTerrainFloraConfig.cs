using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using TaleWorlds.Engine;

namespace ForgeLink.Editor
{
    // The editor's own seasonal layer-inspector insertion path. Callers must
    // finish initializing the new layer's renderer in the same editor frame.
    internal static class NativeTerrainFloraConfig
    {
        [DllImport("Qt5Core.dll", EntryPoint = "?thread@QObject@@QEBAPEAVQThread@@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr ObjectThread(IntPtr value);
        [DllImport("Qt5Core.dll", EntryPoint = "?currentThread@QThread@@SAPEAV1@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr CurrentThread();
        [DllImport("Qt5Widgets.dll", EntryPoint = "?isHidden@QWidget@@QEBA_NXZ", CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)] private static extern bool IsHidden(IntPtr value);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?isVisible@QWidget@@QEBA_NXZ", CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)] private static extern bool IsVisible(IntPtr value);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setValue@QDoubleSpinBox@@QEAAXN@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern void SetSpinValue(IntPtr widget, double value);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?value@QDoubleSpinBox@@QEBANXZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern double SpinValue(IntPtr widget);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?minimum@QDoubleSpinBox@@QEBANXZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern double SpinMinimum(IntPtr widget);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?maximum@QDoubleSpinBox@@QEBANXZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern double SpinMaximum(IntPtr widget);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Refresh(IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Add(IntPtr set, IntPtr inspector, int id, int season, IntPtr parameters);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int ChangeRow(IntPtr row, IntPtr variable);

        internal sealed class Prepared
        {
            internal UIntPtr Scene;
            internal byte[][] Records;
            internal int[] Ids;
        }

        private sealed class DensityControl
        {
            internal IntPtr Row, Variable, Spin, Record;
            internal float Before, After;
        }

        internal static Prepared Prepare(Scene scene, AiLayerFloraSpec[] specs)
        {
            if (specs == null || specs.Length < 1 || specs.Length > 8) throw new ArgumentException("图层植被配置无效。");
            var c = NativePaintSurface.Open(scene);
            IntPtr manager = NativePaintSurface.Pointer(c.Image, 0x18eec90);
            if (!NativePaintSurface.Readable(manager, 0xf0)) throw new InvalidOperationException("当前编辑器的植被目录不可读取。");
            long start = NativePaintSurface.Pointer(manager, 0xd8).ToInt64(), end = NativePaintSurface.Pointer(manager, 0xe0).ToInt64();
            long capacity = NativePaintSurface.Pointer(manager, 0xe8).ToInt64();
            if (start <= 0 || end < start || capacity < end || capacity - start > 32768 * 8L || (end - start) % 8 != 0 ||
                !NativePaintSurface.Readable(new IntPtr(start), checked((int)(end - start))))
                throw new InvalidOperationException("当前编辑器的植被目录格式不受支持。");
            var wanted = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var spec in specs) wanted.Add(spec.Name, -1);
            for (int index = 0; index < (end - start) / 8; index++)
            {
                IntPtr kind = Marshal.ReadIntPtr(new IntPtr(start + index * 8L));
                if (!NativePaintSurface.Readable(kind, 0x18)) continue;
                IntPtr text = NativePaintSurface.Pointer(kind, 0x10);
                if (text == IntPtr.Zero) continue;
                string name = ReadName(text);
                if (!wanted.ContainsKey(name)) continue;
                if (wanted[name] >= 0) throw new InvalidOperationException("编辑器中存在同名植被，无法唯一确认：" + name);
                wanted[name] = index;
            }
            var result = new Prepared { Scene = scene.Pointer, Ids = new int[specs.Length], Records = new byte[specs.Length][] };
            for (int i = 0; i < specs.Length; i++)
            {
                var spec = specs[i]; int id = wanted[spec.Name];
                if (id < 0) throw new InvalidOperationException("当前编辑器尚未加载植被：" + spec.Name);
                var bytes = new byte[0x48];
                void Put(int offset, float number) { Buffer.BlockCopy(BitConverter.GetBytes(number), 0, bytes, offset, 4); }
                Buffer.BlockCopy(BitConverter.GetBytes(id), 0, bytes, 0, 4);
                Put(4, spec.Density); Buffer.BlockCopy(BitConverter.GetBytes(spec.Seed), 0, bytes, 8, 4);
                Put(0xc, 0); Put(0x10, 0); Put(0x14, .5f);
                for (int axis = 0; axis < 3; axis++)
                { Put(0x18 + axis * 4, spec.MinSize); Put(0x28 + axis * 4, spec.MaxSize); Put(0x38 + axis * 4, 1); }
                Put(0x44, 1); result.Ids[i] = id; result.Records[i] = bytes;
            }
            return result;
        }

        internal static void AssertLayerMaterialsIndependent(Scene scene, int layer)
        {
            var c = NativePaintSurface.Open(scene);
            if (layer < 1 || layer >= c.Layers) throw new InvalidOperationException("目标植被图层不存在。");
            IntPtr list = NativePaintSurface.Pointer(IntPtr.Add(c.NativeScene, 0x999f0), 0);
            if (!NativePaintSurface.Readable(list, c.Layers * 8)) throw new InvalidOperationException("地表图层列表不可读取。");
            IntPtr target = Marshal.ReadIntPtr(IntPtr.Add(list, layer * 8)); var own = new HashSet<IntPtr>();
            for (int season = 0; season < 4; season++)
            {
                IntPtr material = NativePaintSurface.Pointer(target, 8 + season * 8);
                if (!NativePaintSurface.Readable(material, 0x3d0) || !own.Add(material))
                    throw new InvalidOperationException("该图层的季节材质不能单独设置。");
            }
            for (int index = 0; index < c.Layers; index++)
            {
                if (index == layer) continue;
                IntPtr other = Marshal.ReadIntPtr(IntPtr.Add(list, index * 8));
                for (int season = 0; season < 4; season++)
                {
                    IntPtr material = NativePaintSurface.Pointer(other, 8 + season * 8); var seen = new HashSet<IntPtr>();
                    while (material != IntPtr.Zero)
                    {
                        if (!seen.Add(material) || seen.Count > 16 || !NativePaintSurface.Readable(material, 0x3d0))
                            throw new InvalidOperationException("其他图层的材质继承状态不受支持。");
                        if (own.Contains(material)) throw new InvalidOperationException("该植被材质与其他图层共享，无法只修改当前区域。");
                        material = NativePaintSurface.Pointer(material, 0x3c8);
                    }
                }
            }
        }

        internal static void AssertExistingEmptyLayerReady(Scene scene, int layer) => AssertExistingLayerReady(scene, layer, true);

        internal static void AssertExistingLayerReady(Scene scene, int layer, bool requireEmpty)
        {
            var c = NativePaintSurface.Open(scene);
            AssertLayerMaterialsIndependent(scene, layer);
            IntPtr list = IntPtr.Add(c.Inspector, 0x428), first = NativePaintSurface.Pointer(list, 0), last = NativePaintSurface.Pointer(list, 8);
            if (first == IntPtr.Zero || last.ToInt64() - first.ToInt64() != c.Layers * 8L || !NativePaintSurface.Readable(first, c.Layers * 8))
                throw new InvalidOperationException("地表图层面板状态不受支持。");
            IntPtr set = Marshal.ReadIntPtr(IntPtr.Add(first, layer * 8));
            IntPtr layerFirst = NativePaintSurface.Pointer(IntPtr.Add(c.NativeScene, 0x999f0), 0);
            if (!NativePaintSurface.Readable(set, 0xe0) || NativePaintSurface.Pointer(set, 0) != IntPtr.Add(c.Image, 0x14170c0) ||
                NativePaintSurface.Integer(set, 0x90) != layer || !NativePaintSurface.Readable(layerFirst, c.Layers * 8) ||
                NativePaintSurface.Pointer(set, 0xd0) != Marshal.ReadIntPtr(IntPtr.Add(layerFirst, layer * 8)))
                throw new InvalidOperationException("不能确认目标图层面板的归属。");
            IntPtr widget = NativePaintSurface.Pointer(set, 0xd8), info = NativePaintSurface.Pointer(set, 0xd0);
            if (!NativePaintSurface.Readable(widget, 8) || ObjectThread(widget) != CurrentThread() || IsVisible(widget))
                throw new InvalidOperationException("该图层的设置面板正在使用，请关闭面板后重试。");
            byte initialized = Marshal.ReadByte(set, 0xa0);
            if (initialized > 1 || (initialized == 0 && !NativePaintSurface.Writable(IntPtr.Add(set, 0xa0), 1)))
                throw new InvalidOperationException("目标图层面板未准备完成。");
            var own = new IntPtr[4]; var counts = new int[4]; var parents = new int[4];
            for (int season = 0; season < 4; season++) own[season] = NativePaintSurface.Pointer(info, 8 + season * 8);
            for (int season = 0; season < 4; season++)
            {
                IntPtr material = own[season], inspector = NativePaintSurface.Pointer(set, 0xb0 + season * 8);
                if (!NativePaintSurface.Readable(material, 0x3d0)) throw new InvalidOperationException("目标图层材质不可读取。");
                long start = NativePaintSurface.Pointer(material, 0x360).ToInt64(), end = NativePaintSurface.Pointer(material, 0x368).ToInt64();
                if (end < start || (end - start) % 8 != 0 || end - start > 8 * 8L ||
                    (end > start && (start <= 0 || !NativePaintSurface.Readable(new IntPtr(start), checked((int)(end - start))))) ||
                    (requireEmpty && end != start))
                    throw new InvalidOperationException("目标图层植被列表不受支持或并非空图层。");
                counts[season] = checked((int)((end - start) / 8));
                IntPtr parent = NativePaintSurface.Pointer(material, 0x3c8);
                parents[season] = parent == IntPtr.Zero ? -1 : Array.IndexOf(own, parent);
                if (parent != IntPtr.Zero && parents[season] < 0) parents[season] = -2;
                if (initialized == 0 && inspector != IntPtr.Zero) throw new InvalidOperationException("目标图层面板初始化状态不受支持。");
                if (initialized == 1 && (!NativePaintSurface.Readable(inspector, 0x150) ||
                    NativePaintSurface.Pointer(inspector, 0) != IntPtr.Add(c.Image, 0x142ed50) ||
                    NativePaintSurface.Pointer(inspector, 0xf0) != material || NativePaintSurface.Pointer(inspector, 0x100) != set ||
                    NativePaintSurface.Integer(inspector, 0x110) != layer))
                    throw new InvalidOperationException("季节植被面板与目标图层不匹配。");
            }
            if (!requireEmpty) AiFloraDensityOwners.AddTargets(counts, parents);
        }

        internal static void ApplyNewLayer(Scene scene, int layer, Prepared prepared) => ApplyLayer(scene, layer, prepared, true, true);
        internal static void ApplyExistingEmptyLayer(Scene scene, int layer, Prepared prepared) => ApplyLayer(scene, layer, prepared, false, true);
        internal static int ApplyExistingLayer(Scene scene, int layer, Prepared prepared) => ApplyLayer(scene, layer, prepared, false, false);

        private static int ApplyLayer(Scene scene, int layer, Prepared prepared, bool requireNew, bool requireEmpty)
        {
            var c = NativePaintSurface.Open(scene);
            if (prepared == null || prepared.Scene != scene.Pointer || layer < 1 || layer >= c.Layers || (requireNew && layer != c.Layers - 1) ||
                !NativePaintSurface.Readable(c.Inspector, 0x440))
                throw new InvalidOperationException("新地表层或植被配置已变化。");
            IntPtr list = IntPtr.Add(c.Inspector, 0x428);
            long start = NativePaintSurface.Pointer(list, 0).ToInt64(), end = NativePaintSurface.Pointer(list, 8).ToInt64();
            long capacity = NativePaintSurface.Pointer(list, 16).ToInt64();
            if (start <= 0 || end - start != c.Layers * 8L || capacity < end || capacity - start > 32L * 8 ||
                !NativePaintSurface.Readable(new IntPtr(start), c.Layers * 8)) throw new InvalidOperationException("地表图层面板状态不受支持。");
            IntPtr set = Marshal.ReadIntPtr(new IntPtr(start + layer * 8L));
            IntPtr layerStart = NativePaintSurface.Pointer(IntPtr.Add(c.NativeScene, 0x999f0), 0);
            if (!NativePaintSurface.Readable(set, 0xe0) || NativePaintSurface.Pointer(set, 0) != IntPtr.Add(c.Image, 0x14170c0) ||
                NativePaintSurface.Integer(set, 0x90) != layer || !NativePaintSurface.Readable(layerStart, c.Layers * 8) ||
                NativePaintSurface.Pointer(set, 0xd0) != Marshal.ReadIntPtr(IntPtr.Add(layerStart, layer * 8)))
                throw new InvalidOperationException("不能确认新地表层面板的归属。");
            IntPtr widget = NativePaintSurface.Pointer(set, 0xd8), info = NativePaintSurface.Pointer(set, 0xd0);
            if (!NativePaintSurface.Readable(widget, 8) || ObjectThread(widget) != CurrentThread() || IsVisible(widget))
                throw new InvalidOperationException("新图层设置面板状态不受支持，请稍后重试。");
            bool wasHidden = IsHidden(widget);
            byte initialized = Marshal.ReadByte(set, 0xa0);
            if (initialized == 0)
            {
                if (!NativePaintSurface.Writable(IntPtr.Add(set, 0xa0), 1)) throw new InvalidOperationException("图层设置面板不可初始化。");
                for (int season = 0; season < 4; season++)
                    if (NativePaintSurface.Pointer(set, 0xb0 + season * 8) != IntPtr.Zero)
                        throw new InvalidOperationException("图层季节设置状态不受支持。");
                Fn<Refresh>(c.Image, 0x92c400)(set); Marshal.WriteByte(set, 0xa0, 1);
            }
            else if (initialized != 1 || requireNew) throw new InvalidOperationException("图层设置面板状态不受支持。");
            if (IsHidden(widget) != wasHidden) throw new InvalidOperationException("初始化植被面板时可见状态发生变化。");
            var materials = new HashSet<IntPtr>(); var baseCounts = new int[4]; var seasonMaterials = new IntPtr[4];
            for (int season = 0; season < 4; season++) seasonMaterials[season] = NativePaintSurface.Pointer(info, 8 + season * 8);
            for (int season = 0; season < 4; season++)
            {
                IntPtr inspector = NativePaintSurface.Pointer(set, 0xb0 + season * 8);
                IntPtr material = seasonMaterials[season];
                if (!materials.Add(material) || !NativePaintSurface.Readable(inspector, 0x150) ||
                    NativePaintSurface.Pointer(inspector, 0) != IntPtr.Add(c.Image, 0x142ed50) ||
                    NativePaintSurface.Pointer(inspector, 0xf0) != material || NativePaintSurface.Pointer(inspector, 0x100) != set ||
                    NativePaintSurface.Integer(inspector, 0x110) != layer || !NativePaintSurface.Readable(material, 0x378))
                    throw new InvalidOperationException("季节植被面板与目标图层不匹配。");
                if (Marshal.ReadByte(inspector, 0x118) == 0) Fn<Refresh>(c.Image, 0xae6290)(inspector);
                if (Marshal.ReadByte(inspector, 0x118) != 1 || NativePaintSurface.Pointer(inspector, 0x140) != set ||
                    NativePaintSurface.Pointer(inspector, 0x148) != material || IsHidden(widget) != wasHidden)
                    throw new InvalidOperationException("图层的季节植被设置尚未准备完成。");
                long first = NativePaintSurface.Pointer(material, 0x360).ToInt64(), last = NativePaintSurface.Pointer(material, 0x368).ToInt64();
                if (last < first || (last - first) % 8 != 0 || last - first > 8 * 8L ||
                    (last > first && (first <= 0 || !NativePaintSurface.Readable(new IntPtr(first), checked((int)(last - first))))) ||
                    (requireEmpty && last != first)) throw new InvalidOperationException("目标图层植被列表不受支持或并非空图层。");
                int count = checked((int)((last - first) / 8));
                if (count + prepared.Ids.Length > 8) throw new InvalidOperationException("该图层植物种类过多，暂不能继续添加。");
                for (int index = 0; index < count; index++)
                {
                    IntPtr record = Marshal.ReadIntPtr(new IntPtr(first + index * 8L));
                    if (!NativePaintSurface.Readable(record, 0x48) || prepared.Ids.Contains(Marshal.ReadInt32(record)))
                        throw new InvalidOperationException("该图层已包含所选植物，或植物设置不可读取。");
                }
                baseCounts[season] = count;
            }
            var parents = new int[4];
            for (int season = 0; season < 4; season++)
            {
                if (!NativePaintSurface.Readable(seasonMaterials[season], 0x3d0)) throw new InvalidOperationException("季节材质不可读取。");
                IntPtr parent = NativePaintSurface.Pointer(seasonMaterials[season], 0x3c8);
                parents[season] = parent == IntPtr.Zero ? -1 : Array.IndexOf(seasonMaterials, parent);
                if (parent != IntPtr.Zero && parents[season] < 0) parents[season] = -2;
            }
            bool[] targets = requireEmpty ? new[] { true, true, true, true } : AiFloraDensityOwners.AddTargets(baseCounts, parents);
            var inheritedCopies = new List<byte[]>[4];
            for (int season = 0; season < 4; season++)
            {
                inheritedCopies[season] = new List<byte[]>();
                if (targets[season]) continue;
                int owner = parents[season];
                while (owner >= 0 && owner < 4 && baseCounts[owner] == 0) owner = parents[owner];
                if (owner < 0 || owner >= 4 || baseCounts[owner] + prepared.Ids.Length > 8)
                    throw new InvalidOperationException("继承的季节植物过多或无法安全复制。");
                long first = NativePaintSurface.Pointer(seasonMaterials[owner], 0x360).ToInt64();
                var ids = new HashSet<int>();
                for (int index = 0; index < baseCounts[owner]; index++)
                {
                    IntPtr record = Marshal.ReadIntPtr(new IntPtr(first + index * 8L));
                    if (!NativePaintSurface.Readable(record, 0x48) || !ids.Add(Marshal.ReadInt32(record)))
                        throw new InvalidOperationException("继承植物配置不可读取或包含重复种类。");
                    var bytes = new byte[0x48]; Marshal.Copy(record, bytes, 0, bytes.Length); inheritedCopies[season].Add(bytes);
                }
            }
            var add = Fn<Add>(c.Image, 0x92c8f0); var rebuild = Fn<Refresh>(c.Image, 0x92cae0);
            void AddRecord(int season, byte[] bytes, int expectedCount)
            {
                IntPtr source = Marshal.AllocHGlobal(bytes.Length);
                try
                {
                    Marshal.Copy(bytes, 0, source, bytes.Length);
                    IntPtr inspector = NativePaintSurface.Pointer(set, 0xb0 + season * 8);
                    IntPtr rows = NativePaintSurface.Pointer(inspector, 0x138), material = NativePaintSurface.Pointer(inspector, 0x148);
                    long firstRow = NativePaintSurface.Pointer(rows, 0x10).ToInt64(), lastRow = NativePaintSurface.Pointer(rows, 0x18).ToInt64();
                    long first = NativePaintSurface.Pointer(material, 0x360).ToInt64(), last = NativePaintSurface.Pointer(material, 0x368).ToInt64();
                    if (firstRow <= 0 || lastRow - firstRow != (expectedCount + 1) * 0x78L ||
                        !NativePaintSurface.Readable(new IntPtr(firstRow), checked((int)(lastRow - firstRow))) ||
                        Marshal.ReadIntPtr(new IntPtr(lastRow - 0x20)) != IntPtr.Zero || last - first != expectedCount * 8L)
                        throw new InvalidOperationException("图层植被列表已改变，无法安全添加。");
                    add(set, inspector, BitConverter.ToInt32(bytes, 0), season, source);
                    long afterFirst = NativePaintSurface.Pointer(material, 0x360).ToInt64(), afterLast = NativePaintSurface.Pointer(material, 0x368).ToInt64();
                    if (afterFirst <= 0 || afterLast - afterFirst != (expectedCount + 1) * 8L ||
                        !NativePaintSurface.Readable(new IntPtr(afterFirst), checked((expectedCount + 1) * 8)))
                        throw new InvalidOperationException("编辑器未确认新增的植被配置。");
                    IntPtr record = Marshal.ReadIntPtr(new IntPtr(afterFirst + expectedCount * 8L));
                    if (!NativePaintSurface.Readable(record, bytes.Length) || Marshal.ReadIntPtr(new IntPtr(lastRow - 0x20)) != record)
                        throw new InvalidOperationException("植被配置与编辑器行未能绑定。");
                    var actual = new byte[bytes.Length]; Marshal.Copy(record, actual, 0, actual.Length);
                    if (!actual.SequenceEqual(bytes) || IsHidden(widget) != wasHidden)
                        throw new InvalidOperationException("植被配置未按请求写入。");
                }
                finally { Marshal.FreeHGlobal(source); }
            }
            int copied = 0;
            for (int season = 0; season < 4; season++) foreach (byte[] bytes in inheritedCopies[season])
            {
                AddRecord(season, bytes, baseCounts[season]++); copied++;
                rebuild(set);
                if (IsHidden(widget) != wasHidden) throw new InvalidOperationException("刷新植被面板时可见状态发生变化。");
            }
            for (int kind = 0; kind < prepared.Records.Length; kind++)
            {
                for (int season = 0; season < 4; season++) AddRecord(season, prepared.Records[kind], baseCounts[season] + kind);
                rebuild(set);
                if (IsHidden(widget) != wasHidden) throw new InvalidOperationException("刷新植被面板时可见状态发生变化。");
            }
            return copied + 4 * prepared.Records.Length;
        }

        // Uses the editor's own per-row value update, without the aggregate
        // handler that also regenerates unrelated layers. The caller must
        // preflight the complete layer footprint and regenerate the target.
        internal static int ApplyDensities(Scene scene, int layer, Prepared prepared)
        {
            var c = NativePaintSurface.Open(scene);
            if (prepared == null || prepared.Scene != scene.Pointer || layer < 1 || layer >= c.Layers ||
                !NativePaintSurface.Readable(c.Inspector, 0x440) || !NativePaintSurface.Writable(IntPtr.Add(c.NativeScene, 0x2c0c), 4))
                throw new InvalidOperationException("植被图层或配置已变化。");
            int dirty = NativePaintSurface.Integer(c.NativeScene, 0x2c0c);
            if (dirty == int.MaxValue) throw new InvalidOperationException("地图变更计数已达到上限。");
            IntPtr list = IntPtr.Add(c.Inspector, 0x428), start = NativePaintSurface.Pointer(list, 0), end = NativePaintSurface.Pointer(list, 8);
            if (start == IntPtr.Zero || end.ToInt64() - start.ToInt64() != c.Layers * 8L || !NativePaintSurface.Readable(start, c.Layers * 8))
                throw new InvalidOperationException("地表图层面板状态不受支持。");
            IntPtr set = Marshal.ReadIntPtr(IntPtr.Add(start, layer * 8));
            IntPtr layerStart = NativePaintSurface.Pointer(IntPtr.Add(c.NativeScene, 0x999f0), 0);
            if (!NativePaintSurface.Readable(set, 0xe0) || NativePaintSurface.Pointer(set, 0) != IntPtr.Add(c.Image, 0x14170c0) ||
                NativePaintSurface.Integer(set, 0x90) != layer || !NativePaintSurface.Readable(layerStart, c.Layers * 8) ||
                NativePaintSurface.Pointer(set, 0xd0) != Marshal.ReadIntPtr(IntPtr.Add(layerStart, layer * 8)))
                throw new InvalidOperationException("不能确认植被面板与目标图层的归属。");
            IntPtr widget = NativePaintSurface.Pointer(set, 0xd8), info = NativePaintSurface.Pointer(set, 0xd0);
            if (!NativePaintSurface.Readable(widget, 8) || ObjectThread(widget) != CurrentThread() || IsVisible(widget))
                throw new InvalidOperationException("该图层的设置面板正在使用，请关闭面板后重试。");
            bool wasHidden = IsHidden(widget);
            byte initialized = Marshal.ReadByte(set, 0xa0);
            if (initialized == 0)
            {
                for (int season = 0; season < 4; season++)
                    if (NativePaintSurface.Pointer(set, 0xb0 + season * 8) != IntPtr.Zero) throw new InvalidOperationException("植被面板初始化状态不受支持。");
                if (!NativePaintSurface.Writable(IntPtr.Add(set, 0xa0), 1)) throw new InvalidOperationException("植被面板不可初始化。");
                Fn<Refresh>(c.Image, 0x92c400)(set); Marshal.WriteByte(set, 0xa0, 1);
            }
            else if (initialized != 1) throw new InvalidOperationException("植被面板初始化状态不受支持。");

            var materials = new HashSet<IntPtr>(); var controls = new List<DensityControl>();
            var seasonMaterials = new IntPtr[4]; var counts = new int[4]; var parents = new int[4];
            var direct = new DensityControl[4, prepared.Ids.Length]; var present = new bool[4, prepared.Ids.Length];
            for (int season = 0; season < 4; season++) seasonMaterials[season] = NativePaintSurface.Pointer(info, 8 + season * 8);
            for (int season = 0; season < 4; season++)
            {
                IntPtr inspector = NativePaintSurface.Pointer(set, 0xb0 + season * 8);
                IntPtr material = seasonMaterials[season];
                if (!materials.Add(material) || !NativePaintSurface.Readable(inspector, 0x150) ||
                    NativePaintSurface.Pointer(inspector, 0) != IntPtr.Add(c.Image, 0x142ed50) ||
                    NativePaintSurface.Pointer(inspector, 0xf0) != material || NativePaintSurface.Pointer(inspector, 0x100) != set ||
                    NativePaintSurface.Integer(inspector, 0x110) != layer || !NativePaintSurface.Readable(material, 0x3d0))
                    throw new InvalidOperationException("季节植被设置与目标图层不匹配。");
                if (Marshal.ReadByte(inspector, 0x118) == 0) Fn<Refresh>(c.Image, 0xae6290)(inspector);
                if (Marshal.ReadByte(inspector, 0x118) != 1 || NativePaintSurface.Pointer(inspector, 0x140) != set ||
                    NativePaintSurface.Pointer(inspector, 0x148) != material || IsHidden(widget) != wasHidden || IsVisible(widget))
                    throw new InvalidOperationException("季节植被面板尚未准备完成。");
                long records = NativePaintSurface.Pointer(material, 0x360).ToInt64(), recordsEnd = NativePaintSurface.Pointer(material, 0x368).ToInt64();
                long count = (recordsEnd - records) / 8;
                if (records < 0 || recordsEnd < records || (recordsEnd - records) % 8 != 0 || count < 0 || count > 32 ||
                    (count > 0 && (records == 0 || !NativePaintSurface.Readable(new IntPtr(records), checked((int)(recordsEnd - records))))))
                    throw new InvalidOperationException("植被列表格式不受支持。");
                counts[season] = (int)count;
                parents[season] = Array.IndexOf(seasonMaterials, NativePaintSurface.Pointer(material, 0x3c8));
                // Inherited seasons have no local controls to write. Resolve
                // their owning material only after all four are inspected.
                if (count == 0) continue;
                IntPtr rows = NativePaintSurface.Pointer(inspector, 0x138);
                long first = NativePaintSurface.Pointer(rows, 0x10).ToInt64(), last = NativePaintSurface.Pointer(rows, 0x18).ToInt64();
                if (first <= 0 || last - first != (count + 1) * 0x78L || !NativePaintSurface.Readable(new IntPtr(first), checked((int)(last - first))))
                    throw new InvalidOperationException("植被列表格式不受支持。");
                for (int wanted = 0; wanted < prepared.Ids.Length; wanted++)
                {
                    DensityControl found = null;
                    for (int index = 0; index < count; index++)
                    {
                        IntPtr record = Marshal.ReadIntPtr(new IntPtr(records + index * 8L));
                        if (!NativePaintSurface.Readable(record, 0x48)) throw new InvalidOperationException("植被设置不可读取。");
                        if (Marshal.ReadInt32(record) != prepared.Ids[wanted]) continue;
                        if (found != null) throw new InvalidOperationException("同一季节中有重复的植物种类。");
                        IntPtr row = new IntPtr(first + index * 0x78L), variable = NativePaintSurface.Pointer(row, 8);
                        if (NativePaintSurface.Pointer(row, 0x58) != record || !NativePaintSurface.Readable(variable, 0x58) ||
                            NativePaintSurface.Pointer(variable, 0) != IntPtr.Add(c.Image, 0x14793a0))
                            throw new InvalidOperationException("植被密度控件与图层记录不匹配。");
                        IntPtr spin = NativePaintSurface.Pointer(variable, 0x50);
                        float before = BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(record, 4)), 0);
                        float after = BitConverter.ToSingle(prepared.Records[wanted], 4);
                        if (!NativePaintSurface.Readable(spin, 8) || ObjectThread(spin) != CurrentThread() || float.IsNaN(before) ||
                            float.IsInfinity(before) || Math.Abs(SpinValue(spin) - before) > .0001 || after < SpinMinimum(spin) || after > SpinMaximum(spin))
                            throw new InvalidOperationException("植被密度控件状态或取值范围不受支持。");
                        found = new DensityControl { Row = row, Variable = variable, Spin = spin, Record = record, Before = before, After = after };
                    }
                    direct[season, wanted] = found;
                    present[season, wanted] = found != null;
                }
            }
            var owners = AiFloraDensityOwners.Resolve(counts, parents, present);
            var uniqueRecords = new HashSet<IntPtr>();
            for (int season = 0; season < 4; season++) for (int wanted = 0; wanted < prepared.Ids.Length; wanted++)
            {
                var control = direct[owners[season, wanted], wanted];
                if (control == null) throw new InvalidOperationException("无法确认继承植物的密度控件。");
                if (uniqueRecords.Add(control.Record)) controls.Add(control);
            }
            // A target material must not be shared directly or inherited by a
            // different layer, or changing it would affect another AI region.
            for (int other = 0; other < c.Layers; other++)
            {
                if (other == layer) continue;
                IntPtr otherInfo = Marshal.ReadIntPtr(IntPtr.Add(layerStart, other * 8));
                for (int season = 0; season < 4; season++)
                {
                    IntPtr value = NativePaintSurface.Pointer(otherInfo, 8 + season * 8); var seen = new HashSet<IntPtr>();
                    while (value != IntPtr.Zero)
                    {
                        if (!seen.Add(value) || seen.Count > 16 || !NativePaintSurface.Readable(value, 0x3d0))
                            throw new InvalidOperationException("其他图层的材质继承状态不受支持。");
                        if (materials.Contains(value)) throw new InvalidOperationException("该植被材质与其他图层共享，无法只修改当前区域。");
                        value = NativePaintSurface.Pointer(value, 0x3c8);
                    }
                }
            }
            var update = Fn<ChangeRow>(c.Image, 0xaeddd0); var touched = new List<DensityControl>();
            try
            {
                foreach (var control in controls)
                {
                    if (Math.Abs(control.Before - control.After) < .0001) continue;
                    touched.Add(control); SetSpinValue(control.Spin, control.After);
                    if (Math.Abs(SpinValue(control.Spin) - control.After) > .0001 || update(control.Row, control.Variable) != 0 ||
                        Math.Abs(BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(control.Record, 4)), 0) - control.After) > .0001)
                        throw new InvalidOperationException("编辑器未确认植被密度修改。");
                }
                if (touched.Count != 0) Marshal.WriteInt32(c.NativeScene, 0x2c0c, dirty + 1);
                return touched.Count;
            }
            catch (Exception original)
            {
                try
                {
                    for (int i = touched.Count - 1; i >= 0; i--)
                    {
                        var control = touched[i]; SetSpinValue(control.Spin, control.Before);
                        if (update(control.Row, control.Variable) != 0 || Math.Abs(SpinValue(control.Spin) - control.Before) > .0001 ||
                            Math.Abs(BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(control.Record, 4)), 0) - control.Before) > .0001)
                            throw new InvalidOperationException("原密度无法确认。");
                    }
                }
                catch (Exception rollback) { throw new InvalidOperationException("植被密度回退无法确认：" + rollback.Message, original); }
                throw;
            }
        }

        private static string ReadName(IntPtr address)
        {
            var bytes = new List<byte>();
            for (int offset = 0; offset < 128; offset += 16)
            {
                IntPtr item = IntPtr.Add(address, offset);
                if (NativePaintSurface.Readable(item, 16))
                {
                    var block = new byte[16]; Marshal.Copy(item, block, 0, block.Length);
                    foreach (byte value in block) { if (value == 0) return Encoding.ASCII.GetString(bytes.ToArray()); bytes.Add(value); }
                }
                else
                {
                    for (int i = 0; i < 16; i++)
                    {
                        IntPtr next = IntPtr.Add(item, i);
                        if (!NativePaintSurface.Readable(next, 1)) throw new InvalidOperationException("植被目录名称不可读取。");
                        byte value = Marshal.ReadByte(next); if (value == 0) return Encoding.ASCII.GetString(bytes.ToArray()); bytes.Add(value);
                    }
                }
            }
            throw new InvalidOperationException("植被目录名称过长。");
        }
        private static T Fn<T>(IntPtr image, int rva) where T : class => (T)(object)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(image, rva), typeof(T));
    }
}
