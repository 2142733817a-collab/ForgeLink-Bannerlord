using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Path = System.IO.Path;

namespace ForgeLink.TerrainEditorTrial
{
    // Development-only probe: the caller has already restricted the scene to
    // an isolated, newly-created map. This does not operate a desktop window.
    internal sealed class AiIndependentViewTrial
    {
        private readonly string root;
        private readonly Action<string> log;
        private readonly Stopwatch wait = Stopwatch.StartNew();
        private SceneView view;
        private Texture texture;
        private Camera camera;
        private GameEntity ready, visible;
        private Vec2 userProjection;
        private int stage;

        internal AiIndependentViewTrial(string root, Action<string> log) { this.root = root; this.log = log; }

        internal bool Tick(Scene scene)
        {
            var focus = new Vec3(50, 50, 31);
            if (stage == 0)
            {
                var frame = MatrixFrame.Identity;
                frame.origin = new Vec3(43, 50, scene.GetTerrainHeight(new Vec2(43, 50)));
                frame.rotation.ApplyScaleLocal(new Vec3(4, 4, 4));
                ready = GameEntity.Instantiate(scene, "bd_barrel_f", frame, true);
                frame.origin = new Vec3(57, 50, scene.GetTerrainHeight(new Vec2(57, 50)));
                visible = GameEntity.Instantiate(scene, "bd_barrel_f", frame, true);
                if (ready == null || visible == null || ready.Pointer == UIntPtr.Zero || visible.Pointer == UIntPtr.Zero) throw new InvalidOperationException("Test objects were not created.");
                if (File.Exists(Path.Combine(root, "new-blank-visibility-memory")))
                {
                    ProbeVisibilityField(ready, "left"); ProbeVisibilityField(visible, "right");
                    log("PASS: isolated visibility flag memory was inspected"); stage = 3; return false;
                }
                ready.UpdateTriadFrameForEditor(); ready.UpdateTriadFrameForEditorForAllChildren();
                visible.UpdateTriadFrameForEditor(); visible.UpdateTriadFrameForEditorForAllChildren();
                var originalFlags = visible.EntityFlags;
                ready.EntityFlags |= EntityFlags.NoOcclusionCulling;
                visible.SetDoNotCheckVisibility(true);
                log("x=43 barrel: NoOcclusionCulling flag; x=57 barrel: no-check only; entity flags=" + originalFlags + " -> " + visible.EntityFlags);
                wait.Restart(); stage = 4; return false;
            }
            if (stage == 4)
            {
                if (wait.ElapsedMilliseconds < 3500) return false;
                userProjection = MBEditor.GetEditorSceneView().WorldPointToScreenPoint(focus);
                log("main view baseline projection=" + userProjection.x + "," + userProjection.y + "; scene camera=" + scene.LastFinalRenderCameraPosition);
                texture = Texture.CreateRenderTarget("forgelink-independent-view-trial", 960, 720, true, false, false, false);
                view = SceneView.CreateSceneView();
                view.SetScene(scene);
                view.SetRenderTarget(texture);
                view.SetAutoDepthTargetCreation(true);
                view.SetAcceptGlobalDebugRenderObjects(false);
                view.SetSceneUsesSkybox(true);
                view.SetSceneUsesShadows(true);
                view.SetRenderWithPostfx(true);
                camera = Camera.CreateCamera();
                camera.SetFovVertical((float)Math.PI / 3, 960f / 720f, .2f, 600f);
                camera.LookAt(new Vec3(50, 30, 42), focus, new Vec3(0, 0, 1));
                var focusProjection = camera.WorldPointToViewPortPoint(ref focus);
                var leftPoint = new Vec3(43, 50, 31); var rightPoint = new Vec3(57, 50, 31);
                log("camera position=" + camera.Position + "; direction=" + camera.Direction + "; focus projection=" + focusProjection + "; x43=" + camera.WorldPointToViewPortPoint(ref leftPoint) + "; x57=" + camera.WorldPointToViewPortPoint(ref rightPoint));
                view.SetCamera(camera);
                view.SetEnable(true);
                wait.Restart(); stage = 1;
                log("independent trial view created with a test barrel; main editor camera was not moved");
                return false;
            }
            if (stage == 1)
            {
                if (wait.ElapsedMilliseconds < 6000) return false;
                RequestSave(scene, "box-view-south.png", focus); wait.Restart(); stage = 5; return false;
            }
            if (stage == 5)
            {
                if (!VerifySaved("box-view-south.png")) return false;
                visible.SetDoNotCheckVisibility(false);
                scene.SetOcclusionMode(false);
                log("turned off the isolated scene's occlusion and restored the x=57 test barrel's no-check flag");
                wait.Restart(); stage = 2; return false;
            }
            if (stage == 2)
            {
                if (wait.ElapsedMilliseconds < 6000) return false;
                RequestSave(scene, "box-view-west.png", focus); wait.Restart(); stage = 6; return false;
            }
            if (stage == 6)
            {
                if (!VerifySaved("box-view-west.png")) return false;
                view.SetEnable(false);
                view.AddClearTask(true);
                texture.Release();
                camera.ReleaseCamera();
                view = null; texture = null; camera = null;
                wait.Restart(); stage = 7; return false;
            }
            if (stage == 7)
            {
                if (wait.ElapsedMilliseconds < 2500) return false;
                var current = MBEditor.GetEditorSceneView().WorldPointToScreenPoint(focus);
                log("main view after cleanup projection=" + current.x + "," + current.y + "; scene camera=" + scene.LastFinalRenderCameraPosition);
                log("PASS: isolated independent-view diagnostics produced two visibility images");
                stage = 3; return false;
            }
            return false;
        }

