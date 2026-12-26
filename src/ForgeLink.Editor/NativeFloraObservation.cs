using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using TaleWorlds.Engine;

namespace ForgeLink.Editor
{
    // Read-only, version-pinned renderer observations. These are a sampled
    // view of one season, not a complete inventory of editor flora.
    internal static class NativeFloraObservation
    {
        private const int MaxKinds = 4096, MaxSamples = 8192;
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ReadProcessMemory(IntPtr process, IntPtr source, [Out] byte[] destination, UIntPtr size, out UIntPtr bytesRead);

        internal static AiFloraRenderSample[] Capture(Scene scene)
        {
            var context = NativePaintSurface.Open(scene);
            // Cold native/Qt ownership verification is a separate preflight;
            // the budget bounds only the actual double-checked observation.
            var budget = Stopwatch.StartNew();
            long rendererValue = Int64(Read(IntPtr.Add(context.NativeScene, 0x780), 8), 0);
            if (rendererValue == 0) return null; // The renderer may not be initialized yet.
            var renderer = new IntPtr(rendererValue);
            if (Int64(Read(IntPtr.Add(renderer, 0x2168), 8), 0) != context.NativeScene.ToInt64())
                throw new InvalidOperationException("植被观察数据与当前场景不匹配。");
            var kindsAddress = IntPtr.Add(renderer, 0x2180); // one season, not a complete inventory
            var kindsHeader = Read(kindsAddress, 24);
            if (ZeroVector(kindsHeader))
            {
                if (!Same(kindsHeader, Read(kindsAddress, 24))) throw new InvalidOperationException("植被种类列表在采样时发生变化。");
                return Array.Empty<AiFloraRenderSample>();
            }
            ValidateVector(kindsHeader, IntPtr.Size, MaxKinds, out long firstKind, out int kindCount);
            var kindPointers = Read(new IntPtr(firstKind), checked(kindCount * IntPtr.Size));
            var result = new List<AiFloraRenderSample>(); var witnesses = new List<Action>();
            for (int k = 0; k < kindCount; k++)
            {
                CheckBudget(budget);
                var kind = new IntPtr(Int64(kindPointers, k * IntPtr.Size));
                var info = Read(kind, 0x34);
                if (BitConverter.ToInt32(info, 0x30) != -1)
                {
                    witnesses.Add(() => { if (!Same(info, Read(kind, 0x34))) throw new InvalidOperationException("植被种类在采样时发生变化。"); });
                    continue;
                }
                var nameAddress = new IntPtr(Int64(info, 0x18));
                var nameBytes = Read(nameAddress, 128); int nameLength = Array.IndexOf(nameBytes, (byte)0);
                if (nameLength < 1) throw new InvalidOperationException("植被资源名称无法完整读取。");
                string name = new UTF8Encoding(false, true).GetString(nameBytes, 0, nameLength);
                if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
                    throw new InvalidOperationException("植被资源名称无效。");
                var data = new IntPtr(Int64(info, 0)); var vector = IntPtr.Add(data, 0x80);
                var header = Read(vector, 24);
                if (ZeroVector(header))
                {
                    witnesses.Add(() => { if (!Same(info, Read(kind, 0x34)) || !Same(header, Read(vector, 24))) throw new InvalidOperationException("植被列表在采样时发生变化。"); });
                    continue;
                }
                ValidateVector(header, 40, MaxSamples, out long first, out int count);
                if (result.Count + count > MaxSamples) throw new InvalidOperationException("独立植被观察超过采样上限。");
                var values = Read(new IntPtr(first), checked(count * 40));
                // A changing vector is discarded rather than turned into a
                // misleading creation/deletion event. The OS handles bad reads.
                if (!Same(values, Read(new IntPtr(first), values.Length)) || !Same(header, Read(vector, 24)) || !Same(info, Read(kind, 0x34)))
                    throw new InvalidOperationException("植被数据在采样时发生变化。");
                witnesses.Add(() => {
                    if (!Same(info, Read(kind, 0x34)) || !Same(nameBytes, Read(nameAddress, 128)) || !Same(header, Read(vector, 24)) ||
                        !Same(values, Read(new IntPtr(first), values.Length))) throw new InvalidOperationException("植被数据在采样时发生变化。");
                });
                for (int i = 0; i < count; i++)
                {
                    if ((i & 255) == 0) CheckBudget(budget);
                    int offset = i * 40;
                    float x = BitConverter.ToSingle(values, offset), y = BitConverter.ToSingle(values, offset + 4), z = BitConverter.ToSingle(values, offset + 8);
                    float size = BitConverter.ToSingle(values, offset + 24);
                    if (!Finite(x) || !Finite(y) || !Finite(z) || !Finite(size)) throw new InvalidOperationException("植被位置或大小采样无效。");
                    var rotation = new byte[8]; Buffer.BlockCopy(values, offset + 16, rotation, 0, rotation.Length);
                    result.Add(new AiFloraRenderSample { Kind = name, X = x, Y = y, Z = z, SizeHint = size, RotationRaw = Convert.ToBase64String(rotation) });
                }
            }
            if (!Same(kindsHeader, Read(kindsAddress, 24)) || !Same(kindPointers, Read(new IntPtr(firstKind), kindPointers.Length)))
                throw new InvalidOperationException("植被种类列表在采样时发生变化。");
            foreach (var verify in witnesses) { CheckBudget(budget); verify(); }
            if (Int64(Read(IntPtr.Add(context.NativeScene, 0x780), 8), 0) != rendererValue ||
                Int64(Read(IntPtr.Add(renderer, 0x2168), 8), 0) != context.NativeScene.ToInt64())
                throw new InvalidOperationException("植被观察的场景归属发生变化。");
            return result.ToArray();
        }

        private static byte[] Read(IntPtr address, int length)
        {
            if (length < 0 || length > 1024 * 1024 || (length != 0 && address.ToInt64() <= 0))
                throw new InvalidOperationException("植被观察地址或长度无效。");
            var bytes = new byte[length];
            if (length != 0 && (!ReadProcessMemory(GetCurrentProcess(), address, bytes, (UIntPtr)(uint)length, out var read) || read.ToUInt64() != (ulong)length))
                throw new InvalidOperationException("植被观察数据暂时不可读取。");
            return bytes;
        }
        private static bool ZeroVector(byte[] data) => Int64(data, 0) == 0 && Int64(data, 8) == 0 && Int64(data, 16) == 0;
        private static void ValidateVector(byte[] data, int stride, int limit, out long start, out int count)
        {
            start = Int64(data, 0); long end = Int64(data, 8), capacity = Int64(data, 16);
            if (start <= 0 || end < start || capacity < end || capacity - start > 128L * 1024 * 1024 ||
                (end - start) % stride != 0 || (end - start) / stride > limit)
                throw new InvalidOperationException("植被观察列表格式或数量不受支持。");
            count = checked((int)((end - start) / stride));
        }
        private static long Int64(byte[] bytes, int offset) => BitConverter.ToInt64(bytes, offset);
        private static bool Same(byte[] a, byte[] b)
        { if (a.Length != b.Length) return false; for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false; return true; }
        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value) && Math.Abs(value) <= 1000000;
        private static void CheckBudget(Stopwatch timer)
        { if (timer.ElapsedMilliseconds > 30) throw new InvalidOperationException("植被观察超过单次采样时间上限。"); }
    }
}
