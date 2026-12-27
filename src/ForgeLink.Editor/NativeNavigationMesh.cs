using System;
using System.IO;
using System.Runtime.InteropServices;
using ForgeLink.Protocol;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace ForgeLink.Editor
{
    internal static partial class NativePaintSurface
    {
        // Matches the in-memory prefab reader and writer in the verified Kit.
        // The public export command shows a blocking module-selection dialog.
        // Use only the engine's serialization step here, without its file UI.
        [StructLayout(LayoutKind.Sequential, Size = 32)]
        private struct NavigationStream
        {
            public IntPtr Start, Cursor;
            public long Capacity;
            public byte External, Reserved, Kind;
        }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void WriteNavigation(IntPtr mesh, ref NavigationStream stream, byte selectedOnly, ref MatrixFrame frame);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void ReadNavigation(IntPtr mesh, ref NavigationStream stream, IntPtr regions, byte prefab, int shift,
            ref MatrixFrame frame, byte special, byte dynamicLinks);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void RefreshNavigation(IntPtr mesh);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void ReleaseNavigationBuffer(IntPtr allocator, IntPtr data, int pool);

        internal static bool IsNavigationToolActive()
        {
            // ToolbarManager commands in this Kit are not checkable QActions.
            // Read the same editor mode field used by the terrain tools. Mode 3
            // is selected by navigation_mesh_mode_button on this exact build.
            var manager = Pointer(VerifyImage(), 0x18eebf0);
            if (manager == IntPtr.Zero || Pointer(manager, 0x9c8) != manager)
                throw new InvalidOperationException("Editor tool manager is unavailable.");
            return Integer(manager, 0x1130) == 3;
        }

        private static IntPtr OpenNavigation(Scene scene, out IntPtr image)
        {
            if (scene == null || scene.Pointer == UIntPtr.Zero || !MBEditor.IsEditModeOn ||
                MBEditor._editorScene == null || MBEditor._editorScene.Pointer != scene.Pointer)
                throw new InvalidOperationException("Navigation requires the current editor scene.");
            image = VerifyImage();
            VerifyLibrary("Qt5Core.dll", CoreHash, ref coreImage);
            VerifyLibrary("Qt5Widgets.dll", WidgetsHash, ref widgetsImage);
            var manager = Pointer(image, 0x18eebf0);
            var owner = Pointer(manager, 0x10c0);
            var mesh = IntPtr.Add(owner, 0x2e20);
            if (owner != new IntPtr(unchecked((long)scene.Pointer.ToUInt64())) || Pointer(manager, 0x9c8) != manager ||
                !Readable(mesh, 0x5d0) || !Writable(IntPtr.Add(owner, 0x5f0), 3) ||
                !Readable(Pointer(mesh, 0x5c8), 0x899) || (uint)Integer(mesh, 0x30) > 1)
                throw new InvalidOperationException("Navigation is not accessible for this scene.");
            var window = Pointer(Pointer(image, 0x18eec20), 0xa0);
            var thread = ObjectThread(window);
            if (thread == IntPtr.Zero || thread != CurrentThread())
                throw new InvalidOperationException("Navigation access requires the editor thread.");
            return owner;
        }
        private static int NavigationCount(IntPtr mesh, int offset, int max)
        {
            var start = Pointer(mesh, offset);
            long size = checked(Pointer(mesh, offset + 8).ToInt64() - start.ToInt64());
            if (size < 0 || (size & 7) != 0 || size > max * 8 || (size != 0 && !Readable(start, (int)size)))
                throw new InvalidDataException("Unexpected navigation array.");
            return (int)(size / 8);
        }
        [DllImport("ucrtbase.dll", EntryPoint = "memcmp", CallingConvention = CallingConvention.Cdecl)]
        private static extern int CompareNavigation(IntPtr stream, [In] byte[] baseline, UIntPtr length);

        internal static NavigationMeshData CaptureNavigation(Scene scene, NavigationMeshData baseline = null)
        {
            var owner = OpenNavigation(scene, out var image);
            var mesh = IntPtr.Add(owner, 0x2e20);
            int vertices = NavigationCount(mesh, 0x468, NavigationMeshData.MaxVertices);
            int edges = NavigationCount(mesh, 0x488, NavigationMeshData.MaxEdges);
            int faces = NavigationCount(mesh, 0x4a8, NavigationMeshData.MaxFaces);
            if (scene.GetNavMeshFaceCount() != faces ||
                vertices * 12L + edges * 24L + faces * 57L + NavigationMeshData.EmptyBytes > NavigationMeshData.MaxBytes)
                throw new InvalidDataException("Unsupported static navigation size.");
            if (vertices == 0 && edges == 0 && faces == 0) return NavigationMeshData.Empty();
            var writer = Marshal.GetDelegateForFunctionPointer<WriteNavigation>(IntPtr.Add(image, 0x7761a0));
            var release = Marshal.GetDelegateForFunctionPointer<ReleaseNavigationBuffer>(IntPtr.Add(image, 0xdfc900));
            IntPtr allocator = Pointer(image, 0x18faa48);
            if (!Readable(allocator, 8)) throw new InvalidOperationException("Engine allocator unavailable.");
            var stream = new NavigationStream { Kind = 3 };
            var frame = MatrixFrame.Identity;
            byte[] bytes;
            try
            {
                writer(mesh, ref stream, 0, ref frame);
                long size = checked(stream.Cursor.ToInt64() - stream.Start.ToInt64());
                if (size < NavigationMeshData.EmptyBytes || size > NavigationMeshData.MaxBytes ||
                    size > stream.Capacity || !Readable(stream.Start, (int)size))
                    throw new InvalidDataException("Invalid navigation export.");
                // The native CRC stays unchanged on some edits. Compare every
                // byte, including vertex positions and flags, without copying
                // or parsing another full mesh when the tool is idle.
                if (baseline != null && baseline.Bytes.Length == size && baseline.Vertices == vertices &&
                    baseline.Edges == edges && baseline.Faces == faces &&
                    CompareNavigation(stream.Start, baseline.Bytes, (UIntPtr)size) == 0) return baseline;
                bytes = new byte[(int)size];
                Marshal.Copy(stream.Start, bytes, 0, bytes.Length);
            }
            finally
            {
                if (stream.External == 0 && stream.Start != IntPtr.Zero) release(allocator, stream.Start, 0);
            }
            var result = NavigationMeshData.Parse(bytes);
            if (result.Vertices != vertices || result.Edges != edges || result.Faces != faces)
                throw new InvalidDataException("Incomplete navigation export.");
            return result;
        }

        private static void ReplaceNavigation(Scene scene, NavigationMeshData target)
        {
            var owner = OpenNavigation(scene, out var image);
            var mesh = IntPtr.Add(owner, 0x2e20);
            var read = Marshal.GetDelegateForFunctionPointer<ReadNavigation>(IntPtr.Add(image, 0x7858d0));
            var refresh = Marshal.GetDelegateForFunctionPointer<RefreshNavigation>(IntPtr.Add(image, 0x7839a0));
            var pin = GCHandle.Alloc(target.Bytes, GCHandleType.Pinned);
            try
            {
                var memory = pin.AddrOfPinnedObject();
                var stream = new NavigationStream { Start = memory, Cursor = memory, Capacity = target.Bytes.Length, External = 1, Kind = 3 };
                var frame = MatrixFrame.Identity;
                scene.ClearNavMesh();
                if (target.Vertices > 0)
                {
                    read(mesh, ref stream, IntPtr.Add(owner, 0x2c20), 1, 0, ref frame, 0, 0);
                    refresh(mesh);
                }
                // The public import wrapper invalidates all three editor views.
                for (int i = 0; i < 3; i++) Marshal.WriteByte(owner, 0x5f0 + i, 1);
            }
            finally { pin.Free(); }
        }

        internal static void ApplyNavigation(Scene scene, string previous, NavigationMeshData target, NavigationMeshData baseline = null)
        {
            if (IsNavigationToolActive()) throw new InvalidOperationException("Exit navigation editing before replacing a mesh.");
            var before = CaptureNavigation(scene, baseline);
            if (before.Hash == target.Hash) return;
            if (before.Hash != previous) throw new InvalidOperationException("Navigation changed before remote apply.");
            if (NavigationMeshData.Parse(target.Bytes).Hash != target.Hash) throw new InvalidDataException("Navigation buffer changed.");
            try
            {
                ReplaceNavigation(scene, target);
                if (CaptureNavigation(scene, target).Hash != target.Hash) throw new InvalidDataException("Navigation readback mismatch.");
            }
            catch (Exception error)
            {
                ReplaceNavigation(scene, before);
                if (CaptureNavigation(scene, before).Hash != before.Hash)
                    throw new InvalidOperationException("Failed to restore local navigation.", error);
                throw;
            }
        }
    }
}
