using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using TaleWorlds.Engine;

namespace ForgeLink.Editor
{
    // The native editor's layer panel reads these direct seasonal material
    // records. This observer does not change the records or infer inherited
    // records from an empty vector. It is pinned by NativePaintSurface.Open.
    internal static class NativeTerrainFloraObservation
    {
        private const int PageSize = 32, MaxEntries = 1024, MaxKinds = 32768, MaxNameBytes = 128;
        private const int FloraManagerPointerRva = 0x18eec90;
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ReadProcessMemory(IntPtr process, IntPtr address, [Out] byte[] value, UIntPtr length, out UIntPtr read);

        internal static JObject Read(Scene scene, string layerName, int offset, string expectedRevision)
        {
            if (string.IsNullOrWhiteSpace(layerName) || layerName.Length > 256 || offset < 0 || offset > MaxEntries ||
                (offset > 0 && string.IsNullOrEmpty(expectedRevision)) || (expectedRevision != null && expectedRevision.Length != 64))
                throw new ArgumentException("图层名称或植被分页参数无效。");
            var c = NativePaintSurface.Open(scene);
            string[] names = NativePaintSurface.ReadLayerNames(scene);
            int layer = Array.FindIndex(names, value => string.Equals(value, layerName, StringComparison.Ordinal));
            if (layer < 0) throw new InvalidOperationException("找不到该地表层，请重新读取当前地表信息。");
            var timer = Stopwatch.StartNew();

            JObject Snapshot()
            {
                CheckTime(timer);
                IntPtr layerVector = IntPtr.Add(c.NativeScene, 0x999f0);
                byte[] layerHeader = Bytes(layerVector, 24);
                Vector(layerHeader, 8, 32, out long firstLayer, out int layerCount);
                if (layerCount != c.Layers || layer >= layerCount) throw new InvalidOperationException("地表层列表已变化。");
                byte[] layerPointers = Bytes(new IntPtr(firstLayer), checked(layerCount * 8));
                var layerInfo = Pointer(layerPointers, layer * 8);
                byte[] layerData = Bytes(layerInfo, 40);
                var seasons = new JArray(); var entries = new JArray();
                var kindNames = new Dictionary<int, string>();
                byte[] kindHeader = null; IntPtr kindVector = IntPtr.Zero; byte[] kindPointers = null;

                string KindName(int id)
                {
                    if (kindNames.TryGetValue(id, out string existing)) return existing;
                    if (kindHeader == null)
                    {
                        IntPtr manager = Pointer(Bytes(IntPtr.Add(c.Image, FloraManagerPointerRva), 8), 0);
                        kindVector = IntPtr.Add(manager, 0xd8);
                        kindHeader = Bytes(kindVector, 24);
                        Vector(kindHeader, 8, MaxKinds, out long first, out int count);
                        kindPointers = count == 0 ? new byte[0] : Bytes(new IntPtr(first), checked(count * 8));
                    }
                    int kinds = kindPointers.Length / 8;
                    if (id < 0 || id >= kinds) throw new InvalidOperationException("图层中的植被种类编号无效。");
                    IntPtr kind = Pointer(kindPointers, id * 8);
                    IntPtr name = Pointer(Bytes(kind, 0x18), 0x10);
                    string value = CString(name);
                    if (value.Length == 0 || value.Any(ch => !((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') ||
                        (ch >= '0' && ch <= '9') || ch == '_' || ch == '-' || ch == '.')))
                        throw new InvalidOperationException("图层中的植被资源名称格式不受支持。");
                    kindNames.Add(id, value); return value;
                }

                for (int season = 0; season < 4; season++)
                {
                    CheckTime(timer);
                    IntPtr material = Pointer(layerData, 8 + season * 8);
                    byte[] materialData = Bytes(material, 0x3d0);
                    var header = new byte[24]; Buffer.BlockCopy(materialData, 0x360, header, 0, 24);
                    Vector(header, 8, MaxEntries, out long firstEntry, out int count);
                    if (entries.Count + count > MaxEntries) throw new InvalidOperationException("该图层的植被配置过多，暂不能完整读取。");
                    byte[] pointers = count == 0 ? new byte[0] : Bytes(new IntPtr(firstEntry), checked(count * 8));
                    bool hasParent = Pointer(materialData, 0x3c8) != IntPtr.Zero;
                    seasons.Add(new JObject { ["seasonIndex"] = season, ["directCount"] = count, ["hasParentMaterial"] = hasParent });
                    for (int i = 0; i < count; i++)
                    {
                        CheckTime(timer);
                        var entry = Bytes(Pointer(pointers, i * 8), 0x48);
                        int id = BitConverter.ToInt32(entry, 0);
                        entries.Add(new JObject { ["seasonIndex"] = season, ["index"] = i, ["name"] = KindName(id),
                            ["density"] = Number(entry, 4), ["seedIndex"] = BitConverter.ToInt32(entry, 8),
                            ["colonyRadius"] = Number(entry, 0xc), ["colonyThreshold"] = Number(entry, 0x10),
                            ["weightOffset"] = Number(entry, 0x14), ["sizeMin"] = Triple(entry, 0x18),
                            ["sizeMax"] = Triple(entry, 0x28), ["albedoMultiplier"] = Triple(entry, 0x38) });
                    }
                    if (!Same(header, Slice(Bytes(material, 0x3d0), 0x360, 24)) ||
                        (count != 0 && !Same(pointers, Bytes(new IntPtr(firstEntry), pointers.Length))))
                        throw new InvalidOperationException("图层植被配置在读取时发生变化。");
                }
                if (!Same(layerHeader, Bytes(layerVector, 24)) || !Same(layerPointers, Bytes(new IntPtr(firstLayer), layerPointers.Length)) ||
                    !Same(layerData, Bytes(layerInfo, 40)) || (kindHeader != null &&
                    (!Same(kindHeader, Bytes(kindVector, 24)) || !Same(kindPointers, Bytes(Pointer(kindHeader, 0), kindPointers.Length)))))
                    throw new InvalidOperationException("地表层或植被种类列表在读取时发生变化。");
                return new JObject { ["layer"] = layerName, ["seasons"] = seasons, ["entries"] = entries };
            }

            JObject firstSnapshot = Snapshot(), secondSnapshot = Snapshot();
            if (!JToken.DeepEquals(firstSnapshot, secondSnapshot) || !names.SequenceEqual(NativePaintSurface.ReadLayerNames(scene), StringComparer.Ordinal))
                throw new InvalidOperationException("图层植被配置在读取时发生变化，请重新读取。");
            var all = (JArray)secondSnapshot["entries"];
            if (offset > all.Count) throw new ArgumentException("植被分页位置超出当前列表。");
            string revision;
            using (var hash = SHA256.Create())
                revision = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(c.NativeScene.ToInt64() + "\n" +
                    secondSnapshot.ToString(Formatting.None)))).Replace("-", "").ToLowerInvariant();
            if (expectedRevision != null && !string.Equals(expectedRevision, revision, StringComparison.Ordinal))
                throw new InvalidOperationException("图层植被配置已变化，请从第一页重新读取。");
            int returned = Math.Min(PageSize, all.Count - offset);
            return new JObject { ["ok"] = true, ["layer"] = layerName, ["seasons"] = secondSnapshot["seasons"].DeepClone(),
                ["offset"] = offset, ["total"] = all.Count, ["revision"] = revision,
                ["entries"] = new JArray(all.Skip(offset).Take(returned).Select(value => value.DeepClone())),
                ["nextOffset"] = offset + returned < all.Count ? (JToken)new JValue(offset + returned) : JValue.CreateNull(),
                ["note"] = "这是当前各季材质直接保存的植物记录；有父材质时可能存在继承，空列表不能证明最终没有植被，也不能证明视口中的散射效果。季节使用原生索引。" };
        }

