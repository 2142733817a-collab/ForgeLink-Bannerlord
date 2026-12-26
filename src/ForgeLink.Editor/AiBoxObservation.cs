using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using Path = System.IO.Path;

namespace ForgeLink.Editor
{
    // Scene and renderer work stays on the editor thread. The native-library
    // file hash is verified on a worker; each chat receives its four views
    // together while preparation is spread over frames.
    internal static class AiBoxObservation
    {
        private enum Stage { Start, Verifying, Preparing, Rendering, Reading, Restoring }
        private sealed class Request
        {
            internal Scene Scene; internal UIntPtr Pointer; internal string Identity, Root;
            internal AiEditPolicy Policy; internal AiBounds Bounds; internal AiBoxCameraPlan[] Plans; internal AiEditTicket Ticket;
            internal readonly TaskCompletionSource<AiCapture[]> Completion = new TaskCompletionSource<AiCapture[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal readonly List<AiCapture> Images = new List<AiCapture>();
            internal AiBoxVisibility Visibility; internal SceneView View; internal Texture Texture; internal Camera Camera;
            internal Task<AiCapture> Reading; internal readonly Stopwatch Timer = Stopwatch.StartNew();
            internal Task Verification;
            internal int Index; internal Stage Stage; internal Exception Error;
        }
        private static readonly Queue<Request> Pending = new Queue<Request>();
        private static Request active;
        private static long cameraStableAfter;
        internal static bool MainCameraTemporarilyUnavailable =>
            (active != null && active.View != null && active.Stage == Stage.Rendering) || Stopwatch.GetTimestamp() < cameraStableAfter;
        private static void WaitForMainCamera() { cameraStableAfter = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 3; }

        internal static Task<AiCapture[]> Begin(Scene scene, string identity, AiEditPolicy policy, AiBounds bounds, AiBoxCameraPlan[] plans, string root)
        {
            if (scene == null || scene.Pointer == UIntPtr.Zero || plans == null || plans.Length < 1 || plans.Length > 4)
                throw new InvalidOperationException("独立观察请求无效。");
            if (Pending.Count + (active == null ? 0 : 1) >= 32) throw new InvalidOperationException("其他对话正在观察，请稍后重试。");
            var request = new Request { Scene = scene, Pointer = scene.Pointer, Identity = identity, Policy = policy, Bounds = bounds,
                Plans = plans, Root = root, Ticket = policy.Ticket() };
            Pending.Enqueue(request); return request.Completion.Task;
        }

        internal static void Tick(Scene current, string identity)
        {
            if (active == null && Pending.Count != 0) active = Pending.Dequeue();
            var request = active;
            if (request == null) return;
            try
            {
                if (request.Stage != Stage.Restoring)
                {
                    var ticket = request.Policy.Ticket();
                    if (current == null || current.Pointer != request.Pointer || identity != request.Identity || ticket.Generation != request.Ticket.Generation ||
                        ticket.Scene != request.Ticket.Scene || !request.Policy.TryGetBox(identity, out var box) || !box.SameShape(request.Bounds, .0001))
                        throw new InvalidOperationException("观察期间任务已暂停或地图、Box 已变化，请重新观察。");
                }
                switch (request.Stage)
                {
                    case Stage.Start:
                        Directory.CreateDirectory(request.Root);
                        // Hashing a 26 MB engine library on its first use can
                        // visibly stall the editor; this check touches no
                        // scene objects and is safe on a background worker.
                        request.Verification = Task.Run((Action)NativePaintSurface.AssertImageProfile);
                        request.Stage = Stage.Verifying; return;
                    case Stage.Verifying:
                        if (!request.Verification.IsCompleted) return;
                        request.Verification.GetAwaiter().GetResult(); request.Verification = null;
                        request.Visibility = AiBoxVisibility.Begin(current, request.Bounds);
                        request.Stage = Stage.Preparing; return;
                    case Stage.Preparing:
                        if (!request.Visibility.PrepareStep()) return;
                        CreateView(request); StartAngle(request); return;
                    case Stage.Rendering:
                        if (request.Timer.Elapsed > TimeSpan.FromSeconds(12)) throw new TimeoutException("独立场景视图未准备完成。");
                        if (request.Timer.ElapsedMilliseconds < 350 || !request.View.ReadyToRender()) return;
                        string path = Path.Combine(request.Root, "box-" + Guid.NewGuid().ToString("N") + "-" + (request.Index + 1) + ".png");
                        request.Texture.SaveToFile(path, false);
                        request.View.SetEnable(false); WaitForMainCamera();
                        request.Reading = AiScreenshot.ReadGeneratedAsync(path); request.Stage = Stage.Reading; return;
                    case Stage.Reading:
                        if (!request.Reading.IsCompleted) return;
                        var image = request.Reading.GetAwaiter().GetResult(); request.Reading = null;
                        var plan = request.Plans[request.Index];
                        image.Description = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                            "第 {0} 个方向：观察位置 [{1:0.###},{2:0.###},{3:0.###}]，目标 [{4:0.###},{5:0.###},{6:0.###}]。",
                            request.Index + 1, plan.X, plan.Y, plan.Z, plan.TargetX, plan.TargetY, plan.TargetZ);
                        request.Images.Add(image);
                        if (++request.Index < request.Plans.Length) StartAngle(request);
                        else request.Stage = Stage.Restoring;
                        return;
                    case Stage.Restoring:
                        if (request.Visibility != null && !request.Visibility.RestoreStep()) return;
                        request.Visibility = null;
                        // A queued GPU save may still be completing after a
                        // pause; leave its texture alive until reading settles.
                        if (request.Reading != null && !request.Reading.IsCompleted) return;
                        CleanupNative(request); active = null;
                        if (request.Error != null) request.Completion.TrySetException(request.Error);
                        else request.Completion.TrySetResult(request.Images.ToArray());
                        return;
                }
            }
            catch (Exception ex)
            {
                request.Error = request.Error == null ? ex : new AggregateException(request.Error, ex);
                try { if (request.View != null) { request.View.SetEnable(false); WaitForMainCamera(); } } catch (Exception disable) { request.Error = new AggregateException(request.Error, disable); }
                if (request.Stage == Stage.Restoring)
                {
                    try { CleanupNative(request); } catch (Exception cleanup) { request.Error = new AggregateException(request.Error, cleanup); }
                    active = null; request.Completion.TrySetException(request.Error); return;
                }
                request.Stage = Stage.Restoring;
            }
        }

