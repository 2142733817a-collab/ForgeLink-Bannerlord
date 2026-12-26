using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using Newtonsoft.Json.Linq;
using TaleWorlds.Engine;

namespace ForgeLink.Editor
{
    // Screenshot defaults apply only while creating a new layer. All native
    // access is restricted to the editor profile checked by Open(scene).
    internal static class NativeTerrainBlend
    {
        private const int HeightBlend = 0x10, DiffuseAlpha = 0x20, Triplanar = 0x200;
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void BindMaterial(IntPtr layer, IntPtr material, int index);
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ReadProcessMemory(IntPtr process, IntPtr source, [Out] byte[] destination, UIntPtr size, out UIntPtr bytesRead);

        private sealed class MaterialState
        {
            public IntPtr Pointer;
            public int Flags, Height, Smooth, EffectiveFlags;
            public byte FlagsSet, HeightSet, SmoothSet, FloraLayer;
        }

        // Read only the fields already validated for the native blend adapter.
        // The seasonal indices are retained without guessing their names.
        internal static JArray ObserveLayerSettings(Scene scene)
        {
            var c = NativePaintSurface.Open(scene);
            string[] names = NativePaintSurface.ReadLayerNames(scene);
            // Profile validation and the first JIT/loader work are separate
            // from the bounded native-material snapshot itself.
            var timer = Stopwatch.StartNew();
            JArray Read()
            {
                IntPtr vector = IntPtr.Add(c.NativeScene, 0x999f0);
                byte[] header = ObserveBytes(vector, 3 * IntPtr.Size);
                IntPtr start = ObservePointer(header, 0), end = ObservePointer(header, 8), capacity = ObservePointer(header, 16);
                if (start == IntPtr.Zero || end.ToInt64() - start.ToInt64() != (long)c.Layers * IntPtr.Size ||
                    capacity.ToInt64() < end.ToInt64() || capacity.ToInt64() - start.ToInt64() > 32L * IntPtr.Size)
                    throw new InvalidOperationException("地表图层设置列表格式不受支持。");
                byte[] layerPointers = ObserveBytes(start, checked(c.Layers * IntPtr.Size));
                var materials = new Dictionary<IntPtr, byte[]>();
                byte[] Material(IntPtr address)
                {
                    if (!materials.TryGetValue(address, out byte[] value))
                    { value = ObserveBytes(address, 0x3d0); materials.Add(address, value); }
                    return value;
                }
                int Effective(IntPtr material, int offset, int present)
                {
                    var seen = new HashSet<IntPtr>();
                    for (int n = 0; n < 16; n++)
                    {
                        if (material == IntPtr.Zero || !seen.Add(material)) throw new InvalidOperationException("地表材质继承关系不受支持。");
                        byte[] value = Material(material);
                        if (value[present] != 0 || ObservePointer(value, 0x3c8) == IntPtr.Zero) return BitConverter.ToInt32(value, offset);
                        material = ObservePointer(value, 0x3c8);
                    }
                    throw new InvalidOperationException("地表材质继承关系过深。");
                }
                var result = new JArray();
                for (int layer = 0; layer < c.Layers; layer++)
                {
                    if (timer.ElapsedMilliseconds > 30) throw new InvalidOperationException("地表设置采样超过时间上限（" + timer.ElapsedMilliseconds + "ms）。");
                    IntPtr info = ObservePointer(layerPointers, layer * IntPtr.Size);
                    byte[] layerData = ObserveBytes(info, 5 * IntPtr.Size);
                    var seasons = new JArray();
                    for (int season = 0; season < 4; season++)
                    {
                        if (timer.ElapsedMilliseconds > 30) throw new InvalidOperationException("地表设置采样超过时间上限（" + timer.ElapsedMilliseconds + "ms）。");
                        IntPtr material = ObservePointer(layerData, 8 + season * IntPtr.Size);
                        int flags = Effective(material, 0x288, 0x290);
                        float height = BitConverter.ToSingle(BitConverter.GetBytes(Effective(material, 0x2b8, 0x2c0)), 0);
                        float smooth = BitConverter.ToSingle(BitConverter.GetBytes(Effective(material, 0x2c4, 0x2cc)), 0);
                        byte flora = Material(material)[0x381];
                        if (float.IsNaN(height) || float.IsInfinity(height) || Math.Abs(height) > 1000000 ||
                            float.IsNaN(smooth) || float.IsInfinity(smooth) || Math.Abs(smooth) > 1000000 || flora > 1)
                            throw new InvalidOperationException("地表混合或植被层采样无效。");
                        seasons.Add(new JObject { ["seasonIndex"] = season,
                            ["smoothBlendAmount"] = smooth, ["heightBlendScale"] = height,
                            ["heightBlend"] = (flags & HeightBlend) != 0, ["diffuseAlphaTransparency"] = (flags & DiffuseAlpha) != 0,
                            ["triplanar"] = (flags & Triplanar) != 0, ["floraLayerFlag"] = flora != 0 });
                    }
                    result.Add(new JObject { ["name"] = names[layer], ["seasons"] = seasons });
                }
                if (!header.SequenceEqual(ObserveBytes(vector, header.Length)) || !layerPointers.SequenceEqual(ObserveBytes(start, layerPointers.Length)))
                    throw new InvalidOperationException("地表图层列表在采样时发生变化。");
                return result;
            }
            var first = Read(); var second = Read();
            if (!JToken.DeepEquals(first, second) || !names.SequenceEqual(NativePaintSurface.ReadLayerNames(scene), StringComparer.Ordinal))
                throw new InvalidOperationException("地表设置在采样时发生变化。");
            return second;
        }