        // An ancestor may inherit the target layer's own summer configuration.
        // Such entries are safe if all species and maximum sizes are already
        // included in the direct seasonal snapshot used for the bounds check.
        internal static bool HasUnaccountedInheritedFlora(Scene scene, string layerName)
        {
            var c = NativePaintSurface.Open(scene);
            string[] names = NativePaintSurface.ReadLayerNames(scene);
            int layer = Array.FindIndex(names, value => string.Equals(value, layerName, StringComparison.Ordinal));
            if (layer < 0) throw new InvalidOperationException("地表图层已变化，请重新读取。");
            byte[] header = Bytes(IntPtr.Add(c.NativeScene, 0x999f0), 24);
            Vector(header, 8, 32, out long first, out int count);
            if (count != c.Layers || layer >= count) throw new InvalidOperationException("地表图层列表已变化。");
            byte[] slots = Bytes(new IntPtr(first), checked(count * 8));
            byte[] info = Bytes(Pointer(slots, layer * 8), 40);
            var timer = Stopwatch.StartNew(); var direct = new Dictionary<int, float>();
            void RecordDirect(IntPtr material)
            {
                byte[] data = Bytes(material, 0x3d0);
                Vector(Slice(data, 0x360, 24), 8, MaxEntries, out long entries, out int length);
                byte[] pointers = length == 0 ? new byte[0] : Bytes(new IntPtr(entries), checked(length * 8));
                for (int i = 0; i < length; i++)
                {
                    byte[] record = Bytes(Pointer(pointers, i * 8), 0x48); int id = BitConverter.ToInt32(record, 0);
                    float scale = Math.Max(BitConverter.ToSingle(record, 0x28), Math.Max(BitConverter.ToSingle(record, 0x2c), BitConverter.ToSingle(record, 0x30)));
                    if (float.IsNaN(scale) || float.IsInfinity(scale) || scale <= 0 || scale > 5) throw new InvalidOperationException("地表植被大小不受支持。");
                    if (!direct.TryGetValue(id, out float old) || scale > old) direct[id] = scale;
                }
            }
            for (int season = 0; season < 4; season++) RecordDirect(Pointer(info, 8 + season * 8));
            for (int season = 0; season < 4; season++)
            {
                IntPtr material = Pointer(info, 8 + season * 8);
                var seen = new HashSet<IntPtr> { material };
                byte[] own = Bytes(material, 0x3d0);
                IntPtr parent = Pointer(own, 0x3c8);
                while (parent != IntPtr.Zero)
                {
                    CheckTime(timer);
                    if (!seen.Add(parent) || seen.Count > 16) throw new InvalidOperationException("地表材质继承关系不受支持。");
                    byte[] value = Bytes(parent, 0x3d0);
                    Vector(Slice(value, 0x360, 24), 8, MaxEntries, out long inheritedStart, out int inherited);
                    byte[] inheritedPointers = inherited == 0 ? new byte[0] : Bytes(new IntPtr(inheritedStart), checked(inherited * 8));
                    for (int i = 0; i < inherited; i++)
                    {
                        byte[] record = Bytes(Pointer(inheritedPointers, i * 8), 0x48); int id = BitConverter.ToInt32(record, 0);
                        float scale = Math.Max(BitConverter.ToSingle(record, 0x28), Math.Max(BitConverter.ToSingle(record, 0x2c), BitConverter.ToSingle(record, 0x30)));
                        float colony = BitConverter.ToSingle(record, 0x0c);
                        float weight = BitConverter.ToSingle(record, 0x14);
                        if (float.IsNaN(scale) || float.IsInfinity(scale) || float.IsNaN(colony) || float.IsInfinity(colony) ||
                            float.IsNaN(weight) || float.IsInfinity(weight) || weight < 0 || weight > 1 || Math.Abs(colony) > .0001f ||
                            !direct.TryGetValue(id, out float maximum) || scale > maximum + .0001f) return true;
                    }
                    parent = Pointer(value, 0x3c8);
                }
            }
            if (!Same(header, Bytes(IntPtr.Add(c.NativeScene, 0x999f0), 24)) ||
                !Same(slots, Bytes(new IntPtr(first), slots.Length))) throw new InvalidOperationException("地表材质在检查时发生变化。");
            return false;
        }

