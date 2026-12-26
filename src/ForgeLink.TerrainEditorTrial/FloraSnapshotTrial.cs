using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using TaleWorlds.Engine;

namespace ForgeLink.TerrainEditorTrial
{
    // Bounded, test-only reader for a version-pinned editor renderer. It is not
    // part of the mod's recording path and is not a complete flora inventory.
    internal static class FloraSnapshotTrial
    {
        internal sealed class Item { internal string Kind, RotationRaw; internal float X, Y, Z, Scale; }
        internal static Item[] Capture(Scene scene)
        {
            var context = ForgeLink.Editor.NativePaintSurface.Open(scene);
            IntPtr renderer = ForgeLink.Editor.NativePaintSurface.Pointer(context.NativeScene, 0x780);
            if (!ForgeLink.Editor.NativePaintSurface.Readable(renderer, 0x21a0) ||
                ForgeLink.Editor.NativePaintSurface.Pointer(renderer, 0x2168) != context.NativeScene)
                throw new InvalidOperationException("The trial flora renderer is unavailable.");
            IntPtr kinds = IntPtr.Add(renderer, 0x2180);
            long firstKind = Marshal.ReadIntPtr(kinds, 0).ToInt64(), lastKind = Marshal.ReadIntPtr(kinds, 8).ToInt64(), capKind = Marshal.ReadIntPtr(kinds, 16).ToInt64();
            if (firstKind == 0 && lastKind == 0 && capKind == 0) return Array.Empty<Item>();
            if (firstKind <= 0 || lastKind < firstKind || capKind < lastKind || capKind - firstKind > 1024 * 1024 ||
                (lastKind - firstKind) % IntPtr.Size != 0 || (lastKind > firstKind && !ForgeLink.Editor.NativePaintSurface.Readable(new IntPtr(firstKind), checked((int)(lastKind - firstKind)))))
                throw new InvalidOperationException("The trial flora kind vector is unsupported.");
            var result = new List<Item>();
            for (long location = firstKind; location < lastKind; location += IntPtr.Size)
            {
                IntPtr kind = Marshal.ReadIntPtr(new IntPtr(location));
                if (!ForgeLink.Editor.NativePaintSurface.Readable(kind, 0x34)) throw new InvalidOperationException("The trial flora kind is unreadable.");
                if (Marshal.ReadInt32(kind, 0x30) != -1) continue;
                IntPtr namePointer = Marshal.ReadIntPtr(kind, 0x18);
                if (!ForgeLink.Editor.NativePaintSurface.Readable(namePointer, 128)) throw new InvalidOperationException("The trial flora name is unreadable.");
                var nameBytes = new byte[128]; Marshal.Copy(namePointer, nameBytes, 0, nameBytes.Length);
                int length = Array.IndexOf(nameBytes, (byte)0);
                if (length < 1) throw new InvalidOperationException("The trial flora name is not terminated.");
                string name = new UTF8Encoding(false, true).GetString(nameBytes, 0, length);
                IntPtr data = Marshal.ReadIntPtr(kind, 0);
                if (!ForgeLink.Editor.NativePaintSurface.Readable(data, 0x98)) throw new InvalidOperationException("The trial flora data is unreadable.");
                IntPtr vector = IntPtr.Add(data, 0x80);
                long first = Marshal.ReadIntPtr(vector, 0).ToInt64(), last = Marshal.ReadIntPtr(vector, 8).ToInt64(), cap = Marshal.ReadIntPtr(vector, 16).ToInt64();
                if (first == 0 && last == 0 && cap == 0) continue;
                if (first <= 0 || last < first || cap < last || cap - first > 128L * 1024 * 1024 || (last - first) % 40 != 0 ||
                    last - first > int.MaxValue || (last > first && !ForgeLink.Editor.NativePaintSurface.Readable(new IntPtr(first), checked((int)(last - first)))))
                    throw new InvalidOperationException("The trial placed-flora vector is unsupported.");
                int count = checked((int)((last - first) / 40));
                if (result.Count + count > 8192) throw new InvalidOperationException("The trial placed-flora snapshot exceeds its bound.");
                var bytes = new byte[checked(count * 40)]; if (bytes.Length != 0) Marshal.Copy(new IntPtr(first), bytes, 0, bytes.Length);
                if (Marshal.ReadIntPtr(vector, 0).ToInt64() != first || Marshal.ReadIntPtr(vector, 8).ToInt64() != last || Marshal.ReadIntPtr(vector, 16).ToInt64() != cap)
                    throw new InvalidOperationException("The trial placed-flora vector changed during sampling.");
                for (int i = 0; i < count; i++)
                {
                    int p = i * 40; float x = BitConverter.ToSingle(bytes, p), y = BitConverter.ToSingle(bytes, p + 4), z = BitConverter.ToSingle(bytes, p + 8);
                    float scale = BitConverter.ToSingle(bytes, p + 24);
                    if (float.IsNaN(x) || float.IsInfinity(x) || float.IsNaN(y) || float.IsInfinity(y) || float.IsNaN(z) || float.IsInfinity(z) ||
                        float.IsNaN(scale) || float.IsInfinity(scale)) throw new InvalidOperationException("The trial flora transform is invalid.");
                    result.Add(new Item { Kind = name, X = x, Y = y, Z = z, Scale = scale, RotationRaw = BitConverter.ToString(bytes, p + 16, 8) });
                }
            }
            if (Marshal.ReadIntPtr(kinds, 0).ToInt64() != firstKind || Marshal.ReadIntPtr(kinds, 8).ToInt64() != lastKind || Marshal.ReadIntPtr(kinds, 16).ToInt64() != capKind)
                throw new InvalidOperationException("The trial flora kind vector changed during sampling.");
            return result.ToArray();
        }
    }
}