        // A layer or material can be replaced while it is observed. Ask the OS
        // to copy it instead of dereferencing a possibly stale native pointer.
        private static byte[] ObserveBytes(IntPtr address, int length)
        {
            if (length < 0 || length > 1024 * 1024 || (length != 0 && address.ToInt64() <= 0))
                throw new InvalidOperationException("地表设置采样地址无效。");
            var result = new byte[length];
            if (length != 0 && (!ReadProcessMemory(GetCurrentProcess(), address, result, (UIntPtr)(uint)length, out var read) || read.ToUInt64() != (ulong)length))
                throw new InvalidOperationException("地表设置暂时不可读取。");
            return result;
        }
        private static IntPtr ObservePointer(byte[] value, int offset) => new IntPtr(BitConverter.ToInt64(value, offset));

        public static void ApplyNewLayerDefaults(Scene scene, int index, IntPtr templateMaterial)
        {
            ApplyNewLayerDefaultsCore(scene, index, templateMaterial, false);
        }

        public static void ApplyNewScatterDefaults(Scene scene, int index, IntPtr templateMaterial)
        {
            ApplyNewLayerDefaultsCore(scene, index, templateMaterial, true);
        }

        // Enable only the flora switch of an existing, independent layer;
        // leave all of the user's blend and texture settings untouched.
        internal static void EnableExistingFloraLayer(Scene scene, int index)
        {
            var c = NativePaintSurface.Open(scene);
            NativeTerrainFloraConfig.AssertLayerMaterialsIndependent(scene, index);
            if (!NativePaintSurface.Writable(IntPtr.Add(c.NativeScene, 0x2c0c), 4)) throw new InvalidOperationException("地图状态不可修改。");
            int dirty = NativePaintSurface.Integer(c.NativeScene, 0x2c0c);
            if (dirty == int.MaxValue) throw new InvalidOperationException("地图变更计数已达到上限。");
            IntPtr first = NativePaintSurface.Pointer(IntPtr.Add(c.NativeScene, 0x999f0), 0);
            if (!NativePaintSurface.Readable(first, c.Layers * 8)) throw new InvalidOperationException("地表图层列表不可读取。");
            IntPtr info = Marshal.ReadIntPtr(IntPtr.Add(first, index * 8));
            var values = new IntPtr[4]; var old = new byte[4];
            for (int season = 0; season < 4; season++)
            {
                values[season] = NativePaintSurface.Pointer(info, 8 + season * 8);
                if (!NativePaintSurface.Writable(IntPtr.Add(values[season], 0x381), 1)) throw new InvalidOperationException("植被图层开关不可修改。");
                old[season] = Marshal.ReadByte(values[season], 0x381);
            }
            int current = NativePaintSurface.Integer(c.NativeScene, 0x3504);
            if (current < 0 || current > 3) throw new InvalidOperationException("当前季节不受支持。");
            IntPtr layer = NativePaintSurface.Pointer(c.Terrain, 0x80 + index * 8);
            IntPtr address = NativePaintSurface.Pointer(NativePaintSurface.Pointer(layer, 0), 8);
            if (address != IntPtr.Add(c.Image, 0x921110)) throw new InvalidOperationException("当前地表材质绑定不受支持。");
            var bind = (BindMaterial)Marshal.GetDelegateForFunctionPointer(address, typeof(BindMaterial));
            try
            {
                for (int season = 0; season < 4; season++) Marshal.WriteByte(values[season], 0x381, 1);
                bind(layer, values[current], index);
                for (int season = 0; season < 4; season++)
                    if (Marshal.ReadByte(values[season], 0x381) != 1) throw new InvalidOperationException("植被图层开关未能确认。");
                Marshal.WriteInt32(c.NativeScene, 0x2c0c, dirty + 1);
            }
            catch (Exception original)
            {
                try { for (int season = 0; season < 4; season++) Marshal.WriteByte(values[season], 0x381, old[season]); bind(layer, values[current], index); }
                catch (Exception rollback) { throw new InvalidOperationException("植被图层开关回退无法确认：" + rollback.Message, original); }
                throw;
            }
        }

