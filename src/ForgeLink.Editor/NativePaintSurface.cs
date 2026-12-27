using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using ForgeLink.Protocol;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace ForgeLink.Editor
{
    // Version-pinned experimental engine adapter used by the AI preview and
    // isolated trials. Parts of the ownership and layer-reading approach derive
    // from BannerlordSage; see its MIT license beside this source file.
    internal static partial class NativePaintSurface
    {
        private const string SupportedHash = "E9A298ECCCEB32B795E0DD17A752F99E29FA45E8F85511CBA7E07080E0B88A9E";
        private const string CoreHash = "35F7E20E8E0A58A9C6C7D4D9821E1511D82BEB5C3D5D0B4931E3B4A009F7A5EF";
        private const string WidgetsHash = "400263BC067522C37BF01694277846BC747FA50C01849B2EE5B4E2B37CEACA97";
        private const long MaxValues = 16L * 1024 * 1024;
        private static readonly object ProfileLock = new object();
        private static IntPtr nativeImage, coreImage, widgetsImage;
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern UIntPtr VirtualQuery(IntPtr address, out MemoryInfo info, UIntPtr length);
        [DllImport("Qt5Core.dll", EntryPoint = "?thread@QObject@@QEBAPEAVQThread@@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr ObjectThread(IntPtr obj);
        [DllImport("Qt5Core.dll", EntryPoint = "?currentThread@QThread@@SAPEAV1@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr CurrentThread();
        [StructLayout(LayoutKind.Sequential)] private struct MemoryInfo
        { public IntPtr BaseAddress, AllocationBase; public uint AllocationProtect; public UIntPtr RegionSize; public uint State, Protect, Type; }
        [StructLayout(LayoutKind.Sequential)] private struct Rectangle
        { public int Left, Top, Right, Bottom; }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate IntPtr GetNode(IntPtr terrain, int x, int y);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte RefreshLayer(IntPtr node, int layer, ref Rectangle rectangle, [MarshalAs(UnmanagedType.I1)] bool refresh);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void RefreshNode(IntPtr node);
        internal sealed class Context
        {
            public IntPtr Image, Manager, Terrain, NativeScene, Inspector;
            public int NodesX, NodesY, Layers;
            public float NodeSize;
            public GetNode Get;
        }
        internal sealed class BrushObservation
        {
            public int Tool, SelectedLayer;
            public int? Mode;
            public double? Radius, Strength;
        }
        private sealed class Layer
        {
            public IntPtr Node, Values;
            public int Width, Height;
        }
        private sealed class LayerEdit
        {
            public int X, Y, Slot;
            public float[] Before, After;
        }
        // Read-only experimental check of the ordered, live layer identifiers.
        // The native layout and the meaning of this list must first be verified
        // against saved scenes for each supported editor build.
        public static string[] ReadLayerNames(Scene scene)
        {
            var c = Open(scene);
            IntPtr vector = IntPtr.Add(c.NativeScene, 0x999f0);
            if (!Readable(vector, 3 * IntPtr.Size)) throw new InvalidOperationException("Terrain layer vector is unreadable.");
            long start = Marshal.ReadIntPtr(vector).ToInt64(), end = Marshal.ReadIntPtr(vector, 8).ToInt64();
            long capacity = Marshal.ReadIntPtr(vector, 16).ToInt64();
            if (start <= 0 || end < start || capacity < end || end - start != (long)c.Layers * IntPtr.Size ||
                capacity - start > 32L * IntPtr.Size || !Readable(new IntPtr(start), checked(c.Layers * IntPtr.Size)))
                throw new InvalidOperationException("Terrain layer vector has an unsupported layout.");
            var names = new string[c.Layers]; var unique = new HashSet<string>(StringComparer.Ordinal);
            var utf8 = new UTF8Encoding(false, true);
            for (int i = 0; i < names.Length; i++)
            {
                IntPtr info = Pointer(new IntPtr(start), i * IntPtr.Size);
                IntPtr value = IntPtr.Add(info, 0x28);
                if (!Readable(value, 24)) throw new InvalidOperationException("Terrain layer identifier is unreadable.");
                int length = Integer(value, 16);
                if (length < 1 || length > 256) throw new InvalidOperationException("Terrain layer identifier length is unsupported.");
                IntPtr data = Pointer(value, 8);
                if (!Readable(data, length)) throw new InvalidOperationException("Terrain layer identifier bytes are unreadable.");
                var bytes = new byte[length]; Marshal.Copy(data, bytes, 0, length);
                string name = utf8.GetString(bytes);
                if (string.IsNullOrWhiteSpace(name) || name.IndexOf('\0') >= 0 || !unique.Add(name))
                    throw new InvalidOperationException("Terrain layer identifiers are invalid or duplicated.");
                names[i] = name;
            }
            return names;
        }
        public static TerrainPaintSnapshot Capture(Scene scene, string schema)
        {
            float[] unused = null;
            return CaptureAgainst(scene, schema, null, ref unused);
        }

        // Compare every live value, including the edges of adjacent nodes.
        // A scene dirty counter cannot tell us which peer has seen an edit.
        // Matching immutable frames can be shared with that peer's baseline.
        internal static TerrainPaintSnapshot CaptureAgainst(Scene scene, string schema, TerrainPaintSnapshot baseline, ref float[] buffer)
        {
            var c = Open(scene); var frames = new List<TerrainPaintFrame>(); long total = 0;
            if (baseline != null && (baseline.NodesX != c.NodesX || baseline.NodesY != c.NodesY ||
                baseline.NodeSize != c.NodeSize || baseline.Schema != schema))
                throw new InvalidOperationException("Terrain geometry or schema changed during synchronization.");
            bool unchanged = baseline != null;
            for (int x = 0; x < c.NodesX; x++) for (int y = 0; y < c.NodesY; y++)
            {
                var known = baseline?.BorrowNode(x, y);
                if (known != null)
                {
                    if (known.LayerCount != c.Layers) throw new InvalidOperationException("Terrain layer count changed during synchronization.");
                    bool equal = true;
                    for (int slot = 1; slot <= c.Layers; slot++)
                    {
                        var layer = Locate(c, x, y, slot);
                        if (known.Width != layer.Width || known.Height != layer.Height)
                            throw new InvalidOperationException("Terrain resolution changed during synchronization.");
                        if (buffer == null || buffer.Length < known.Samples) buffer = new float[known.Samples];
                        Marshal.Copy(layer.Values, buffer, 0, known.Samples);
                        if (!known.MatchesLayer(slot - 1, slot, buffer)) { equal = false; break; }
                    }
                    if (equal)
                    {
                        total += (long)known.Samples * known.LayerCount;
                        if (total > MaxValues) throw new InvalidOperationException("Terrain capture exceeds the supported memory bound.");
                        frames.Add(known);
                        continue;
                    }
                    unchanged = false;
                }
                int width = -1, height = -1; var ids = new int[c.Layers]; var weights = new float[c.Layers][];
                for (int slot = 1; slot <= c.Layers; slot++)
                {
                    var layer = Locate(c, x, y, slot);
                    if (width != -1 && (width != layer.Width || height != layer.Height))
                        throw new InvalidOperationException("Terrain layers have different node resolutions.");
                    width = layer.Width; height = layer.Height;
                    int count = checked(width * height); total += count;
                    if (total > MaxValues) throw new InvalidOperationException("Terrain capture exceeds the supported memory bound.");
                    ids[slot - 1] = slot; weights[slot - 1] = CopyWeights(layer);
                }
                frames.Add(TerrainPaintFrame.TakeOwnership(x, y, width, height, schema, ids, weights));
            }
            return unchanged ? baseline : TerrainPaintSnapshot.ShareOwned(c.NodesX, c.NodesY, c.NodeSize, frames);
        }

        // A single AI paint stroke changes one layer only. Capturing every
        // unrelated layer twice keeps the editor thread busy on large maps.
        // Retain all nodes for the selected layer so stale data is still caught.
        public static TerrainPaintSnapshot CaptureSelected(Scene scene, string schema, int slot)
        {
            var c = Open(scene);
            if (slot < 1 || slot > c.Layers) throw new InvalidOperationException("Terrain layer is out of bounds.");
            var frames = new List<TerrainPaintFrame>(); long total = 0;
            for (int x = 0; x < c.NodesX; x++) for (int y = 0; y < c.NodesY; y++)
            {
                var layer = Locate(c, x, y, slot);
                total += checked(layer.Width * layer.Height);
                if (total > MaxValues) throw new InvalidOperationException("Terrain capture exceeds the supported memory bound.");
                frames.Add(TerrainPaintFrame.TakeOwnership(x, y, layer.Width, layer.Height, schema,
                    new[] { slot }, new[] { CopyWeights(layer) }));
            }
            return TerrainPaintSnapshot.ShareOwned(c.NodesX, c.NodesY, c.NodeSize, frames);
        }
        public static void AssertSceneAndThread(Scene scene) { Open(scene); }
        // Rendering observation uses only a version-pinned entity field and
        // must reject an unsupported native engine before inspecting it.
        internal static void AssertImageProfile() { VerifyImage(); }

        // Read only the version-pinned fields used by the editor's terrain
        // brush. Raw codes are not interpreted as proof of a user's intent.
        internal static BrushObservation ObserveBrush(Scene scene)
        {
            var c = Open(scene);
            var result = new BrushObservation { Tool = Integer(c.Manager, 0x1130), SelectedLayer = Integer(c.Manager, 0x11c8) };
            if (result.Tool != 1 && result.Tool != 2) return result;
            IntPtr brush = IntPtr.Add(c.Manager, 0x10d8 + (result.Tool == 2 ? 0x110 : 0x178));
            if (!Readable(brush, 0x14)) throw new InvalidOperationException("地形笔刷状态不可读取。");
            result.Mode = Marshal.ReadInt32(brush, 0);
            float radius = BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(brush, 8)), 0);
            float strength = BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(brush, 12)), 0);
            if (!float.IsNaN(radius) && !float.IsInfinity(radius) && Math.Abs(radius) < 100000) result.Radius = Math.Round(radius, 4);
            if (!float.IsNaN(strength) && !float.IsInfinity(strength) && Math.Abs(strength) < 100000) result.Strength = Math.Round(strength, 4);
            return result;
        }

        // Sparse, read-only observation at a world point. This samples the
        // existing terrain layers; it neither paints nor captures the map.
        internal static Dictionary<string, double> SamplePoint(Scene scene, float x, float y)
        {
            var c = Open(scene); string[] names = ReadLayerNames(scene);
            if (float.IsNaN(x) || float.IsInfinity(x) || float.IsNaN(y) || float.IsInfinity(y) ||
                x < 0 || y < 0 || x >= c.NodesX * c.NodeSize || y >= c.NodesY * c.NodeSize)
                throw new InvalidOperationException("地表采样点不在地形节点内。");
            int nx = (int)(x / c.NodeSize), ny = (int)(y / c.NodeSize);
            double localX = (x - nx * c.NodeSize) / c.NodeSize, localY = (y - ny * c.NodeSize) / c.NodeSize;
            var result = new Dictionary<string, double>(StringComparer.Ordinal);
            for (int slot = 1; slot <= c.Layers; slot++)
            {
                var layer = Locate(c, nx, ny, slot);
                int row = Math.Max(0, Math.Min(layer.Height - 1, (int)Math.Round(localX * (layer.Height - 1))));
                int column = Math.Max(0, Math.Min(layer.Width - 1, (int)Math.Round(localY * (layer.Width - 1))));
                int byteOffset = checked((row * layer.Width + column) * sizeof(float));
                float value = BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(layer.Values, byteOffset)), 0);
                if (!ValidWeight(value)) throw new InvalidOperationException("地表采样包含无效的图层权重。");
                result.Add(names[slot - 1], value);
            }
            return result;
        }
        public static void ApplyNodeLayer(Scene scene, int nodeX, int nodeY, int slot, float[] before, float[] after)
        {
            var c = Open(scene); var layer = Locate(c, nodeX, nodeY, slot);
            int count = checked(layer.Width * layer.Height);
            if (before == null || after == null || before.Length != count || after.Length != count || !Writable(layer.Values, checked(count * sizeof(float))))
                throw new InvalidOperationException("Terrain edit has an invalid or unwritable target.");
            if (!Writable(IntPtr.Add(c.NativeScene, 0x2c0c), sizeof(int))) throw new InvalidOperationException("Terrain scene change counter is not writable.");
            float[] live = CopyWeights(layer); bool changed = false;
            for (int i = 0; i < count; i++)
            {
                if (live[i] != before[i]) throw new InvalidOperationException("Terrain changed before the edit could be applied.");
                if (!ValidWeight(after[i])) throw new InvalidOperationException("Terrain edit has an invalid weight.");
                if (before[i] != after[i]) changed = true;
            }
            if (!changed) return;
            bool wrote = false;
            try
            {
                Marshal.Copy(after, 0, layer.Values, count); wrote = true;
                Refresh(c, layer, slot);
                var current = Locate(Open(scene), nodeX, nodeY, slot);
                if (current.Values != layer.Values || current.Width != layer.Width || current.Height != layer.Height || !Same(CopyWeights(current), after))
                    throw new InvalidOperationException("Terrain verification failed after the edit.");
                int dirty = Integer(c.NativeScene, 0x2c0c);
                if (dirty == int.MaxValue) throw new InvalidOperationException("Terrain scene change counter is exhausted.");
                Marshal.WriteInt32(c.NativeScene, 0x2c0c, dirty + 1);
            }
            catch (Exception original)
            {
                if (wrote)
                {
                    try
                    {
                        var now = Locate(Open(scene), nodeX, nodeY, slot);
                        if (now.Values != layer.Values || now.Width != layer.Width || now.Height != layer.Height || !Writable(now.Values, checked(count * sizeof(float))))
                            throw new InvalidOperationException("Terrain target changed before rollback.");
                        Marshal.Copy(before, 0, now.Values, count); Refresh(c, now, slot);
                        if (!Same(CopyWeights(now), before)) throw new InvalidOperationException("Terrain rollback verification failed.");
                    }
                    catch (Exception rollback) { throw new InvalidOperationException("Terrain edit failed and rollback could not be verified: " + rollback.Message, original); }
                }
                throw;
            }
        }
        public static void ApplySnapshot(Scene scene, TerrainPaintSnapshot before, TerrainPaintSnapshot after)
        { ApplySnapshot(scene, before, after, 0); }

        public static void ApplySelectedSnapshot(Scene scene, TerrainPaintSnapshot before, TerrainPaintSnapshot after, int slot)
        {
            if (before == null || slot < 1) throw new ArgumentException("A selected terrain layer is required.");
            for (int x = 0; x < before.NodesX; x++) for (int y = 0; y < before.NodesY; y++)
            {
                int[] ids = before.BorrowNode(x, y).LayerIds();
                if (ids.Length != 1 || ids[0] != slot) throw new InvalidOperationException("Terrain snapshot does not match its selected layer.");
            }
            ApplySnapshot(scene, before, after, slot);
        }

        private static void ApplySnapshot(Scene scene, TerrainPaintSnapshot before, TerrainPaintSnapshot after, int selectedSlot)
        {
            if (before == null || after == null) throw new ArgumentNullException();
            before.RequireSameLayout(after);
            var live = selectedSlot == 0 ? Capture(scene, before.Schema) : CaptureSelected(scene, before.Schema, selectedSlot);
            if (live.Fingerprint() != before.Fingerprint())
                throw new InvalidOperationException("Terrain changed before the proposed snapshot could be applied.");
            var changes = new List<LayerEdit>();
            for (int x = 0; x < before.NodesX; x++) for (int y = 0; y < before.NodesY; y++)
            {
                var oldNode = before.BorrowNode(x, y); var newNode = after.BorrowNode(x, y); int[] ids = oldNode.LayerIds();
                if (ReferenceEquals(oldNode, newNode)) continue;
                for (int layer = 0; layer < ids.Length; layer++)
                {
                    if (oldNode.LayerEquals(newNode, layer)) continue;
                    float[] oldValues = oldNode.CopyLayer(layer), newValues = newNode.CopyLayer(layer);
                    if (changes.Count >= 64) throw new InvalidOperationException("Terrain update affects too many layers for one safe transaction.");
                    changes.Add(new LayerEdit { X = x, Y = y, Slot = ids[layer], Before = oldValues, After = newValues });
                }
            }
            int applied = 0;
            try
            {
                foreach (var edit in changes) { ApplyNodeLayer(scene, edit.X, edit.Y, edit.Slot, edit.Before, edit.After); applied++; }
            }
            catch (Exception original)
            {
                try
                {
                    for (int i = applied - 1; i >= 0; i--)
                    {
                        var edit = changes[i]; ApplyNodeLayer(scene, edit.X, edit.Y, edit.Slot, edit.After, edit.Before);
                    }
                }
                catch (Exception rollback) { throw new InvalidOperationException("Terrain transaction failed and rollback could not be verified: " + rollback.Message, original); }
                throw;
            }
        }
        private static void Refresh(Context c, Layer layer, int slot)
        {
            int size = Integer(layer.Node, 0x70);
            if (size < 2 || size > 2049) throw new InvalidOperationException("Terrain texture dimensions are unsupported.");
            var rect = new Rectangle { Left = 0, Top = 0, Right = size - 1, Bottom = size - 1 };
            var refreshLayer = (RefreshLayer)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0x6d1160), typeof(RefreshLayer));
            var refreshNode = (RefreshNode)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0x6d35a0), typeof(RefreshNode));
            if (refreshLayer(layer.Node, slot - 1, ref rect, true) != 0) throw new InvalidOperationException("Native terrain layer refresh failed.");
            refreshNode(layer.Node);
        }
        internal static Context Open(Scene scene)
        {
            if (scene == null || scene.Pointer == UIntPtr.Zero || !scene.ContainsTerrain || !MBEditor.IsEditModeOn ||
                MBEditor._editorScene == null || MBEditor._editorScene.Pointer != scene.Pointer)
                throw new InvalidOperationException("The expected editor terrain is not active.");
            IntPtr image = VerifyImage();
            VerifyLibrary("Qt5Core.dll", CoreHash, ref coreImage);
            VerifyLibrary("Qt5Widgets.dll", WidgetsHash, ref widgetsImage);
            IntPtr manager = Pointer(image, 0x18eebf0), terrain = Pointer(manager, 0x10d0), nativeScene = Pointer(manager, 0x10c0);
            if (nativeScene != new IntPtr(unchecked((long)scene.Pointer.ToUInt64())) || Pointer(terrain, 0x68) != nativeScene ||
                Pointer(manager, 0x460 + 0x568) != manager)
                throw new InvalidOperationException("The active terrain ownership does not match this editor build.");
            IntPtr qt = Pointer(image, 0x18eec20), window = Pointer(qt, 0xa0), inspectors = Pointer(window, 0x118), inspector = Pointer(inspectors, 0x38);
            IntPtr vtable = Pointer(inspector, 0);
            if (vtable != IntPtr.Add(image, 0x13d9b28) || Pointer(vtable, 0xf0) != IntPtr.Add(image, 0x59eac0))
                throw new InvalidOperationException("The terrain inspector does not match this editor build.");
            IntPtr thread = ObjectThread(inspector);
            if (thread == IntPtr.Zero || thread != CurrentThread()) throw new InvalidOperationException("Terrain access must run on the editor's Qt thread.");
            Vec2i nodes; float size; int layers, version;
            scene.GetTerrainData(out nodes, out size, out layers, out version);
            if (nodes.X < 1 || nodes.Y < 1 || nodes.X > 16 || nodes.Y > 16 || layers < 1 || layers > 15 ||
                float.IsNaN(size) || float.IsInfinity(size) || size <= 0 || size > 1000 || Integer(terrain, 0x78) != layers ||
                Integer(terrain, 0x48) < 1 || Pointer(terrain, 0x40) == IntPtr.Zero)
                throw new InvalidOperationException("The active terrain dimensions or native node table are unsupported.");
            return new Context { Image = image, Manager = manager, Terrain = terrain, NativeScene = nativeScene, Inspector = inspector, NodesX = nodes.X, NodesY = nodes.Y,
                Layers = layers, NodeSize = size, Get = (GetNode)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(image, 0x328bd0), typeof(GetNode)) };
        }
        private static Layer Locate(Context c, int x, int y, int slot)
        {
            if (slot < 1) throw new InvalidOperationException("A material layer is required.");
            return LocateGrid(c, x, y, slot);
        }
        private static Layer LocateGrid(Context c, int x, int y, int slot)
        {
            if (x < 0 || y < 0 || x >= c.NodesX || y >= c.NodesY || slot < 0 || slot > c.Layers)
                throw new InvalidOperationException("Terrain node or layer is out of bounds.");
            IntPtr node = c.Get(c.Terrain, x, y);
            if (!Readable(node, Math.Max(0xb44, checked(0x948 + (slot + 1) * 8))) || Pointer(node, 0x10) != c.Terrain)
                throw new InvalidOperationException("Terrain node ownership is invalid.");
            int width = Integer(node, 0x8b8 + slot * 8), height = Integer(node, 0x8bc + slot * 8);
            if (width < 2 || height < 2 || width > 1025 || height > 1025) throw new InvalidOperationException("Terrain layer dimensions are unsupported.");
            IntPtr values = Pointer(node, 0x948 + slot * 8);
            if (!Readable(values, checked(width * height * sizeof(float)))) throw new InvalidOperationException("Terrain layer data is unreadable.");
            return new Layer { Node = node, Values = values, Width = width, Height = height };
        }
        private static float[] CopyWeights(Layer layer)
        {
            var result = new float[checked(layer.Width * layer.Height)]; Marshal.Copy(layer.Values, result, 0, result.Length);
            foreach (float value in result) if (!ValidWeight(value)) throw new InvalidOperationException("Terrain contains an invalid layer weight.");
            return result;
        }
        private static bool ValidWeight(float value) => !float.IsNaN(value) && !float.IsInfinity(value) && value >= 0 && value <= 1;
        private static bool Same(float[] first, float[] second)
        { if (first.Length != second.Length) return false; for (int i = 0; i < first.Length; i++) if (first[i] != second[i]) return false; return true; }
        private static IntPtr VerifyImage()
        {
            return VerifyLibrary("TaleWorlds.Native.dll", SupportedHash, ref nativeImage);
        }
        private static IntPtr VerifyLibrary(string name, string expected, ref IntPtr cached)
        {
            IntPtr image = GetModuleHandle(name);
            if (IntPtr.Size != 8 || image == IntPtr.Zero) throw new InvalidOperationException("The x64 editor library is unavailable: " + name);
            lock (ProfileLock)
            {
                if (cached == image) return image;
                if (cached != IntPtr.Zero) throw new InvalidOperationException("The editor library changed during this process: " + name);
                ProcessModule found = null;
                foreach (ProcessModule module in Process.GetCurrentProcess().Modules) if (module.BaseAddress == image) { found = module; break; }
                if (found == null) throw new InvalidOperationException("The editor library cannot be verified: " + name);
                string hash; using (var sha = SHA256.Create()) using (var stream = File.OpenRead(found.FileName))
                    hash = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
                if (hash != expected) throw new InvalidOperationException("This editor build has no verified terrain profile: " + name);
                cached = image; return image;
            }
        }
        private static bool Region(IntPtr address, int bytes, bool write)
        {
            if (address == IntPtr.Zero || bytes < 1) return false;
            MemoryInfo info;
            if (VirtualQuery(address, out info, (UIntPtr)Marshal.SizeOf(typeof(MemoryInfo))) == UIntPtr.Zero ||
                info.State != 0x1000 || (info.Protect & 0x101) != 0) return false;
            uint p = info.Protect & 0xff;
            if (write ? !(p == 4 || p == 8 || p == 0x40 || p == 0x80) : !(p == 2 || p == 4 || p == 8 || p == 0x20 || p == 0x40 || p == 0x80)) return false;
            ulong start = (ulong)address.ToInt64(), region = (ulong)info.BaseAddress.ToInt64(), length = info.RegionSize.ToUInt64();
            return start >= region && start - region <= length && (ulong)bytes <= length - (start - region);
        }
        internal static bool Readable(IntPtr address, int bytes) => Region(address, bytes, false);
        internal static bool Writable(IntPtr address, int bytes) => Region(address, bytes, true);
        internal static IntPtr Pointer(IntPtr owner, int offset)
        { IntPtr p = IntPtr.Add(owner, offset); if (!Readable(p, IntPtr.Size)) throw new InvalidOperationException("Native terrain pointer is unreadable."); return Marshal.ReadIntPtr(p); }
        internal static int Integer(IntPtr owner, int offset)
        { IntPtr p = IntPtr.Add(owner, offset); if (!Readable(p, sizeof(int))) throw new InvalidOperationException("Native terrain field is unreadable."); return Marshal.ReadInt32(p); }
    }
}
