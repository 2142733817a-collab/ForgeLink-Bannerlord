using System;
using System.Runtime.InteropServices;
using System.Text;
using TaleWorlds.Engine;

namespace ForgeLink.Editor
{
    // Editor-native add-layer path, pinned and ownership-checked by
    // NativePaintSurface.Open. The bridge performs the Box and full-map data
    // checks; this adapter does not save the scene.
    internal static class NativeTerrainLayer
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr CopyString(IntPtr destination, IntPtr source);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr DestroyString(IntPtr value, byte flags);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr LookupMaterial(IntPtr unused, IntPtr name);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr AddLayer(IntPtr terrain, IntPtr template, IntPtr unused, IntPtr name, IntPtr material);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Refresh(IntPtr value);

        private sealed class EngineString : IDisposable
        {
            private readonly IntPtr image;
            public readonly IntPtr Value;
            public EngineString(IntPtr image, string text)
            {
                this.image = image;
                byte[] bytes = Encoding.UTF8.GetBytes(text + "\0");
                IntPtr source = Marshal.AllocHGlobal(32), chars = Marshal.AllocHGlobal(bytes.Length);
                Value = Marshal.AllocHGlobal(32);
                try
                {
                    Marshal.Copy(new byte[32], 0, source, 32);
                    Marshal.Copy(bytes, 0, chars, bytes.Length);
                    Marshal.WriteIntPtr(source, 8, chars);
                    Marshal.WriteInt32(source, 16, bytes.Length - 1);
                    Fn<CopyString>(image, 0xdfd160)(Value, source);
                }
                catch { Marshal.FreeHGlobal(Value); throw; }
                finally { Marshal.FreeHGlobal(chars); Marshal.FreeHGlobal(source); }
            }
            public void Dispose()
            {
                try { Fn<DestroyString>(image, 0xdfcd80)(Value, 0); }
                finally { Marshal.FreeHGlobal(Value); }
            }
        }

        public static IntPtr AddEmpty(Scene scene, string template, int expectedLayers) => AddEmptyNamed(scene, template, template, expectedLayers);

        public static IntPtr AddEmptyNamed(Scene scene, string template, string name, int expectedLayers)
        {
            var c = NativePaintSurface.Open(scene);
            if (template == null || template.Length < 1 || template.Length > 128 || name == null || name.Length < 1 || name.Length > 128 ||
                expectedLayers != c.Layers || c.Layers >= 15 ||
                !NativePaintSurface.Readable(c.Inspector, 0x438) ||
                !NativePaintSurface.Writable(IntPtr.Add(c.NativeScene, 0x2c0c), sizeof(int)))
                throw new InvalidOperationException("当前编辑器的地表层创建状态不受支持。");
            int dirty = NativePaintSurface.Integer(c.NativeScene, 0x2c0c);
            if (dirty == int.MaxValue) throw new InvalidOperationException("地图变更计数已达到上限。");
            IntPtr templateMaterial;
            using (var source = new EngineString(c.Image, template))
            using (var label = new EngineString(c.Image, name))
            {
                IntPtr material = Fn<LookupMaterial>(c.Image, 0x1dddf0)(IntPtr.Zero, source.Value);
                if (!NativePaintSurface.Readable(material, IntPtr.Size)) throw new InvalidOperationException("编辑器尚未加载所选地表模板。");
                templateMaterial = material;
                IntPtr result;
                try { result = Fn<AddLayer>(c.Image, 0x596b60)(c.Terrain, source.Value, IntPtr.Zero, label.Value, material); }
                finally { Marshal.WriteInt32(c.NativeScene, 0x2c0c, dirty + 1); }
                if (result == IntPtr.Zero || NativePaintSurface.Integer(c.Terrain, 0x78) != expectedLayers + 1)
                    throw new InvalidOperationException("编辑器未完成地表层创建，请检查场景后再继续。");
            }
            // These are the same inspector and terrain render refreshes used
            // by the editor's add-layer handler. They don't finalize terrain.
            Fn<Refresh>(c.Image, 0x5a1e40)(c.Inspector);
            Fn<Refresh>(c.Image, 0x5a2a20)(c.Inspector);
            Fn<Refresh>(c.Image, 0x599c60)(c.Terrain);
            return templateMaterial;
        }

        private static T Fn<T>(IntPtr image, int rva) where T : class =>
            (T)(object)Marshal.GetDelegateForFunctionPointer(IntPtr.Add(image, rva), typeof(T));
    }
}
