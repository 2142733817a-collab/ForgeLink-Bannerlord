using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using ForgeLink.Protocol;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;
using Path = System.IO.Path;

namespace ForgeLink.Editor
{
    // Experimental adapter; the source session integration remains unreleased
    // while bootstrap, reconnect and real editing are being tested.
    internal sealed class EditorPaintScene : IPaintSyncScene
    {
        private readonly Func<Scene> currentScene;
        private readonly UIntPtr pointer;
        private readonly string sceneFile, schema;
        private readonly string[] names;
        private long fileLength, fileTime, lastBusy;
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?activeModalWidget@QApplication@@SAPEAVQWidget@@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr ActiveModalWidget();

        public EditorPaintScene(Func<Scene> currentScene, string sceneFile)
        {
            this.currentScene = currentScene ?? throw new ArgumentNullException(nameof(currentScene));
            this.sceneFile = Path.GetFullPath(sceneFile ?? throw new ArgumentNullException(nameof(sceneFile)));
            var scene = Scene(); pointer = scene.Pointer;
            var info = StableFile(); fileLength = info.Length; fileTime = info.LastWriteTimeUtc.Ticks;
            using (var file = OpenFile()) schema = TerrainPaintSchema.Fingerprint(file);
            using (var file = OpenFile()) names = TerrainPaintSchema.LayerNames(file);
            RequireSameFile(info);
            ValidateLive(scene);
            lastBusy = Stopwatch.GetTimestamp();
        }
        public bool CanAccess()
        {
            var scene = Scene(); NativePaintSurface.AssertSceneAndThread(scene);
            if (MBEditor.IsEditorMissionOn() || ActiveModalWidget() != IntPtr.Zero ||
                (GetAsyncKeyState(1) & 0x8000) != 0 || (GetAsyncKeyState(2) & 0x8000) != 0 || (GetAsyncKeyState(4) & 0x8000) != 0)
            { lastBusy = Stopwatch.GetTimestamp(); return false; }
            return Stopwatch.GetTimestamp() - lastBusy >= Stopwatch.Frequency / 4;
        }
        public TerrainPaintSnapshot Capture()
        {
            var scene = Scene(); ValidateLive(scene);
            return NativePaintSurface.Capture(scene, schema);
        }
        public void Apply(TerrainPaintSnapshot before, TerrainPaintSnapshot proposed)
        {
            var scene = Scene(); ValidateLive(scene);
            NativePaintSurface.ApplySnapshot(scene, before, proposed);
        }
        private Scene Scene()
        {
            var scene = currentScene();
            if (scene == null || scene.Pointer == UIntPtr.Zero || (pointer != UIntPtr.Zero && scene.Pointer != pointer))
                throw new InvalidOperationException("The terrain scene changed during synchronization.");
            return scene;
        }
        private void ValidateLive(Scene scene)
        {
            var info = StableFile();
            if (info.Length != fileLength || info.LastWriteTimeUtc.Ticks != fileTime)
            {
                string current; using (var file = OpenFile()) current = TerrainPaintSchema.Fingerprint(file);
                RequireSameFile(info);
                if (current != schema) throw new InvalidOperationException("Saved terrain layer configuration changed during synchronization.");
                fileLength = info.Length; fileTime = info.LastWriteTimeUtc.Ticks;
            }
            if (!NativePaintSurface.ReadLayerNames(scene).SequenceEqual(names, StringComparer.Ordinal))
                throw new InvalidOperationException("Live terrain layer names or order changed during synchronization.");
        }
        private FileInfo StableFile()
        {
            var info = new FileInfo(sceneFile); info.Refresh();
            if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0 || info.Length < 1 || info.Length > 64L * 1024 * 1024)
                throw new InvalidOperationException("The saved terrain configuration cannot be read safely.");
            return info;
        }
        private void RequireSameFile(FileInfo before)
        {
            var after = StableFile();
            if (before.Length != after.Length || before.LastWriteTimeUtc.Ticks != after.LastWriteTimeUtc.Ticks)
                throw new IOException("The saved terrain configuration changed while being read.");
        }
        private FileStream OpenFile() => new FileStream(sceneFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    }
}