        private static void ApplyNewLayerDefaultsCore(Scene scene, int index, IntPtr templateMaterial, bool floraLayer)
        {
            var c = NativePaintSurface.Open(scene);
            if (index != c.Layers - 1 || templateMaterial == IntPtr.Zero ||
                !NativePaintSurface.Writable(IntPtr.Add(c.NativeScene, 0x2c0c), sizeof(int)))
                throw new InvalidOperationException("只能为刚新建的地表层设置混合参数。");
            int dirty = NativePaintSurface.Integer(c.NativeScene, 0x2c0c);
            if (dirty == int.MaxValue) throw new InvalidOperationException("地图变更计数已达到上限。");
            IntPtr vector = IntPtr.Add(c.NativeScene, 0x999f0), start = NativePaintSurface.Pointer(vector, 0), end = NativePaintSurface.Pointer(vector, 8);
            if (start == IntPtr.Zero || end.ToInt64() - start.ToInt64() != (long)c.Layers * IntPtr.Size ||
                !NativePaintSurface.Readable(start, checked(c.Layers * IntPtr.Size)))
                throw new InvalidOperationException("地表图层列表状态不受支持。");
            IntPtr info = NativePaintSurface.Pointer(start, index * IntPtr.Size);
            var targets = new HashSet<IntPtr>(); var states = new List<MaterialState>();
            for (int season = 0; season < 4; season++)
            {
                IntPtr value = NativePaintSurface.Pointer(info, 8 + season * IntPtr.Size);
                if (value == templateMaterial || !NativePaintSurface.Readable(value, 0x3d0) ||
                    !NativePaintSurface.Writable(IntPtr.Add(value, 0x288), 9) || !NativePaintSurface.Writable(IntPtr.Add(value, 0x2b8), 0x15) ||
                    (floraLayer && !NativePaintSurface.Writable(IntPtr.Add(value, 0x381), 1)))
                    throw new InvalidOperationException("新图层的材质不能安全地单独设置。");
                if (!targets.Add(value)) continue;
                states.Add(new MaterialState { Pointer = value, Flags = NativePaintSurface.Integer(value, 0x288), FlagsSet = Marshal.ReadByte(value, 0x290),
                    Height = NativePaintSurface.Integer(value, 0x2b8), HeightSet = Marshal.ReadByte(value, 0x2c0),
                    Smooth = NativePaintSurface.Integer(value, 0x2c4), SmoothSet = Marshal.ReadByte(value, 0x2cc),
                    EffectiveFlags = EffectiveInteger(value, 0x288, 0x290), FloraLayer = Marshal.ReadByte(value, 0x381) });
            }
            // A layer may inherit a material from another layer. Never modify a
            // material reachable through any existing layer's inheritance chain.
            for (int layer = 0; layer < index; layer++)
            {
                IntPtr old = NativePaintSurface.Pointer(start, layer * IntPtr.Size);
                for (int season = 0; season < 4; season++)
                {
                    IntPtr value = NativePaintSurface.Pointer(old, 8 + season * IntPtr.Size); var seen = new HashSet<IntPtr>();
                    while (value != IntPtr.Zero)
                    {
                        if (!seen.Add(value) || seen.Count > 16 || !NativePaintSurface.Readable(value, 0x3d0))
                            throw new InvalidOperationException("已有地表层的材质继承关系不受支持。");
                        if (targets.Contains(value)) throw new InvalidOperationException("新图层与已有图层共用材质，不能自动设置混合参数。");
                        value = NativePaintSurface.Pointer(value, 0x3c8);
                    }
                }
            }
            int currentSeason = NativePaintSurface.Integer(c.NativeScene, 0x3504);
            if (currentSeason < 0 || currentSeason > 3) throw new InvalidOperationException("当前场景季节不受支持。");
            IntPtr layerObject = NativePaintSurface.Pointer(c.Terrain, 0x80 + index * IntPtr.Size);
            IntPtr bindAddress = NativePaintSurface.Pointer(NativePaintSurface.Pointer(layerObject, 0), 8);
            if (bindAddress != IntPtr.Add(c.Image, 0x921110)) throw new InvalidOperationException("当前编辑器的地表材质绑定不受支持。");
            var bind = (BindMaterial)Marshal.GetDelegateForFunctionPointer(bindAddress, typeof(BindMaterial));
            IntPtr currentMaterial = NativePaintSurface.Pointer(info, 8 + currentSeason * IntPtr.Size);
            try
            {
                foreach (var state in states)
                {
                    Marshal.WriteInt32(state.Pointer, 0x288, state.EffectiveFlags & ~(HeightBlend | DiffuseAlpha | Triplanar));
                    Marshal.WriteByte(state.Pointer, 0x290, 1);
                    Marshal.WriteInt32(state.Pointer, 0x2b8, BitConverter.ToInt32(BitConverter.GetBytes(0.6f), 0));
                    Marshal.WriteByte(state.Pointer, 0x2c0, 1);
                    Marshal.WriteInt32(state.Pointer, 0x2c4, BitConverter.ToInt32(BitConverter.GetBytes(0.5f), 0));
                    Marshal.WriteByte(state.Pointer, 0x2cc, 1);
                    if (floraLayer) Marshal.WriteByte(state.Pointer, 0x381, 1);
                }
                bind(layerObject, currentMaterial, index);
                foreach (var state in states)
                    if ((EffectiveInteger(state.Pointer, 0x288, 0x290) & (HeightBlend | DiffuseAlpha | Triplanar)) != 0 ||
                        EffectiveInteger(state.Pointer, 0x2b8, 0x2c0) != BitConverter.ToInt32(BitConverter.GetBytes(0.6f), 0) ||
                        EffectiveInteger(state.Pointer, 0x2c4, 0x2cc) != BitConverter.ToInt32(BitConverter.GetBytes(0.5f), 0) ||
                        (floraLayer && Marshal.ReadByte(state.Pointer, 0x381) != 1))
                        throw new InvalidOperationException("新图层混合参数未能确认。");
                int currentDirty = NativePaintSurface.Integer(c.NativeScene, 0x2c0c);
                if (currentDirty == int.MaxValue) throw new InvalidOperationException("地图变更计数已达到上限。");
                Marshal.WriteInt32(c.NativeScene, 0x2c0c, currentDirty + 1);
            }
            catch (Exception original)
            {
                try
                {
                    foreach (var state in states)
                    {
                        Marshal.WriteInt32(state.Pointer, 0x288, state.Flags); Marshal.WriteByte(state.Pointer, 0x290, state.FlagsSet);
                        Marshal.WriteInt32(state.Pointer, 0x2b8, state.Height); Marshal.WriteByte(state.Pointer, 0x2c0, state.HeightSet);
                        Marshal.WriteInt32(state.Pointer, 0x2c4, state.Smooth); Marshal.WriteByte(state.Pointer, 0x2cc, state.SmoothSet);
                        if (floraLayer) Marshal.WriteByte(state.Pointer, 0x381, state.FloraLayer);
                    }
                    bind(layerObject, currentMaterial, index);
                }
                catch (Exception rollback) { throw new InvalidOperationException("地表混合参数回退无法确认：" + rollback.Message, original); }
                throw;
            }
        }

        private static int EffectiveInteger(IntPtr material, int offset, int present)
        {
            var seen = new HashSet<IntPtr>();
            for (int n = 0; n < 16; n++)
            {
                if (material == IntPtr.Zero || !seen.Add(material) || !NativePaintSurface.Readable(material, 0x3d0))
                    throw new InvalidOperationException("地表材质继承关系不受支持。");
                if (Marshal.ReadByte(material, present) != 0) return NativePaintSurface.Integer(material, offset);
                IntPtr parent = NativePaintSurface.Pointer(material, 0x3c8);
                if (parent == IntPtr.Zero) return NativePaintSurface.Integer(material, offset);
                material = parent;
            }
            throw new InvalidOperationException("地表材质继承关系过深。");
        }
    }
}