        private static void Vector(byte[] header, int stride, int max, out long first, out int count)
        {
            first = BitConverter.ToInt64(header, 0); long end = BitConverter.ToInt64(header, 8), capacity = BitConverter.ToInt64(header, 16);
            if (first == 0 && end == 0 && capacity == 0) { count = 0; return; }
            if (first <= 0 || end < first || capacity < end || capacity - first > (long)max * stride ||
                (end - first) % stride != 0 || (end - first) / stride > max)
                throw new InvalidOperationException("图层植被列表格式或数量不受支持。");
            count = checked((int)((end - first) / stride));
        }

        private static string CString(IntPtr address)
        {
            var value = new List<byte>();
            for (int offset = 0; offset < MaxNameBytes; offset += 16)
            {
                byte[] part;
                try { part = Bytes(IntPtr.Add(address, offset), 16); }
                catch (InvalidOperationException)
                {
                    part = new byte[16];
                    for (int i = 0; i < part.Length; i++)
                    { part[i] = Bytes(IntPtr.Add(address, offset + i), 1)[0]; if (part[i] == 0) break; }
                }
                int end = Array.IndexOf(part, (byte)0);
                value.AddRange(end >= 0 ? part.Take(end) : part);
                if (end >= 0) return new UTF8Encoding(false, true).GetString(value.ToArray());
            }
            throw new InvalidOperationException("植被资源名称过长或缺少结束标记。");
        }
        private static byte[] Bytes(IntPtr address, int length)
        {
            if (length < 0 || length > 1024 * 1024 || (length != 0 && address.ToInt64() <= 0))
                throw new InvalidOperationException("植被配置采样地址无效。");
            var result = new byte[length];
            if (length != 0 && (!ReadProcessMemory(GetCurrentProcess(), address, result, (UIntPtr)(uint)length, out var read) || read.ToUInt64() != (ulong)length))
                throw new InvalidOperationException("植被配置暂时不可读取。");
            return result;
        }
        private static IntPtr Pointer(byte[] value, int offset) => new IntPtr(BitConverter.ToInt64(value, offset));
        private static byte[] Slice(byte[] value, int offset, int length) { var result = new byte[length]; Buffer.BlockCopy(value, offset, result, 0, length); return result; }
        private static bool Same(byte[] a, byte[] b) => a.SequenceEqual(b);
        private static double Number(byte[] value, int offset)
        {
            float number = BitConverter.ToSingle(value, offset);
            if (float.IsNaN(number) || float.IsInfinity(number) || Math.Abs(number) > 1000000)
                throw new InvalidOperationException("图层植被参数无效。");
            return number;
        }
        private static JArray Triple(byte[] value, int offset) => new JArray(Number(value, offset), Number(value, offset + 4), Number(value, offset + 8));
        private static void CheckTime(Stopwatch timer)
        { if (timer.ElapsedMilliseconds > 80) throw new InvalidOperationException("图层植被采样超过时间上限，请稍后重试。"); }
    }
}
