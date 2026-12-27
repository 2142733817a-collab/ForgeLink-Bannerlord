using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using ForgeLink.Protocol;
using Path = System.IO.Path;

namespace ForgeLink.TerrainEditorTrial
{
    // Read-only profile reconnaissance, isolated trial process only. Derived
    // from BannerlordSage's native terrain inspector ownership checks; its MIT
    // notice is preserved alongside this development-only project.
    internal static class NativeTerrainTrial
    {
        internal sealed class LayerCapture
        {
            public int X, Y, Slot, Width, Height;
            public float[] Values;
        }
        internal sealed class FullCapture
        {
            public readonly List<LayerCapture> Layers = new List<LayerCapture>();
            public long Samples;
            public int NodesX, NodesY, LayerCount;
            public float NodeSize;
            public string Schema;
            public TerrainPaintSnapshot ToSnapshot()
            {
                var frames = new List<TerrainPaintFrame>(); int index = 0;
                for (int x = 0; x < NodesX; x++) for (int y = 0; y < NodesY; y++)
                {
                    var ids = new int[LayerCount]; var weights = new float[LayerCount][];
                    int width = -1, height = -1;
                    for (int slot = 1; slot <= LayerCount; slot++)
                    {
                        if (index >= Layers.Count) throw new InvalidOperationException("Full capture is missing a terrain layer.");
                        var item = Layers[index++];
                        if (item.X != x || item.Y != y || item.Slot != slot ||
                            (width != -1 && (item.Width != width || item.Height != height)))
                            throw new InvalidOperationException("Full capture layer layouts differ within a node.");
                        width = item.Width; height = item.Height; ids[slot - 1] = slot; weights[slot - 1] = item.Values;
                    }
                    frames.Add(new TerrainPaintFrame(x, y, width, height, Schema, ids, weights));
                }
                if (index != Layers.Count) throw new InvalidOperationException("Full capture contains extra layers.");
                return new TerrainPaintSnapshot(NodesX, NodesY, NodeSize, frames);
            }
            public long CountDifferences(FullCapture other, out int changedNodes)
            {
                if (other == null || Layers.Count != other.Layers.Count) throw new InvalidOperationException("Full capture layouts differ.");
                long differences = 0; var nodes = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < Layers.Count; i++)
                {
                    LayerCapture a = Layers[i], b = other.Layers[i];
                    if (a.X != b.X || a.Y != b.Y || a.Slot != b.Slot || a.Width != b.Width || a.Height != b.Height || a.Values.Length != b.Values.Length)
                        throw new InvalidOperationException("Captured terrain layer dimensions changed.");
                    for (int index = 0; index < a.Values.Length; index++)
                        if (a.Values[index] != b.Values[index]) { differences++; nodes.Add(a.X + ":" + a.Y); }
                }
                changedNodes = nodes.Count; return differences;
            }
        }
        private const string SupportedHash = "E9A298ECCCEB32B795E0DD17A752F99E29FA45E8F85511CBA7E07080E0B88A9E";
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern UIntPtr VirtualQuery(IntPtr address, out MemoryInfo info, UIntPtr length);
        [DllImport("Qt5Core.dll", EntryPoint = "?thread@QObject@@QEBAPEAVQThread@@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr ObjectThread(IntPtr obj);
        [DllImport("Qt5Core.dll", EntryPoint = "?currentThread@QThread@@SAPEAV1@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr CurrentThread();
        [DllImport("Qt5Widgets.dll", EntryPoint = "?isHidden@QWidget@@QEBA_NXZ", CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool IsHidden(IntPtr widget);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setValue@QDoubleSpinBox@@QEAAXN@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern void SetSpinValue(IntPtr widget, double value);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?value@QDoubleSpinBox@@QEBANXZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern double SpinValue(IntPtr widget);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void GroundBrush(IntPtr terrain, int layer, ref Vec3 position, IntPtr unused4, IntPtr unused5,
            float radius, IntPtr unused7, IntPtr unused8, IntPtr unused9, IntPtr unused10, IntPtr unused11,
            ref int mode, [MarshalAs(UnmanagedType.I1)] bool allLayers);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void FinishBrush(IntPtr controller, int layer);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void CopyEditableTerrain(IntPtr terrain, IntPtr sceneTerrain, [MarshalAs(UnmanagedType.I1)] bool heights,
            [MarshalAs(UnmanagedType.I1)] bool includeLayers);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr GetEditableNode(IntPtr terrain, int x, int y);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void RefreshHeightRange(IntPtr terrain);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void ClearFloraDraw(IntPtr collection, int layer);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void GenerateLayerFlora(IntPtr renderer, IntPtr terrain, int layer, [MarshalAs(UnmanagedType.I1)] bool allSeasons);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void AggregateFlora(IntPtr renderer, IntPtr terrain, int layers, [MarshalAs(UnmanagedType.I1)] bool onBodies);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void AppendFlora(IntPtr destination, IntPtr insertAt, IntPtr first, IntPtr end);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void QueueFloraDraw(IntPtr collection, IntPtr flora, IntPtr placement, int layer, float size);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void FilterFloraDraw(IntPtr collection, IntPtr selected);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void ResetFloraDraw(IntPtr collection);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr CopyEditorString(IntPtr destination, IntPtr source);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr DestroyEditorString(IntPtr value, byte flags);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr LookupLayerMaterial(IntPtr unused, IntPtr name);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr AddEditorLayer(IntPtr terrain, IntPtr template, IntPtr unused, IntPtr name, IntPtr material);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void RefreshEditorTerrain(IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void BindLayerMaterial(IntPtr layer, IntPtr material, int index);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void AddInspectorFlora(IntPtr set, IntPtr inspector, int kindId, int season, IntPtr parameters);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate byte ChangeTrialFloraValue(IntPtr rows, IntPtr variable);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int ChangeTrialFloraRow(IntPtr row, IntPtr variable);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr AllocateTrialNative(IntPtr allocator, int size, int alignment, byte tag);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void FreeTrialNative(IntPtr allocator, IntPtr memory, int flags);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void DestroyTrialFloraData(IntPtr memory);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr ConstructTrialFloraData(IntPtr memory, IntPtr renderer);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void GenerateTrialFloraData(IntPtr unused, IntPtr data, IntPtr configuration, IntPtr terrain, int layer, byte sceneFlag);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void AppendTrialFlora(IntPtr vector, IntPtr insertAt, IntPtr first, IntPtr end);

        // This input wrapper is restricted to the isolated trial and to the
        // verified 1.5.7 image. The editor's add operation mutates its label,
        // so both strings must be owned by the engine's allocator.
        private sealed class TrialEditorString : IDisposable
        {
            private readonly IntPtr image;
            public readonly IntPtr Value;
            public TrialEditorString(IntPtr image, string text)
            {
                this.image = image;
                byte[] bytes = System.Text.Encoding.UTF8.GetBytes(text + "\0");
                IntPtr source = Marshal.AllocHGlobal(32), chars = Marshal.AllocHGlobal(bytes.Length);
                Value = Marshal.AllocHGlobal(32);
                try
                {
                    Marshal.Copy(new byte[32], 0, source, 32);
                    Marshal.Copy(bytes, 0, chars, bytes.Length);
                    Marshal.WriteIntPtr(source, 8, chars);
                    Marshal.WriteInt32(source, 16, bytes.Length - 1);
                    var copy = (CopyEditorString)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(image, 0xdfd160), typeof(CopyEditorString));
                    copy(Value, source);
                }
                catch { Marshal.FreeHGlobal(Value); throw; }
                finally { Marshal.FreeHGlobal(chars); Marshal.FreeHGlobal(source); }
            }
            public void Dispose()
            {
                var destroy = (DestroyEditorString)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(image, 0xdfcd80), typeof(DestroyEditorString));
                destroy(Value, 0);
                Marshal.FreeHGlobal(Value);
            }
        }

        public static int InvestigateEditorLayerAddition(Scene scene, string template, bool refresh, Action<string> log)
        {
            return InvestigateEditorLayerAddition(scene, template, template, refresh, log);
        }
        public static int InvestigateFloraGuardLayer(Scene scene, Action<string> log)
        {
            return InvestigateEditorLayerAddition(scene, "flora_habitat_a", "forgelink_scatter_guard", true, log);
        }
        public static void InspectPresetParentsForTrial(Scene scene, string layerName, Action<string> log)
        {
            string root = Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOT");
            if (scene == null || scene.GetName() != "forgelink_trial_scene" || string.IsNullOrWhiteSpace(root) ||
                !File.Exists(Path.Combine(root, "new-blank-scatter-preset-inspect")))
                throw new InvalidOperationException("Preset inspection is restricted to the isolated scene.");
            var c = ForgeLink.Editor.NativePaintSurface.Open(scene);
            int index = Array.IndexOf(ForgeLink.Editor.NativePaintSurface.ReadLayerNames(scene), layerName);
            if (index < 1) throw new InvalidOperationException("Trial preset layer was not found.");
            IntPtr first = Pointer(IntPtr.Add(c.NativeScene, 0x999f0), 0);
            if (!Readable(first, c.Layers * 8)) throw new InvalidOperationException("Trial layer list is unavailable.");
            IntPtr info = Marshal.ReadIntPtr(first, index * 8);
            if (!Readable(info, 40)) throw new InvalidOperationException("Trial layer info is unavailable.");
            var materials = new IntPtr[4];
            for (int i = 0; i < 4; i++) materials[i] = Pointer(info, 8 + i * 8);
            for (int i = 0; i < 4; i++)
            {
                IntPtr material = materials[i]; var seen = new System.Collections.Generic.HashSet<IntPtr>();
                for (int depth = 0; material != IntPtr.Zero && depth < 8; depth++)
                {
                    if (!seen.Add(material) || !Readable(material, 0x3d0)) throw new InvalidOperationException("Trial parent chain is invalid.");
                    long start = Pointer(material, 0x360).ToInt64(), end = Pointer(material, 0x368).ToInt64();
                    if (end < start || (end - start) % 8 != 0 || end - start > 1024 ||
                        (end > start && !Readable(new IntPtr(start), checked((int)(end - start)))))
                        throw new InvalidOperationException("Trial parent flora list is invalid.");
                    var values = new System.Collections.Generic.List<string>();
                    for (long p = start; p < end; p += 8)
                    {
                        IntPtr record = Marshal.ReadIntPtr(new IntPtr(p));
                        if (!Readable(record, 0x48)) throw new InvalidOperationException("Trial parent record is unreadable.");
                        values.Add(Marshal.ReadInt32(record) + ":" + BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(record, 4)), 0));
                    }
                    log("trial preset parent chain season=" + i + " depth=" + depth + " equals-own=" + Array.IndexOf(materials, material) +
                        " kinds=" + string.Join(",", values));
                    material = Pointer(material, 0x3c8);
                }
                if (material != IntPtr.Zero) throw new InvalidOperationException("Trial parent chain is too deep.");
            }
        }
        public static void AssertPresetDensityForTrial(Scene scene, string layerName, string name, float density, Action<string> log)
        {
            string root = Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOT");
            if (scene == null || scene.GetName() != "forgelink_trial_scene" || string.IsNullOrWhiteSpace(root) ||
                !File.Exists(Path.Combine(root, "new-blank-scatter-preset-density")))
                throw new InvalidOperationException("Preset density verification is restricted to the isolated scene.");
            var c = ForgeLink.Editor.NativePaintSurface.Open(scene);
            int index = Array.IndexOf(ForgeLink.Editor.NativePaintSurface.ReadLayerNames(scene), layerName);
            if (index < 1) throw new InvalidOperationException("Trial preset layer is unavailable.");
            IntPtr first = Pointer(IntPtr.Add(c.NativeScene, 0x999f0), 0);
            if (!Readable(first, c.Layers * 8)) throw new InvalidOperationException("Trial layer list is unavailable.");
            IntPtr info = Marshal.ReadIntPtr(first, index * 8);
            int wanted = FindTrialFloraId(c.Image, name);
            for (int season = 0; season < 4; season++)
            {
                IntPtr material = Pointer(info, 8 + season * 8); var seen = new System.Collections.Generic.HashSet<IntPtr>();
                bool found = false;
                while (material != IntPtr.Zero && seen.Count < 8)
                {
                    if (!seen.Add(material) || !Readable(material, 0x3d0)) throw new InvalidOperationException("Trial preset inheritance is invalid.");
                    long start = Pointer(material, 0x360).ToInt64(), end = Pointer(material, 0x368).ToInt64();
                    if (end < start || (end - start) % 8 != 0 || end - start > 1024 ||
                        (end > start && !Readable(new IntPtr(start), checked((int)(end - start)))))
                        throw new InvalidOperationException("Trial preset plant list is invalid.");
                    for (long pos = start; pos < end; pos += 8)
                    {
                        IntPtr record = Marshal.ReadIntPtr(new IntPtr(pos));
                        if (!Readable(record, 0x48)) throw new InvalidOperationException("Trial preset plant record is unreadable.");
                        if (Marshal.ReadInt32(record) != wanted) continue;
                        float actual = BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(record, 4)), 0);
                        if (Math.Abs(actual - density) > .0001f) throw new InvalidOperationException("Preset inherited density differs in season " + season);
                        found = true; break;
                    }
                    if (found || end > start) break;
                    material = Pointer(material, 0x3c8);
                }
                if (!found) throw new InvalidOperationException("Preset inherited plant was not found in season " + season);
            }
            log("trial preset effective density " + name + "=" + density + " in all four seasons");
        }
        private static int InvestigateEditorLayerAddition(Scene scene, string template, string label, bool refresh, Action<string> log)
        {
            if (scene.GetName() != "forgelink_trial_scene" || !((template == "rock_cliff" && label == template) ||
                (template == "flora_habitat_a" && label == "forgelink_scatter_guard")))
                throw new InvalidOperationException("Editor layer investigation is restricted to the isolated fixture.");
            Inspect(scene, _ => { }); // includes native image hash and Qt ownership checks
            IntPtr image = GetModuleHandle("TaleWorlds.Native.dll");
            IntPtr manager = Pointer(image, 0x18eebf0), terrain = Pointer(manager, 0x10d0), nativeScene = Pointer(manager, 0x10c0);
            IntPtr qt = Pointer(image, 0x18eec20), window = Pointer(qt, 0xa0), inspectors = Pointer(window, 0x118), inspector = Pointer(inspectors, 0x38);
            IntPtr vtable = Pointer(inspector, 0);
            if (nativeScene != new IntPtr(unchecked((long)scene.Pointer.ToUInt64())) || Pointer(terrain, 0x68) != nativeScene ||
                Pointer(manager, 0x460 + 0x568) != manager || vtable != IntPtr.Add(image, 0x13d9b28) ||
                Pointer(vtable, 0xf0) != IntPtr.Add(image, 0x59eac0) || ObjectThread(inspector) == IntPtr.Zero || ObjectThread(inspector) != CurrentThread())
                throw new InvalidOperationException("Editor layer investigation failed its ownership or thread checks.");
            int before = Integer(terrain, 0x78);
            if (before < 1 || before >= 15) throw new InvalidOperationException("No space remains for the trial layer.");
            using (var source = new TrialEditorString(image, template))
            using (var name = new TrialEditorString(image, label))
            {
                var lookup = (LookupLayerMaterial)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(image, 0x1dddf0), typeof(LookupLayerMaterial));
                IntPtr material = lookup(IntPtr.Zero, source.Value);
                if (material == IntPtr.Zero) throw new InvalidOperationException("Trial terrain template was not found.");
                var add = (AddEditorLayer)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(image, 0x596b60), typeof(AddEditorLayer));
                if (add(terrain, source.Value, IntPtr.Zero, name.Value, material) == IntPtr.Zero || Integer(terrain, 0x78) != before + 1)
                    throw new InvalidOperationException("Editor layer creation did not complete.");
            }
            if (refresh)
            {
                // Mirrors the editor's add-layer handler, trial only. The last
                // routine touches render state across the terrain; its effects
                // on unrelated nodes must be proven before product use.
                foreach (int rva in new[] { 0x5a1e40, 0x5a2a20 })
                    ((RefreshEditorTerrain)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(image, rva), typeof(RefreshEditorTerrain)))(inspector);
                ((RefreshEditorTerrain)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(image, 0x599c60), typeof(RefreshEditorTerrain)))(terrain);
                log("trial-only editor layer and terrain render refresh completed");
            }
            log("trial-only editor-native layer creation completed; auditing map data and rendering");
            return before;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryInfo
        {
            public IntPtr BaseAddress, AllocationBase;
            public uint AllocationProtect;
            public UIntPtr RegionSize;
            public uint State, Protect, Type;
        }
        private static bool Readable(IntPtr address, int count)
        {
            if (address == IntPtr.Zero || count < 1) return false;
            MemoryInfo info;
            if (VirtualQuery(address, out info, (UIntPtr)Marshal.SizeOf(typeof(MemoryInfo))) == UIntPtr.Zero ||
                info.State != 0x1000 || (info.Protect & 0x101) != 0) return false;
            ulong start = (ulong)address.ToInt64(), region = (ulong)info.BaseAddress.ToInt64(), size = info.RegionSize.ToUInt64();
            return start >= region && start - region <= size && (ulong)count <= size - (start - region);
        }
        private static bool Writable(IntPtr address, int count)
        {
            MemoryInfo info;
            if (!Readable(address, count) || VirtualQuery(address, out info, (UIntPtr)Marshal.SizeOf(typeof(MemoryInfo))) == UIntPtr.Zero) return false;
            uint protect = info.Protect & 0xff;
            return protect == 0x04 || protect == 0x08 || protect == 0x40 || protect == 0x80;
        }
        private static IntPtr Pointer(IntPtr owner, int offset)
        {
            IntPtr p = IntPtr.Add(owner, offset);
            if (!Readable(p, IntPtr.Size)) throw new InvalidOperationException("Native pointer field is unreadable at +0x" + offset.ToString("X"));
            return Marshal.ReadIntPtr(p);
        }
        private static int Integer(IntPtr owner, int offset)
        {
            IntPtr p = IntPtr.Add(owner, offset);
            if (!Readable(p, 4)) throw new InvalidOperationException("Native integer field is unreadable at +0x" + offset.ToString("X"));
            return Marshal.ReadInt32(p);
        }
        private static string Address(IntPtr p) { return "0x" + p.ToInt64().ToString("X"); }
        private static string Relative(IntPtr p, IntPtr image, int imageSize)
        {
            long value = p.ToInt64() - image.ToInt64();
            return value >= 0 && value < imageSize ? "0x" + value.ToString("X") : "outside native image";
        }
        public static void Inspect(Scene scene, Action<string> log)
        {
            if (IntPtr.Size != 8) throw new InvalidOperationException("Expected x64.");
            IntPtr image = GetModuleHandle("TaleWorlds.Native.dll");
            ProcessModule native = null;
            foreach (ProcessModule module in Process.GetCurrentProcess().Modules)
                if (module.BaseAddress == image) { native = module; break; }
            if (native == null) throw new InvalidOperationException("Native editor image not loaded.");
            string hash;
            using (var sha = SHA256.Create()) using (var file = File.OpenRead(native.FileName))
                hash = BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
            if (hash != SupportedHash) throw new InvalidOperationException("Unsupported native editor hash: " + hash);
            Vec2i nodes; float size; int layers, version;
            scene.GetTerrainData(out nodes, out size, out layers, out version);
            log("terrain: nodes=" + nodes.X + "x" + nodes.Y + "; nodeSize=" + size + "; layers=" + layers + "; version=" + version);
            IntPtr manager = Pointer(image, 0x18eebf0);
            if (!Readable(manager, 0x1d00)) throw new InvalidOperationException("Candidate manager is not readable.");
            IntPtr terrain = Pointer(manager, 0x10d0), nativeScene = Pointer(manager, 0x10c0);
            IntPtr terrainOwner = Pointer(terrain, 0x68), controllerOwner = Pointer(manager, 0x460 + 0x568);
            log("owners: scene=" + Address(new IntPtr(unchecked((long)scene.Pointer.ToUInt64()))) + "; native=" + Address(nativeScene)
                + "; terrainOwnerMatches=" + (terrainOwner == nativeScene) + "; controllerOwnerMatches=" + (controllerOwner == manager)
                + "; nativeLayerCount=" + Integer(terrain, 0x78));
            IntPtr qt = Pointer(image, 0x18eec20);
            IntPtr window = Pointer(qt, 0xa0), inspectors = Pointer(window, 0x118), inspector = Pointer(inspectors, 0x38);
            IntPtr vtable = Pointer(inspector, 0), slot = Pointer(vtable, 0xf0);
            log("Qt chain: qt=" + Address(qt) + "; inspector=" + Address(inspector) + "; vtable=" + Relative(vtable, image, native.ModuleMemorySize)
                + "; slotF0=" + Relative(slot, image, native.ModuleMemorySize));
            log("editor fields: tool=" + Integer(manager, 0x1130) + "; dtBits=" + Integer(manager, 0x2d4)
                + "; selectedLayer=" + Integer(manager, 0x11c8));
        }
        public static void PaintOne(Scene scene, Action<string> log)
        { RunBrush(scene, log, 2, 0, 0.6f, 8, 150, 150, 8); }
        public static void EraseOne(Scene scene, Action<string> log)
        { RunBrush(scene, log, 2, 1, 0.6f, 3, 150, 150, 8); }
        public static void PaintAt(Scene scene, float x, float y, int slot, Action<string> log, Action whileConfigured = null)
        { RunBrush(scene, log, slot, 0, 0.6f, 8, x, y, 8, whileConfigured); }
        public static void TouchBlankLayerAt(Scene scene, float x, float y, int slot, Action<string> log)
        { RunBrush(scene, log, slot, 1, 0.6f, 1, x, y, 1); }
        // Development-only experiment: the 1.5.7 height branch is not used by
        // the product until a copied-scene save/reopen has been verified.
        public static void RaiseAt(Scene scene, float x, float y, Action<string> log)
        { RunBrush(scene, log, 0, 0, 0.2f, 2, x, y, 8); }
        // Test-only: inject an editor-thread action between two native dabs.
        public static void RaiseInterleaved(Scene scene, float x, float y, Action betweenDabs, Action<string> log)
        { RunBrush(scene, log, 0, 0, 0.2f, 2, x, y, 8, null, 0, betweenDabs); }
        public static void LowerAt(Scene scene, float x, float y, Action<string> log)
        { RunBrush(scene, log, 0, 1, 0.2f, 2, x, y, 8); }
        // Experiment only: restore exactly the samples changed by one stroke,
        // while retaining a later stroke elsewhere on the same terrain node.
        // This does not yet expose undo to the mod or prove render-cache safety.
        public static float[][] InvestigateSparseHeightUndo(Scene scene, Action<string> log, Action<float[]> managedApply = null)
        {
            string root = Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOT");
            if (scene == null || scene.GetName() != "forgelink_trial_scene" || string.IsNullOrEmpty(root) ||
                !File.Exists(Path.Combine(root, "new-blank-height-undo")))
                throw new InvalidOperationException("Sparse height undo is restricted to the new isolated test scene.");
            var c = ForgeLink.Editor.NativePaintSurface.Open(scene);
            if (c.NodesX != 1 || c.NodesY != 1) throw new InvalidOperationException("The height undo trial requires one new terrain node.");
            int originalMin = Integer(c.Terrain, 0x154), originalMax = Integer(c.Terrain, 0x158);
            void HeightProfile(string label)
            {
                var profile = ForgeLink.Editor.NativePaintSurface.Open(scene);
                float low = BitConverter.ToSingle(BitConverter.GetBytes(Integer(profile.Terrain, 0x154)), 0);
                float high = BitConverter.ToSingle(BitConverter.GetBytes(Integer(profile.Terrain, 0x158)), 0);
                log("trial height encoding " + label + ": global=" + low + ".." + high + "; nodes=" + profile.NodesX + "x" + profile.NodesY + "; size=" + profile.NodeSize);
            }
            HeightProfile("before strokes");
            float beforeA = scene.GetTerrainHeight(new Vec2(25, 75)), beforeB = scene.GetTerrainHeight(new Vec2(75, 75));
            bool usePlan = File.Exists(Path.Combine(root, "new-blank-height-undo-plan"));
            bool conflictProbe = File.Exists(Path.Combine(root, "new-blank-height-undo-conflict"));
            if (conflictProbe && !usePlan) throw new InvalidOperationException("The height undo conflict test requires the plan.");
            var assembly = usePlan ? AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor") : null;
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance;
            var captureMethod = assembly?.GetType("ForgeLink.Editor.NativeTerrainHeight", true).GetMethod("Capture", flags);
            Func<object> captureState = () => captureMethod.Invoke(null, new object[] { scene });
            object originalState = usePlan ? captureState() : null;
            var original = CaptureEditableHeights(scene, _ => { });
            RaiseAt(scene, 25, 75, _ => { }); var afterFirst = CaptureEditableHeights(scene, _ => { });
            object firstState = usePlan ? captureState() : null;
            RaiseAt(scene, 75, 75, _ => { });
            if (conflictProbe) RaiseAt(scene, 25, 75, _ => { });
            HeightProfile("before restore");
            var afterSecond = CaptureEditableHeights(scene, _ => { }); object currentState = usePlan ? captureState() : null;
            bool guardFlora = File.Exists(Path.Combine(root, "new-blank-height-undo-guard"));
            var beforeFlora = guardFlora ? CaptureFloraDraw(scene) : null;
            if (guardFlora && !beforeFlora.Any(item => item.Layer == 1)) throw new InvalidOperationException("Height undo trial has no established guard flora.");
            string FloraKey(FloraDrawRecord item) => item.Layer + "/" + Convert.ToBase64String(item.Bytes, 0, 40) + "/" +
                BitConverter.ToInt32(item.Bytes, 48) + "/" + BitConverter.ToInt32(item.Bytes, 52);
            void DiagnoseFlora(string stage)
            {
                if (!guardFlora || !File.Exists(Path.Combine(root, "new-blank-height-undo-flora-diagnose"))) return;
                var now = CaptureFloraDraw(scene);
                var priorCounts = beforeFlora.GroupBy(FloraKey).ToDictionary(group => group.Key, group => group.Count());
                var nowCounts = now.GroupBy(FloraKey).ToDictionary(group => group.Key, group => group.Count());
                int removed = priorCounts.Sum(pair => Math.Max(0, pair.Value - (nowCounts.TryGetValue(pair.Key, out int n) ? n : 0)));
                int added = nowCounts.Sum(pair => Math.Max(0, pair.Value - (priorCounts.TryGetValue(pair.Key, out int n) ? n : 0)));
                var sample = now.FirstOrDefault(item => !priorCounts.ContainsKey(FloraKey(item)));
                var match = sample == null ? null : beforeFlora.FirstOrDefault(item => item.Layer == sample.Layer && item.X == sample.X && item.Y == sample.Y &&
                    BitConverter.ToInt32(item.Bytes, 48) == BitConverter.ToInt32(sample.Bytes, 48) && BitConverter.ToInt32(item.Bytes, 52) == BitConverter.ToInt32(sample.Bytes, 52));
                string byteChanges = match == null ? "" : string.Join(",", Enumerable.Range(0, 40).Where(index => sample.Bytes[index] != match.Bytes[index])
                    .Select(index => index + ":" + match.Bytes[index].ToString("X2") + ">" + sample.Bytes[index].ToString("X2")));
                string PrefixKey(FloraDrawRecord item) => item.Layer + "/" + Convert.ToBase64String(item.Bytes, 0, 32) + "/" +
                    BitConverter.ToInt32(item.Bytes, 48) + "/" + BitConverter.ToInt32(item.Bytes, 52);
                var oldPrefix = beforeFlora.Select(PrefixKey).OrderBy(value => value, StringComparer.Ordinal).ToArray();
                var newPrefix = now.Select(PrefixKey).OrderBy(value => value, StringComparer.Ordinal).ToArray();
                log("flora checkpoint " + stage + ": before=" + beforeFlora.Length + "; now=" + now.Length + "; removed=" + removed + "; added=" + added +
                    (sample == null ? "" : "; added example=" + sample.X + "," + sample.Y + "," + sample.Z + "/layer=" + sample.Layer + "/vector=" + BitConverter.ToInt32(sample.Bytes, 52)) +
                    (match == null ? "" : "; previousZ=" + match.Z + "; changedBytes=" + byteChanges) + "; first32MultisetUnchanged=" + oldPrefix.SequenceEqual(newPrefix));
            }
            float changedA = scene.GetTerrainHeight(new Vec2(25, 75)), changedB = scene.GetTerrainHeight(new Vec2(75, 75));
            if (changedA <= beforeA || changedB <= beforeB) throw new InvalidOperationException("The two trial height strokes did not raise their centers.");
            if (File.Exists(Path.Combine(root, "new-blank-height-undo-control")))
            {
                log("control trial kept both height strokes and did not perform undo");
                return afterSecond;
            }
            object plannedState = null;
            if (usePlan)
            {
                var boundsType = assembly.GetType("ForgeLink.Editor.AiBounds", true);
                object allowed = Activator.CreateInstance(boundsType, new object[] { 0d, 40d, -20d, 50d, 100d, 90d });
                var undoType = assembly.GetType("ForgeLink.Editor.AiTerrainHeightUndo", true);
                object record = undoType.GetMethod("Capture", flags).Invoke(null, new[] { originalState, firstState, allowed });
                try { plannedState = undoType.GetMethod("Prepare", flags).Invoke(record, new[] { currentState, allowed }); }
                catch (System.Reflection.TargetInvocationException ex) when (conflictProbe && ex.InnerException is InvalidOperationException)
                {
                    var unchanged = CaptureEditableHeights(scene, _ => { });
                    if (unchanged.Length != afterSecond.Length || unchanged.Where((values, n) => !values.SequenceEqual(afterSecond[n])).Any())
                        throw new InvalidOperationException("A rejected height undo modified the test scene.");
                    log("PASS: trial-only undo rejected a conflicting later height edit without changing the scene");
                    return afterSecond;
                }
                if (conflictProbe) throw new InvalidOperationException("A conflicting later height edit was not rejected.");
            }
            var expected = new float[afterSecond.Length][]; int restored = 0, retained = 0;
            for (int n = 0; n < original.Length; n++)
            {
                if (original[n].Length != afterFirst[n].Length || original[n].Length != afterSecond[n].Length)
                    throw new InvalidOperationException("Height undo trial sample layout changed.");
                expected[n] = (float[])afterSecond[n].Clone();
                for (int i = 0; i < original[n].Length; i++)
                {
                    if (afterFirst[n][i] != original[n][i])
                    {
                        if (afterSecond[n][i] != afterFirst[n][i]) throw new InvalidOperationException("Later trial edit overlapped the first undo target.");
                        expected[n][i] = original[n][i]; restored++;
                    }
                    else if (afterSecond[n][i] != original[n][i]) retained++;
                }
            }
            if (restored == 0 || retained == 0) throw new InvalidOperationException("Height undo trial did not establish two distinct strokes.");
            if (plannedState != null)
            {
                var frames = (Array)plannedState.GetType().GetField("Frames", flags).GetValue(plannedState);
                if (frames.Length != expected.Length) throw new InvalidOperationException("Undo plan node count differs from the trial.");
                for (int n = 0; n < frames.Length; n++)
                {
                    var values = (float[])frames.GetValue(n).GetType().GetField("Values", flags).GetValue(frames.GetValue(n));
                    if (!values.SequenceEqual(expected[n])) throw new InvalidOperationException("Undo plan did not match the verified sparse restoration.");
                }
                log("trial-only production undo plan matched the sparse height restoration");
            }
            DiagnoseFlora("after planning");
            GameEntity selection = null;
            if (File.Exists(Path.Combine(root, "new-blank-height-undo-selection")))
            {
                selection = GameEntity.CreateEmpty(scene, true, false, false);
                if (selection == null || selection.Pointer == UIntPtr.Zero) throw new InvalidOperationException("Could not create the trial selection sentinel.");
                selection.Name = "forgelink_trial_selection"; selection.EntityFlags |= EntityFlags.DontSaveToScene;
                var frame = MatrixFrame.Identity; frame.origin = new Vec3(10, 10, 30); selection.SetGlobalFrame(frame, true);
                Utilities.SelectEntities(new List<GameEntity> { selection });
                if (!selection.IsSelectedOnEditor()) throw new InvalidOperationException("Could not select the trial sentinel.");
            }
            DiagnoseFlora("after selection");
            IntPtr node = c.Get(c.Terrain, 0, 0), data = Pointer(node, 0x948), target = Pointer(c.NativeScene, 0x2c60);
            int bytes = checked(expected[0].Length * sizeof(float));
            if (Pointer(node, 0x10) != c.Terrain || !Writable(data, bytes) || !Readable(target, 0x18) ||
                !Writable(IntPtr.Add(c.NativeScene, 0x2c0c), sizeof(int)))
                throw new InvalidOperationException("Trial height undo destination is unavailable.");
            bool productRestore = File.Exists(Path.Combine(root, "new-blank-height-undo-product"));
            if (productRestore)
            {
                throw new InvalidOperationException("The experimental product undo adapter is disabled because it changed the global height encoding range.");
            }
            else if (managedApply != null)
            {
                managedApply(expected[0]);
                log("trial-only restored height samples through TerrainEditContext and its finalizer");
                HeightProfile("after managed restore");
                var refreshed = ForgeLink.Editor.NativePaintSurface.Open(scene);
                if (refreshed.NativeScene != c.NativeScene) throw new InvalidOperationException("Managed height restore changed the trial scene owner.");
                c = refreshed;
            }
            else
            {
                Marshal.Copy(expected[0], 0, data, expected[0].Length);
                DiagnoseFlora("after height memory copy");
                if (!File.Exists(Path.Combine(root, "new-blank-height-undo-no-scene-sync")))
                {
                    var copy = (CopyEditableTerrain)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0x597510), typeof(CopyEditableTerrain));
                    copy(c.Terrain, target, true, false);
                }
                else log("trial-only skipped scene terrain sync to check whether a narrower update is possible");
                DiagnoseFlora("after scene terrain sync");
                HeightProfile("after direct sparse restore");
            }
            if (File.Exists(Path.Combine(root, "new-blank-height-undo-no-global-change")) &&
                (Integer(c.Terrain, 0x154) != originalMin || Integer(c.Terrain, 0x158) != originalMax))
                throw new InvalidOperationException("Trial height undo changed the global terrain height encoding range.");
            if (!productRestore) Marshal.WriteInt32(c.NativeScene, 0x2c0c, checked(Integer(c.NativeScene, 0x2c0c) + 1));
            var actual = CaptureEditableHeights(scene, _ => { });
            if (!actual[0].SequenceEqual(expected[0])) throw new InvalidOperationException("Trial height samples did not restore as expected.");
            if (guardFlora)
            {
                DiagnoseFlora("before final guard");
                var prior = beforeFlora.Select(FloraKey).OrderBy(value => value, StringComparer.Ordinal).ToArray();
                var currentFlora = CaptureFloraDraw(scene);
                var now = currentFlora.Select(FloraKey).OrderBy(value => value, StringComparer.Ordinal).ToArray();
                if (!prior.SequenceEqual(now))
                {
                    string PrefixKey(FloraDrawRecord item) => item.Layer + "/" + Convert.ToBase64String(item.Bytes, 0, 32) + "/" +
                        BitConverter.ToInt32(item.Bytes, 48) + "/" + BitConverter.ToInt32(item.Bytes, 52);
                    if (!File.Exists(Path.Combine(root, "new-blank-height-undo-allow-flora-tail-diagnosis")) ||
                        !beforeFlora.Select(PrefixKey).OrderBy(value => value, StringComparer.Ordinal).SequenceEqual(
                            currentFlora.Select(PrefixKey).OrderBy(value => value, StringComparer.Ordinal)))
                        throw new InvalidOperationException("Height undo changed existing flora rendering records.");
                    log("trial-only diagnostic: first 32 flora record bytes retained; the last 8 changed and remain unverified");
                }
                else log("trial-only height undo preserved " + prior.Length + " existing flora records before save");
            }
            if (selection != null)
            {
                if (selection.Pointer == UIntPtr.Zero || !selection.IsSelectedOnEditor())
                    throw new InvalidOperationException("Height undo changed the editor's selected object.");
                log("trial-only height undo retained the user's selected object");
                selection.DeselectEntityOnEditor(); selection.Remove(0);
            }
            float restoredA = scene.GetTerrainHeight(new Vec2(25, 75)), retainedB = scene.GetTerrainHeight(new Vec2(75, 75));
            log("trial-only sparse height restore: restored samples=" + restored + "; retained samples=" + retained +
                "; A=" + beforeA + "/" + changedA + "/" + restoredA + "; B=" + beforeB + "/" + changedB + "/" + retainedB);
            if (Math.Abs(restoredA - beforeA) > 0.05f || Math.Abs(retainedB - changedB) > 0.05f)
                throw new InvalidOperationException("Scene height queries did not reflect the sparse restore and retained edit.");
            return expected;
        }
        public static void InvestigateHeightModeTwo(Scene scene, float x, float y, Action<string> log)
        { RunBrush(scene, log, 0, 2, 0.2f, 2, x, y, 8); }
        public static void PaintExistingFloraLayerForTrial(Scene scene, int slot, float x, float y, Action<string> log)
        {
            string root = Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOT");
            if (scene == null || scene.GetName() != "forgelink_trial_scene" || string.IsNullOrWhiteSpace(root) ||
                !File.Exists(Path.Combine(root, "new-blank-existing-flora-brush")))
                throw new InvalidOperationException("The existing-layer brush trial requires the new isolated scene.");
            RunBrush(scene, log, slot, 0, 0.6f, 8, x, y, 8);
        }
        public static void RaiseSmoothTrialPeak(Scene scene, float x, float y, Action<string> log)
        { RunBrush(scene, log, 0, 0, 0.2f, 8, x, y, 1); }
        public static void InvestigateHeightModeThree(Scene scene, float x, float y, float target, Action<string> log)
        { RunBrush(scene, log, 0, 3, 0.25f, 4, x, y, 8, null, target); }
        public static void InvestigateFloraRefresh(Scene scene, int layer, Action<string> log)
        {
            // Trial only. These whole-layer native functions can affect flora
            // outside an AI box and are deliberately not exposed by the mod.
            Inspect(scene, _ => { });
            IntPtr image = GetModuleHandle("TaleWorlds.Native.dll"), manager = Pointer(image, 0x18eebf0);
            IntPtr terrain = Pointer(manager, 0x10d0), nativeScene = Pointer(manager, 0x10c0);
            IntPtr renderer = Pointer(nativeScene, 0x780);
            if (nativeScene != new IntPtr(unchecked((long)scene.Pointer.ToUInt64())) || Pointer(terrain, 0x68) != nativeScene ||
                !Readable(renderer, 0x2390) || Pointer(renderer, 0x2168) != nativeScene || !Readable(IntPtr.Add(nativeScene, 0x2cbc), 1))
                throw new InvalidOperationException("Trial flora renderer ownership is invalid.");
            Vec2i nodes; float size; int layers, version; scene.GetTerrainData(out nodes, out size, out layers, out version);
            if (layers < 1 || layers > 15 || layer < 0 || layer >= layers) throw new InvalidOperationException("Trial flora layer is invalid.");
            var clear = (ClearFloraDraw)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(image, 0x589750), typeof(ClearFloraDraw));
            var generate = (GenerateLayerFlora)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(image, 0x57f7b0), typeof(GenerateLayerFlora));
            var aggregate = (AggregateFlora)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(image, 0x57f0e0), typeof(AggregateFlora));
            int before = scene.GetFloraInstanceCount();
            log("starting trial-only native flora generation for layer " + layer + "; whole-scene effects remain unverified");
            for (int i = 0; i < layers; i++) clear(IntPtr.Add(renderer, 0x88), i);
            generate(renderer, terrain, layer, false);
            aggregate(renderer, terrain, layers, Marshal.ReadByte(nativeScene, 0x2cbc) != 0);
            log("trial-only native flora generation returned: instances before=" + before + "; after=" + scene.GetFloraInstanceCount());
        }
        public static void InvestigateSingleFloraLayerRefresh(Scene scene, int layer, Action<string> log)
        {
            // Test-only: unlike the earlier probe, do not explicitly clear any
            // other layer. This is not exposed to user scenes.
            var c = ForgeLink.Editor.NativePaintSurface.Open(scene);
            IntPtr renderer = Pointer(c.NativeScene, 0x780);
            if (!Readable(renderer, 0x2390) || Pointer(renderer, 0x2168) != c.NativeScene ||
                layer < 0 || layer >= c.Layers || !Readable(IntPtr.Add(c.NativeScene, 0x2cbc), 1))
                throw new InvalidOperationException("Single-layer flora renderer ownership is invalid.");
            var generate = (GenerateLayerFlora)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0x57f7b0), typeof(GenerateLayerFlora));
            var aggregate = (AggregateFlora)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0x57f0e0), typeof(AggregateFlora));
            generate(renderer, c.Terrain, layer, false);
            aggregate(renderer, c.Terrain, c.Layers, Marshal.ReadByte(c.NativeScene, 0x2cbc) != 0);
            log("trial-only single-layer flora regeneration returned; outside effects are not established");
        }
        public static void GenerateExistingFloraLayerForTrial(Scene scene, int layer, Action<string> log)
        {
            string root = Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOT");
            if (scene == null || scene.GetName() != "forgelink_trial_scene" || string.IsNullOrWhiteSpace(root) ||
                !File.Exists(Path.Combine(root, "new-blank-existing-flora-generate")))
                throw new InvalidOperationException("The existing-layer generator is restricted to the isolated trial scene.");
            var c = ForgeLink.Editor.NativePaintSurface.Open(scene);
            IntPtr renderer = Pointer(c.NativeScene, 0x780);
            if (!Readable(renderer, 0x2390) || Pointer(renderer, 0x2168) != c.NativeScene || layer != 1 || layer >= c.Layers)
                throw new InvalidOperationException("The trial flora renderer or layer is unavailable.");
            var generate = (GenerateLayerFlora)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0x57f7b0), typeof(GenerateLayerFlora));
            generate(renderer, c.Terrain, layer, false);
            log("trial-only existing-layer generator returned; its pending and rendered effects still require inspection");
        }
        public static void RebindLayerMaterialForTrial(Scene scene, int layer, Action<string> log)
        {
            string root = Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOT");
            if (scene == null || scene.GetName() != "forgelink_trial_scene" || string.IsNullOrEmpty(root) ||
                !File.Exists(Path.Combine(root, "new-blank-flora-api-rebind")))
                throw new InvalidOperationException("Layer rebind is restricted to the isolated trial.");
            var c = ForgeLink.Editor.NativePaintSurface.Open(scene);
            if (layer != c.Layers - 1) throw new InvalidOperationException("The trial target must be the new layer.");
            IntPtr first = Pointer(IntPtr.Add(c.NativeScene, 0x999f0), 0);
            IntPtr info = Pointer(first, layer * IntPtr.Size);
            int season = Integer(c.NativeScene, 0x3504);
            if (season < 0 || season > 3) throw new InvalidOperationException("Trial season is invalid.");
            IntPtr material = Pointer(info, 8 + season * IntPtr.Size);
            IntPtr layerObject = Pointer(c.Terrain, 0x80 + layer * IntPtr.Size);
            IntPtr bindAddress = Pointer(Pointer(layerObject, 0), 8);
            if (bindAddress != IntPtr.Add(c.Image, 0x921110)) throw new InvalidOperationException("Trial layer bind method differs.");
            ((BindLayerMaterial)Marshal.GetDelegateForFunctionPointer(bindAddress, typeof(BindLayerMaterial)))(layerObject, material, layer);
            log("trial-only rebound the configured target material without finalizing other flora");
        }
        internal sealed class ScratchFloraCounts
        {
            public int Rendered, Pending, TargetRendered, TargetPending;
        }
        public static ScratchFloraCounts GenerateScratchFloraForTrial(Scene scene, Action<string> log, string name = "flora_grass_a_non_shadow")
        {
            string root = Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOT");
            if (scene == null || scene.GetName() != "forgelink_trial_scene" || string.IsNullOrWhiteSpace(root) ||
                !File.Exists(Path.Combine(root, "new-blank-existing-flora-scratch")))
                throw new InvalidOperationException("Scratch flora generation is restricted to the isolated trial scene.");
            var c = ForgeLink.Editor.NativePaintSurface.Open(scene);
            IntPtr renderer = Pointer(c.NativeScene, 0x780), allocator = Pointer(c.Image, 0x18faa48);
            if (!Readable(renderer, 0x2390) || Pointer(renderer, 0x2168) != c.NativeScene || !Readable(allocator, 8) ||
                !Readable(IntPtr.Add(c.NativeScene, 0x40dd0), 1) || c.Layers != 2)
                throw new InvalidOperationException("The isolated scratch flora renderer or terrain is unavailable.");
            int season = Marshal.ReadInt32(c.NativeScene, 0x3504), wanted = FindTrialFloraId(c.Image, name);
            if (season < 0 || season >= 4) throw new InvalidOperationException("The trial flora season is invalid.");
            IntPtr vector = IntPtr.Add(renderer, 0x2180 + season * 0x20);
            long start = Pointer(vector, 0).ToInt64(), end = Pointer(vector, 8).ToInt64(), cap = Pointer(vector, 16).ToInt64();
            if (start <= 0 || end < start || cap < end || cap - start > 1024 * 1024 || (end - start) % 8 != 0 ||
                !Readable(new IntPtr(start), checked((int)(end - start))))
                throw new InvalidOperationException("The isolated scratch flora kind vector is invalid.");
            IntPtr config = IntPtr.Zero, targetData = IntPtr.Zero;
            for (long slot = start; slot < end; slot += 8)
            {
                IntPtr kind = Marshal.ReadIntPtr(new IntPtr(slot));
                if (!Readable(kind, 0x34)) throw new InvalidOperationException("A trial flora kind is unreadable.");
                if (Marshal.ReadInt32(kind, 0x30) != 1) continue;
                IntPtr candidate = Pointer(kind, 8);
                if (!Readable(candidate, 0x48)) throw new InvalidOperationException("A trial flora configuration is unreadable.");
                if (Marshal.ReadInt32(candidate) == wanted)
                {
                    if (config != IntPtr.Zero) throw new InvalidOperationException("The scratch flora kind is ambiguous.");
                    config = candidate;
                    targetData = Pointer(kind, 0);
                }
            }
            if (config == IntPtr.Zero) throw new InvalidOperationException("The scratch flora kind was not registered on the test layer.");
            var allocate = (AllocateTrialNative)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0xdfbc80), typeof(AllocateTrialNative));
            var construct = (ConstructTrialFloraData)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0x5752e0), typeof(ConstructTrialFloraData));
            var generate = (GenerateTrialFloraData)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0x57b880), typeof(GenerateTrialFloraData));
            IntPtr memory = allocate(allocator, 0x170, 8, 3);
            if (!Writable(memory, 0x170) || construct(memory, renderer) != memory || Pointer(memory, 0x68) != renderer)
                throw new InvalidOperationException("The isolated scratch flora object could not be constructed.");
            // Test only: the scratch object is never registered in the real
            // renderer. An explicit marker enables the experimental native
            // cleanup path; it is not available to the product module.
            bool cleanup = File.Exists(Path.Combine(root, "new-blank-existing-flora-scratch-cleanup"));
            try
            {
            generate(IntPtr.Zero, memory, config, c.Terrain, 1, Marshal.ReadByte(c.NativeScene, 0x40dd0));
            var result = new ScratchFloraCounts();
            for (int which = 0; which < 2; which++)
            {
                int offset = which == 0 ? 0x80 : 0xa8;
                long first = Pointer(memory, offset).ToInt64(), last = Pointer(memory, offset + 8).ToInt64(), capacity = Pointer(memory, offset + 16).ToInt64();
                if (first == 0 && last == 0 && capacity == 0) continue;
                if (first <= 0 || last < first || capacity < last || capacity - first > 8 * 1024 * 1024 ||
                    (last - first) % 40 != 0 || (last > first && !Readable(new IntPtr(first), checked((int)(last - first)))))
                    throw new InvalidOperationException("The scratch flora results have an unsupported layout.");
                for (long item = first; item < last; item += 40)
                {
                    byte[] position = new byte[12]; Marshal.Copy(new IntPtr(item), position, 0, position.Length);
                    float x = BitConverter.ToSingle(position, 0), y = BitConverter.ToSingle(position, 4), z = BitConverter.ToSingle(position, 8);
                    if (float.IsNaN(x) || float.IsInfinity(x) || float.IsNaN(y) || float.IsInfinity(y) || float.IsNaN(z) || float.IsInfinity(z))
                        throw new InvalidOperationException("The scratch flora position is invalid.");
                    bool target = Math.Sqrt((x - 50) * (x - 50) + (y - 80) * (y - 80)) <= 10;
                    if (which == 0) { result.Rendered++; if (target) result.TargetRendered++; }
                    else { result.Pending++; if (target) result.TargetPending++; }
                }
            }
            log("trial-only scratch flora generated for " + name + ": rendered=" + result.Rendered + ", pending=" + result.Pending +
                ", target=" + result.TargetRendered + "/" + result.TargetPending);
            if (File.Exists(Path.Combine(root, "new-blank-scratch-append-save")))
            {
                if (!cleanup || name != "flora_grass_a_non_shadow" || result.Pending != 0 || !Readable(targetData, 0x170) ||
                    !Writable(IntPtr.Add(targetData, 0x161), 1))
                    throw new InvalidOperationException("The trial scratch append requires its one supported empty candidate queue.");
                IntPtr source = IntPtr.Add(memory, 0x80), destination = IntPtr.Add(targetData, 0x80);
                long sf = Pointer(source, 0).ToInt64(), se = Pointer(source, 8).ToInt64();
                long df = Pointer(destination, 0).ToInt64(), de = Pointer(destination, 8).ToInt64();
                if (de < df || (de - df) % 40 != 0 || (de > df && !Readable(new IntPtr(df), checked((int)(de - df)))))
                    throw new InvalidOperationException("The trial target flora vector is invalid.");
                bool IsTarget(long address)
                {
                    float x = BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(new IntPtr(address), 0)), 0);
                    float y = BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(new IntPtr(address), 4)), 0);
                    return Math.Sqrt((x - 50) * (x - 50) + (y - 80) * (y - 80)) <= 10;
                }
                for (long item = df; item < de; item += 40)
                    if (IsTarget(item)) throw new InvalidOperationException("The trial target was not empty before appending.");
                var append = (AppendTrialFlora)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0x58c020), typeof(AppendTrialFlora));
                int appended = 0;
                for (long item = sf; item < se; item += 40) if (IsTarget(item))
                {
                    append(destination, Pointer(destination, 8), new IntPtr(item), new IntPtr(item + 40));
                    appended++;
                }
                ((DestroyTrialFloraData)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0x575970), typeof(DestroyTrialFloraData)))(targetData);
                Marshal.WriteByte(targetData, 0x161, 0);
                if (appended != result.TargetRendered || appended == 0) throw new InvalidOperationException("The trial append count differs.");
                log("trial-only appended " + appended + " scratch placements to the empty target area");
            }
            return result;
            }
            finally
            {
                if (cleanup)
                {
                    var clear = (DestroyTrialFloraData)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0x575970), typeof(DestroyTrialFloraData));
                    var destroy = (DestroyTrialFloraData)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0x5754c0), typeof(DestroyTrialFloraData));
                    var free = (FreeTrialNative)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0xdfc900), typeof(FreeTrialNative));
                    clear(memory);
                    destroy(memory);
                    free(allocator, memory, 0);
                }
            }
        }
        public static void SetTrialFloraLayerFlag(Scene scene, int layer, Action<string> log)
        {
            if (scene.GetName() != "forgelink_trial_scene") throw new InvalidOperationException("Flora flag investigation requires the new isolated test scene.");
            var c = ForgeLink.Editor.NativePaintSurface.Open(scene);
            if (layer != c.Layers - 1) throw new InvalidOperationException("Only the freshly added trial layer may be changed.");
            IntPtr vector = IntPtr.Add(c.NativeScene, 0x999f0);
            long first = Pointer(vector, 0).ToInt64(), end = Pointer(vector, 8).ToInt64();
            if (first <= 0 || end - first != c.Layers * 8L || !Readable(new IntPtr(first), c.Layers * 8))
                throw new InvalidOperationException("Trial layer metadata is unavailable.");
            IntPtr info = Marshal.ReadIntPtr(new IntPtr(first + layer * 8L));
            var values = new IntPtr[4];
            for (int season = 0; season < values.Length; season++)
            {
                values[season] = Pointer(info, 8 + season * 8);
                if (!Readable(values[season], 0x3d0) || !Writable(IntPtr.Add(values[season], 0x381), 1))
                    throw new InvalidOperationException("Trial flora flag is unavailable.");
                for (int oldLayer = 0; oldLayer < layer; oldLayer++)
                {
                    IntPtr old = Marshal.ReadIntPtr(new IntPtr(first + oldLayer * 8L));
                    for (int oldSeason = 0; oldSeason < 4; oldSeason++)
                        if (values[season] == Pointer(old, 8 + oldSeason * 8))
                            throw new InvalidOperationException("The trial flora flag shares a material with an old layer.");
                }
            }
            int current = Integer(c.NativeScene, 0x3504);
            if (current < 0 || current > 3) throw new InvalidOperationException("Trial season is invalid.");
            IntPtr layerObject = Pointer(c.Terrain, 0x80 + layer * 8);
            IntPtr bindAddress = Pointer(Pointer(layerObject, 0), 8);
            if (bindAddress != IntPtr.Add(c.Image, 0x921110)) throw new InvalidOperationException("Trial layer binding is unavailable.");
            foreach (IntPtr value in values) Marshal.WriteByte(value, 0x381, 1);
            ((BindLayerMaterial)Marshal.GetDelegateForFunctionPointer(bindAddress, typeof(BindLayerMaterial)))(layerObject, values[current], layer);
            int dirty = Integer(c.NativeScene, 0x2c0c);
            if (dirty == int.MaxValue || !Writable(IntPtr.Add(c.NativeScene, 0x2c0c), 4)) throw new InvalidOperationException("Trial dirty counter is invalid.");
            Marshal.WriteInt32(c.NativeScene, 0x2c0c, dirty + 1);
            log("trial-only enabled Flora Layer on the new layer for all four seasons");
        }
        public static bool TrialFloraLayerFlag(Scene scene, int layer)
        {
            return TrialFloraLayerFlags(scene, layer).All(value => value == 1);
        }

        // Exercise the same density controls as the native editor on the
        // freshly generated trial scene only; never drive the user's desktop.
        public static void SetTrialFloraDensities(Scene scene, int layer, Action<string> log)
        {
            string root = Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOT");
            if (scene == null || scene.GetName() != "forgelink_trial_scene" || string.IsNullOrWhiteSpace(root) ||
                !File.Exists(Path.Combine(root, "new-blank-flora-ui-density")))
                throw new InvalidOperationException("Density control testing is restricted to the isolated new test scene.");
            var c = ForgeLink.Editor.NativePaintSurface.Open(scene);
            IntPtr list = IntPtr.Add(c.Inspector, 0x428);
            IntPtr listStart = Pointer(list, 0);
            if (layer < 1 || layer >= c.Layers || !Readable(listStart, c.Layers * 8)) throw new InvalidOperationException("The trial layer list is unavailable.");
            IntPtr set = Marshal.ReadIntPtr(IntPtr.Add(listStart, layer * 8));
            if (!Readable(set, 0xd8) || Marshal.ReadInt32(set, 0x90) != layer) throw new InvalidOperationException("The trial layer inspector differs.");
            for (int season = 0; season < 4; season++)
            {
                IntPtr inspector = Pointer(set, 0xb0 + season * 8), rows = Pointer(inspector, 0x138), material = Pointer(inspector, 0x148);
                long start = Pointer(rows, 0x10).ToInt64(), end = Pointer(rows, 0x18).ToInt64();
                long materials = Pointer(material, 0x360).ToInt64(), materialsEnd = Pointer(material, 0x368).ToInt64();
                if (start <= 0 || end - start != 3 * 0x78L || materials <= 0 || materialsEnd - materials != 16 ||
                    !Readable(new IntPtr(start), 3 * 0x78) || !Readable(new IntPtr(materials), 16))
                    throw new InvalidOperationException("The trial's two editable plant rows are unavailable.");
                for (int index = 0; index < 2; index++)
                {
                    IntPtr row = new IntPtr(start + index * 0x78L);
                    IntPtr record = Pointer(row, 0x58), expected = Marshal.ReadIntPtr(new IntPtr(materials + index * 8));
                    IntPtr variable = Pointer(row, 8), spin = Pointer(variable, 0x50);
                    if (record != expected || !Readable(record, 0x48) || !Readable(variable, 0x58) ||
                        Pointer(variable, 0) != IntPtr.Add(c.Image, 0x14793a0) || !Readable(spin, 8) || ObjectThread(spin) != CurrentThread())
                        throw new InvalidOperationException("The trial density control is not bound to the expected flora record.");
                    double before = BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(record, 4)), 0);
                    if (Math.Abs(SpinValue(spin) - before) > .0001) throw new InvalidOperationException("The trial density control and configuration differ.");
                    double wanted = index == 0 ? 70 : 15;
                    SetSpinValue(spin, wanted);
                    log("trial density result season=" + season + "; index=" + index + "; widget=" + SpinValue(spin) +
                        "; record=" + BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(record, 4)), 0));
                    if (Math.Abs(SpinValue(spin) - wanted) <= .0001 &&
                        Math.Abs(BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(record, 4)), 0) - wanted) > .0001 &&
                        File.Exists(Path.Combine(root, "new-blank-flora-ui-density-local")))
                    {
                        var change = (ChangeTrialFloraRow)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0xaeddd0), typeof(ChangeTrialFloraRow));
                        int changed = change(row, variable);
                        log("trial invoked native flora row value update without global commit; result=" + changed + "; record=" +
                            BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(record, 4)), 0));
                    }
                    else if (Math.Abs(SpinValue(spin) - wanted) <= .0001 &&
                        Math.Abs(BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(record, 4)), 0) - wanted) > .0001 &&
                        File.Exists(Path.Combine(root, "new-blank-flora-ui-density-commit")))
                    {
                        var change = (ChangeTrialFloraValue)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0xaee750), typeof(ChangeTrialFloraValue));
                        byte changed = change(rows, variable);
                        log("trial invoked native flora row commit; result=" + changed + "; record=" +
                            BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(record, 4)), 0));
                    }
                    if (Math.Abs(SpinValue(spin) - wanted) > .0001 ||
                        Math.Abs(BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(record, 4)), 0) - wanted) > .0001)
                        throw new InvalidOperationException("The editor did not apply the requested trial density.");
                    log("trial native density control updated season=" + season + "; index=" + index + "; " + before + " -> " + wanted);
                }
            }
        }

        // Only inspect the newly created layer's native editor objects. The
        // panel itself is not opened and no Qt input is synthesized.
        public static void InspectFloraLayerInspector(Scene scene, int layer, Action<string> log)
        {
            string root = Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOT");
            if (scene == null || scene.GetName() != "forgelink_trial_scene" || string.IsNullOrWhiteSpace(root) ||
                !File.Exists(Path.Combine(root, "new-blank-inspect-flora-ui")))
                throw new InvalidOperationException("Layer inspector inspection is restricted to the new isolated scene.");
            var c = ForgeLink.Editor.NativePaintSurface.Open(scene);
            if (layer < 1 || layer != c.Layers - 1 || !Readable(c.Inspector, 0x448))
                throw new InvalidOperationException("The new layer inspector is unavailable.");
            IntPtr list = IntPtr.Add(c.Inspector, 0x428);
            long first = Pointer(list, 0).ToInt64(), end = Pointer(list, 8).ToInt64(), capacity = Pointer(list, 16).ToInt64();
            if (first <= 0 || end - first != c.Layers * 8L || capacity < end || capacity - first > 32L * 8 ||
                !Readable(new IntPtr(first), c.Layers * 8)) throw new InvalidOperationException("The layer inspector list has an unsupported layout.");
            IntPtr set = Marshal.ReadIntPtr(new IntPtr(first + layer * 8L));
            IntPtr layerVector = IntPtr.Add(c.NativeScene, 0x999f0), layerStart = Pointer(layerVector, 0);
            if (!Readable(set, 0xd8) || Pointer(set, 0) != IntPtr.Add(c.Image, 0x14170c0) || Marshal.ReadInt32(set, 0x90) != layer ||
                !Readable(layerStart, c.Layers * 8) || Pointer(set, 0xd0) != Marshal.ReadIntPtr(layerStart, layer * 8))
                throw new InvalidOperationException("The layer inspector does not own the expected layer.");
            byte initialized = Marshal.ReadByte(set, 0xa0);
            var constructed = new bool[4];
            for (int i = 0; i < 4; i++)
            {
                IntPtr inspector = Pointer(set, 0xb0 + i * 8);
                constructed[i] = inspector != IntPtr.Zero;
                if (constructed[i] && (!Readable(inspector, 0x150) || Pointer(inspector, 0) != IntPtr.Add(c.Image, 0x142ed50) ||
                    Pointer(inspector, 0x140) != set)) throw new InvalidOperationException("A seasonal layer inspector has an unexpected owner.");
            }
            log("layer inspector graph verified: initialized=" + initialized + "; seasonal inspectors=" + string.Join(",", constructed));
            if (File.Exists(Path.Combine(root, "new-blank-init-flora-ui")))
            {
                if (initialized != 0 || constructed.Any(value => value) || !Writable(IntPtr.Add(set, 0xa0), 1))
                    throw new InvalidOperationException("The target layer inspector is not in the expected uninitialized state.");
                IntPtr widget = Pointer(set, 0xd8);
                if (!Readable(widget, 8) || ObjectThread(widget) != CurrentThread())
                    throw new InvalidOperationException("The target layer widget is unavailable on the Qt thread.");
                bool hiddenBefore = IsHidden(widget);
                ((RefreshEditorTerrain)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0x92c400), typeof(RefreshEditorTerrain)))(set);
                // Mirror the native double-click handler's initialization flag,
                // without invoking the handler that shows the panel.
                Marshal.WriteByte(set, 0xa0, 1);
                if (IsHidden(widget) != hiddenBefore) throw new InvalidOperationException("Initializing the target layer changed panel visibility.");
                IntPtr info = Pointer(set, 0xd0);
                for (int i = 0; i < 4; i++)
                {
                    IntPtr inspector = Pointer(set, 0xb0 + i * 8);
                    if (!Readable(inspector, 0x150)) throw new InvalidOperationException("A seasonal inspector is unreadable.");
                    if (Pointer(inspector, 0) != IntPtr.Add(c.Image, 0x142ed50) || Pointer(inspector, 0xf0) != Pointer(info, 8 + i * 8) ||
                        Pointer(inspector, 0x100) != set || Marshal.ReadInt32(inspector, 0x110) != layer)
                        throw new InvalidOperationException("A seasonal inspector's constructor arguments have unexpected ownership.");
                    byte rowsReady = Marshal.ReadByte(inspector, 0x118);
                    if (rowsReady == 0 && File.Exists(Path.Combine(root, "new-blank-init-flora-seasons")))
                    {
                        ((RefreshEditorTerrain)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0xae6290), typeof(RefreshEditorTerrain)))(inspector);
                        rowsReady = Marshal.ReadByte(inspector, 0x118);
                        if (rowsReady != 1 || IsHidden(widget) != hiddenBefore)
                            throw new InvalidOperationException("Preparing a seasonal inspector changed panel visibility or failed to initialize.");
                    }
                    bool typeMatches = Pointer(inspector, 0) == IntPtr.Add(c.Image, 0x142ed50);
                    bool ownerMatches = rowsReady != 0 && Pointer(inspector, 0x140) == set;
                    IntPtr rows = rowsReady != 0 ? Pointer(inspector, 0x138) : IntPtr.Zero;
                    IntPtr material = rowsReady != 0 ? Pointer(inspector, 0x148) : IntPtr.Zero, expectedMaterial = Pointer(info, 8 + i * 8);
                    string detail = "uninitialized";
                    log("season " + i + " native inspector: type matches=" + typeMatches + "; owner matches=" + ownerMatches +
                        "; material matches=" + (material == expectedMaterial) + "; material empty=" + (material == IntPtr.Zero) + "; row state=" + rowsReady);
                    if (rowsReady != 0)
                    {
                        if (!typeMatches || !ownerMatches || material != expectedMaterial) throw new InvalidOperationException("An initialized seasonal inspector has an unexpected type, owner, or material.");
                        if (!Readable(rows, 0x48)) throw new InvalidOperationException("The seasonal flora row container is unreadable.");
                        long start = Pointer(rows, 0x10).ToInt64(), endRows = Pointer(rows, 0x18).ToInt64(), cap = Pointer(rows, 0x20).ToInt64();
                        if (start <= 0 || endRows < start || cap < endRows || cap - start > 1024 * 1024 || (endRows - start) % 0x78 != 0 ||
                            !Readable(new IntPtr(start), checked((int)(endRows - start))))
                            throw new InvalidOperationException("The initialized flora rows have an unsupported layout.");
                        detail = ((endRows - start) / 0x78) + " rows";
                        if (endRows - start >= 0x78)
                            detail += "; last row unbound=" + (Marshal.ReadIntPtr(new IntPtr(endRows - 0x20)) == IntPtr.Zero);
                    }
                    log("season " + i + ": row state=" + rowsReady + "; " + detail +
                        "; material matches=" + (material == expectedMaterial) + "; material empty=" + (material == IntPtr.Zero));
                }
                if (File.Exists(Path.Combine(root, "new-blank-init-flora-seasons")))
                    log("PASS: all four isolated seasonal flora inspectors initialized without opening the layer panel");
                if (File.Exists(Path.Combine(root, "new-blank-flora-ui-add")))
                    AddTrialInspectorFlora(c.Image, set, info, widget, hiddenBefore, log);
                log("PASS: isolated flora inspectors initialized without opening the layer panel");
            }
            log("PASS: isolated target layer inspector ownership was inspected without opening its panel");
        }

        // Isolated experiment only: use the same native insertion routine as
        // the editor's flora row. This is not exposed to real user scenes.
        private static void AddTrialInspectorFlora(IntPtr image, IntPtr set, IntPtr info, IntPtr widget, bool wasHidden, Action<string> log)
        {
            string root = Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOT");
            if (string.IsNullOrWhiteSpace(root) || !File.Exists(Path.Combine(root, "new-blank-scene")) ||
                !File.Exists(Path.Combine(root, "new-blank-flora-ui-add")) ||
                !File.Exists(Path.Combine(root, "new-blank-init-flora-seasons")))
                throw new InvalidOperationException("Inspector insertion is restricted to the isolated trial scene.");
            var kinds = new[] { "flora_grass_a_non_shadow", "flora_green__mix" };
            var ids = kinds.Select(name => FindTrialFloraId(image, name)).ToArray();
            var add = (AddInspectorFlora)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(image, 0x92c8f0), typeof(AddInspectorFlora));
            var rebuild = (RefreshEditorTerrain)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(image, 0x92cae0), typeof(RefreshEditorTerrain));
            var materials = new HashSet<IntPtr>();
            for (int season = 0; season < 4; season++)
            {
                IntPtr inspector = Pointer(set, 0xb0 + season * 8), material = Pointer(info, 8 + season * 8);
                if (!materials.Add(material) || !Readable(inspector, 0x150) || Marshal.ReadByte(inspector, 0x118) != 1 ||
                    Pointer(inspector, 0x140) != set || Pointer(inspector, 0x148) != material || !Readable(material, 0x378))
                    throw new InvalidOperationException("The trial seasons do not have independently initialized materials.");
                if (Pointer(material, 0x360) != Pointer(material, 0x368))
                    throw new InvalidOperationException("The trial layer unexpectedly already has flora records.");
            }
            for (int kind = 0; kind < kinds.Length; kind++)
            {
                var bytes = new byte[0x48];
                void Put(int offset, float value) { Buffer.BlockCopy(BitConverter.GetBytes(value), 0, bytes, offset, 4); }
                Buffer.BlockCopy(BitConverter.GetBytes(ids[kind]), 0, bytes, 0, 4);
                Put(4, kind == 0 ? 55 : 30);
                Buffer.BlockCopy(BitConverter.GetBytes(kind + 1), 0, bytes, 8, 4);
                Put(0x0c, 0); Put(0x10, 0); Put(0x14, 0.5f);
                for (int axis = 0; axis < 3; axis++)
                { Put(0x18 + axis * 4, kind == 0 ? 0.65f : 0.8f); Put(0x28 + axis * 4, kind == 0 ? 1f : 1.2f); Put(0x38 + axis * 4, 1); }
                Put(0x44, 1);
                IntPtr source = Marshal.AllocHGlobal(bytes.Length);
                try
                {
                    Marshal.Copy(bytes, 0, source, bytes.Length);
                    for (int season = 0; season < 4; season++)
                    {
                        IntPtr inspector = Pointer(set, 0xb0 + season * 8), rows = Pointer(inspector, 0x138), material = Pointer(inspector, 0x148);
                        if (!Readable(rows, 0x28)) throw new InvalidOperationException("The target flora rows are unreadable.");
                        long start = Pointer(rows, 0x10).ToInt64(), end = Pointer(rows, 0x18).ToInt64();
                        if (start <= 0 || end - start != (kind + 1) * 0x78L || !Readable(new IntPtr(start), checked((int)(end - start))) ||
                            Marshal.ReadIntPtr(new IntPtr(end - 0x20)) != IntPtr.Zero)
                            throw new InvalidOperationException("The target flora add row is not in the expected state.");
                        long first = Pointer(material, 0x360).ToInt64(), last = Pointer(material, 0x368).ToInt64();
                        if (last - first != kind * 8L) throw new InvalidOperationException("The target flora material changed during the trial.");
                        add(set, inspector, ids[kind], season, source);
                        long afterFirst = Pointer(material, 0x360).ToInt64(), afterLast = Pointer(material, 0x368).ToInt64();
                        if (afterFirst <= 0 || afterLast - afterFirst != (kind + 1) * 8L || !Readable(new IntPtr(afterFirst), checked((kind + 1) * 8)))
                            throw new InvalidOperationException("The native flora insertion did not append one record.");
                        IntPtr record = Marshal.ReadIntPtr(new IntPtr(afterFirst + kind * 8L));
                        if (!Readable(record, bytes.Length) || Marshal.ReadIntPtr(new IntPtr(end - 0x20)) != record)
                            throw new InvalidOperationException("The native flora row did not bind the inserted record.");
                        var actual = new byte[bytes.Length]; Marshal.Copy(record, actual, 0, actual.Length);
                        if (!actual.SequenceEqual(bytes) || IsHidden(widget) != wasHidden)
                            throw new InvalidOperationException("The native flora insertion changed its parameters or panel visibility.");
                    }
                }
                finally { Marshal.FreeHGlobal(source); }
                rebuild(set);
                if (IsHidden(widget) != wasHidden) throw new InvalidOperationException("Refreshing flora rows changed panel visibility.");
                log("trial-only inspector inserted " + kinds[kind] + " for all four seasons and rebuilt its rows");
            }
        }

        private static int FindTrialFloraId(IntPtr image, string name)
        {
            IntPtr manager = Pointer(image, 0x18eec90);
            if (!Readable(manager, 0xf0)) throw new InvalidOperationException("The native flora catalog is unavailable.");
            long start = Pointer(manager, 0xd8).ToInt64(), end = Pointer(manager, 0xe0).ToInt64(), cap = Pointer(manager, 0xe8).ToInt64();
            if (start <= 0 || end < start || cap < end || cap - start > 32768 * 8L || (end - start) % 8 != 0 ||
                !Readable(new IntPtr(start), checked((int)(end - start))))
                throw new InvalidOperationException("The native flora catalog vector is unsupported.");
            byte[] expected = System.Text.Encoding.ASCII.GetBytes(name + "\0");
            for (int index = 0; index < (end - start) / 8; index++)
            {
                IntPtr kind = Marshal.ReadIntPtr(new IntPtr(start + index * 8L));
                if (!Readable(kind, 0x18)) continue;
                IntPtr text = Pointer(kind, 0x10);
                if (!Readable(text, expected.Length)) continue;
                bool matches = true;
                for (int i = 0; i < expected.Length; i++) if (Marshal.ReadByte(text, i) != expected[i]) { matches = false; break; }
                if (matches) return index;
            }
            throw new InvalidOperationException("The trial flora resource is not present in the native catalog: " + name);
        }

        private sealed class TrialPendingFlora
        {
            public IntPtr Kind, Data, Start, End, Capacity;
            public byte[] Bytes;
        }

        // Experiment only, on a new test map. Preserve the pending vectors of
        // other layers while the managed API finalizes the new layer. Nothing
        // here is exposed to the product until its effects are established.
        public static void FinalizeFloraWithProtectedPending(Scene scene, int targetLayer, Action finalize, Action<string> log)
        {
            string root = Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOT");
            if (scene == null || scene.GetName() != "forgelink_trial_scene" || string.IsNullOrWhiteSpace(root) ||
                !File.Exists(Path.Combine(root, "new-blank-flora-scoped-finalize")))
                throw new InvalidOperationException("Protected flora finalize is restricted to the new isolated trial scene.");
            var c = ForgeLink.Editor.NativePaintSurface.Open(scene);
            IntPtr renderer = Pointer(c.NativeScene, 0x780);
            if (!Readable(renderer, 0x2390) || Pointer(renderer, 0x2168) != c.NativeScene || targetLayer != c.Layers - 1)
                throw new InvalidOperationException("Trial renderer or target flora layer is unavailable.");
            var owners = new Dictionary<IntPtr, int>(); var pending = new List<TrialPendingFlora>();
            for (int season = 0; season < 4; season++)
            {
                IntPtr vector = IntPtr.Add(renderer, 0x2180 + season * 0x20);
                long start = Pointer(vector, 0).ToInt64(), end = Pointer(vector, 8).ToInt64(), capacity = Pointer(vector, 16).ToInt64();
                if (start == 0 && end == 0 && capacity == 0) continue;
                if (start <= 0 || end < start || capacity < end || capacity - start > 1024 * 1024 || (end - start) % 8 != 0 ||
                    (end > start && !Readable(new IntPtr(start), checked((int)(end - start)))))
                    throw new InvalidOperationException("Trial flora kind vector is invalid.");
                for (long slot = start; slot < end; slot += 8)
                {
                    IntPtr kind = Marshal.ReadIntPtr(new IntPtr(slot));
                    if (!Readable(kind, 0x34)) throw new InvalidOperationException("Trial flora kind is unreadable.");
                    int layer = Marshal.ReadInt32(kind, 0x30); IntPtr data = Pointer(kind, 0);
                    if (!Readable(data, 0xc0)) throw new InvalidOperationException("Trial flora data is unreadable.");
                    if (owners.TryGetValue(data, out int owner))
                    { if (owner != layer) throw new InvalidOperationException("Trial flora layers share pending data."); continue; }
                    owners.Add(data, layer);
                    if (layer == targetLayer) continue;
                    IntPtr begin = Pointer(data, 0xa8), finish = Pointer(data, 0xb0), limit = Pointer(data, 0xb8);
                    long first = begin.ToInt64(), last = finish.ToInt64(), cap = limit.ToInt64();
                    if (first == 0 && last == 0 && cap == 0) continue;
                    if (first <= 0 || last < first || cap < last || cap - first > 16 * 1024 * 1024 || (last - first) % 40 != 0 ||
                        (last > first && !Readable(begin, checked((int)(last - first)))) || !Writable(IntPtr.Add(data, 0xb0), IntPtr.Size))
                        throw new InvalidOperationException("Trial pending flora vector is unsupported.");
                    if (last == first) continue;
                    var bytes = new byte[checked((int)(last - first))]; Marshal.Copy(begin, bytes, 0, bytes.Length);
                    pending.Add(new TrialPendingFlora { Kind = kind, Data = data, Start = begin, End = finish, Capacity = limit, Bytes = bytes });
                }
            }
            try
            {
                foreach (var item in pending) Marshal.WriteIntPtr(item.Data, 0xb0, item.Start);
                finalize();
            }
            finally
            {
                foreach (var item in pending)
                {
                    if (!Readable(item.Kind, 0x34) || Pointer(item.Kind, 0) != item.Data || !Readable(item.Data, 0xc0) ||
                        Pointer(item.Data, 0xa8) != item.Start || Pointer(item.Data, 0xb0) != item.Start || Pointer(item.Data, 0xb8) != item.Capacity ||
                        !Readable(item.Start, item.Bytes.Length) || !Writable(IntPtr.Add(item.Data, 0xb0), IntPtr.Size))
                        throw new InvalidOperationException("Trial finalize changed protected flora vector ownership.");
                    var now = new byte[item.Bytes.Length]; Marshal.Copy(item.Start, now, 0, now.Length);
                    if (!now.SequenceEqual(item.Bytes)) throw new InvalidOperationException("Trial finalize changed protected pending flora records.");
                    Marshal.WriteIntPtr(item.Data, 0xb0, item.End);
                }
            }
            log("trial-only protected finalize restored " + pending.Count + " other-layer pending vectors");
        }
        public static byte[] TrialFloraLayerFlags(Scene scene, int layer)
        {
            var c = ForgeLink.Editor.NativePaintSurface.Open(scene);
            IntPtr vector = IntPtr.Add(c.NativeScene, 0x999f0);
            long first = Pointer(vector, 0).ToInt64(), end = Pointer(vector, 8).ToInt64();
            if (layer < 0 || layer >= c.Layers || first <= 0 || end - first != c.Layers * 8L || !Readable(new IntPtr(first), c.Layers * 8))
                throw new InvalidOperationException("Trial layer metadata is unavailable after reopening.");
            IntPtr info = Marshal.ReadIntPtr(new IntPtr(first + layer * 8L));
            var flags = new byte[4];
            for (int season = 0; season < 4; season++)
            {
                IntPtr value = Pointer(info, 8 + season * 8);
                if (!Readable(IntPtr.Add(value, 0x381), 1)) throw new InvalidOperationException("Trial flora flag is unreadable.");
                flags[season] = Marshal.ReadByte(value, 0x381);
            }
            return flags;
        }
        public static void InvestigateTargetFloraLayerRefresh(Scene scene, int layer, Action<string> log)
        {
            // Test-only experiment: the general aggregate routine also appends
            // pending records from other layers. Reproduce only the current
            // season and target-layer append for a newly created test layer.
            var c = ForgeLink.Editor.NativePaintSurface.Open(scene);
            IntPtr renderer = Pointer(c.NativeScene, 0x780);
            bool rendererReady = Readable(renderer, 0x2390);
            bool sceneSeasonReady = Readable(IntPtr.Add(c.NativeScene, 0x3504), 4);
            bool sceneModeReady = Readable(IntPtr.Add(c.NativeScene, 0x2cbc), 1);
            byte mode = sceneModeReady ? Marshal.ReadByte(c.NativeScene, 0x2cbc) : (byte)255;
            log("target-only probe preflight: renderer=" + rendererReady + "; scene season=" + sceneSeasonReady +
                "; scene mode=" + mode + "; requested layer=" + layer + "; total=" + c.Layers);
            if (!rendererReady || Pointer(renderer, 0x2168) != c.NativeScene ||
                !sceneSeasonReady || !sceneModeReady || layer < 1 || layer >= c.Layers)
                throw new InvalidOperationException("Trial target-only flora generation is unavailable.");
            int season = Marshal.ReadInt32(c.NativeScene, 0x3504);
            if (season < 0 || season >= 4) throw new InvalidOperationException("Trial scene season is invalid.");
            var generate = (GenerateLayerFlora)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0x57f7b0), typeof(GenerateLayerFlora));
            var append = (AppendFlora)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0x58c020), typeof(AppendFlora));
            LogTargetFloraVectors(scene, layer, "before generation", log);
            generate(renderer, c.Terrain, layer, false);
            LogTargetFloraVectors(scene, layer, "after generation", log);
            IntPtr kinds = IntPtr.Add(renderer, 0x2180 + season * 0x20);
            long firstKind = Pointer(kinds, 0).ToInt64(), endKind = Pointer(kinds, 8).ToInt64(), capacityKind = Pointer(kinds, 16).ToInt64();
            if (firstKind <= 0 || endKind < firstKind || capacityKind < endKind || capacityKind - firstKind > 1024 * 1024 ||
                (endKind - firstKind) % 8 != 0 || (endKind > firstKind && !Readable(new IntPtr(firstKind), checked((int)(endKind - firstKind)))))
                throw new InvalidOperationException("Trial target flora kinds have an unsupported layout.");
            int matched = 0;
            for (long slot = firstKind; slot < endKind; slot += 8)
            {
                IntPtr kind = Marshal.ReadIntPtr(new IntPtr(slot));
                if (!Readable(kind, 0x34)) throw new InvalidOperationException("Trial target flora kind is unavailable.");
                if (Marshal.ReadInt32(kind, 0x30) != layer) continue;
                IntPtr data = Pointer(kind, 0);
                if (!Readable(data, 0xc0)) throw new InvalidOperationException("Trial target flora data is unavailable.");
                IntPtr vector = IntPtr.Add(data, 0x80), first = Pointer(data, 0xa8), end = Pointer(data, 0xb0);
                long startValue = first.ToInt64(), endValue = end.ToInt64();
                if (startValue == 0 && endValue == 0) { matched++; continue; }
                if (startValue <= 0 || endValue < startValue || endValue - startValue > 128L * 1024 * 1024 ||
                    (endValue - startValue) % 40 != 0 || (endValue > startValue && !Readable(first, checked((int)(endValue - startValue)))))
                    throw new InvalidOperationException("Trial target flora records have an unsupported layout.");
                append(vector, Pointer(vector, 8), first, end);
                matched++;
            }
            if (matched == 0) throw new InvalidOperationException("No target flora kinds were available for the trial.");
            LogTargetFloraVectors(scene, layer, "after target append", log);
            log("trial-only target-layer flora regeneration returned; matched kinds=" + matched);
        }
        public static void InvestigateFilteredTargetFloraRefresh(Scene scene, int layer, Action<string> log)
        {
            // Isolated trial only. Reproduce the editor's draw filtering with
            // every pending layer, then commit selected target records alone.
            var c = ForgeLink.Editor.NativePaintSurface.Open(scene);
            IntPtr renderer = Pointer(c.NativeScene, 0x780), draw = IntPtr.Add(renderer, 0x88);
            if (!Readable(renderer, 0x2390) || Pointer(renderer, 0x2168) != c.NativeScene ||
                !Readable(IntPtr.Add(c.NativeScene, 0x3504), 4) || Marshal.ReadByte(c.NativeScene, 0x2cbc) != 1 ||
                layer < 1 || layer >= c.Layers || Pointer(draw, 0) != Pointer(draw, 8))
                throw new InvalidOperationException("Trial filtered flora state is unavailable.");
            int season = Marshal.ReadInt32(c.NativeScene, 0x3504);
            if (season < 0 || season >= 4) throw new InvalidOperationException("Trial scene season is invalid.");
            var generate = (GenerateLayerFlora)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0x57f7b0), typeof(GenerateLayerFlora));
            var queue = (QueueFloraDraw)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0x588e60), typeof(QueueFloraDraw));
            var filter = (FilterFloraDraw)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0x589140), typeof(FilterFloraDraw));
            var append = (AppendFlora)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0x58c020), typeof(AppendFlora));
            var reset = (ResetFloraDraw)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(c.Image, 0x589e80), typeof(ResetFloraDraw));
            generate(renderer, c.Terrain, layer, false);
            IntPtr kinds = IntPtr.Add(renderer, 0x2180 + season * 0x20);
            long firstKind = Pointer(kinds, 0).ToInt64(), endKind = Pointer(kinds, 8).ToInt64(), capacityKind = Pointer(kinds, 16).ToInt64();
            if (firstKind <= 0 || endKind < firstKind || capacityKind < endKind || capacityKind - firstKind > 1024 * 1024 ||
                (endKind - firstKind) % 8 != 0 || (endKind > firstKind && !Readable(new IntPtr(firstKind), checked((int)(endKind - firstKind)))))
                throw new InvalidOperationException("Trial filtered flora kinds have an unsupported layout.");
            IntPtr selection = IntPtr.Zero, indices = IntPtr.Zero;
            int candidates = 0, accepted = 0;
            try
            {
                for (long slot = firstKind; slot < endKind; slot += 8)
                {
                    IntPtr kind = Marshal.ReadIntPtr(new IntPtr(slot));
                    if (!Readable(kind, 0x34)) throw new InvalidOperationException("Trial filtered flora kind is unavailable.");
                    int kindLayer = Marshal.ReadInt32(kind, 0x30);
                    if (kindLayer < 0 || kindLayer >= c.Layers) continue;
                    IntPtr data = Pointer(kind, 0);
                    if (!Readable(data, 0xe8)) throw new InvalidOperationException("Trial filtered flora data is unavailable.");
                    long first = Pointer(data, 0xa8).ToInt64(), end = Pointer(data, 0xb0).ToInt64();
                    if (first == 0 && end == 0) continue;
                    if (first <= 0 || end < first || end - first > 32L * 1024 * 1024 || (end - first) % 40 != 0 ||
                        (end > first && !Readable(new IntPtr(first), checked((int)(end - first)))))
                        throw new InvalidOperationException("Trial filtered flora placements have an unsupported layout.");
                    int count = checked((int)((end - first) / 40));
                    if (count == 0) continue;
                    IntPtr sizes = Pointer(data, 0xd0), sizeEnd = Pointer(data, 0xd8);
                    if (sizeEnd.ToInt64() - sizes.ToInt64() < count * 4L || !Readable(sizes, checked(count * 4)))
                        throw new InvalidOperationException("Trial filtered flora sizes have an unsupported layout.");
                    if ((long)candidates + count > 200000) throw new InvalidOperationException("Trial filtered flora candidate limit exceeded.");
                    for (int i = 0; i < count; i++)
                    {
                        float size = BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(sizes, i * 4)), 0);
                        if (float.IsNaN(size) || float.IsInfinity(size)) throw new InvalidOperationException("Trial filtered flora size is invalid.");
                        queue(draw, data, new IntPtr(first + i * 40L), kindLayer, size); candidates++;
                    }
                }
                if (candidates == 0) throw new InvalidOperationException("Trial filtered flora has no candidates.");
                selection = Marshal.AllocHGlobal(32); indices = Marshal.AllocHGlobal(checked(candidates * 4));
                Marshal.Copy(new byte[32], 0, selection, 32);
                Marshal.WriteIntPtr(selection, 0, indices); Marshal.WriteIntPtr(selection, 8, indices);
                Marshal.WriteIntPtr(selection, 16, IntPtr.Add(indices, candidates * 4)); Marshal.WriteInt32(selection, 24, 3);
                filter(draw, selection);
                long selectedEnd = Pointer(selection, 8).ToInt64();
                long selectedBytes = selectedEnd - indices.ToInt64();
                if (Pointer(selection, 0) != indices || selectedBytes < 0 || selectedBytes > candidates * 4L || selectedBytes % 4 != 0)
                    throw new InvalidOperationException("Trial filtered flora selection is invalid.");
                long drawStart = Pointer(draw, 0).ToInt64(), drawEnd = Pointer(draw, 8).ToInt64();
                if (drawStart <= 0 || drawEnd - drawStart != candidates * 72L || !Readable(new IntPtr(drawStart), checked(candidates * 72)))
                    throw new InvalidOperationException("Trial filtered flora draw records are invalid.");
                for (int offset = 0; offset < selectedBytes; offset += 4)
                {
                    int index = Marshal.ReadInt32(indices, offset);
                    if (index < 0 || index >= candidates) throw new InvalidOperationException("Trial flora selection index is invalid.");
                    IntPtr record = new IntPtr(drawStart + index * 72L);
                    if (Marshal.ReadInt32(record, 56) != layer) continue;
                    IntPtr data = Pointer(record, 0), destination = IntPtr.Add(data, 0x80);
                    if (!Readable(destination, 24)) throw new InvalidOperationException("Trial flora destination is unavailable.");
                    append(destination, Pointer(destination, 8), IntPtr.Add(record, 8), IntPtr.Add(record, 48)); accepted++;
                }
                log("trial-only filtered target flora generation: candidates=" + candidates + "; selected=" + (selectedBytes / 4) + "; target accepted=" + accepted);
            }
            finally
            {
                if (indices != IntPtr.Zero) Marshal.FreeHGlobal(indices);
                if (selection != IntPtr.Zero) Marshal.FreeHGlobal(selection);
                reset(draw);
            }
        }
        private static void LogTargetFloraVectors(Scene scene, int layer, string description, Action<string> log)
        {
            var records = CaptureFloraDraw(scene).Where(item => item.Layer == layer).ToArray();
            var groups = records.GroupBy(item => "S" + BitConverter.ToInt32(item.Bytes, 48) + "/V" + BitConverter.ToInt32(item.Bytes, 52).ToString("X"))
                .Select(group => group.Key + ":" + group.Count());
            int duplicates = records.GroupBy(item => Convert.ToBase64String(item.Bytes)).Sum(group => Math.Max(0, group.Count() - 1));
            Func<FloraDrawRecord, string> fullKey = item => Convert.ToBase64String(item.Bytes, 0, 48) + "/S" + BitConverter.ToInt32(item.Bytes, 48);
            Func<FloraDrawRecord, string> positionKey = item => item.X.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + "," +
                item.Y.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + "," + item.Z.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) +
                "/K" + BitConverter.ToInt64(item.Bytes, 40) + "/S" + BitConverter.ToInt32(item.Bytes, 48);
            var full = new HashSet<string>(records.Where(item => BitConverter.ToInt32(item.Bytes, 52) == 0x80).Select(fullKey));
            var positions = new HashSet<string>(records.Where(item => BitConverter.ToInt32(item.Bytes, 52) == 0x80).Select(positionKey));
            var pending = records.Where(item => BitConverter.ToInt32(item.Bytes, 52) == 0xa8).ToArray();
            log("target flora " + description + ": " + string.Join(",", groups) + "; duplicate records=" + duplicates +
                "; pending already in rendered vector: exact=" + pending.Count(item => full.Contains(fullKey(item))) +
                "; positions=" + pending.Count(item => positions.Contains(positionKey(item))));
        }
        internal sealed class FloraDrawRecord
        {
            public int Layer; public float X, Y, Z; public byte[] Bytes;
        }
        public static int CountTrialFloraKind(Scene scene, int layer, string name)
        {
            var c = ForgeLink.Editor.NativePaintSurface.Open(scene);
            int id = FindTrialFloraId(c.Image, name), count = 0;
            foreach (var item in CaptureFloraDraw(scene).Where(value => value.Layer == layer))
            {
                IntPtr kind = new IntPtr(BitConverter.ToInt64(item.Bytes, 40));
                IntPtr configuration = Pointer(kind, 8);
                if (!Readable(configuration, 4)) throw new InvalidOperationException("Trial flora kind configuration is unreadable.");
                if (Marshal.ReadInt32(configuration) == id) count++;
            }
            return count;
        }
        public static int[] CountTrialFloraKindBySeason(Scene scene, int layer, string name)
        {
            var c = ForgeLink.Editor.NativePaintSurface.Open(scene);
            int id = FindTrialFloraId(c.Image, name); var counts = new int[4];
            foreach (var item in CaptureFloraDraw(scene).Where(value => value.Layer == layer))
            {
                IntPtr kind = new IntPtr(BitConverter.ToInt64(item.Bytes, 40)), configuration = Pointer(kind, 8);
                if (!Readable(configuration, 4)) throw new InvalidOperationException("Trial flora kind configuration is unreadable.");
                int season = BitConverter.ToInt32(item.Bytes, 48);
                if (season < 0 || season > 3) throw new InvalidOperationException("Trial flora season is invalid.");
                if (Marshal.ReadInt32(configuration) == id) counts[season]++;
            }
            return counts;
        }
        public static FloraDrawRecord[] CaptureFloraDraw(Scene scene)
        {
            string trialRoot = Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOT");
            bool trace = !string.IsNullOrEmpty(trialRoot) && File.Exists(Path.Combine(trialRoot, "new-blank-flora-snapshot-trace"));
            void Trace(string message)
            {
                if (trace) File.AppendAllText(Path.Combine(trialRoot, "flora-snapshot-trace.log"), DateTime.UtcNow.ToString("O") + " " + message + "\n");
            }
            Trace("snapshot begin");
            var c = ForgeLink.Editor.NativePaintSurface.Open(scene);
            Trace("native context verified");
            IntPtr renderer = Pointer(c.NativeScene, 0x780);
            if (!Readable(renderer, 0x2390) || Pointer(renderer, 0x2168) != c.NativeScene)
                throw new InvalidOperationException("Trial flora renderer is unavailable.");
            // The common renderer path stores 40-byte placements per flora
            // kind and season, rather than in the optional renderer+0x88 list.
            // This is read-only investigation, restricted to the isolated trial.
            var records = new List<FloraDrawRecord>();
            for (int season = 0; season < 4; season++)
            {
                Trace("season " + season + " begin");
                IntPtr kinds = IntPtr.Add(renderer, 0x2180 + season * 0x20);
                long firstKind = Pointer(kinds, 0).ToInt64(), endKind = Pointer(kinds, 8).ToInt64(), capacityKind = Pointer(kinds, 16).ToInt64();
                if (firstKind == 0 && endKind == 0 && capacityKind == 0) continue;
                if (firstKind <= 0 || endKind < firstKind || capacityKind < endKind || capacityKind - firstKind > 1024 * 1024 ||
                    (endKind - firstKind) % 8 != 0 || (endKind > firstKind && !Readable(new IntPtr(firstKind), checked((int)(endKind - firstKind)))))
                    throw new InvalidOperationException("Trial flora kinds have an unsupported layout.");
                for (long slot = firstKind; slot < endKind; slot += 8)
                {
                    Trace("season " + season + " kind index " + ((slot - firstKind) / 8));
                    IntPtr kind = Marshal.ReadIntPtr(new IntPtr(slot));
                    if (!Readable(kind, 0x34)) throw new InvalidOperationException("Trial flora kind is unavailable.");
                    int layer = Marshal.ReadInt32(kind, 0x30);
                    IntPtr data = Pointer(kind, 0);
                    if (data == IntPtr.Zero && layer == 2 && !string.IsNullOrEmpty(trialRoot) &&
                        File.Exists(Path.Combine(trialRoot, "new-blank-flora-ui-guard")))
                    { Trace("uninitialized target-layer kind; no render records yet"); continue; }
                    if (!Readable(data, 0xc0)) throw new InvalidOperationException("Trial flora kind data is unavailable.");
                    foreach (int offset in new[] { 0x80, 0xa8 })
                    {
                        IntPtr vector = IntPtr.Add(data, offset);
                        long first = Pointer(vector, 0).ToInt64(), end = Pointer(vector, 8).ToInt64(), capacity = Pointer(vector, 16).ToInt64();
                        if (first == 0 && end == 0 && capacity == 0) continue;
                        if (first <= 0 || end < first || capacity < end || capacity - first > 128L * 1024 * 1024 || (end - first) % 40 != 0 ||
                            end - first > int.MaxValue || (end > first && !Readable(new IntPtr(first), checked((int)(end - first)))))
                            throw new InvalidOperationException("Trial flora placement records have an unsupported layout.");
                        if ((long)records.Count + (end - first) / 40 > 200000)
                            throw new InvalidOperationException("Trial flora snapshot exceeds the bounded record limit.");
                        Trace("layer " + layer + " vector " + offset.ToString("x") + " records " + ((end - first) / 40));
                        for (long item = first; item < end; item += 40)
                        {
                            var bytes = new byte[56]; Marshal.Copy(new IntPtr(item), bytes, 0, 40);
                            Buffer.BlockCopy(BitConverter.GetBytes(kind.ToInt64()), 0, bytes, 40, 8);
                            Buffer.BlockCopy(BitConverter.GetBytes(season), 0, bytes, 48, 4);
                            Buffer.BlockCopy(BitConverter.GetBytes(offset), 0, bytes, 52, 4);
                            float x = BitConverter.ToSingle(bytes, 0), y = BitConverter.ToSingle(bytes, 4), z = BitConverter.ToSingle(bytes, 8);
                            if (float.IsNaN(x) || float.IsInfinity(x) || float.IsNaN(y) || float.IsInfinity(y) || float.IsNaN(z) || float.IsInfinity(z))
                                throw new InvalidOperationException("Trial flora placement position is invalid.");
                            records.Add(new FloraDrawRecord { Layer = layer, X = x, Y = y, Z = z, Bytes = bytes });
                        }
                    }
                }
            }
            Trace("snapshot completed records=" + records.Count);
            return records.ToArray();
        }
        public static void InvestigateLayerRenderSync(Scene scene, Action<string> log)
        {
            // Trial only: the normal height brush uses this engine copy to
            // propagate editor data to the scene. Its wider effects on layer
            // rendering are unknown and must be checked in a copied scene.
            Inspect(scene, _ => { });
            IntPtr image = GetModuleHandle("TaleWorlds.Native.dll"), manager = Pointer(image, 0x18eebf0);
            IntPtr terrain = Pointer(manager, 0x10d0), nativeScene = Pointer(manager, 0x10c0), target = Pointer(nativeScene, 0x2c60);
            if (nativeScene != new IntPtr(unchecked((long)scene.Pointer.ToUInt64())) || Pointer(terrain, 0x68) != nativeScene || !Readable(target, 0x18))
                throw new InvalidOperationException("Trial layer render sync failed ownership checks.");
            var copy = (CopyEditableTerrain)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(image, 0x597510), typeof(CopyEditableTerrain));
            copy(terrain, target, true, false);
            log("trial-only editor-to-scene terrain sync returned");
        }
        public static void InspectNewLayerBlend(Scene scene, Action<string> log)
        {
            Inspect(scene, _ => { });
            IntPtr image = GetModuleHandle("TaleWorlds.Native.dll"), manager = Pointer(image, 0x18eebf0);
            IntPtr terrain = Pointer(manager, 0x10d0), nativeScene = Pointer(manager, 0x10c0);
            if (nativeScene != new IntPtr(unchecked((long)scene.Pointer.ToUInt64())) || Pointer(terrain, 0x68) != nativeScene)
                throw new InvalidOperationException("Trial blend inspection failed scene ownership checks.");
            int count = Integer(terrain, 0x78), index = count - 1;
            IntPtr start = Pointer(IntPtr.Add(nativeScene, 0x999f0), 0), info = Pointer(start, index * IntPtr.Size);
            var prior = new HashSet<IntPtr>();
            for (int layer = 0; layer < index; layer++)
            {
                var old = Pointer(start, layer * IntPtr.Size);
                for (int season = 0; season < 4; season++) prior.Add(Pointer(old, 8 + season * IntPtr.Size));
            }
            var unique = new HashSet<IntPtr>();
            using (var text = new TrialEditorString(image, "rock_cliff"))
            {
                var lookup = (LookupLayerMaterial)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(image, 0x1dddf0), typeof(LookupLayerMaterial));
                IntPtr template = lookup(IntPtr.Zero, text.Value);
                for (int season = 0; season < 4; season++)
                {
                    IntPtr value = Pointer(info, 8 + season * IntPtr.Size); unique.Add(value);
                    if (!Readable(value, 0x3d0)) throw new InvalidOperationException("Trial material is unreadable.");
                    log("trial blend material season=" + season + "; sharedWithOld=" + prior.Contains(value) + "; sharedWithTemplate=" + (value == template) +
                        "; ownFlags=" + Integer(value, 0x288) + "; flagsSet=" + Marshal.ReadByte(value, 0x290) +
                        "; ownHeightScale=" + BitConverter.ToSingle(BitConverter.GetBytes(Integer(value, 0x2b8)), 0) + "; heightSet=" + Marshal.ReadByte(value, 0x2c0) +
                        "; ownSmooth=" + BitConverter.ToSingle(BitConverter.GetBytes(Integer(value, 0x2c4)), 0) + "; smoothSet=" + Marshal.ReadByte(value, 0x2cc));
                }
            }
            IntPtr layerObject = Pointer(terrain, 0x80 + index * IntPtr.Size), vtable = Pointer(layerObject, 0), bind = Pointer(vtable, 8);
            log("trial blend new layer material count=" + unique.Count + "; binding RVA=0x" + (bind.ToInt64() - image.ToInt64()).ToString("X"));
        }
        public static string[] CaptureBlendSettings(Scene scene, int layers)
        {
            Inspect(scene, _ => { });
            IntPtr image = GetModuleHandle("TaleWorlds.Native.dll"), manager = Pointer(image, 0x18eebf0);
            IntPtr nativeScene = Pointer(manager, 0x10c0), terrain = Pointer(manager, 0x10d0);
            if (layers < 0 || layers > Integer(terrain, 0x78)) throw new InvalidOperationException("Trial blend layer count is invalid.");
            IntPtr start = Pointer(IntPtr.Add(nativeScene, 0x999f0), 0);
            var values = new List<string>();
            for (int layer = 0; layer < layers; layer++)
            {
                IntPtr info = Pointer(start, layer * IntPtr.Size);
                for (int season = 0; season < 4; season++)
                {
                    IntPtr material = Pointer(info, 8 + season * IntPtr.Size);
                    values.Add(EffectiveInteger(material, 0x288, 0x290) + ":" +
                        EffectiveInteger(material, 0x2b8, 0x2c0) + ":" + EffectiveInteger(material, 0x2c4, 0x2cc));
                }
            }
            return values.ToArray();
        }
        public static void ApplyTrialBlendDefaults(Scene scene, int index, Action<string> log)
        {
            if (scene.GetName() != "forgelink_trial_scene") throw new InvalidOperationException("Blend editing requires the isolated scene.");
            Inspect(scene, _ => { });
            IntPtr image = GetModuleHandle("TaleWorlds.Native.dll"), manager = Pointer(image, 0x18eebf0);
            IntPtr terrain = Pointer(manager, 0x10d0), nativeScene = Pointer(manager, 0x10c0);
            if (nativeScene != new IntPtr(unchecked((long)scene.Pointer.ToUInt64())) || Pointer(terrain, 0x68) != nativeScene || index != Integer(terrain, 0x78) - 1)
                throw new InvalidOperationException("Trial blend layer ownership is invalid.");
            IntPtr start = Pointer(IntPtr.Add(nativeScene, 0x999f0), 0), info = Pointer(start, index * IntPtr.Size);
            var targets = new HashSet<IntPtr>();
            for (int season = 0; season < 4; season++)
            {
                IntPtr value = Pointer(info, 8 + season * IntPtr.Size);
                if (!Readable(value, 0x3d0) || !Writable(IntPtr.Add(value, 0x288), 9) || !Writable(IntPtr.Add(value, 0x2b8), 0x15))
                    throw new InvalidOperationException("Trial blend target is unavailable.");
                targets.Add(value);
            }
            for (int layer = 0; layer < index; layer++)
            {
                IntPtr old = Pointer(start, layer * IntPtr.Size);
                for (int season = 0; season < 4; season++)
                {
                    IntPtr value = Pointer(old, 8 + season * IntPtr.Size); var chain = new HashSet<IntPtr>();
                    while (value != IntPtr.Zero)
                    {
                        if (!chain.Add(value) || chain.Count > 16 || !Readable(value, 0x3d0)) throw new InvalidOperationException("Old material inheritance is invalid.");
                        if (targets.Contains(value)) throw new InvalidOperationException("New material is shared with an old layer.");
                        value = Pointer(value, 0x3c8);
                    }
                }
            }
            using (var text = new TrialEditorString(image, "rock_cliff"))
            {
                var lookup = (LookupLayerMaterial)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(image, 0x1dddf0), typeof(LookupLayerMaterial));
                if (targets.Contains(lookup(IntPtr.Zero, text.Value))) throw new InvalidOperationException("New material is the shared template.");
            }
            foreach (IntPtr value in targets)
            {
                int flags = EffectiveInteger(value, 0x288, 0x290) & ~(0x10 | 0x20 | 0x200);
                Marshal.WriteInt32(value, 0x288, flags); Marshal.WriteByte(value, 0x290, 1);
                WriteFloat(value, 0x2b8, 0.6f); Marshal.WriteByte(value, 0x2c0, 1);
                WriteFloat(value, 0x2c4, 0.5f); Marshal.WriteByte(value, 0x2cc, 1);
            }
            int seasonIndex = Integer(nativeScene, 0x3504);
            if (seasonIndex < 0 || seasonIndex > 3) throw new InvalidOperationException("Trial current season is invalid.");
            IntPtr layerObject = Pointer(terrain, 0x80 + index * IntPtr.Size), bind = Pointer(Pointer(layerObject, 0), 8);
            if (bind != IntPtr.Add(image, 0x921110)) throw new InvalidOperationException("Trial layer material binding differs from the verified build.");
            ((BindLayerMaterial)Marshal.GetDelegateForFunctionPointer(bind, typeof(BindLayerMaterial)))(layerObject, Pointer(info, 8 + seasonIndex * IntPtr.Size), index);
            VerifyTrialBlendDefaults(scene, index);
            log("PASS: trial-only new-layer blend defaults applied in all seasons without editing old materials");
        }
        public static void VerifyTrialBlendDefaults(Scene scene, int index)
        {
            var values = CaptureBlendSettings(scene, index + 1);
            int smooth = BitConverter.ToInt32(BitConverter.GetBytes(0.5f), 0), height = BitConverter.ToInt32(BitConverter.GetBytes(0.6f), 0);
            foreach (string value in values.Skip(index * 4).Take(4))
            {
                string[] parts = value.Split(':'); int flags = int.Parse(parts[0]);
                if ((flags & (0x10 | 0x20 | 0x200)) != 0 || int.Parse(parts[1]) != height || int.Parse(parts[2]) != smooth)
                    throw new InvalidOperationException("Trial new-layer blend defaults do not match the screenshot.");
            }
        }
        private static int EffectiveInteger(IntPtr material, int offset, int present)
        {
            var seen = new HashSet<IntPtr>();
            for (int n = 0; n < 16; n++)
            {
                if (material == IntPtr.Zero || !seen.Add(material) || !Readable(material, 0x3d0))
                    throw new InvalidOperationException("Trial material inheritance is invalid.");
                if (Marshal.ReadByte(material, present) != 0) return Integer(material, offset);
                IntPtr parent = Pointer(material, 0x3c8);
                if (parent == IntPtr.Zero) return Integer(material, offset);
                material = parent;
            }
            throw new InvalidOperationException("Trial material inheritance is too deep.");
        }
        public static float[][] CaptureEditableHeights(Scene scene, Action<string> log)
        {
            Inspect(scene, log);
            IntPtr image = GetModuleHandle("TaleWorlds.Native.dll");
            IntPtr manager = Pointer(image, 0x18eebf0), terrain = Pointer(manager, 0x10d0), nativeScene = Pointer(manager, 0x10c0);
            if (nativeScene != new IntPtr(unchecked((long)scene.Pointer.ToUInt64())) || Pointer(terrain, 0x68) != nativeScene)
                throw new InvalidOperationException("Editable height owner differs from the copied scene.");
            Vec2i nodes; float size; int layers, version;
            scene.GetTerrainData(out nodes, out size, out layers, out version);
            if (nodes.X < 1 || nodes.Y < 1 || nodes.X > 16 || nodes.Y > 16) throw new InvalidOperationException("Unsupported height node count.");
            var get = (GetEditableNode)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(image, 0x328bd0), typeof(GetEditableNode));
            var result = new float[checked(nodes.X * nodes.Y)][];
            for (int x = 0; x < nodes.X; x++) for (int y = 0; y < nodes.Y; y++)
            {
                IntPtr node = get(terrain, x, y);
                if (!Readable(node, 0x950) || Pointer(node, 0x10) != terrain) throw new InvalidOperationException("Height node owner is invalid.");
                int width = Integer(node, 0x8b8), height = Integer(node, 0x8bc);
                if (width < 2 || height < 2 || width > 1025 || height > 1025) throw new InvalidOperationException("Height node dimensions are invalid.");
                IntPtr data = Pointer(node, 0x948); int count = checked(width * height);
                if (!Readable(data, checked(count * sizeof(float)))) throw new InvalidOperationException("Editable height samples are unreadable.");
                var values = new float[count]; Marshal.Copy(data, values, 0, count);
                foreach (float value in values) if (float.IsNaN(value) || float.IsInfinity(value) || Math.Abs(value) > 10000)
                    throw new InvalidOperationException("Editable height sample is invalid.");
                result[x * nodes.Y + y] = values;
            }
            return result;
        }
        public static void VerifyHeightBounds(Scene scene, float centerX, float centerY, float radius)
        {
            IntPtr image = GetModuleHandle("TaleWorlds.Native.dll");
            IntPtr manager = Pointer(image, 0x18eebf0), terrain = Pointer(manager, 0x10d0), nativeScene = Pointer(manager, 0x10c0);
            if (nativeScene != new IntPtr(unchecked((long)scene.Pointer.ToUInt64())) || Pointer(terrain, 0x68) != nativeScene)
                throw new InvalidOperationException("Height bounds owner differs from the copied scene.");
            Vec2i nodes; float size; int layers, version; scene.GetTerrainData(out nodes, out size, out layers, out version);
            var get = (GetEditableNode)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(image, 0x328bd0), typeof(GetEditableNode));
            for (int x = 0; x < nodes.X; x++) for (int y = 0; y < nodes.Y; y++)
            {
                if (centerX + radius < x * size || centerX - radius > (x + 1) * size ||
                    centerY + radius < y * size || centerY - radius > (y + 1) * size) continue;
                IntPtr node = get(terrain, x, y);
                if (!Readable(node, 0x950) || Pointer(node, 0x10) != terrain) throw new InvalidOperationException("Height bounds node owner is invalid.");
                int width = Integer(node, 0x8b8), height = Integer(node, 0x8bc);
                if (width < 2 || height < 2 || width > 1025 || height > 1025) throw new InvalidOperationException("Height bounds dimensions are invalid.");
                float low = BitConverter.ToSingle(BitConverter.GetBytes(Integer(node, 0x78)), 0);
                float high = BitConverter.ToSingle(BitConverter.GetBytes(Integer(node, 0x7c)), 0);
                if (float.IsNaN(low) || float.IsNaN(high) || float.IsInfinity(low) || float.IsInfinity(high) || low > high)
                    throw new InvalidOperationException("Height bounds are invalid.");
                IntPtr data = Pointer(node, 0x948); var values = new float[checked(width * height)];
                if (!Readable(data, checked(values.Length * sizeof(float)))) throw new InvalidOperationException("Height bounds samples are unreadable.");
                Marshal.Copy(data, values, 0, values.Length);
                foreach (float value in values)
                    if (float.IsNaN(value) || float.IsInfinity(value) || value < low - 0.0001f || value > high + 0.0001f)
                        throw new InvalidOperationException("Editable height exceeds node (" + x + "," + y + ") encoding bounds: value=" + value + ", bounds=" + low + ".." + high + ".");
            }
        }
        // Trial-only experiment. Expanding the local node range deliberately
        // forces the global range to change so the saved render textures can
        // be checked independently for changes outside the brush footprint.
        public static void ExpandHeightBoundsForTrial(Scene scene, float centerX, float centerY, Action<string> log)
        {
            Inspect(scene, log);
            IntPtr image = GetModuleHandle("TaleWorlds.Native.dll");
            IntPtr manager = Pointer(image, 0x18eebf0), terrain = Pointer(manager, 0x10d0), nativeScene = Pointer(manager, 0x10c0);
            IntPtr qt = Pointer(image, 0x18eec20), window = Pointer(qt, 0xa0), inspectors = Pointer(window, 0x118), inspector = Pointer(inspectors, 0x38);
            if (nativeScene != new IntPtr(unchecked((long)scene.Pointer.ToUInt64())) || Pointer(terrain, 0x68) != nativeScene ||
                ObjectThread(inspector) != CurrentThread() || CurrentThread() == IntPtr.Zero)
                throw new InvalidOperationException("Trial height-range owner or thread is invalid.");
            Vec2i nodes; float size; int layers, version; scene.GetTerrainData(out nodes, out size, out layers, out version);
            int x = (int)(centerX / size), y = (int)(centerY / size);
            var get = (GetEditableNode)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(image, 0x328bd0), typeof(GetEditableNode));
            IntPtr node = get(terrain, x, y);
            if (!Readable(node, 0x950) || !Writable(IntPtr.Add(node, 0x78), 8) || Pointer(node, 0x10) != terrain)
                throw new InvalidOperationException("Trial height-range node is invalid.");
            int width = Integer(node, 0x8b8), height = Integer(node, 0x8bc);
            if (width < 2 || height < 2 || width > 1025 || height > 1025) throw new InvalidOperationException("Trial height-range dimensions are invalid.");
            var data = Pointer(node, 0x948); var values = new float[checked(width * height)];
            if (!Readable(data, checked(values.Length * sizeof(float)))) throw new InvalidOperationException("Trial height-range samples are unreadable.");
            Marshal.Copy(data, values, 0, values.Length);
            float low = BitConverter.ToSingle(BitConverter.GetBytes(Integer(node, 0x78)), 0);
            float high = BitConverter.ToSingle(BitConverter.GetBytes(Integer(node, 0x7c)), 0);
            foreach (float value in values)
            {
                if (float.IsNaN(value) || float.IsInfinity(value) || Math.Abs(value) > 10000) throw new InvalidOperationException("Invalid trial height sample.");
                low = Math.Min(low, value - 0.01f); high = Math.Max(high, value + 0.01f);
            }
            high = Math.Max(high, 50); // Force the global encoding range to expand.
            WriteFloat(node, 0x78, low); WriteFloat(node, 0x7c, high);
            var refresh = (RefreshHeightRange)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(image, 0x591510), typeof(RefreshHeightRange));
            refresh(terrain);
            log("expanded copied node (" + x + "," + y + ") encoding range to " + low + ".." + high);
        }
        public static void VerifyGlobalHeightBounds(Scene scene, float centerX, float centerY, float radius, float slack, Action<string> log)
        {
            IntPtr image = GetModuleHandle("TaleWorlds.Native.dll");
            IntPtr manager = Pointer(image, 0x18eebf0), terrain = Pointer(manager, 0x10d0), nativeScene = Pointer(manager, 0x10c0);
            if (nativeScene != new IntPtr(unchecked((long)scene.Pointer.ToUInt64())) || Pointer(terrain, 0x68) != nativeScene)
                throw new InvalidOperationException("Global height-range owner differs from the copied scene.");
            float low = BitConverter.ToSingle(BitConverter.GetBytes(Integer(terrain, 0x154)), 0);
            float high = BitConverter.ToSingle(BitConverter.GetBytes(Integer(terrain, 0x158)), 0);
            if (float.IsNaN(low) || float.IsNaN(high) || float.IsInfinity(low) || float.IsInfinity(high) || low >= high)
                throw new InvalidOperationException("Global height range is invalid.");
            log("existing global height range=" + low + ".." + high);
            Vec2i nodes; float size; int layers, version; scene.GetTerrainData(out nodes, out size, out layers, out version);
            var get = (GetEditableNode)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(image, 0x328bd0), typeof(GetEditableNode));
            for (int x = 0; x < nodes.X; x++) for (int y = 0; y < nodes.Y; y++)
            {
                if (centerX + radius < x * size || centerX - radius > (x + 1) * size ||
                    centerY + radius < y * size || centerY - radius > (y + 1) * size) continue;
                IntPtr node = get(terrain, x, y);
                if (!Readable(node, 0x950) || Pointer(node, 0x10) != terrain) throw new InvalidOperationException("Height node owner is invalid.");
                int width = Integer(node, 0x8b8), height = Integer(node, 0x8bc);
                if (width < 2 || height < 2 || width > 1025 || height > 1025) throw new InvalidOperationException("Height dimensions are invalid.");
                IntPtr data = Pointer(node, 0x948); var values = new float[checked(width * height)];
                if (!Readable(data, checked(values.Length * sizeof(float)))) throw new InvalidOperationException("Height samples are unreadable.");
                Marshal.Copy(data, values, 0, values.Length);
                for (int i = 0; i < values.Length; i++)
                {
                    float value = values[i];
                    if (float.IsNaN(value) || float.IsInfinity(value) || value < low || value > high)
                        throw new InvalidOperationException("An affected node has a sample outside the global encoding range.");
                    double px = x * size + (i / width) * (double)size / (height - 1);
                    double py = y * size + (i % width) * (double)size / (width - 1);
                    double margin = Math.Max((double)size / (width - 1), (double)size / (height - 1)) * 2;
                    if (Math.Abs(px - centerX) <= radius + margin && Math.Abs(py - centerY) <= radius + margin &&
                        ((slack > 0 && value + slack >= high) || (slack < 0 && value + slack <= low)))
                        throw new InvalidOperationException("The brush would exceed the existing global encoding range.");
                }
            }
        }
        private static void RunBrush(Scene scene, Action<string> log, int layer, int selectedMode, float strength, int passes, float x, float y, float radius, Action whileConfigured = null, float target = 0, Action afterFirstPass = null)
        {
            // Inspect repeats the exact image hash, safe pointer reads, scene
            // dimensions and Qt ownership chain for this same main-thread tick.
            Inspect(scene, log);
            IntPtr image = GetModuleHandle("TaleWorlds.Native.dll");
            IntPtr manager = Pointer(image, 0x18eebf0), terrain = Pointer(manager, 0x10d0), nativeScene = Pointer(manager, 0x10c0);
            IntPtr scenePointer = new IntPtr(unchecked((long)scene.Pointer.ToUInt64()));
            IntPtr qt = Pointer(image, 0x18eec20), window = Pointer(qt, 0xa0), inspectors = Pointer(window, 0x118), inspector = Pointer(inspectors, 0x38);
            IntPtr vtable = Pointer(inspector, 0);
            if (nativeScene != scenePointer || Pointer(terrain, 0x68) != nativeScene || Pointer(manager, 0x460 + 0x568) != manager ||
                vtable != IntPtr.Add(image, 0x13d9b28) || Pointer(vtable, 0xf0) != IntPtr.Add(image, 0x59eac0))
                throw new InvalidOperationException("The trial scene, terrain owner or inspector profile differs from the tested build.");
            IntPtr thread = ObjectThread(inspector);
            if (thread == IntPtr.Zero || thread != CurrentThread())
                throw new InvalidOperationException("Native brush must execute on the inspector's Qt thread.");
            Vec2i nodes; float nodeSize; int layers, version;
            scene.GetTerrainData(out nodes, out nodeSize, out layers, out version);
            bool height = layer == 0;
            if (layer < 0 || layer > layers || passes < 1 || passes > 8 || strength <= 0 || strength > 1 ||
                (selectedMode != 0 && selectedMode != 1 && !(height && (selectedMode == 2 || selectedMode == 3))) ||
                float.IsNaN(x) || float.IsNaN(y) || float.IsNaN(radius) || radius < 1 || radius > 20 || x < radius || y < radius ||
                Integer(terrain, 0x78) != layers || nodes.X * nodeSize <= x + radius || nodes.Y * nodeSize <= y + radius)
                throw new InvalidOperationException("Trial brush coordinates or layer are outside the copied scene.");
            IntPtr brush = IntPtr.Add(manager, 0x10d8 + (height ? 0x110 : 0x178));
            if (!Readable(brush, 0x68) || !Readable(IntPtr.Add(nativeScene, 0x2c0c), 4))
                throw new InvalidOperationException("Trial brush or scene dirty field is unreadable.");
            int previousTool = Integer(manager, 0x1130), previousDelta = Integer(manager, 0x2d4);
            byte previousAffectUpper = Marshal.ReadByte(manager, 0x1459);
            byte[] previousBrush = new byte[0x68]; Marshal.Copy(brush, previousBrush, 0, previousBrush.Length);
            var paint = (GroundBrush)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(image, 0x590070), typeof(GroundBrush));
            var finish = (FinishBrush)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(image, 0x47e2a0), typeof(FinishBrush));
            var position = new Vec3(x, y, scene.GetTerrainHeight(new Vec2(x, y)));
            int mode = selectedMode;
            try
            {
                Marshal.WriteInt32(manager, 0x1130, height ? 2 : 1);
                WriteFloat(manager, 0x2d4, 0.1f);
                Marshal.WriteInt32(brush, 0, mode);
                WriteFloat(brush, 4, 0);
                WriteFloat(brush, 8, radius);
                WriteFloat(brush, 0xc, strength);
                WriteFloat(brush, 0x10, 0.5f);
                WriteFloat(brush, 0x14, target);
                WriteFloat(brush, 0x18, 0);
                Marshal.WriteInt32(brush, 0x1c, -1);
                Marshal.WriteByte(brush, 0x3c, 0); Marshal.WriteByte(brush, 0x48, 0); Marshal.WriteByte(brush, 0x54, 0);
                Marshal.WriteByte(manager, 0x1459, 0);
                whileConfigured?.Invoke();
                log("calling version-pinned native " + (height ? "height" : "paint") + " brush on the copied scene");
                for (int i = 0; i < passes; i++)
                {
                    paint(terrain, layer, ref position, IntPtr.Zero, IntPtr.Zero, radius, IntPtr.Zero, IntPtr.Zero,
                        IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ref mode, false);
                    if (i == 0) afterFirstPass?.Invoke();
                }
                log("native paint returned; calling brush finish");
                finish(IntPtr.Add(manager, 0x460), layer);
                Marshal.WriteInt32(nativeScene, 0x2c0c, checked(Integer(nativeScene, 0x2c0c) + 1));
                if (height)
                {
                    IntPtr refresh = IntPtr.Add(manager, 0x156c);
                    if (!Writable(refresh, 1)) throw new InvalidOperationException("Trial terrain refresh flag is not writable.");
                    log("height refresh flag before request=" + Marshal.ReadByte(refresh));
                    // Trial only: the editor calls this copy path for changed
                    // height rectangles; the target must belong to this scene.
                    IntPtr sceneTerrain = Pointer(nativeScene, 0x2c60);
                    if (!Readable(sceneTerrain, 0x18)) throw new InvalidOperationException("Trial scene terrain data is unreadable.");
                    var copy = (CopyEditableTerrain)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(image, 0x597510), typeof(CopyEditableTerrain));
                    copy(terrain, sceneTerrain, true, false);
                    log("height data copied to the copied scene's terrain representation");
                }
                log("native brush finish returned");
            }
            finally
            {
                Marshal.Copy(previousBrush, 0, brush, previousBrush.Length);
                Marshal.WriteInt32(manager, 0x1130, previousTool);
                Marshal.WriteInt32(manager, 0x2d4, previousDelta);
                Marshal.WriteByte(manager, 0x1459, previousAffectUpper);
            }
        }
        public static float[] CaptureTestLayer(Scene scene, Action<string> log)
        {
            IntPtr ignored; int width, height;
            return ReadTestLayer(scene, 2, log, out ignored, out width, out height);
        }
        public static float[] CaptureNodeLayer(Scene scene, int nodeX, int nodeY, int slot, Action<string> log)
        {
            IntPtr ignored; int width, height;
            return ReadNodeLayer(scene, nodeX, nodeY, slot, log, out ignored, out width, out height);
        }
        public static FullCapture CaptureAllTestLayers(Scene scene, Action<string> log)
        {
            // Isolated profile: read a bounded copy on the editor thread. This
            // is not a synchronization barrier while real users are painting.
            var timer = Stopwatch.StartNew(); Inspect(scene, log);
            IntPtr image = GetModuleHandle("TaleWorlds.Native.dll");
            IntPtr manager = Pointer(image, 0x18eebf0), terrain = Pointer(manager, 0x10d0), nativeScene = Pointer(manager, 0x10c0);
            IntPtr qt = Pointer(image, 0x18eec20), window = Pointer(qt, 0xa0), inspectors = Pointer(window, 0x118), inspector = Pointer(inspectors, 0x38);
            IntPtr vtable = Pointer(inspector, 0);
            if (nativeScene != new IntPtr(unchecked((long)scene.Pointer.ToUInt64())) || Pointer(terrain, 0x68) != nativeScene ||
                Pointer(manager, 0x460 + 0x568) != manager || vtable != IntPtr.Add(image, 0x13d9b28) ||
                Pointer(vtable, 0xf0) != IntPtr.Add(image, 0x59eac0))
                throw new InvalidOperationException("Full test capture failed scene-owner checks.");
            IntPtr thread = ObjectThread(inspector);
            if (thread == IntPtr.Zero || thread != CurrentThread()) throw new InvalidOperationException("Full test capture failed its Qt-thread check.");
            Vec2i nodes; float size; int layers, version;
            scene.GetTerrainData(out nodes, out size, out layers, out version);
            if (nodes.X < 1 || nodes.Y < 1 || nodes.X > 16 || nodes.Y > 16 || layers < 1 || layers > 15 ||
                Integer(terrain, 0x78) != layers || Integer(terrain, 0x48) < 1 || Pointer(terrain, 0x40) == IntPtr.Zero)
                throw new InvalidOperationException("Full test capture geometry is unsupported.");
            var get = (GetEditableNode)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(image, 0x328bd0), typeof(GetEditableNode));
            string root = Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOT");
            string sceneFile = Path.Combine(root, "Modules", "ForgeLinkTerrainTrial", "SceneObj", scene.GetName(), "scene.xscene");
            string schema; using (var file = File.OpenRead(sceneFile)) schema = TerrainPaintSchema.Fingerprint(file);
            var result = new FullCapture { NodesX = nodes.X, NodesY = nodes.Y, NodeSize = size, LayerCount = layers, Schema = schema };
            for (int x = 0; x < nodes.X; x++) for (int y = 0; y < nodes.Y; y++)
            {
                IntPtr node = get(terrain, x, y);
                if (!Readable(node, checked(0x948 + (layers + 1) * 8)) || Pointer(node, 0x10) != terrain)
                    throw new InvalidOperationException("Full test capture encountered an invalid node owner.");
                for (int slot = 1; slot <= layers; slot++)
                {
                    int width = Integer(node, 0x8b8 + slot * 8), height = Integer(node, 0x8bc + slot * 8);
                    if (width < 2 || height < 2 || width > 1025 || height > 1025)
                        throw new InvalidOperationException("Full test capture encountered unsupported dimensions.");
                    int count = checked(width * height); result.Samples += count;
                    if (result.Samples > 16L * 1024 * 1024) throw new InvalidOperationException("Full test capture exceeds its memory bound.");
                    IntPtr values = Pointer(node, 0x948 + slot * 8);
                    if (!Readable(values, checked(count * sizeof(float)))) throw new InvalidOperationException("Full test capture encountered unreadable samples.");
                    float[] copy = new float[count]; Marshal.Copy(values, copy, 0, count);
                    foreach (float value in copy)
                        if (float.IsNaN(value) || float.IsInfinity(value) || value < -0.001f || value > 1.001f)
                            throw new InvalidOperationException("Full test capture encountered an invalid sample.");
                    result.Layers.Add(new LayerCapture { X = x, Y = y, Slot = slot, Width = width, Height = height, Values = copy });
                }
            }
            timer.Stop(); log("captured all test layers: node-layer pairs=" + result.Layers.Count + "; samples=" + result.Samples + "; elapsedMs=" + timer.ElapsedMilliseconds);
            if (File.Exists(Path.Combine(root, "shared-adapter-probe")))
            {
                var shared = ForgeLink.Editor.NativePaintSurface.Capture(scene, schema);
                if (shared.Fingerprint() != result.ToSnapshot().Fingerprint())
                    throw new InvalidOperationException("Shared native adapter capture differs from the independent trial capture.");
                log("shared native adapter capture matches independent test capture");
            }
            return result;
        }
        private static float[] ReadTestLayer(Scene scene, int slot, Action<string> log, out IntPtr values, out int width, out int height)
        { return ReadNodeLayer(scene, 1, 1, slot, log, out values, out width, out height); }
        private static float[] ReadNodeLayer(Scene scene, int nodeX, int nodeY, int slot, Action<string> log, out IntPtr values, out int width, out int height)
        {
            Inspect(scene, log);
            IntPtr image = GetModuleHandle("TaleWorlds.Native.dll");
            IntPtr manager = Pointer(image, 0x18eebf0), terrain = Pointer(manager, 0x10d0), nativeScene = Pointer(manager, 0x10c0);
            IntPtr qt = Pointer(image, 0x18eec20), window = Pointer(qt, 0xa0), inspectors = Pointer(window, 0x118), inspector = Pointer(inspectors, 0x38);
            IntPtr vtable = Pointer(inspector, 0);
            if (nativeScene != new IntPtr(unchecked((long)scene.Pointer.ToUInt64())) || Pointer(terrain, 0x68) != nativeScene ||
                Pointer(manager, 0x460 + 0x568) != manager || vtable != IntPtr.Add(image, 0x13d9b28) ||
                Pointer(vtable, 0xf0) != IntPtr.Add(image, 0x59eac0) || ObjectThread(inspector) == IntPtr.Zero || ObjectThread(inspector) != CurrentThread())
                throw new InvalidOperationException("Live layer capture failed its owner or Qt-thread checks.");
            Vec2i nodes; float size; int layers, version;
            scene.GetTerrainData(out nodes, out size, out layers, out version);
            if (nodeX < 0 || nodeY < 0 || nodeX >= nodes.X || nodeY >= nodes.Y || slot < 1 || slot > layers ||
                Integer(terrain, 0x48) < 1 || Pointer(terrain, 0x40) == IntPtr.Zero)
                throw new InvalidOperationException("Live layer capture has an invalid node table.");
            var get = (GetEditableNode)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(image, 0x328bd0), typeof(GetEditableNode));
            IntPtr node = get(terrain, nodeX, nodeY);
            if (!Readable(node, checked(0x948 + (slot + 1) * 8)) || Pointer(node, 0x10) != terrain)
                throw new InvalidOperationException("Editable test node owner is invalid.");
            width = Integer(node, 0x8b8 + slot * 8); height = Integer(node, 0x8bc + slot * 8);
            if (width < 2 || height < 2 || width > 1025 || height > 1025)
                throw new InvalidOperationException("Editable test layer dimensions are invalid: " + width + "x" + height);
            int count = checked(width * height); values = Pointer(node, 0x948 + slot * 8);
            if (!Readable(values, checked(count * sizeof(float)))) throw new InvalidOperationException("Editable test layer is unreadable.");
            float[] result = new float[count]; Marshal.Copy(values, result, 0, count);
            foreach (float value in result)
                if (float.IsNaN(value) || float.IsInfinity(value) || value < -0.001f || value > 1.001f)
                    throw new InvalidOperationException("Editable test layer contains an invalid value.");
            log("captured live layer node (" + nodeX + "," + nodeY + "), slot " + slot + ": " + width + "x" + height);
            return result;
        }
        public static TrialRoomTransfer ApplyToCopiedScene(Scene scene, string expectedName, float[] before, float[] after, Action<string> log)
        {
            // An intentionally narrow experiment, not a general patch writer:
            // one node/layer, one known test brush footprint, copied scenes only.
            if ((expectedName != "forgelink_trial_scene" && expectedName != "forgelink_trial_reopen") || scene.GetName() != expectedName ||
                before == null || after == null || before.Length != after.Length)
                throw new InvalidOperationException("Test layer apply is restricted to the named copied scenes.");
            IntPtr unusedTarget; int width, height;
            float[] current = ReadTestLayer(scene, 2, log, out unusedTarget, out width, out height);
            if (current.Length != before.Length) throw new InvalidOperationException("Copied layer layout is invalid.");
            for (int i = 0; i < current.Length; i++)
                if (current[i] != before[i] || float.IsNaN(after[i]) || float.IsInfinity(after[i]) || after[i] < 0 || after[i] > 1)
                    throw new InvalidOperationException("Second copied layer no longer matches the baseline.");
            string root = Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOT");
            string firstScene = Path.Combine(root, "Modules", "ForgeLinkTerrainTrial", "SceneObj", "forgelink_trial_scene", "scene.xscene");
            string secondScene = Path.Combine(root, "Modules", "ForgeLinkTerrainTrial", "SceneObj", "forgelink_trial_reopen", "scene.xscene");
            string schemaA, schemaB;
            using (var file = File.OpenRead(firstScene)) schemaA = TerrainPaintSchema.Fingerprint(file);
            using (var file = File.OpenRead(secondScene)) schemaB = TerrainPaintSchema.Fingerprint(file);
            if (schemaA != schemaB) throw new InvalidOperationException("Copied scenes have different terrain layer definitions.");
            var expected = new TerrainPaintFrame(1, 1, width, height, schemaA, new[] { 2 }, new[] { before });
            var source = new TerrainPaintFrame(1, 1, width, height, schemaA, new[] { 2 }, new[] { after });
            var destination = new TerrainPaintFrame(1, 1, width, height, schemaA, new[] { 2 }, new[] { current });
            var patch = TerrainPaintPatch.FromDifference(expected, source);
            TrialRoomTransfer room = null;
            try
            {
            TerrainPaintPatch received;
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOM_PORT")))
            {
                room = new TrialRoomTransfer(patch, destination, log);
                received = room.Received;
            }
            else
            {
                var sender = new TerrainPaintTransferSender(patch);
                var receiver = new TerrainPaintTransferReceiver(sender.Descriptor, destination);
                int chunkCount = 0;
                while (!sender.Complete) { int offset; byte[] chunk = sender.Next(out offset); receiver.Append(offset, chunk); chunkCount++; }
                received = receiver.Finish();
                log("editor samples passed through " + chunkCount + " checked in-process transfer chunks");
            }
            if (!received.IsSubsetOf(patch) || !patch.IsSubsetOf(received)) throw new InvalidOperationException("Trial wire patch changed during encoding.");
            var plan = received.Analyze(destination);
            if (plan.Conflicts.Count != 0 || plan.Applied != patch.Count || plan.Applied == 0)
                throw new InvalidOperationException("Trial wire patch did not merge cleanly.");
            var proposed = plan.Proposed(); var receivedValues = new float[after.Length];
            for (int i = 0; i < receivedValues.Length; i++) receivedValues[i] = proposed.Get(2, i);
            log("received editor sample changes=" + plan.Applied);
            ApplyTestValues(scene, expectedName, before, receivedValues, log);
            return room;
            }
            catch { room?.Dispose(); throw; }
        }
        public static void ApplyTestValues(Scene scene, string expectedName, float[] before, float[] after, Action<string> log)
        {
            if ((expectedName != "forgelink_trial_scene" && expectedName != "forgelink_trial_reopen") || scene.GetName() != expectedName ||
                before == null || after == null || before.Length != after.Length)
                throw new InvalidOperationException("Test sample writes are restricted to the named copied scene.");
            IntPtr target; int width, height;
            float[] current = ReadTestLayer(scene, 2, log, out target, out width, out height);
            if (current.Length != before.Length || !Writable(target, checked(current.Length * sizeof(float))))
                throw new InvalidOperationException("Copied test layer layout is invalid or not writable.");
            for (int i = 0; i < current.Length; i++)
                if (current[i] != before[i] || float.IsNaN(after[i]) || float.IsInfinity(after[i]) || after[i] < 0 || after[i] > 1)
                    throw new InvalidOperationException("Copied test layer changed or received invalid samples.");
            string root = Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOT");
            if (File.Exists(Path.Combine(root, "paint-direct-refresh-trial")))
            {
                DirectRefreshNode(scene, 1, 1, 2, before, after, log);
                return;
            }
            Vec2i nodes; float size; int layers, version;
            scene.GetTerrainData(out nodes, out size, out layers, out version);
            int spare = -1; float[] spareBefore = null;
            // MCP's cache refresh uses a native erase brush over a completely
            // zero footprint. Verify the larger enclosing square before writing.
            for (int slot = 1; slot <= layers && spare < 0; slot++)
            {
                if (slot == 2) continue;
                IntPtr ignored; int w, h;
                float[] values = ReadTestLayer(scene, slot, log, out ignored, out w, out h);
                int cx = (int)Math.Round((150 / size - 1) * (w - 1)), cy = (int)Math.Round((150 / size - 1) * (h - 1));
                int mx = (int)Math.Ceiling(8 / (size / (w - 1))) + 2, my = (int)Math.Ceiling(8 / (size / (h - 1))) + 2;
                if (cx - mx < 0 || cy - my < 0 || cx + mx >= w || cy + my >= h) continue;
                bool zero = true;
                for (int x = cx - mx; x <= cx + mx && zero; x++) for (int y = cy - my; y <= cy + my; y++)
                    if (BitConverter.ToInt32(BitConverter.GetBytes(values[x * h + y]), 0) != 0) { zero = false; break; }
                if (zero) { spare = slot; spareBefore = values; }
            }
            if (spare < 0) throw new InvalidOperationException("No verified zero brush footprint exists in the copied target scene.");
            log("verified unchanged zero footprint for cache touch in slot " + spare);
            IntPtr latestTarget; int latestWidth, latestHeight;
            float[] latest = ReadTestLayer(scene, 2, log, out latestTarget, out latestWidth, out latestHeight);
            if (latestTarget != target || latestWidth != width || latestHeight != height || latest.Length != before.Length)
                throw new InvalidOperationException("Copied target layer changed while preparing the test.");
            for (int i = 0; i < latest.Length; i++)
                if (latest[i] != before[i]) throw new InvalidOperationException("Copied target samples changed while preparing the test.");
            Marshal.Copy(after, 0, target, after.Length);
            log("copied test sample values to second scene; invoking zero-footprint native cache touch");
            RunBrush(scene, log, spare, 1, 0.01f, 1, 150, 150, 8);
            IntPtr unused; int ignoredWidth, ignoredHeight;
            float[] spareAfter = ReadTestLayer(scene, spare, log, out unused, out ignoredWidth, out ignoredHeight);
            if (spareAfter.Length != spareBefore.Length) throw new InvalidOperationException("Cache-touch layer size changed.");
            for (int i = 0; i < spareAfter.Length; i++)
                if (spareAfter[i] != spareBefore[i]) throw new InvalidOperationException("Cache touch unexpectedly changed its zero layer.");
            log("zero-footprint cache touch retained the spare layer samples");
        }
        public static void DirectRefreshNode(Scene scene, int nodeX, int nodeY, int slot, float[] before, float[] after, Action<string> log)
        {
            // This alternative is restricted to an isolated, explicitly marked
            // trial. The calling convention and cache effects are experimental.
            IntPtr target; int width, height;
            string root = Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOT");
            if (!File.Exists(Path.Combine(root, "paint-direct-refresh-trial")) ||
                (scene.GetName() != "forgelink_trial_scene" && scene.GetName() != "forgelink_trial_reopen") ||
                before == null || after == null || before.Length != after.Length)
                throw new InvalidOperationException("Direct refresh is restricted to explicitly marked copied scenes.");
            float[] current = ReadNodeLayer(scene, nodeX, nodeY, slot, log, out target, out width, out height);
            if (current.Length != before.Length || !Writable(target, checked(current.Length * sizeof(float))))
                throw new InvalidOperationException("Direct-refresh test target is unavailable.");
            for (int i = 0; i < current.Length; i++)
                if (current[i] != before[i] || float.IsNaN(after[i]) || float.IsInfinity(after[i]) || after[i] < 0 || after[i] > 1)
                    throw new InvalidOperationException("Direct-refresh baseline changed or received invalid samples.");
            log("direct-refresh trial: invoking shared native adapter");
            ForgeLink.Editor.NativePaintSurface.ApplyNodeLayer(scene, nodeX, nodeY, slot, before, after);
            log("direct-refresh trial: shared native adapter returned");
        }
        private static void WriteFloat(IntPtr owner, int offset, float value)
        { Marshal.WriteInt32(owner, offset, BitConverter.ToInt32(BitConverter.GetBytes(value), 0)); }
    }
}
