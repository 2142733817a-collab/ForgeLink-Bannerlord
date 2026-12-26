using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Path = System.IO.Path;

namespace ForgeLink.TerrainEditorTrial
{
    internal sealed class AiBoxHandleTrialDriver
    {
        private const BindingFlags Flags = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private readonly string root;
        private readonly Action<string> log;
        private readonly Stopwatch timer = Stopwatch.StartNew();
        private Type handleType, gizmoType;
        private object handle;
        private GameEntity entity;
        private GameEntity otherSelection;
        private Type captureType;
        private Task capture;
        private Vec3 beforeFocus;
        private int stage;
        public AiBoxHandleTrialDriver(string root, Action<string> log) { this.root = root; this.log = log; }
        public bool Tick(Scene scene)
        {
            if (scene == null) throw new InvalidOperationException("Copied scene changed.");
            if (stage == 0)
            {
                var assembly = AppDomain.CurrentDomain.GetAssemblies().First(value => value.GetName().Name == "ForgeLink.Editor");
                handleType = assembly.GetType("ForgeLink.Editor.AiBoxHandle", true);
                gizmoType = assembly.GetType("ForgeLink.Editor.RemoteGizmo", true);
                captureType = assembly.GetType("ForgeLink.Editor.AiScreenshot", true);
                float ground = scene.GetTerrainHeight(new Vec2(130, 245));
                handle = Call(handleType, null, "Create", scene, new Vec3(130, 245, ground));
                entity = (GameEntity)handleType.GetField("entity", Flags).GetValue(handle);
                var visual = entity.MultiMeshComponentCount == 1 ? entity.GetMetaMesh(0) : null;
                if (visual == null || !visual.IsValid || visual.GetName() != "volume_box" || entity.MultiMeshComponentCount != 1)
                    throw new InvalidOperationException("The box does not use the original volume_box model.");
                if ((entity.EntityFlags & EntityFlags.DontSaveToScene) == 0 ||
                    (entity.EntityVisibilityFlags & EntityVisibilityFlags.VisibleOnlyWhenEditing) == 0 || entity.HasScriptComponent("VolumeBox"))
                    throw new InvalidOperationException("The box must be temporary, editor-only and have no detection script.");
                var nativeBounds = visual.GetBoundingBox(); var nativeFrame = visual.Frame;
                log("native volume_box bounds=(" + nativeBounds.min.x + "," + nativeBounds.min.y + "," + nativeBounds.min.z + ") to (" + nativeBounds.max.x + "," + nativeBounds.max.y + "," + nativeBounds.max.z + "); mesh frame origin=(" + nativeFrame.origin.x + "," + nativeFrame.origin.y + "," + nativeFrame.origin.z + ") scale=(" + nativeFrame.rotation.s.x + "," + nativeFrame.rotation.f.y + "," + nativeFrame.rotation.u.z + ")");
                VerifyMeshFits(visual);
                Call(handleType, handle, "SyncHelperVisibility", scene, true);
                var frame = entity.GetGlobalFrame(); frame.origin.z -= 5; entity.SetGlobalFrame(frame, true);
                TrialCamera.PositionAboveTerrain(scene, 85, 245, log);
                timer.Restart(); stage = 1; log("temporary AI box created and selected in the copied editor scene"); return false;
            }
            var bounds = Call(handleType, handle, "ReadBounds", scene);
            Call(gizmoType, null, "DrawBox", bounds);
            if (stage == 1 && timer.ElapsedMilliseconds >= 3000)
            {
                if (!entity.IsSelectedOnEditor()) throw new InvalidOperationException("The editor did not select the temporary box handle.");
                beforeFocus = scene.LastFinalRenderCameraPosition;
                Call(handleType, handle, "Select", scene);
                log("select requested focus at the current Box center"); timer.Restart(); stage = 2;
            }
            if (stage == 2 && timer.ElapsedMilliseconds >= 3000)
            {
                var camera = scene.LastFinalRenderCameraPosition;
                var center = entity.GetGlobalFrame().origin;
                var projected = MBEditor.GetEditorSceneView().WorldPointToScreenPoint(center);
                log("focused box: camera before=(" + beforeFocus.x + "," + beforeFocus.y + "," + beforeFocus.z + "), after=(" + camera.x + "," + camera.y + "," + camera.z + "), centerScreen=(" + projected.x + "," + projected.y + ")");
                if (Math.Abs(projected.x - 0.5) > 0.15 || Math.Abs(projected.y - 0.5) > 0.15)
                    throw new InvalidOperationException("Selecting the box did not frame its center.");
                if (!entity.IsSelectedOnEditor()) throw new InvalidOperationException("The box was deselected while focusing.");
                if (camera.DistanceSquared(center) < 400) throw new InvalidOperationException("The camera is inside or too close to the box.");
                if (camera.z < scene.GetTerrainHeight(new Vec2(camera.x, camera.y)) + 2) throw new InvalidOperationException("The camera is below terrain.");
                VerifyCorners(bounds);
                capture = (Task)Call(captureType, null, "CaptureAsync", Path.Combine(root, "box-native-model"));
                timer.Restart(); stage = 3;
            }
            if (stage == 3 && capture.IsCompleted)
            {
                LogCapture("native box model");
                var entities = new List<GameEntity>(); scene.GetEntities(ref entities);
                otherSelection = entities.FirstOrDefault(value => value != null && value.Pointer != UIntPtr.Zero && value.Pointer != entity.Pointer &&
                    (value.EntityFlags & EntityFlags.DontSaveToScene) == 0);
                if (otherSelection == null) throw new InvalidOperationException("The copied scene has no other object to select.");
                entity.DeselectEntityOnEditor();
                Utilities.SelectEntities(new List<GameEntity> { otherSelection });
                timer.Restart(); stage = 4;
            }
            if (stage == 4 && timer.ElapsedMilliseconds >= 1500)
            {
                var selected = new List<GameEntity>(); Utilities.GetSelectedEntities(ref selected);
                log("after choosing another object: box.IsSelectedOnEditor=" + entity.IsSelectedOnEditor() +
                    "; editor.IsEntitySelected(box)=" + MBEditor.IsEntitySelected(entity) + "; other=" + otherSelection.Name +
                    "; editor.IsEntitySelected(other)=" + MBEditor.IsEntitySelected(otherSelection) + "; selectionCount=" + selected.Count);
                capture = (Task)Call(captureType, null, "CaptureAsync", Path.Combine(root, "box-native-alternate-selection"));
                stage = 5;
            }
            if (stage == 5 && capture.IsCompleted)
            {
                LogCapture("native box after alternate selection");
                Call(handleType, handle, "SyncHelperVisibility", scene, false);
                timer.Restart(); stage = 7;
            }
            if (stage == 7 && timer.ElapsedMilliseconds >= 1500)
            {
                if (entity.GetVisibilityExcludeParents()) throw new InvalidOperationException("Box model did not follow disabled helpers.");
                capture = (Task)Call(captureType, null, "CaptureAsync", Path.Combine(root, "box-helpers-off"));
                stage = 8;
            }
            if (stage == 8 && capture.IsCompleted)
            {
                LogCapture("Box outline with helpers off");
                Call(handleType, handle, "SyncHelperVisibility", scene, true);
                timer.Restart(); stage = 9;
            }
            if (stage == 9 && timer.ElapsedMilliseconds >= 1500)
            {
                if (!entity.GetVisibilityExcludeParents()) throw new InvalidOperationException("Box model did not return after helpers were re-enabled.");
                capture = (Task)Call(captureType, null, "CaptureAsync", Path.Combine(root, "box-helpers-on"));
                stage = 10;
            }
            if (stage == 10 && capture.IsCompleted)
            {
                LogCapture("Box model with helpers on again");
                var frame = entity.GetGlobalFrame(); var factor = new Vec3(1.5f, 1.0f, 1.0f);
                frame.rotation.ApplyScaleLocal(factor); frame.origin.x += 8; frame.origin.y -= 4;
                entity.SetGlobalFrame(frame, true); entity.UpdateTriadFrameForEditor();
                var resized = Call(handleType, handle, "ReadBounds", scene);
                var type = resized.GetType();
                double width = (double)type.GetField("MaxX", Flags).GetValue(resized) - (double)type.GetField("MinX", Flags).GetValue(resized);
                if (Math.Abs(width - 30) > 0.1) throw new InvalidOperationException("Scaling the temporary box did not update its allowed bounds: " + width);
                VerifyMeshFits(entity.GetMetaMesh(0));
                log("temporary box scale changed its approved world-space width to " + width);
                Call(handleType, handle, "Select", scene);
                timer.Restart(); stage = 6;
            }
            if (stage == 6 && timer.ElapsedMilliseconds >= 3000)
            {
                var center = entity.GetGlobalFrame().origin;
                var projected = MBEditor.GetEditorSceneView().WorldPointToScreenPoint(center);
                if (Math.Abs(projected.x - 0.5) > 0.15 || Math.Abs(projected.y - 0.5) > 0.15)
                    throw new InvalidOperationException("Selecting the moved and resized box did not focus on its new center.");
                var selected = new List<GameEntity>(); Utilities.GetSelectedEntities(ref selected);
                log("after reselecting Box: box=" + MBEditor.IsEntitySelected(entity) + "; other=" + MBEditor.IsEntitySelected(otherSelection) + "; selectionCount=" + selected.Count);
                if (!MBEditor.IsEntitySelected(entity) || MBEditor.IsEntitySelected(otherSelection) || selected.Count != 1 || selected[0].Pointer != entity.Pointer)
                    throw new InvalidOperationException("Selecting the Box did not replace the previous object selection.");
                VerifyCorners(bounds);
                log("moved and resized box refocused at (" + center.x + "," + center.y + "," + center.z + ")");
                return true;
            }
            return false;
        }
        private static void VerifyMeshFits(MetaMesh mesh)
        {
            var box = mesh.GetBoundingBox(); var frame = mesh.Frame;
            double[] actual = { frame.origin.x + box.min.x * frame.rotation.s.x, frame.origin.y + box.min.y * frame.rotation.f.y,
                frame.origin.z + box.min.z * frame.rotation.u.z, frame.origin.x + box.max.x * frame.rotation.s.x,
                frame.origin.y + box.max.y * frame.rotation.f.y, frame.origin.z + box.max.z * frame.rotation.u.z };
            for (int i = 0; i < actual.Length; i++)
                if (Math.Abs(actual[i] - (i < 3 ? -0.5 : 0.5)) > 0.001)
                    throw new InvalidOperationException("Native model does not align with the editable box: " + actual[i]);
        }
        private static void VerifyCorners(object bounds)
        {
            var type = bounds.GetType(); var view = MBEditor.GetEditorSceneView();
            foreach (string xName in new[] { "MinX", "MaxX" }) foreach (string yName in new[] { "MinY", "MaxY" }) foreach (string zName in new[] { "MinZ", "MaxZ" })
            {
                var point = new Vec3((float)(double)type.GetField(xName, Flags).GetValue(bounds), (float)(double)type.GetField(yName, Flags).GetValue(bounds), (float)(double)type.GetField(zName, Flags).GetValue(bounds));
                var screen = view.WorldPointToScreenPoint(point);
                if (float.IsNaN(screen.x) || float.IsNaN(screen.y) || screen.x < 0.02f || screen.x > 0.98f || screen.y < 0.02f || screen.y > 0.98f)
                    throw new InvalidOperationException("The focused box does not fit the viewport: corner screen=(" + screen.x + "," + screen.y + ")");
            }
        }
        private void LogCapture(string name)
        {
            if (capture.IsFaulted) throw new InvalidOperationException(name + " screenshot unavailable", capture.Exception.GetBaseException());
            var result = capture.GetType().GetProperty("Result").GetValue(capture);
            log(name + " screenshot: " + result.GetType().GetField("Path", Flags).GetValue(result));
        }
        public void Remove(Scene scene) { Call(handleType, handle, "Remove", scene); }
        private static object Call(Type type, object target, string name, params object[] args)
        {
            try { return type.GetMethod(name, Flags).Invoke(target, args); }
            catch (TargetInvocationException ex) { throw new InvalidOperationException(name + " failed", ex.InnerException); }
        }
    }
}