        private static void CreateView(Request request)
        {
            const int width = 720, height = 540;
            request.Texture = Texture.CreateRenderTarget("forgelink-box-" + Guid.NewGuid().ToString("N"), width, height, true, false, false, false);
            request.View = SceneView.CreateSceneView();
            request.View.SetScene(request.Scene); request.View.SetRenderTarget(request.Texture); request.View.SetAutoDepthTargetCreation(true);
            request.View.SetAcceptGlobalDebugRenderObjects(false); request.View.SetSceneUsesSkybox(true); request.View.SetSceneUsesShadows(false);
            request.View.SetRenderWithPostfx(true); request.View.SetRenderOrder(-100);
            request.Camera = Camera.CreateCamera();
        }
        private static void StartAngle(Request request)
        {
            var plan = request.Plans[request.Index];
            request.Camera.SetFovVertical((float)(plan.FovDegrees * Math.PI / 180), 720f / 540f, .2f, 10000f);
            double horizontal = Math.Abs(plan.X - plan.TargetX) + Math.Abs(plan.Y - plan.TargetY);
            var up = horizontal < .001 ? new Vec3(0, 1, 0) : new Vec3(0, 0, 1);
            request.Camera.LookAt(new Vec3((float)plan.X, (float)plan.Y, (float)plan.Z),
                new Vec3((float)plan.TargetX, (float)plan.TargetY, (float)plan.TargetZ), up);
            request.View.SetCamera(request.Camera); request.View.SetEnable(true);
            request.Timer.Restart(); request.Stage = Stage.Rendering;
        }
        private static void CleanupNative(Request request)
        {
            var errors = new List<Exception>();
            if (request.View != null)
            {
                try { request.View.SetEnable(false); request.View.AddClearTask(true); } catch (Exception ex) { errors.Add(ex); }
                WaitForMainCamera(); request.View = null;
            }
            try { request.Texture?.Release(); } catch (Exception ex) { errors.Add(ex); } request.Texture = null;
            try { request.Camera?.ReleaseCamera(); } catch (Exception ex) { errors.Add(ex); } request.Camera = null;
            if (errors.Count != 0) throw new AggregateException("独立观察资源未能完全恢复。", errors);
        }
        internal static void CancelAll()
        {
            if (active != null)
            {
                var request = active; active = null;
                try { request.Visibility?.Dispose(); CleanupNative(request); } catch (Exception ex) { Log.FileOnly("AI Box observation cleanup failed: " + ex.Message); }
                request.Completion.TrySetException(new InvalidOperationException("独立观察已取消。"));
            }
            while (Pending.Count != 0) Pending.Dequeue().Completion.TrySetException(new InvalidOperationException("独立观察已取消。"));
        }
    }
}