        private void ProbeVisibilityField(GameEntity entity, string name)
        {
            var address = new IntPtr(unchecked((long)entity.Pointer.ToUInt64()));
            if (!ForgeLink.Editor.NativePaintSurface.Readable(address, 1024)) throw new InvalidOperationException("Test entity memory is not readable.");
            var before = new byte[1024]; var after = new byte[1024]; var restored = new byte[1024];
            entity.SetDoNotCheckVisibility(false); Marshal.Copy(address, before, 0, before.Length);
            entity.SetDoNotCheckVisibility(true); Marshal.Copy(address, after, 0, after.Length);
            entity.SetDoNotCheckVisibility(false); Marshal.Copy(address, restored, 0, restored.Length);
            var changed = Enumerable.Range(0, before.Length).Where(i => before[i] != after[i])
                .Select(i => "0x" + i.ToString("x") + ":" + before[i].ToString("x2") + "->" + after[i].ToString("x2") + "->" + restored[i].ToString("x2"));
            log(name + " native visibility byte differences: " + string.Join(",", changed));
        }

        private void RequestSave(Scene scene, string name, Vec3 focus)
        {
            var current = MBEditor.GetEditorSceneView().WorldPointToScreenPoint(focus);
            log("main view current projection=" + current.x + "," + current.y + "; scene camera=" + scene.LastFinalRenderCameraPosition);
            string path = Path.Combine(root, name);
            log("independent trial view ready=" + view.ReadyToRender() + "; output=" + path);
            texture.SaveToFile(path, false);
        }
        private bool VerifySaved(string name)
        {
            string path = Path.Combine(root, name);
            if (!File.Exists(path)) { if (wait.ElapsedMilliseconds > 10000) throw new IOException("The independent view did not write an image."); return false; }
            try
            {
                using (var image = new Bitmap(path))
                {
                    if (image.Width < 16 || image.Height < 16) throw new InvalidDataException("Independent image is empty.");
                    int visible = 0;
                    for (int y = 0; y < image.Height; y += 16) for (int x = 0; x < image.Width; x += 16)
                    {
                        var c = image.GetPixel(x, y);
                        if (Math.Max(c.R, Math.Max(c.G, c.B)) > 16) visible++;
                    }
                    if (visible < 16) throw new InvalidDataException("The independent image is black.");
                }
            }
            catch (ArgumentException) { if (wait.ElapsedMilliseconds > 10000) throw; return false; }
            catch (IOException) { if (wait.ElapsedMilliseconds > 10000) throw; return false; }
            log("independent trial image is readable"); return true;
        }
    }
}
