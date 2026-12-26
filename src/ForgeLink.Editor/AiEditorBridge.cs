using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Diagnostics;
using ForgeLink.Protocol;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.InputSystem;
using Path = System.IO.Path;

namespace ForgeLink.Editor
{
    // This is the only route exposed to the Codex thread for editor mutations.
    // The model's callback runs on the editor tick, never on its network thread.
    internal static partial class AiEditorBridge
    {
        // The editor has one native scene and one UI thread, while each chat
        // owns a policy, tool queue, box handle and Codex client.
        private sealed class EditorContext
        {
            internal string Id;
            internal AiEditPolicy Policy;
            internal AiDockModel Model;
            internal AiBoxStore BoxStore;
            internal string PendingBoxScene;
            internal string BoxSceneKey;
            internal AiBounds? PendingBox;
            internal long BoxSaveAfter;
            internal bool Picking, PlacementArmed, InvalidBoxReported, PendingFocus;
            internal AiBoxHandle BoxHandle;
            internal AiBounds? PreviousBox;
            internal long NextBoxPoll;
        }
        private static readonly AiRegionCoordinator Regions = new AiRegionCoordinator();
        private static readonly Dictionary<AiDockModel, EditorContext> Contexts = new Dictionary<AiDockModel, EditorContext>();
        private static AiEditPolicy Policy = new AiEditPolicy();
        private static AiDockModel model;
        private static AiDockModel recorderModel;
        private static AiConversationHub hub;
        private static EditorContext currentContext;
        private static UIntPtr previousScene;
        private static UIntPtr autoRestoreScene;
        private static string autoRestoreKey;
        private static bool picking, placementArmed, invalidBoxReported;
        private static AiBoxHandle boxHandle;
        private static AiBounds? previousBox;
        private static long nextBoxPoll;

        internal static bool IsConnected => hub != null && hub.AnyConnected;
        internal static string RecordButtonText => recorderModel?.RecordButtonText ?? "开始记录";
        private static void EnsureModel()
        {
            if (hub == null)
            {
                string root = DataRoot();
                var registry = new AiChatStore(Path.Combine(root, "chats"));
                hub = new AiConversationHub(registry, id => CreateContext(root, id), selected => {
                    var next = Contexts[selected];
                    if (currentContext != null && currentContext != next && picking)
                    {
                        picking = placementArmed = false;
                        model.ShowStatus("已切换对话，取消放置 Box；可返回该对话重新生成。");
                    }
                    SwitchContext(next);
                });
                var existingScene = CurrentScene();
                if (existingScene != null && previousScene == existingScene.Pointer)
                    foreach (var context in Contexts.Values.ToArray()) InContext(context, () => RestoreSavedBox(existingScene));
            }
        }
        private static AiDockModel CreateContext(string root, string id)
        {
            var context = new EditorContext { Id = id, Policy = new AiEditPolicy(Regions, id), BoxStore = new AiBoxStore(Path.Combine(root, "chats", id)) };
            context.Model = new AiDockModel(SceneIdentity, SceneName,
                (name, args, ticket) => InContext(context, () => Execute(name, args, ticket)), context.Policy, root,
                () => InContext(context, BeginPick), () => InContext(context, SelectBox),
                () => AiScreenshot.CaptureAsync(Path.Combine(root, "captures")), null,
                path => AiScreenshot.CapturePreviewAsync(path), () => Input.IsKeyDown(InputKey.LeftMouseButton), SavedSceneFile,
                () => InContext(context, PrepareTaskRange), Path.Combine(Path.GetDirectoryName(root), "EditorTrainingData"),
                null, () => InContext(context, ClearGeneratedBox), id,
                args => InContext(context, () => BeginBoxObservation(root, args)),
                (name, args) => InContext(context, () => BeginSceneRead(name, args)));
            context.Model.SharedRecorder = () => recorderModel;
            context.Model.ObservationOperation = (operation, status, detail) => {
                if (status == "applied" || status == "unknown") AiEditorObservation.InvalidateHover();
                var recording = recorderModel?.Observation;
                if (recording != null) recording.Add("ai_operation", new JObject { ["chatId"] = id, ["operation"] = operation, ["status"] = status, ["detail"] = detail });
            };
            Contexts.Add(context.Model, context);
            return context.Model;
        }
        private static void EnsureRecorder()
        {
            if (recorderModel != null) return;
            string root = DataRoot();
            recorderModel = new AiDockModel(SceneIdentity, SceneName, Execute, new AiEditPolicy(), root, null, null,
                () => AiScreenshot.CaptureAsync(Path.Combine(root, "captures")), null,
                path => AiScreenshot.CapturePreviewAsync(path), null, SavedSceneFile, null,
                Path.Combine(Path.GetDirectoryName(root), "EditorTrainingData"));
            recorderModel.BeforeObservationStop = () => AiEditorObservation.Finish(recorderModel, CurrentScene());
            recorderModel.ObservationStatus = value => { Log.Write(value); NativeMenu.ShowStatus(value); };
        }
        private static void SwitchContext(EditorContext next)
        {
            if (currentContext == next) return;
            if (currentContext != null)
            {
                currentContext.Picking = picking; currentContext.PlacementArmed = placementArmed;
                currentContext.InvalidBoxReported = invalidBoxReported; currentContext.BoxHandle = boxHandle;
                currentContext.PreviousBox = previousBox; currentContext.NextBoxPoll = nextBoxPoll;
            }
            currentContext = next;
            if (next == null)
            {
                model = null; Policy = new AiEditPolicy(); picking = placementArmed = invalidBoxReported = false;
                boxHandle = null; previousBox = null; nextBoxPoll = 0; return;
            }
            model = next.Model; Policy = next.Policy; picking = next.Picking; placementArmed = next.PlacementArmed;
            invalidBoxReported = next.InvalidBoxReported; boxHandle = next.BoxHandle; previousBox = next.PreviousBox; nextBoxPoll = next.NextBoxPoll;
        }
        private static T InContext<T>(EditorContext context, Func<T> action)
        {
            var previous = currentContext; SwitchContext(context);
            try { return action(); } finally { SwitchContext(previous); }
        }
        private static void InContext(EditorContext context, Action action)
        {
            var previous = currentContext; SwitchContext(context);
            try { action(); } finally { SwitchContext(previous); }
        }
        internal static void Open()
        {
            EnsureModel();
            NativeAiDock.Open(NativeMenu.EditorWindow(), hub);
        }
        internal static void ToggleRecording() { EnsureRecorder(); recorderModel.ToggleRecording(); }
        internal static void ChooseRecordingDirectory() { EnsureRecorder(); recorderModel.ChooseObservationDirectory(NativeMenu.EditorWindowHandle()); }
        internal static void PauseAll()
        {
            if (hub == null) { NativeMenu.ShowStatus("没有运行中的 AI 助手。"); return; }
            hub.PauseAll(); NativeMenu.ShowStatus("已请求暂停所有 AI 助手。");
        }

        private static string DataRoot()
        {
            // Isolated development trials keep their conversations inside
            // the copied runtime, not in the user's normal documents.
            string trial = Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOT");
            if (!string.IsNullOrWhiteSpace(trial))
            {
                try
                {
                    string root = Path.GetFullPath(trial).TrimEnd(Path.DirectorySeparatorChar);
                    string actual = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar);
                    string expected = Path.GetFullPath(Path.Combine(root, "bin", "Win64_Shipping_wEditor"));
                    if (Directory.Exists(root) && (File.GetAttributes(root) & FileAttributes.ReparsePoint) == 0 &&
                        string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase)) return Path.Combine(root, "ai-data");
                }
                catch (Exception) { }
            }
            return Path.Combine(Config.DirectoryName, "AI");
        }

        internal static void Tick()
        {
            var scene = CurrentScene();
            string restoreKey = PersistentSceneKey(scene);
            var restorePointer = scene == null ? UIntPtr.Zero : scene.Pointer;
            if (hub == null && (autoRestoreScene != restorePointer || autoRestoreKey != restoreKey))
            {
                autoRestoreScene = restorePointer; autoRestoreKey = restoreKey;
                if (restoreKey != null && AiBoxStore.AnyForScene(Path.Combine(DataRoot(), "chats"), restoreKey)) EnsureModel();
            }
            if (hub == null && recorderModel == null) return;
            var pointer = scene == null ? UIntPtr.Zero : scene.Pointer;
            if (previousScene != pointer)
            {
                if (previousScene != UIntPtr.Zero && recorderModel != null && recorderModel.IsRecording)
                { AiEditorObservation.Abandon(recorderModel, "scene_changed_before_release"); recorderModel.StopRecording("场景已切换", false); }
                foreach (var context in Contexts.Values.ToArray()) InContext(context, () => {
                    FlushSavedBox(true);
                    if (previousScene != UIntPtr.Zero) model.Pause();
                    Policy.Clear(); picking = placementArmed = invalidBoxReported = false;
                    boxHandle = null; previousBox = null; nextBoxPoll = 0;
                    currentContext.BoxSceneKey = null; currentContext.PendingFocus = false;
                    if (scene != null) RestoreSavedBox(scene);
                });
                previousScene = pointer;
            }
            foreach (var context in Contexts.Values.ToArray()) InContext(context, () => {
                EnsureWholeTerrainStillValid();
                if (boxHandle != null && Stopwatch.GetTimestamp() >= nextBoxPoll)
                { nextBoxPoll = Stopwatch.GetTimestamp() + Math.Max(1, Stopwatch.Frequency / 10); SyncBox(scene); }
                string sceneKey = PersistentSceneKey(scene);
                if (boxHandle != null && previousBox.HasValue && sceneKey != null && currentContext.BoxSceneKey != sceneKey)
                    SaveBoxLater(scene, previousBox.Value, true);
                FlushSavedBox(false);
            });
            TickSceneReads(scene, SceneIdentity());
            AiBoxObservation.Tick(scene, SceneIdentity());
            if (!AiBoxObservation.MainCameraTemporarilyUnavailable)
                foreach (var context in Contexts.Values.ToArray()) if (context.PendingFocus) InContext(context, () => { context.PendingFocus = false; SelectBox(); });
            // Sample the user's release before an AI write queued behind the
            // held mouse button can run on the same editor tick.
            if (recorderModel != null)
            {
                recorderModel.DrainUi();
                if (recorderModel.IsRecording && scene != null) AiEditorObservation.Tick(recorderModel, scene);
            }
            if (hub != null)
            {
                NativeAiDock.Tick(NativeMenu.EditorWindow(), hub);
                hub.Tick((item, action) => InContext(Contexts[item], action));
            }
            if (model == null) return;
            if (picking && scene != null && Input.IsKeyPressed(InputKey.Escape)) { picking = placementArmed = false; model.ShowStatus("已取消生成 Box，编辑仍处于暂停状态。"); }
            if (picking && scene != null && !placementArmed && !Input.IsKeyDown(InputKey.LeftMouseButton)) placementArmed = true;
            else if (picking && scene != null && placementArmed && Input.IsKeyPressed(InputKey.LeftMouseButton)) PlaceBox();
            foreach (var context in Contexts.Values.ToArray()) InContext(context, () => {
                if (boxHandle == null || scene == null) return;
                try { boxHandle.SyncHelperVisibility(scene, MBEditor.HelpersEnabled()); }
                catch (Exception ex) { model.ShowStatus("Box 显示状态更新失败：" + ex.Message); }
                if (previousBox.HasValue && Policy.TryGetBox(SceneIdentity(), out var bounds)) RemoteGizmo.DrawBox(bounds);
            });
        }

        internal static void Close()
        {
            CancelSceneReads();
            AiBoxObservation.CancelAll();
            if (recorderModel != null && recorderModel.IsRecording) recorderModel.StopRecording("编辑器面板关闭");
            AiEditorObservation.Reset();
            try { NativeAiDock.Close(NativeMenu.EditorWindow()); } catch (Exception) { }
            foreach (var context in Contexts.Values.ToArray()) InContext(context, () => {
                FlushSavedBox(true);
                try { boxHandle?.Remove(CurrentScene()); } catch (Exception) { }
                Policy.Clear(); boxHandle = null; previousBox = null; nextBoxPoll = 0;
            });
            hub?.Dispose(); hub = null; recorderModel?.Dispose(); recorderModel = null;
            SwitchContext(null); Contexts.Clear(); previousScene = autoRestoreScene = UIntPtr.Zero; autoRestoreKey = null;
        }

        private static void BeginPick()
        {
            if (CurrentScene() == null) { model.ShowStatus("请先打开地图。"); return; }
            if (!model.BeginBoxPlacement()) return;
            picking = true; placementArmed = false;
            Log.FileOnly("AI Box: placing; chat=" + currentContext?.Id + "; scene=" + SceneName());
            model.ShowStatus("在地图地面单击放置 Box；Esc 取消。");
        }

        private static void PlaceBox()
        {
            try
            {
                Vec3 point = default(Vec3), normal = default(Vec3);
                var view = MBEditor.GetEditorSceneView();
                if (view == null || !view.ProjectedMousePositionOnGround(out point, out normal, true, BodyFlags.None, false))
                { model.ShowStatus("没有找到点击位置的地表，请在场景地面单击重试。"); return; }
                PlaceBoxAt(CurrentScene(), point);
            }
            catch (Exception ex)
            {
                model.BoxPlacementFailed(ex.Message);
                Log.FileOnly("AI Box: placement failed; chat=" + currentContext?.Id + "; reason=" + ex.Message);
            }
        }

        private static void PlaceBoxAt(Scene scene, Vec3 point)
        {
            var created = AiBoxHandle.Create(scene, point);
            AiBounds bounds;
            try { bounds = created.ReadBounds(scene); }
            catch { created.Remove(scene); throw; }
            if (!model.SetGeneratedBox(bounds, true))
            {
                Log.FileOnly("AI Box: placement rejected; chat=" + currentContext?.Id + "; reason=" + model.Status);
                created.Remove(scene); return;
            }
            var old = boxHandle; boxHandle = created; previousBox = bounds;
            if (old != null) old.Remove(scene);
            picking = placementArmed = false; invalidBoxReported = false; nextBoxPoll = 0;
            SaveBoxLater(scene, bounds, true);
            Log.FileOnly("AI Box: active; chat=" + currentContext?.Id + "; scene=" + SceneName());
        }

        private static void SelectBox()
        {
            try {
                if (boxHandle == null) throw new InvalidOperationException("请先生成 Box。");
                if (AiBoxObservation.MainCameraTemporarilyUnavailable) { currentContext.PendingFocus = true; model.ShowStatus("AI 正在观察，完成后定位 Box。"); return; }
                boxHandle.Select(CurrentScene()); model.ShowStatus("已选中 Box 并定位视角；按 Y 并拖动缩放控制柄。");
            }
            catch (Exception ex) { Policy.Pause(); model.ShowStatus("无法选择 Box：" + ex.Message); }
        }

        private static void ClearGeneratedBox()
        {
            string key = PersistentSceneKey(CurrentScene());
            currentContext.PendingBox = null; currentContext.PendingBoxScene = null;
            if (key != null) currentContext.BoxStore.Delete(key);
            currentContext.BoxSceneKey = null;
            var old = boxHandle;
            if (old != null) old.Remove(CurrentScene());
            boxHandle = null; previousBox = null; nextBoxPoll = 0;
            currentContext.PendingFocus = false;
            picking = placementArmed = invalidBoxReported = false;
        }

        private static AiBounds? WholeTerrainBounds()
        {
            var scene = CurrentScene();
            if (scene == null || !scene.ContainsTerrain) return null;
            Vec2i nodes; float size; int layers, version;
            scene.GetTerrainData(out nodes, out size, out layers, out version);
            double width = nodes.X * (double)size, height = nodes.Y * (double)size;
            if (nodes.X < 1 || nodes.Y < 1 || float.IsNaN(size) || float.IsInfinity(size) || size <= 0 ||
                width > 1000000 || height > 1000000) return null;
            return new AiBounds(0, 0, -1000000, width, height, 1000000);
        }

        private static bool EnsureWholeTerrainStillValid()
        {
            if (!Policy.IsWholeTerrain) return true;
            var current = WholeTerrainBounds();
            if (current.HasValue && Policy.TryGetBox(SceneIdentity(), out var approved) &&
                approved.MinX == current.Value.MinX && approved.MinY == current.Value.MinY && approved.MinZ == current.Value.MinZ &&
                approved.MaxX == current.Value.MaxX && approved.MaxY == current.Value.MaxY && approved.MaxZ == current.Value.MaxZ) return true;
            model?.Pause(); Policy.Clear();
            model?.ShowStatus("地形范围已变化，整块地形授权已失效；请发送新任务并重新确认。");
            return false;
        }

        private static bool PrepareTaskRange()
        {
            if (picking)
            {
                Log.FileOnly("AI Box: task check; chat=" + currentContext?.Id + "; placement pending");
                return false;
            }
            if (boxHandle == null)
            {
                Log.FileOnly("AI Box: task check; chat=" + currentContext?.Id + "; no generated handle");
                return true;
            }
            SyncBox(CurrentScene());
            bool ready = previousBox.HasValue && Policy.TryGetBox(SceneIdentity(), out _);
            Log.FileOnly("AI Box: task check; chat=" + currentContext?.Id + "; handle present; range=" + (ready ? "valid" : "invalid"));
            return ready;
        }

        private static void SyncBox(Scene scene)
        {
            if (boxHandle == null) return;
            try
            {
                if (scene != null && scene.Pointer == previousScene && boxHandle.RemovedFrom(scene) &&
                    currentContext.BoxSceneKey == PersistentSceneKey(scene))
                {
                    // Native Delete bypasses the dock. Share its cleanup, including
                    // cancellation of any delayed move/scale save for this chat.
                    previousBox = null;
                    Policy.Clear();
                    model.ClearBox();
                    if (boxHandle == null)
                        Log.FileOnly("AI Box: native delete; chat=" + currentContext.Id + "; scene=" + scene.GetName());
                    else
                        nextBoxPoll = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
                    return;
                }
                var bounds = boxHandle.ReadBounds(scene);
                if (!previousBox.HasValue || !SameBox(previousBox.Value, bounds) ||
                    !Policy.TryGetBox(SceneIdentity(), out var approved) || !SameBox(approved, bounds))
                {
                    if (model.SetGeneratedBox(bounds, false))
                    { previousBox = bounds; invalidBoxReported = false; SaveBoxLater(scene, bounds, false); }
                    else
                    {
                        SaveBoxLater(scene, bounds, false);
                        previousBox = null; model.InvalidateGeneratedBox();
                        if (!invalidBoxReported)
                        {
                            string reason = model.Status;
                            if (!model.WaitingForInitialBox) model.Pause();
                            model.ShowStatus(reason);
                            Log.FileOnly("AI Box: invalid; chat=" + currentContext?.Id + "; reason=" + reason);
                            invalidBoxReported = true;
                        }
                        return;
                    }
                }
                invalidBoxReported = false;
            }
            catch (Exception ex)
            {
                Policy.Clear(); previousBox = null;
                if (!invalidBoxReported)
                {
                    model.Pause(); model.ShowStatus("Box 无效，AI 编辑已暂停：" + ex.Message);
                    Log.FileOnly("AI Box: invalid; chat=" + currentContext?.Id + "; reason=" + ex.Message);
                    invalidBoxReported = true;
                }
            }
        }
        private static bool SameBox(AiBounds a, AiBounds b) => a.SameShape(b, 0.001);

        private static string PersistentSceneKey(Scene scene)
        {
            if (scene == null || scene.Pointer == UIntPtr.Zero) return null;
            string name = scene.GetName(), module = scene.GetModulePath();
            if (string.IsNullOrWhiteSpace(name) || name == "__default_new_editor_scene_" || string.IsNullOrWhiteSpace(module)) return null;
            return module.Replace('\\', '/').Trim().TrimEnd('/').ToLowerInvariant() + "|" + name.Trim().ToLowerInvariant();
        }

        private static void SaveBoxLater(Scene scene, AiBounds bounds, bool immediate)
        {
            string key = PersistentSceneKey(scene);
            if (currentContext == null) return;
            if (key == null) { model.ShowStatus("Box 已生效；地图命名并保存后会自动记录范围。"); return; }
            if (currentContext.PendingBox.HasValue && currentContext.PendingBoxScene != key) FlushSavedBox(true);
            currentContext.BoxSceneKey = key;
            currentContext.PendingBoxScene = key; currentContext.PendingBox = bounds;
            currentContext.BoxSaveAfter = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 2;
            if (immediate) FlushSavedBox(true);
        }

        private static void FlushSavedBox(bool force)
        {
            var context = currentContext;
            if (context == null || !context.PendingBox.HasValue || (!force && Stopwatch.GetTimestamp() < context.BoxSaveAfter)) return;
            try
            {
                context.BoxStore.Save(context.PendingBoxScene, context.PendingBox.Value);
                context.PendingBox = null; context.PendingBoxScene = null;
            }
            catch (Exception ex)
            {
                context.PendingBox = null; context.PendingBoxScene = null;
                model.ShowStatus("Box 已生效，但无法保存供下次恢复：" + ex.Message);
                Log.FileOnly("AI Box: could not save; chat=" + context.Id + "; reason=" + ex.Message);
            }
        }

        private static void RestoreSavedBox(Scene scene)
        {
            string key = PersistentSceneKey(scene);
            if (key == null || currentContext == null) return;
            AiBoxHandle restored = null;
            try
            {
                var saved = currentContext.BoxStore.Load(key);
                if (!saved.HasValue) return;
                restored = AiBoxHandle.Restore(scene, saved.Value);
                var actual = restored.ReadBounds(scene);
                bool valid = model.SetGeneratedBox(actual, true);
                boxHandle = restored; restored = null;
                currentContext.BoxSceneKey = key;
                previousBox = valid ? actual : (AiBounds?)null;
                invalidBoxReported = !valid; nextBoxPoll = 0;
                if (valid) model.ShowStatus("已恢复本对话在当前地图的 Box；发送任务后开始。");
                Log.FileOnly("AI Box: restored; chat=" + currentContext.Id + "; valid=" + valid + "; scene=" + scene.GetName());
            }
            catch (Exception ex)
            {
                try { restored?.Remove(scene); } catch (Exception) { }
                model.ShowStatus("无法恢复当前地图的 Box：" + ex.Message);
                Log.FileOnly("AI Box: restore failed; chat=" + currentContext.Id + "; reason=" + ex.Message);
            }
        }

        private static Scene CurrentScene()
        {
            var scene = MBEditor._editorScene;
            return MBEditor.IsEditModeOn && scene != null && scene.Pointer != UIntPtr.Zero ? scene : null;
        }
        private static string SceneName() => CurrentScene()?.GetName();
        private static string SavedSceneFile()
        {
            var scene = CurrentScene();
            if (scene == null || !AutoBackup.TryResolve(scene.GetName(), scene.GetModulePath(), out var module, out _)) return null;
            return System.IO.Path.Combine(module, "SceneObj", scene.GetName(), "scene.xscene");
        }
        private static string SceneIdentity()
        {
            var scene = CurrentScene();
            return scene == null ? null : scene.GetName() + "|" + scene.Pointer.ToUInt64().ToString("x", CultureInfo.InvariantCulture);
        }

        private static System.Threading.Tasks.Task<AiCapture[]> BeginBoxObservation(string root, JObject args)
        {
            var scene = CurrentScene();
            if (scene == null) throw new InvalidOperationException("请先打开地图编辑器场景。");
            if (boxHandle != null) SyncBox(scene);
            string identity = SceneIdentity();
            if (!Policy.TryGetBox(identity, out var bounds)) throw new InvalidOperationException("请先为本对话生成有效 Box。");
            bool custom = args["camera"] != null || args["target"] != null;
            Func<double, double, double?> sample = null;
            if (scene.ContainsTerrain)
            {
                Vec2i nodes; float size; int layers, version; scene.GetTerrainData(out nodes, out size, out layers, out version);
                if (nodes.X > 0 && nodes.Y > 0 && size > 0 && !float.IsNaN(size) && !float.IsInfinity(size))
                    sample = (x, y) => {
                        if (x < 0 || y < 0 || x >= nodes.X * (double)size || y >= nodes.Y * (double)size) return null;
                        float z = scene.GetTerrainHeight(new Vec2((float)x, (float)y));
                        return float.IsNaN(z) || float.IsInfinity(z) ? (double?)null : z;
                    };
            }
            var plans = custom ? new[] { AiBoxCameraPlan.Create(bounds, args) } : AiBoxCameraPlan.Overview(bounds, args, sample);
            if (custom && sample != null)
            {
                var height = sample(plans[0].X, plans[0].Y);
                if (height.HasValue && plans[0].Z < height.Value + .5) throw new InvalidOperationException("观察位置在地表下方，请自行换一个 Box 内、地表以上的位置。");
            }
            return AiBoxObservation.Begin(scene, identity, Policy, bounds, plans, Path.Combine(root, "captures"));
        }

        private static JObject Execute(string name, JObject args, AiEditTicket ticket)
        {
            var scene = CurrentScene();
            if (scene == null) return Error("请先打开地图编辑器场景。");
            if (boxHandle != null) SyncBox(scene);
            if (!EnsureWholeTerrainStillValid()) return Error("地形范围已变化，本次整块地形授权已失效。");
            if (name == "forgelink_scene_status")
            {
                bool has = Policy.TryGetBox(SceneIdentity(), out var box);
                return new JObject { ["ok"] = true, ["scene"] = scene.GetName(), ["paused"] = Policy.Paused,
                    ["scope"] = has ? (Policy.IsWholeTerrain ? "whole_terrain" : "box") : "no_box",
                    ["box"] = has ? BoxJson(box) : null, ["capabilities"] = new JArray("capture_view", "capture_box", "spatial_map", "inspect_box", "list_objects", "move_object", "transform_object", "delete_object", "duplicate_object", "search_prefabs", "create_prefab", "terrain_info", "layer_flora_info", "add_layer_flora", "set_layer_flora_density", "observe_placed_flora", "sample_terrain", "sample_terrain_grid", "paint_terrain", "erase_terrain", "paint_scatter_terrain", "erase_scatter_terrain", "search_terrain_templates", "create_and_paint_terrain", "create_scatter_terrain", "create_custom_scatter_terrain", "raise_terrain", "lower_terrain", "smooth_terrain", "flatten_terrain", "search_flora"),
                    ["note"] = "每个对话使用独立 Box，各助手的地面范围不得重叠。没有有效 Box 且需要编辑时，请让用户在本对话点击生成 Box、在地图单击放置并调整，完成后在聊天中回答；系统会核验范围。等待回答时编辑会自动暂停；范围有效且问题得到回答后由系统决定是否继续。用户可继续操作编辑器。可以读取已有图层的植物，为图层添加植物、调整密度，并用专用散射笔刷同步更新植被；这些操作受实际工具检查限制，同一图层的配置会影响该层所有已绘位置。用户同意时可以新增图层。独立植被暂由用户手动放置；高度塑形受场景高度范围限制；请由用户保存地图。" };
            }
            if (name == "forgelink_list_objects") return ListObjects(scene, args);
            if (name == "forgelink_inspect_box") return InspectBox(scene, args);
            if (name == "forgelink_move_object") return MoveObject(scene, args, ticket);
            if (name == "forgelink_transform_object") return TransformObject(scene, args, ticket);
            if (name == "forgelink_delete_object") return DeleteObject(scene, args, ticket);
            if (name == "forgelink_duplicate_object") return DuplicateObject(scene, args, ticket);
            if (name == "forgelink_create_prefab") return CreatePrefab(scene, args, ticket);
            if (name == "forgelink_terrain_info") return TerrainInfo(scene);
            if (name == "forgelink_layer_flora_info") return LayerFloraInfo(scene, args);
            if (name == "forgelink_add_layer_flora") return AddLayerFlora(scene, args, ticket);
            if (name == "forgelink_set_layer_flora_density") return SetLayerFloraDensity(scene, args, ticket);
            if (name == "forgelink_observe_placed_flora") return ObservePlacedFlora(scene, args);
            if (name == "forgelink_sample_terrain") return SampleTerrain(scene, args);
            if (name == "forgelink_sample_terrain_grid") return SampleTerrainGrid(scene, args);
            if (name == "forgelink_paint_terrain") return PaintTerrain(scene, args, ticket, false);
            if (name == "forgelink_erase_terrain") return PaintTerrain(scene, args, ticket, true);
            if (name == "forgelink_paint_scatter_terrain") return PaintScatterTerrain(scene, args, ticket, false);
            if (name == "forgelink_erase_scatter_terrain") return PaintScatterTerrain(scene, args, ticket, true);
            if (name == "forgelink_create_and_paint_terrain") return CreateAndPaintTerrain(scene, args, ticket);
            if (name == "forgelink_create_scatter_terrain") return CreateAndPaintTerrain(scene, args, ticket, true);
            if (name == "forgelink_create_custom_scatter_terrain") return CreateAndPaintTerrain(scene, args, ticket, true, true);
            if (name == "forgelink_raise_terrain") return ChangeTerrainHeight(scene, args, ticket, false);
            if (name == "forgelink_lower_terrain") return ChangeTerrainHeight(scene, args, ticket, true);
            if (name == "forgelink_smooth_terrain") return ShapeTerrain(scene, args, ticket, false);
            if (name == "forgelink_flatten_terrain") return ShapeTerrain(scene, args, ticket, true);
            if (name == "forgelink_place_flora") return PlaceFlora(scene, args, ticket);
            return Error("不支持该地图操作。");
        }

        private static JObject TerrainInfo(Scene scene)
        {
            if (!scene.ContainsTerrain) return Error("当前场景没有地形。");
            Vec2i nodes; float size; int layers, version;
            scene.GetTerrainData(out nodes, out size, out layers, out version);
            string[] names = NativePaintSurface.ReadLayerNames(scene);
            JObject liveSettings;
            try
            {
                var observed = NativeTerrainBlend.ObserveLayerSettings(scene);
                if (!names.SequenceEqual(observed.Select(value => (string)value["name"]), StringComparer.Ordinal))
                    throw new InvalidOperationException("读取期间地表层发生变化。");
                liveSettings = new JObject { ["available"] = true, ["layers"] = observed,
                    ["note"] = "当前版本的实时采样仅包含各季节混合参数和原始植被层标记，季节使用原生索引；不包含植物种类、密度或视觉效果。标记为假不代表该图层没有绑定植物。" };
            }
            catch (Exception ex)
            {
                liveSettings = new JObject { ["available"] = false, ["note"] = "实时图层设置暂不可用：" + ex.Message };
            }
            return new JObject { ["ok"] = true, ["nodesX"] = nodes.X, ["nodesY"] = nodes.Y, ["nodeSize"] = size,
                ["liveLayerSettings"] = liveSettings,
                ["layers"] = new JArray(names.Select((value, index) => {
                    string physics = null;
                    try { var material = scene.GetTerrainPhysicsMaterialAtLayer(index); if (material.IsValid) physics = material.Name; }
                    catch (Exception) { }
                    return new JObject { ["id"] = index + 1, ["name"] = value, ["physicsMaterial"] = physics };
                })) };
        }

        private static JObject LayerFloraInfo(Scene scene, JObject args)
        {
            if (!scene.ContainsTerrain) return Error("当前场景没有地形。");
            if (args["layer"]?.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)args["layer"]) ||
                !TryPageNumber(args["offset"], 0, 0, 1024, out int offset) ||
                (args["revision"] != null && args["revision"].Type != JTokenType.Null && args["revision"].Type != JTokenType.String))
                return Error("请提供有效的图层名称和分页参数。");
            try { return NativeTerrainFloraObservation.Read(scene, (string)args["layer"], offset, (string)args["revision"]); }
            catch (Exception ex) { return Error(ex.Message); }
        }

        private static JObject ObservePlacedFlora(Scene scene, JObject args)
        {
            if (!scene.ContainsTerrain || !Policy.TryGetBox(SceneIdentity(), out var box))
                return Error("请先在当前场景设置 Box，再观察范围内的独立植被。");
            if (!TryPageNumber(args["offset"], 0, 0, 8192, out int offset) ||
                (args["revision"] != null && args["revision"].Type != JTokenType.Null && args["revision"].Type != JTokenType.String))
                return Error("独立植被分页参数无效。");
            try { return AiPlacedFloraQuery.Page(NativeFloraObservation.Capture(scene), box, SceneIdentity(), offset, (string)args["revision"]); }
            catch (Exception ex) { return Error(ex.Message); }
        }

        private static JObject TransformObject(Scene scene, JObject args, AiEditTicket ticket)
        {
            const string operation = "transform_object"; string logId = model.BeginOperation(operation, args.ToString(Formatting.None));
            bool mutationAttempted = false, logged = false;
            try
            {
                if ((Session.IsActive && !HostedRoom.IsRunning) || AutoBackup.IsWorking || DisconnectSave.IsWriteInProgress || MBEditor.IsEditorMissionOn())
                    return Reject("当前是协作加入者，或地图正在保存/运行；暂不能进行 AI 编辑。");
                if (Input.IsKeyDown(InputKey.LeftMouseButton)) return Reject("你正在使用鼠标；请等当前操作结束后重试。");
                string id = (string)args["id"], expected = (string)args["expectedRevision"];
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(expected) ||
                    !TryNumber(args["rotateDegrees"], out float degrees) || !TryNumber(args["scaleFactor"], out float scale) ||
                    Math.Abs(degrees) > 360 || scale < 0.1 || scale > 5) return Reject("旋转角度或缩放比例无效。");
                var item = FindEditableEntity(scene, id);
                if (item == null) return Reject("物件不存在或身份无法唯一确认，请重新读取场景。");
                var original = EntityBounds(item); var frame = item.GetGlobalFrame();
                if (!string.Equals(Revision(item, original), expected, StringComparison.Ordinal)) return Reject("物件已发生变化，请重新读取后再决定。");
                double angle = degrees * Math.PI / 180, cos = Math.Cos(angle), sin = Math.Sin(angle);
                var predicted = TransformBounds(original, frame.origin, cos, sin, scale);
                if (!Policy.TryBeginObject(ticket, SceneIdentity(), predicted, original, out var lease))
                    return Reject("变换后的完整物件可能超出 Box，或场景、范围与暂停状态已改变。");
                using (lease)
                {
                    Vec3 Rotate(Vec3 axis) => new Vec3((float)((axis.x * cos - axis.y * sin) * scale),
                        (float)((axis.x * sin + axis.y * cos) * scale), (float)(axis.z * scale));
                    frame.rotation.s = Rotate(frame.rotation.s); frame.rotation.f = Rotate(frame.rotation.f); frame.rotation.u = Rotate(frame.rotation.u);
                    mutationAttempted = true; item.SetGlobalFrame(frame, true);
                    item.UpdateTriadFrameForEditor(); item.UpdateTriadFrameForEditorForAllChildren();
                    var actual = EntityBounds(item);
                    if (!Policy.TryGetBox(SceneIdentity(), out var box) || !box.Contains(actual))
                        throw new InvalidOperationException("引擎返回的物件边界与预期不一致。");
                    model.EndOperation(logId, operation, "applied", item.GetPrefabName() + "：旋转 " + degrees + " 度，缩放倍数 " + scale);
                    logged = true;
                    return new JObject { ["ok"] = true, ["id"] = id, ["revision"] = Revision(item, actual), ["bounds"] = BoxJson(actual) };
                }
            }
            catch (Exception ex)
            {
                if (!logged) try { model.EndOperation(logId, operation, mutationAttempted ? "unknown" : "failed", ex.Message); logged = true; } catch (Exception) { }
                if (mutationAttempted) Policy.Pause();
                return Error(mutationAttempted ? "物件变换结果需要检查，编辑已暂停。" : ex.Message);
            }
            JObject Reject(string reason) { model.EndOperation(logId, operation, "rejected", reason); logged = true; return Error(reason); }
        }

        private static AiBounds TransformBounds(AiBounds bounds, Vec3 origin, double cos, double sin, double scale)
        {
            double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
            double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;
            foreach (double x in new[] { bounds.MinX, bounds.MaxX }) foreach (double y in new[] { bounds.MinY, bounds.MaxY }) foreach (double z in new[] { bounds.MinZ, bounds.MaxZ })
            {
                double dx = x - origin.x, dy = y - origin.y, dz = z - origin.z;
                double px = origin.x + (dx * cos - dy * sin) * scale, py = origin.y + (dx * sin + dy * cos) * scale, pz = origin.z + dz * scale;
                minX = Math.Min(minX, px); minY = Math.Min(minY, py); minZ = Math.Min(minZ, pz);
                maxX = Math.Max(maxX, px); maxY = Math.Max(maxY, py); maxZ = Math.Max(maxZ, pz);
            }
            return new AiBounds(minX, minY, minZ, maxX, maxY, maxZ);
        }

        private static JObject DeleteObject(Scene scene, JObject args, AiEditTicket ticket)
        {
            const string operation = "delete_object"; string logId = model.BeginOperation(operation, args.ToString(Formatting.None));
            bool mutationAttempted = false, logged = false;
            try
            {
                if ((Session.IsActive && !HostedRoom.IsRunning) || AutoBackup.IsWorking || DisconnectSave.IsWriteInProgress || MBEditor.IsEditorMissionOn())
                    return Reject("当前是协作加入者，或地图正在保存/运行；暂不能进行 AI 编辑。");
                if (Input.IsKeyDown(InputKey.LeftMouseButton)) return Reject("你正在使用鼠标；请等当前操作结束后重试。");
                string id = (string)args["id"], expected = (string)args["expectedRevision"];
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(expected)) return Reject("物件标识或版本无效。");
                var item = FindEditableEntity(scene, id);
                if (item == null) return Reject("物件不存在或身份无法唯一确认，请重新读取场景。");
                var original = EntityBounds(item);
                if (!string.Equals(Revision(item, original), expected, StringComparison.Ordinal)) return Reject("物件已发生变化，请重新读取后再决定。");
                if (ManagedScriptCatalog.Requirements(item).Length != 0) return Reject("带脚本的物件暂不支持删除。");
                if (!Policy.TryBeginObject(ticket, SceneIdentity(), original, original, out var lease))
                    return Reject("物件不完全位于 Box 内，或场景、范围与暂停状态已改变。");
                using (lease)
                {
                    string prefab = item.GetPrefabName(); UIntPtr pointer = item.Pointer;
                    mutationAttempted = true; item.Remove(0);
                    var remaining = new List<GameEntity>(); scene.GetEntities(ref remaining);
                    if (remaining.Any(value => value != null && value.Pointer == pointer)) throw new InvalidOperationException("引擎未确认物件已移除。");
                    model.EndOperation(logId, operation, "applied", prefab + "（id=" + id + "）"); logged = true;
                    return new JObject { ["ok"] = true, ["id"] = id };
                }
            }
            catch (Exception ex)
            {
                if (!logged) try { model.EndOperation(logId, operation, mutationAttempted ? "unknown" : "failed", ex.Message); logged = true; } catch (Exception) { }
                if (mutationAttempted) Policy.Pause();
                return Error(mutationAttempted ? "物件删除结果需要检查，编辑已暂停。" : ex.Message);
            }
            JObject Reject(string reason) { model.EndOperation(logId, operation, "rejected", reason); logged = true; return Error(reason); }
        }

        private static JObject SampleTerrain(Scene scene, JObject args)
        {
            if (!scene.ContainsTerrain || !TryNumber(args["x"], out float x) || !TryNumber(args["y"], out float y) ||
                !Policy.TryGetBox(SceneIdentity(), out var box)) return Error("请先设置范围并提供有效的地形坐标。");
            Vec2i nodes; float size; int layers, version; scene.GetTerrainData(out nodes, out size, out layers, out version);
            if (x < 0 || y < 0 || x > nodes.X * size || y > nodes.Y * size) return Error("坐标超出地形。");
            float z = scene.GetTerrainHeight(new Vec2(x, y));
            if (!box.ContainsPoint(x, y, z)) return Error("该地面位置不在 Box 内。");
            var result = new JObject { ["ok"] = true, ["x"] = x, ["y"] = y, ["z"] = z };
            try
            {
                result["layerWeights"] = JObject.FromObject(NativePaintSurface.SamplePoint(scene, x, y));
                result["note"] = "地表权重是当前最近采样点，不直接证明贴图外观或植被散射。";
            }
            catch (Exception) { result["layerWeights"] = JValue.CreateNull(); result["note"] = "地面高度已读取；当前位置的图层权重不可用。"; }
            return result;
        }

        private static JObject SampleTerrainGrid(Scene scene, JObject args)
        {
            if (!scene.ContainsTerrain || !Policy.TryGetBox(SceneIdentity(), out var box) ||
                !TryNumber(args["minX"], out float minX) || !TryNumber(args["minY"], out float minY) ||
                !TryNumber(args["maxX"], out float maxX) || !TryNumber(args["maxY"], out float maxY) ||
                !TryGridSize(args["rows"], out int rows) || !TryGridSize(args["columns"], out int columns) ||
                minX >= maxX || minY >= maxY)
                return Error("请先设置范围，并提供有效的网格边界和 2–15 行列数。");
            Vec2i nodes; float size; int layers, version; scene.GetTerrainData(out nodes, out size, out layers, out version);
            if (nodes.X < 1 || nodes.Y < 1 || float.IsNaN(size) || float.IsInfinity(size) || size <= 0 ||
                minX < 0 || minY < 0 || maxX >= nodes.X * (double)size || maxY >= nodes.Y * (double)size ||
                minX < box.MinX || minY < box.MinY || maxX > box.MaxX || maxY > box.MaxY)
                return Error("网格必须完全位于当前地形和 Box 的水平范围内。");
            var values = new JArray(); int included = 0; double low = double.PositiveInfinity, high = double.NegativeInfinity;
            for (int row = 0; row < rows; row++)
            {
                var line = new JArray();
                float y = (float)(minY + (maxY - (double)minY) * row / (rows - 1));
                for (int column = 0; column < columns; column++)
                {
                    float x = (float)(minX + (maxX - (double)minX) * column / (columns - 1));
                    float z = scene.GetTerrainHeight(new Vec2(x, y));
                    if (!box.ContainsPoint(x, y, z)) line.Add(JValue.CreateNull());
                    else { line.Add(z); included++; low = Math.Min(low, z); high = Math.Max(high, z); }
                }
                values.Add(line);
            }
            return new JObject { ["ok"] = true, ["minX"] = minX, ["minY"] = minY, ["maxX"] = maxX, ["maxY"] = maxY,
                ["rows"] = rows, ["columns"] = columns, ["values"] = values, ["included"] = included,
                ["minHeight"] = included == 0 ? JValue.CreateNull() : (JToken)new JValue(low),
                ["maxHeight"] = included == 0 ? JValue.CreateNull() : (JToken)new JValue(high),
                ["note"] = "按行对应 Y、按列对应 X 均匀采样；null 表示地面高度无效或超出 Box 的高度范围。采样不是完整地形。" };
        }

        private static bool TryGridSize(JToken token, out int value)
        {
            value = 0;
            return token != null && token.Type == JTokenType.Integer && int.TryParse(token.ToString(), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out value) && value >= 2 && value <= 15;
        }

        private static JObject PaintTerrain(Scene scene, JObject args, AiEditTicket ticket, bool erase)
        {
            string operation = erase ? "erase_terrain" : "paint_terrain";
            string logId = model.BeginOperation(operation, args.ToString(Formatting.None)); bool mutationAttempted = false, logged = false;
            try
            {
                if ((Session.IsActive && !HostedRoom.IsRunning) || AutoBackup.IsWorking || DisconnectSave.IsWriteInProgress || MBEditor.IsEditorMissionOn())
                    return Reject("当前是协作加入者，或地图正在保存/运行；暂不能进行 AI 编辑。");
                if (Input.IsKeyDown(InputKey.LeftMouseButton)) return Reject("你正在使用鼠标；请等当前操作结束后重试。");
                if (!scene.ContainsTerrain || Policy.Paused || !Policy.TryGetBox(SceneIdentity(), out var box) ||
                    !TryNumber(args["x"], out float x) || !TryNumber(args["y"], out float y) || !TryNumber(args["radius"], out float radius) ||
                    !TryNumber(args["strength"], out float strength)) return Reject("地表笔刷参数无效，或编辑已暂停。");
                string name = (string)args["layer"];
                string[] names = NativePaintSurface.ReadLayerNames(scene);
                int layer = Array.FindIndex(names, value => string.Equals(value, name, StringComparison.Ordinal));
                if (layer < 0) return Reject("找不到该地表材质层，请先读取当前场景的材质层。");
                JObject flora = NativeTerrainFloraObservation.Read(scene, name, 0, null);
                if ((int)flora["total"] != 0 || NativeTerrainFloraObservation.HasUnaccountedInheritedFlora(scene, name))
                    return Reject("该图层绑定了植被，请使用对应的植被图层绘制或擦除工具，以同步生成植被。");
                string schema;
                using (var sha = SHA256.Create()) schema = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n", names)))).Replace("-", "").ToLowerInvariant();
                var before = NativePaintSurface.CaptureSelected(scene, schema, layer + 1);
                var plan = AiTerrainPaintPlan.Create(before, layer + 1, x, y, radius, strength, box,
                    (px, py) => scene.GetTerrainHeight(new Vec2((float)px, (float)py)), erase);
                if (!Policy.TryBeginBrush(ticket, SceneIdentity(), x, y, radius, plan.Margin, plan.Affected, out var lease))
                    return Reject("地表笔刷超出 Box，或场景、范围与暂停状态已改变。");
                using (lease)
                {
                    if (Input.IsKeyDown(InputKey.LeftMouseButton)) return Reject("你正在使用鼠标；请等当前操作结束后重试。");
                    if (!names.SequenceEqual(NativePaintSurface.ReadLayerNames(scene), StringComparer.Ordinal))
                        return Reject("地表图层已经改变，请重新读取后再绘制。");
                    mutationAttempted = true;
                    NativePaintSurface.ApplySelectedSnapshot(scene, before, plan.Proposed, layer + 1);
                    model.EndOperation(logId, operation, "applied", name + "，采样数=" + plan.ChangedSamples + "，中心=(" + x + "," + y + ")，半径=" + radius);
                    logged = true;
                    return new JObject { ["ok"] = true, ["changedSamples"] = plan.ChangedSamples, ["layer"] = name,
                        ["note"] = "已更新图层权重；不能据此认定植被散射已刷新或贴图外观已核实。" };
                }
            }
            catch (Exception ex)
            {
                if (!logged) try { model.EndOperation(logId, operation, mutationAttempted ? "unknown" : "failed", ex.Message); logged = true; } catch (Exception) { }
                if (mutationAttempted) Policy.Pause();
                return Error(mutationAttempted ? "地表绘制结果需要检查，编辑已暂停。" : ex.Message);
            }
            JObject Reject(string reason) { model.EndOperation(logId, operation, "rejected", reason); logged = true; return Error(reason); }
        }

        private static JObject AddLayerFlora(Scene scene, JObject args, AiEditTicket ticket)
        {
            const string operation = "add_layer_flora";
            string logId = model.BeginOperation(operation, args.ToString(Formatting.None)); bool mutationAttempted = false, logged = false;
            try
            {
                if (Session.IsActive || HostedRoom.IsRunning || AutoBackup.IsWorking || DisconnectSave.IsWriteInProgress || MBEditor.IsEditorMissionOn())
                    return Reject("多人协同或地图保存/运行期间不能配置图层植被。");
                if (Input.IsKeyDown(InputKey.LeftMouseButton)) return Reject("你正在使用鼠标；请等当前操作结束后重试。");
                if (!scene.ContainsTerrain || Policy.Paused || !Policy.TryGetBox(SceneIdentity(), out var box)) return Reject("请先确认当前编辑范围。");
                string name = (string)args["layer"], revision = (string)args["revision"];
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(revision)) return Reject("请先读取目标图层植被并提供版本。");
                AiLayerFloraSpec[] specs = AiLayerFloraSpec.Parse(args["flora"]);
                string[] names = NativePaintSurface.ReadLayerNames(scene);
                int layer = Array.FindIndex(names, value => string.Equals(value, name, StringComparison.Ordinal));
                if (layer < 1) return Reject("找不到可编辑的地表图层，请重新读取。");
                JObject old = NativeTerrainFloraObservation.Read(scene, name, 0, revision);
                bool empty = (int)old["total"] == 0;
                if (NativeTerrainFloraObservation.HasUnaccountedInheritedFlora(scene, name)) return Reject("无法确认图层的继承植被，请先检查图层设置。");
                string root = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "Modules"));
                double modelRadius = empty ? 0 : InspectLayerFloraRadius(scene, name, old, root);
                if (!empty && ((JArray)old["entries"]).OfType<JObject>().Any(item =>
                    specs.Any(spec => string.Equals(spec.Name, (string)item["name"], StringComparison.OrdinalIgnoreCase))))
                    return Reject("图层已包含所选植物；如只调整密度，请使用密度设置。");
                if ((int)old["total"] + specs.Length * 4 > 32) return Reject("该图层的植物种类过多，暂不能继续添加。");
                var entries = AiFloraCatalog.FindMany(root, specs.Select(value => value.Name));
                for (int i = 0; i < specs.Length; i++)
                {
                    if (entries[i] == null) return Reject("请先搜索并确认植被素材：" + specs[i].Name);
                    modelRadius = Math.Max(modelRadius, NativePlacedFlora.Measure(scene, entries[i], 0, 0, 0, specs[i].MaxSize).MaxX);
                }
                var prepared = NativeTerrainFloraConfig.Prepare(scene, specs);
                string schema;
                using (var sha = SHA256.Create()) schema = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n", names)))).Replace("-", "").ToLowerInvariant();
                var before = NativePaintSurface.CaptureSelected(scene, schema, layer + 1);
                var heights = NativeTerrainHeight.Capture(scene);
                AiBounds? footprint = AiLayerFloraFootprint.RequireInside(before, heights, layer + 1, modelRadius, box);
                NativeTerrainFloraConfig.AssertExistingLayerReady(scene, layer, empty);
                if (empty) NativeTerrainScatter.CheckOtherLayersReadyForExisting(scene, layer);
                else NativeTerrainScatter.AssertTargetPositions(scene, layer, box, modelRadius);
                AiBounds affected = footprint ?? new AiBounds(box.CenterX, box.CenterY, box.CenterZ, box.CenterX, box.CenterY, box.CenterZ);
                if (!Policy.TryBeginObject(ticket, SceneIdentity(), affected, null, out var lease))
                    return Reject("图层已有绘制超出 Box，或场景、范围与暂停状态已改变。");
                using (lease)
                {
                    if (Input.IsKeyDown(InputKey.LeftMouseButton)) return Reject("你正在使用鼠标；请等当前操作结束后重试。");
                    if (!names.SequenceEqual(NativePaintSurface.ReadLayerNames(scene), StringComparer.Ordinal) ||
                        before.Fingerprint() != NativePaintSurface.CaptureSelected(scene, schema, layer + 1).Fingerprint() ||
                        !NativeTerrainHeight.Same(heights, NativeTerrainHeight.Capture(scene))) return Reject("地形已变化，请重新读取后再配置。");
                    NativeTerrainFloraObservation.Read(scene, name, 0, revision);
                    if (NativeTerrainFloraObservation.HasUnaccountedInheritedFlora(scene, name)) return Reject("图层继承配置已变化，请重新读取。");
                    NativeTerrainFloraConfig.AssertExistingLayerReady(scene, layer, empty);
                    if (empty) NativeTerrainScatter.CheckOtherLayersReadyForExisting(scene, layer);
                    else NativeTerrainScatter.AssertTargetPositions(scene, layer, box, modelRadius);
                    mutationAttempted = true;
                    NativeTerrainBlend.EnableExistingFloraLayer(scene, layer);
                    int addedRecords = 0;
                    try { addedRecords = NativeTerrainFloraConfig.ApplyExistingLayer(scene, layer, prepared); }
                    finally { NativeTerrainScatter.InitializeConfiguredExistingLayer(scene, layer, box, modelRadius); }
                    if (!NativeTerrainHeight.Same(heights, NativeTerrainHeight.Capture(scene))) throw new InvalidOperationException("植被配置改变了地形高度。");
                    JObject after = NativeTerrainFloraObservation.Read(scene, name, 0, null);
                    if (addedRecords < specs.Length * 4 || (int)after["total"] != (int)old["total"] + addedRecords)
                        throw new InvalidOperationException("植物配置未能完整确认。");
                    int copiedInherited = addedRecords - specs.Length * 4;
                    model.EndOperation(logId, operation, "applied", name + "，添加 " + specs.Length + " 种植物"); logged = true;
                    return new JObject { ["ok"] = true, ["layer"] = name, ["revision"] = after["revision"].DeepClone(),
                        ["materializedInheritedEntries"] = copiedInherited,
                        ["flora"] = new JArray(specs.Select(value => new JObject { ["name"] = value.Name, ["density"] = value.Density })),
                        ["note"] = copiedInherited > 0 ? "已保留继承季节的原植物参数并复制为各季独立记录，再添加所选植物；后续季节参数可分别修改。纹理和混合参数未修改，地图尚未保存。" :
                            "已为四季添加所选植物并更新已绘制区域；纹理和混合参数未修改，地图尚未保存。" };
                }
            }
            catch (Exception ex)
            {
                if (!logged) try { model.EndOperation(logId, operation, mutationAttempted ? "unknown" : "failed", ex.Message); logged = true; } catch (Exception) { }
                if (mutationAttempted) Policy.Pause();
                return Error(mutationAttempted ? "添加图层植被后的状态需要检查，编辑已暂停：" + ex.Message : ex.Message);
            }
            JObject Reject(string reason) { model.EndOperation(logId, operation, "rejected", reason); logged = true; return Error(reason); }
        }

        private static JObject SetLayerFloraDensity(Scene scene, JObject args, AiEditTicket ticket)
        {
            const string operation = "set_layer_flora_density";
            string logId = model.BeginOperation(operation, args.ToString(Formatting.None)); bool mutationAttempted = false, logged = false;
            try
            {
                if (Session.IsActive || HostedRoom.IsRunning || AutoBackup.IsWorking || DisconnectSave.IsWriteInProgress || MBEditor.IsEditorMissionOn())
                    return Reject("多人协同或地图保存/运行期间不能调整植被。");
                if (Input.IsKeyDown(InputKey.LeftMouseButton)) return Reject("你正在使用鼠标；请等当前操作结束后重试。");
                if (!scene.ContainsTerrain || Policy.Paused || !Policy.TryGetBox(SceneIdentity(), out var box)) return Reject("请先确认当前编辑范围。");
                string name = (string)args["layer"], revision = (string)args["revision"];
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(revision)) return Reject("请先读取该图层植被并提供版本。");
                var requested = args["flora"] as JArray;
                if (requested == null || requested.OfType<JObject>().Any(item => item.Properties().Any(p => p.Name != "name" && p.Name != "density")))
                    return Reject("密度调整只接受植物名称和密度。");
                var specs = AiLayerFloraSpec.Parse(requested);
                string[] names = NativePaintSurface.ReadLayerNames(scene);
                int layer = Array.FindIndex(names, value => string.Equals(value, name, StringComparison.Ordinal));
                if (layer < 1) return Reject("找不到可编辑的植被图层，请重新读取当前地表层。");
                JObject flora = NativeTerrainFloraObservation.Read(scene, name, 0, revision);
                string root = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "Modules"));
                double modelRadius = InspectLayerFloraRadius(scene, name, flora, root);
                var prepared = NativeTerrainFloraConfig.Prepare(scene, specs);
                string schema;
                using (var sha = SHA256.Create()) schema = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n", names)))).Replace("-", "").ToLowerInvariant();
                var before = NativePaintSurface.CaptureSelected(scene, schema, layer + 1);
                var heights = NativeTerrainHeight.Capture(scene);
                AiBounds? footprint = AiLayerFloraFootprint.RequireInside(before, heights, layer + 1, modelRadius, box);
                NativeTerrainScatter.AssertTargetPositions(scene, layer, box, modelRadius);
                AiBounds affected = footprint ?? new AiBounds(box.CenterX, box.CenterY, box.CenterZ, box.CenterX, box.CenterY, box.CenterZ);
                if (!Policy.TryBeginObject(ticket, SceneIdentity(), affected, null, out var lease))
                    return Reject("图层已有绘制超出 Box，或场景、范围与暂停状态已改变。");
                using (lease)
                {
                    if (Input.IsKeyDown(InputKey.LeftMouseButton)) return Reject("你正在使用鼠标；请等当前操作结束后重试。");
                    if (!names.SequenceEqual(NativePaintSurface.ReadLayerNames(scene), StringComparer.Ordinal) ||
                        before.Fingerprint() != NativePaintSurface.CaptureSelected(scene, schema, layer + 1).Fingerprint() ||
                        !NativeTerrainHeight.Same(heights, NativeTerrainHeight.Capture(scene))) return Reject("地形已变化，请重新读取后再调整。");
                    NativeTerrainFloraObservation.Read(scene, name, 0, revision);
                    if (NativeTerrainFloraObservation.HasUnaccountedInheritedFlora(scene, name)) return Reject("植被继承配置已变化，请重新读取。");
                    NativeTerrainScatter.AssertTargetPositions(scene, layer, box, modelRadius);
                    mutationAttempted = true;
                    int changed = NativeTerrainFloraConfig.ApplyDensities(scene, layer, prepared);
                    if (changed != 0) NativeTerrainScatter.GenerateExistingLayerAllSeasons(scene, layer, box, modelRadius);
                    if (!NativeTerrainHeight.Same(heights, NativeTerrainHeight.Capture(scene))) throw new InvalidOperationException("植被刷新改变了地形高度。");
                    JObject after = NativeTerrainFloraObservation.Read(scene, name, 0, null);
                    model.EndOperation(logId, operation, "applied", name + "，调整了 " + changed + " 条直接植被密度记录，四季按其继承关系生效"); logged = true;
                    return new JObject { ["ok"] = true, ["layer"] = name, ["changedSeasonEntries"] = changed,
                        ["changedDirectEntries"] = changed, ["affectedSeasons"] = 4, ["revision"] = after["revision"].DeepClone(),
                        ["note"] = "已调整该图层的植物密度并刷新已初始化的植被；其他季节可能继承同一记录，其未初始化的视口效果尚待验证。相同图层所有绘制位置共用设置，地图尚未保存。" };
                }
            }
            catch (Exception ex)
            {
                if (!logged) try { model.EndOperation(logId, operation, mutationAttempted ? "unknown" : "failed", ex.Message); logged = true; } catch (Exception) { }
                if (mutationAttempted) Policy.Pause();
                return Error(mutationAttempted ? "植被密度调整后的状态需要检查，编辑已暂停：" + ex.Message : ex.Message);
            }
            JObject Reject(string reason) { model.EndOperation(logId, operation, "rejected", reason); logged = true; return Error(reason); }
        }

        private static JObject PaintScatterTerrain(Scene scene, JObject args, AiEditTicket ticket, bool erase)
        {
            string operation = erase ? "erase_scatter_terrain" : "paint_scatter_terrain";
            string logId = model.BeginOperation(operation, args.ToString(Formatting.None)); bool mutationAttempted = false, logged = false;
            try
            {
                if (Session.IsActive || HostedRoom.IsRunning || AutoBackup.IsWorking || DisconnectSave.IsWriteInProgress || MBEditor.IsEditorMissionOn())
                    return Reject("多人协同或地图保存/运行期间不能进行植被图层操作。");
                if (Input.IsKeyDown(InputKey.LeftMouseButton)) return Reject("你正在使用鼠标；请等当前操作结束后重试。");
                if (!scene.ContainsTerrain || Policy.Paused || !Policy.TryGetBox(SceneIdentity(), out var box) ||
                    !TryNumber(args["x"], out float x) || !TryNumber(args["y"], out float y) || !TryNumber(args["radius"], out float radius) ||
                    !TryNumber(args["strength"], out float strength)) return Reject("地表笔刷参数无效，或编辑已暂停。");
                string name = (string)args["layer"];
                string[] names = NativePaintSurface.ReadLayerNames(scene);
                int layer = Array.FindIndex(names, value => string.Equals(value, name, StringComparison.Ordinal));
                if (layer < 1) return Reject("找不到可编辑的植被图层，请重新读取当前地表层。");
                JObject flora = NativeTerrainFloraObservation.Read(scene, name, 0, null);
                string revision = (string)flora["revision"];
                string root = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "Modules"));
                double modelRadius = InspectLayerFloraRadius(scene, name, flora, root);
                string schema;
                using (var sha = SHA256.Create()) schema = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n", names)))).Replace("-", "").ToLowerInvariant();
                var before = NativePaintSurface.CaptureSelected(scene, schema, layer + 1);
                var heights = NativeTerrainHeight.Capture(scene);
                var plan = AiTerrainPaintPlan.Create(before, layer + 1, x, y, radius, strength, box,
                    (px, py) => scene.GetTerrainHeight(new Vec2((float)px, (float)py)), erase);
                AiLayerFloraFootprint.RequireInside(before, heights, layer + 1, modelRadius, box);
                AiBounds affected = AiScatterBounds.ForBrush(heights, modelRadius, box, x, y, radius, plan.Margin);
                NativeTerrainScatter.AssertTargetPositions(scene, layer, box, modelRadius);
                if (!Policy.TryBeginBrush(ticket, SceneIdentity(), x, y, radius, plan.Margin, affected, out var lease))
                    return Reject("植被笔刷超出 Box，或场景、范围与暂停状态已改变。");
                using (lease)
                {
                    if (Input.IsKeyDown(InputKey.LeftMouseButton)) return Reject("你正在使用鼠标；请等当前操作结束后重试。");
                    if (!names.SequenceEqual(NativePaintSurface.ReadLayerNames(scene), StringComparer.Ordinal) ||
                        before.Fingerprint() != NativePaintSurface.CaptureSelected(scene, schema, layer + 1).Fingerprint() ||
                        !NativeTerrainHeight.Same(heights, NativeTerrainHeight.Capture(scene))) return Reject("地形已变化，请重新读取后再绘制。");
                    NativeTerrainFloraObservation.Read(scene, name, 0, revision);
                    if (NativeTerrainFloraObservation.HasUnaccountedInheritedFlora(scene, name)) return Reject("植被继承配置已变化，请重新读取。");
                    NativeTerrainScatter.AssertTargetPositions(scene, layer, box, modelRadius);
                    mutationAttempted = true;
                    NativePaintSurface.ApplySelectedSnapshot(scene, before, plan.Proposed, layer + 1);
                    int accepted = NativeTerrainScatter.GenerateExistingLayerAllSeasons(scene, layer, box, modelRadius);
                    if (!NativeTerrainHeight.Same(heights, NativeTerrainHeight.Capture(scene))) throw new InvalidOperationException("植被刷新改变了地形高度。");
                    model.EndOperation(logId, operation, "applied", name + "，采样数=" + plan.ChangedSamples + "，中心=(" + x + "," + y + ")，半径=" + radius);
                    logged = true;
                    return new JObject { ["ok"] = true, ["layer"] = name, ["changedSamples"] = plan.ChangedSamples,
                        ["acceptedCandidates"] = accepted, ["note"] = "已更新 Box 内图层权重并按四季配置更新该图层植被；地图尚未保存。" };
                }
            }
            catch (Exception ex)
            {
                if (!logged) try { model.EndOperation(logId, operation, mutationAttempted ? "unknown" : "failed", ex.Message); logged = true; } catch (Exception) { }
                if (mutationAttempted) Policy.Pause();
                return Error(mutationAttempted ? "植被图层绘制后的状态需要检查，编辑已暂停：" + ex.Message : ex.Message);
            }
            JObject Reject(string reason) { model.EndOperation(logId, operation, "rejected", reason); logged = true; return Error(reason); }
        }

        private static double InspectLayerFloraRadius(Scene scene, string name, JObject flora, string root)
        {
            if ((int)flora["total"] == 0 || flora["nextOffset"].Type != JTokenType.Null || NativeTerrainFloraObservation.HasUnaccountedInheritedFlora(scene, name))
                throw new InvalidOperationException("无法完整确认该图层的直接及继承植被，暂不能安全生成；请先检查图层配置。");
            var byKind = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
            foreach (JObject item in ((JArray)flora["entries"]).OfType<JObject>())
            {
                string kind = (string)item["name"];
                if (string.IsNullOrWhiteSpace(kind) || !(item["sizeMax"] is JArray sizes) || sizes.Count != 3 ||
                    !TryNumber(item["colonyRadius"], out float colonyRadius) || Math.Abs(colonyRadius) > .0001f ||
                    !TryNumber(item["weightOffset"], out float weightOffset) || weightOffset < 0 || weightOffset > 1)
                    throw new InvalidOperationException("该图层含有暂无法确认完整范围的植物或群落配置。");
                float scale = 0;
                foreach (JToken size in sizes)
                {
                    if (!TryNumber(size, out float value) || value <= 0 || value > 5) throw new InvalidOperationException("植被大小超出安全检查范围。");
                    scale = Math.Max(scale, value);
                }
                if (!byKind.TryGetValue(kind, out float old) || scale > old) byKind[kind] = scale;
            }
            if (byKind.Count == 0 || byKind.Count > 32) throw new InvalidOperationException("该图层的植被种类无法完整确认。");
            double radius = 0;
            var kinds = byKind.ToArray();
            var entries = AiFloraCatalog.FindMany(root, kinds.Select(value => value.Key));
            for (int i = 0; i < kinds.Length; i++)
            {
                if (entries[i] == null) throw new InvalidOperationException("请先搜索并确认该图层的植被素材：" + kinds[i].Key);
                radius = Math.Max(radius, NativePlacedFlora.Measure(scene, entries[i], 0, 0, 0, kinds[i].Value).MaxX);
            }
            return radius;
        }

        private static JObject CreateAndPaintTerrain(Scene scene, JObject args, AiEditTicket ticket, bool scatter = false, bool customScatter = false)
        {
            string operation = customScatter ? "create_custom_scatter_terrain" : scatter ? "create_scatter_terrain" : "create_and_paint_terrain";
            string logId = model.BeginOperation(operation, args.ToString(Formatting.None)); bool mutationAttempted = false, logged = false;
            try
            {
                // A new layer changes the scene-wide schema; it cannot be
                // synchronized safely by the current multiplayer protocol.
                if (Session.IsActive || HostedRoom.IsRunning || AutoBackup.IsWorking || DisconnectSave.IsWriteInProgress || MBEditor.IsEditorMissionOn())
                    return Reject("多人协同或地图保存/运行期间不能新增地表层。");
                if (Input.IsKeyDown(InputKey.LeftMouseButton)) return Reject("你正在使用鼠标；请等当前操作结束后重试。");
                if (!scene.ContainsTerrain || Policy.Paused || !Policy.TryGetBox(SceneIdentity(), out var box) ||
                    !TryNumber(args["x"], out float x) || !TryNumber(args["y"], out float y) || !TryNumber(args["radius"], out float radius) ||
                    !TryNumber(args["strength"], out float strength)) return Reject("地表笔刷参数无效，或编辑已暂停。");
                string template = scatter && !customScatter ? AiScatterPreset.Name : (string)args["template"];
                string layerName = customScatter ? (string)args["layer"] : template;
                if (customScatter && (string.IsNullOrWhiteSpace(layerName) || layerName.Length > 128 ||
                    layerName.Any(ch => !((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') ||
                        (ch >= '0' && ch <= '9') || ch == '_'))))
                    return Reject("新图层名称只能包含字母、数字和下划线。");
                string root = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "Modules"));
                if (scatter && !customScatter) AiScatterPreset.Verify(root);
                else if (AiTerrainTemplateCatalog.Find(root, template) == null)
                    return Reject("请先搜索并选择可用的原版普通地表模板；植被散射模板暂不支持新增。");
                string[] names = NativePaintSurface.ReadLayerNames(scene);
                if (names.Contains(layerName, StringComparer.OrdinalIgnoreCase)) return Reject("场景已有同名地表层，请直接绘制已有层。");
                string schema;
                using (var sha = SHA256.Create()) schema = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n", names)))).Replace("-", "").ToLowerInvariant();
                var before = NativePaintSurface.Capture(scene, schema);
                var heights = NativeTerrainHeight.Capture(scene);
                var plan = AiTerrainLayerPlan.Create(before, names, layerName, x, y, radius, strength, box,
                    (px, py) => scene.GetTerrainHeight(new Vec2((float)px, (float)py)));
                double scatterRadius = 0;
                AiBounds scatterAffected = box;
                AiLayerFloraSpec[] floraSpecs = customScatter ? AiLayerFloraSpec.Parse(args["flora"]) : null;
                NativeTerrainFloraConfig.Prepared floraPrepared = null;
                if (scatter)
                {
                    NativeTerrainScatter.AssertReady(scene);
                    if (customScatter) NativeTerrainScatter.CheckOtherLayersReady(scene, names.Length);
                    var kinds = (customScatter ? floraSpecs.Select(value => (Name: value.Name, Scale: value.MaxSize)) :
                        AiScatterPreset.Kinds.Select(value => (Name: value, Scale: AiScatterPreset.MaximumScale))).ToArray();
                    var entries = AiFloraCatalog.FindMany(root, kinds.Select(value => value.Name));
                    for (int i = 0; i < kinds.Length; i++)
                    {
                        if (entries[i] == null) return Reject("请先搜索植被素材，确认所选植物的四季资源可以使用：" + kinds[i].Name);
                        scatterRadius = Math.Max(scatterRadius, NativePlacedFlora.Measure(scene, entries[i], 0, 0, 0, kinds[i].Scale).MaxX);
                    }
                    if (customScatter) floraPrepared = NativeTerrainFloraConfig.Prepare(scene, floraSpecs);
                    scatterAffected = AiScatterBounds.ForBrush(heights, scatterRadius, box, x, y, radius, plan.Brush.Margin);
                }
                if (!Policy.TryBeginBrush(ticket, SceneIdentity(), x, y, radius, plan.Brush.Margin, scatter ? scatterAffected : plan.Brush.Affected, out var lease))
                    return Reject("地表笔刷超出 Box，或场景、范围与暂停状态已改变。");
                using (lease)
                {
                    if (Input.IsKeyDown(InputKey.LeftMouseButton)) return Reject("你正在使用鼠标；请等当前操作结束后重试。");
                    if (!names.SequenceEqual(NativePaintSurface.ReadLayerNames(scene), StringComparer.Ordinal) ||
                        before.Fingerprint() != NativePaintSurface.Capture(scene, schema).Fingerprint() ||
                        !NativeTerrainHeight.Same(heights, NativeTerrainHeight.Capture(scene)))
                        return Reject("地形在准备期间发生变化，请重新读取后再绘制。");
                    // Check the catalog again immediately before native mutation.
                    if (scatter && !customScatter) { AiScatterPreset.Verify(root); NativeTerrainScatter.AssertReady(scene); }
                    else if (customScatter) { if (AiTerrainTemplateCatalog.Find(root, template) == null) return Reject("地表模板已发生变化，请重新搜索。"); NativeTerrainScatter.CheckOtherLayersReady(scene, names.Length); }
                    else if (AiTerrainTemplateCatalog.Find(root, template) == null) return Reject("地表模板已发生变化，请重新搜索。");
                    mutationAttempted = true;
                    IntPtr sourceMaterial = customScatter ? NativeTerrainLayer.AddEmptyNamed(scene, template, layerName, names.Length) : NativeTerrainLayer.AddEmpty(scene, template, names.Length);
                    if (!NativeTerrainHeight.Same(heights, NativeTerrainHeight.Capture(scene)))
                        throw new InvalidOperationException("新增地表层改变了地形高度。");
                    plan.VerifyAdded(NativePaintSurface.Capture(scene, schema), NativePaintSurface.ReadLayerNames(scene));
                    if (scatter) NativeTerrainBlend.ApplyNewScatterDefaults(scene, names.Length, sourceMaterial);
                    else NativeTerrainBlend.ApplyNewLayerDefaults(scene, names.Length, sourceMaterial);
                    if (customScatter)
                    {
                        try { NativeTerrainFloraConfig.ApplyNewLayer(scene, names.Length, floraPrepared); }
                        finally { NativeTerrainScatter.InitializeConfiguredNewLayer(scene, names.Length, box, scatterRadius); }
                    }
                    NativeTerrainMaterialBrush.PaintNewLayer(scene, names.Length + 1, x, y, radius, strength);
                    if (!NativeTerrainHeight.Same(heights, NativeTerrainHeight.Capture(scene)))
                        throw new InvalidOperationException("原生地表笔刷改变了地形高度。");
                    int changed = plan.VerifyPainted(NativePaintSurface.Capture(scene, schema), NativePaintSurface.ReadLayerNames(scene),
                        (px, py) => scene.GetTerrainHeight(new Vec2((float)px, (float)py)));
                    int accepted = customScatter ? NativeTerrainScatter.GenerateNewLayerAllSeasons(scene, names.Length, box, scatterRadius) :
                        scatter ? NativeTerrainScatter.GenerateNewLayer(scene, names.Length, box, scatterRadius) : 0;
                    if (scatter && (!NativeTerrainHeight.Same(heights, NativeTerrainHeight.Capture(scene)) ||
                        plan.VerifyPainted(NativePaintSurface.Capture(scene, schema), NativePaintSurface.ReadLayerNames(scene),
                            (px, py) => scene.GetTerrainHeight(new Vec2((float)px, (float)py))) != changed))
                        throw new InvalidOperationException("植被散射刷新改变了地形或地表权重。");
                    model.EndOperation(logId, operation, "applied", layerName + "，采样数=" + changed +
                        "，中心=(" + x + "," + y + ")，半径=" + radius + "；新层平滑混合量 0.5、高度混合缩放 0.6，三个混合/映射开关关闭；Box 外新层权重为零。" +
                        (scatter ? " 已为新层启用植被图层标记并刷新原版植被散射。" : ""));
                    logged = true;
                    return new JObject { ["ok"] = true, ["layer"] = layerName, ["changedSamples"] = changed,
                        ["blend"] = new JObject { ["smooth"] = 0.5, ["heightBlend"] = false, ["heightScale"] = 0.6,
                            ["diffuseAlpha"] = false, ["triplanar"] = false },
                        ["scatter"] = scatter, ["acceptedCandidates"] = scatter ? (JToken)accepted : JValue.CreateNull(),
                        ["flora"] = customScatter ? new JArray(floraSpecs.Select(value => new JObject { ["name"] = value.Name, ["density"] = value.Density, ["sizeMin"] = value.MinSize, ["sizeMax"] = value.MaxSize, ["seed"] = value.Seed })) : JValue.CreateNull(),
                        ["note"] = customScatter ? "已新增指定地表层并为四季配置所选植物和密度，在 Box 内绘制并生成植被。相同图层的植被配置作用于该层所有绘制位置；地图尚未保存。" : scatter ? "已新增并绘制已验证的原版植被散射模板，按用户约定设置新层混合参数、启用植被图层标记并刷新编辑器散射；完整植被边界已在 Box 内检查。游戏内效果尚未验证，请查看视口并由用户保存地图。" :
                            "已新增普通材质层并按用户约定设置其混合参数；绘制位于 Box 内，Box 外新层权重为零。已有图层参数未改动，地图尚未保存。" };
                }
            }
            catch (Exception ex)
            {
                if (!logged) try { model.EndOperation(logId, operation, mutationAttempted ? "unknown" : "failed", ex.Message); logged = true; } catch (Exception) { }
                if (mutationAttempted) Policy.Pause();
                return Error(mutationAttempted ? "新增地表层后的状态需要检查，编辑已暂停：" + ex.Message : ex.Message);
            }
            JObject Reject(string reason) { model.EndOperation(logId, operation, "rejected", reason); logged = true; return Error(reason); }
        }

        private static JObject ChangeTerrainHeight(Scene scene, JObject args, AiEditTicket ticket, bool lower)
        {
            string operation = lower ? "lower_terrain" : "raise_terrain";
            string logId = model.BeginOperation(operation, args.ToString(Formatting.None)); bool mutationAttempted = false, logged = false;
            try
            {
                if ((Session.IsActive && !HostedRoom.IsRunning) || AutoBackup.IsWorking || DisconnectSave.IsWriteInProgress || MBEditor.IsEditorMissionOn())
                    return Reject("当前是协作加入者，或地图正在保存/运行；暂不能进行 AI 编辑。");
                if (Input.IsKeyDown(InputKey.LeftMouseButton)) return Reject("你正在使用鼠标；请等当前操作结束后重试。");
                if (!scene.ContainsTerrain || Policy.Paused || !Policy.TryGetBox(SceneIdentity(), out var box) ||
                    !TryNumber(args["x"], out float x) || !TryNumber(args["y"], out float y) ||
                    !TryNumber(args["radius"], out float radius) || !TryNumber(args["amount"], out float amount))
                    return Reject("地形笔刷参数无效，或编辑已暂停。");
                var before = NativeTerrainHeight.Capture(scene);
                var plan = AiTerrainHeightPlan.Create(before, x, y, radius, amount, box, lower);
                if (!Policy.TryBeginBrush(ticket, SceneIdentity(), x, y, radius, plan.Margin, plan.Affected, out var lease))
                    return Reject("地形笔刷超出 Box，或场景、范围与暂停状态已改变。");
                using (lease)
                {
                    if (Input.IsKeyDown(InputKey.LeftMouseButton)) return Reject("你正在使用鼠标；请等当前操作结束后重试。");
                    mutationAttempted = true;
                    int changed = NativeTerrainHeight.Apply(scene, plan);
                    model.EndOperation(logId, operation, "applied", "采样数=" + changed + "，中心=(" + x + "," + y + ")，半径=" + radius + "，增量=" + amount);
                    logged = true;
                    return new JObject { ["ok"] = true, ["changedSamples"] = changed, ["amount"] = amount };
                }
            }
            catch (Exception ex)
            {
                if (!logged) try { model.EndOperation(logId, operation, mutationAttempted ? "unknown" : "failed", ex.Message); logged = true; } catch (Exception) { }
                if (mutationAttempted) Policy.Pause();
                return Error(mutationAttempted ? "地形塑形结果需要检查，编辑已暂停：" + ex.Message : ex.Message);
            }
            JObject Reject(string reason) { model.EndOperation(logId, operation, "rejected", reason); logged = true; return Error(reason); }
        }

        private static JObject ShapeTerrain(Scene scene, JObject args, AiEditTicket ticket, bool flatten)
        {
            string operation = flatten ? "flatten_terrain" : "smooth_terrain";
            string logId = model.BeginOperation(operation, args.ToString(Formatting.None)); bool mutationAttempted = false, logged = false;
            try
            {
                if ((Session.IsActive && !HostedRoom.IsRunning) || AutoBackup.IsWorking || DisconnectSave.IsWriteInProgress || MBEditor.IsEditorMissionOn())
                    return Reject("当前是协作加入者，或地图正在保存/运行；暂不能进行 AI 编辑。");
                if (Input.IsKeyDown(InputKey.LeftMouseButton)) return Reject("你正在使用鼠标；请等当前操作结束后重试。");
                float target = 0;
                if (!scene.ContainsTerrain || Policy.Paused || !Policy.TryGetBox(SceneIdentity(), out var box) ||
                    !TryNumber(args["x"], out float x) || !TryNumber(args["y"], out float y) ||
                    !TryNumber(args["radius"], out float radius) || !TryNumber(args["strength"], out float strength) ||
                    args["passes"]?.Type != JTokenType.Integer || (flatten && !TryNumber(args["target"], out target)))
                    return Reject("地形笔刷参数无效，或编辑已暂停。");
                int passes = args["passes"].Value<int>();
                var before = NativeTerrainHeight.Capture(scene);
                var smoothPlan = flatten ? null : AiTerrainSmoothPlan.Create(before, x, y, radius, strength, passes, box);
                var flattenPlan = flatten ? AiTerrainFlattenPlan.Create(before, x, y, radius, strength, passes, target, box) : null;
                double margin = flatten ? flattenPlan.Margin : smoothPlan.Margin;
                var affected = flatten ? flattenPlan.Affected : smoothPlan.Affected;
                if (!Policy.TryBeginBrush(ticket, SceneIdentity(), x, y, radius, margin, affected, out var lease))
                    return Reject("地形笔刷超出 Box，或场景、范围与暂停状态已改变。");
                using (lease)
                {
                    if (Input.IsKeyDown(InputKey.LeftMouseButton)) return Reject("你正在使用鼠标；请等当前操作结束后重试。");
                    mutationAttempted = true;
                    int changed = flatten ? NativeTerrainHeight.ApplyFlatten(scene, flattenPlan) : NativeTerrainHeight.ApplySmooth(scene, smoothPlan);
                    model.EndOperation(logId, operation, "applied", "采样数=" + changed + "，中心=(" + x + "," + y + ")，半径=" + radius + "，强度=" + strength + "，次数=" + passes + (flatten ? "，目标高度=" + target : ""));
                    logged = true;
                    return new JObject { ["ok"] = true, ["changedSamples"] = changed,
                        ["note"] = changed == 0 ? "地形没有明显变化；地图尚未保存。" : flatten ? "地形已朝目标高度调整，不保证一次完全平整；地图尚未保存。" : "已执行局部平滑；地图尚未保存。" };
                }
            }
            catch (Exception ex)
            {
                if (!logged) try { model.EndOperation(logId, operation, mutationAttempted ? "unknown" : "failed", ex.Message); logged = true; } catch (Exception) { }
                if (mutationAttempted) Policy.Pause();
                return Error(mutationAttempted ? "地形笔刷结果需要检查，编辑已暂停：" + ex.Message : ex.Message);
            }
            JObject Reject(string reason) { model.EndOperation(logId, operation, "rejected", reason); logged = true; return Error(reason); }
        }

        private static JObject PlaceFlora(Scene scene, JObject args, AiEditTicket ticket)
        {
            const string operation = "place_flora";
            string logId = model.BeginOperation(operation, args.ToString(Formatting.None)); bool mutationAttempted = false, logged = false;
            try
            {
                if (!NativePlacedFlora.AutomaticPlacementEnabled) return Reject(NativePlacedFlora.PlacementDisabledReason);
                // The existing collaboration protocol does not synchronize
                // placed-flora records, so do not diverge peers' scenes.
                if (Session.IsActive || HostedRoom.IsRunning || AutoBackup.IsWorking || DisconnectSave.IsWriteInProgress || MBEditor.IsEditorMissionOn())
                    return Reject("多人协同或地图保存/运行期间不能放置独立植被。");
                if (Input.IsKeyDown(InputKey.LeftMouseButton)) return Reject("你正在使用鼠标；请等当前操作结束后重试。");
                string kind = (string)args["kind"];
                float scale = 1, degrees = 0;
                if (!scene.ContainsTerrain || Policy.Paused || !Policy.TryGetBox(SceneIdentity(), out var box) ||
                    !TryNumber(args["x"], out float x) || !TryNumber(args["y"], out float y) ||
                    (args["scale"] != null && !TryNumber(args["scale"], out scale)) ||
                    (args["rotationDegrees"] != null && !TryNumber(args["rotationDegrees"], out degrees)) ||
                    scale < 0.5f || scale > 2f || Math.Abs(degrees) > 360)
                    return Reject("植被位置无效，或编辑已暂停。");
                Vec2i nodes; float size; int layers, version; scene.GetTerrainData(out nodes, out size, out layers, out version);
                if (nodes.X < 1 || nodes.Y < 1 || size <= 0 || x < 0 || y < 0 || x >= nodes.X * size || y >= nodes.Y * size)
                    return Reject("植被位置不在当前地形内。");
                float z = scene.GetTerrainHeight(new Vec2(x, y));
                if (!box.ContainsPoint(x, y, z)) return Reject("植被所在的地面不在 Box 内。");
                string root = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "Modules"));
                var entry = AiFloraCatalog.Find(root, kind);
                if (entry == null) return Reject("请先搜索并选择没有名称冲突的可用植被。");
                var bounds = NativePlacedFlora.Measure(scene, entry, x, y, z, scale);
                if (!Policy.TryBeginObject(ticket, SceneIdentity(), bounds, null, out var lease))
                    return Reject("植被季节模型和碰撞体的完整安全边界超出 Box，或场景、范围与暂停状态已改变；请扩大 Box 后重试。");
                using (lease)
                {
                    if (Input.IsKeyDown(InputKey.LeftMouseButton)) return Reject("你正在使用鼠标；请等当前操作结束后重试。");
                    if (!ReferenceEquals(entry, AiFloraCatalog.Find(root, kind)) || Math.Abs(scene.GetTerrainHeight(new Vec2(x, y)) - z) > 0.01f)
                        return Reject("植被目录或地面在准备期间发生变化，请重新读取后重试。");
                    mutationAttempted = true;
                    NativePlacedFlora.Add(scene, entry.Name, x, y, z, scale, degrees);
                    model.EndOperation(logId, operation, "applied", entry.Name + " -> (" + x.ToString("R", CultureInfo.InvariantCulture) + "," +
                        y.ToString("R", CultureInfo.InvariantCulture) + "," + z.ToString("R", CultureInfo.InvariantCulture) + ")，缩放=" + scale + "，旋转=" + degrees);
                    logged = true;
                    return new JObject { ["ok"] = true, ["kind"] = entry.Name, ["x"] = x, ["y"] = y, ["z"] = z, ["scale"] = scale, ["rotationDegrees"] = degrees, ["bounds"] = BoxJson(bounds),
                        ["note"] = "已放置一株独立植被；请检查视口效果。它不是地表图层散射，地图尚未保存。" };
                }
            }
            catch (Exception ex)
            {
                if (!logged) try { model.EndOperation(logId, operation, mutationAttempted ? "unknown" : "failed", ex.Message); logged = true; } catch (Exception) { }
                if (mutationAttempted) Policy.Pause();
                return Error(mutationAttempted ? "植被放置结果需要检查，编辑已暂停：" + ex.Message : ex.Message);
            }
            JObject Reject(string reason) { model.EndOperation(logId, operation, "rejected", reason); logged = true; return Error(reason); }
        }

        private static JObject CreatePrefab(Scene scene, JObject args, AiEditTicket ticket)
        {
            const string operation = "create_prefab";
            string logId = model.BeginOperation(operation, args.ToString(Formatting.None));
            bool mutationAttempted = false, logged = false;
            Scene scratch = null; GameEntity created = null;
            try
            {
                if ((Session.IsActive && !HostedRoom.IsRunning) || AutoBackup.IsWorking || DisconnectSave.IsWriteInProgress || MBEditor.IsEditorMissionOn())
                    return Reject("当前是协作加入者，或地图正在保存/运行；暂不能进行 AI 编辑。");
                if (Input.IsKeyDown(InputKey.LeftMouseButton)) return Reject("你正在使用鼠标；请等当前操作结束后重试。");
                string name = (string)args["prefab"];
                if (!ManagedScriptCatalogWire.ValidPrefabName(name) || !TryNumber(args["x"], out float x) ||
                    !TryNumber(args["y"], out float y) || !TryNumber(args["z"], out float z)) return Reject("素材名称或目标坐标无效。");
                if (Policy.Paused || !Policy.TryGetBox(SceneIdentity(), out var approved) || !approved.ContainsPoint(x, y, z))
                    return Reject("编辑已暂停，或目标位置不在 Box 内。");
                string root = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "Modules"));
                if (AiPrefabCatalog.Find(root, name) == null || !GameEntity.PrefabExists(name))
                    return Reject("素材不可用，请先搜索无脚本的单模型预制体并确认已加载。");
                // Determine the complete bounds in a separate temporary scene,
                // never by placing an unmeasured entity into the user's map.
                scratch = Scene.CreateNewScene(true, false, sceneName: "forgelink_prefab_probe_" + Guid.NewGuid().ToString("N"));
                if (scratch == null || scratch.Pointer == UIntPtr.Zero || scratch.Pointer == scene.Pointer ||
                    (CurrentScene() != null && scratch.Pointer == CurrentScene().Pointer))
                { scratch = null; throw new InvalidOperationException("无法创建隔离的素材尺寸检查场景。"); }
                var frame = MatrixFrame.Identity; frame.origin = new Vec3(x, y, z);
                var preview = GameEntity.Instantiate(scratch, name, frame, false);
                if (preview == null || preview.Pointer == UIntPtr.Zero || !CanEdit(preview))
                    throw new InvalidOperationException("无法确认素材的完整边界。");
                EnsureSimpleStaticPrefab(preview);
                preview.UpdateTriadFrameForEditor(); preview.UpdateTriadFrameForEditorForAllChildren();
                var predicted = EntityBounds(preview);
                if (!Policy.TryBeginObject(ticket, SceneIdentity(), predicted, null, out var lease))
                    return Reject("素材的完整边界超出 Box，或场景、范围与暂停状态已改变。");
                using (lease)
                {
                    mutationAttempted = true;
                    created = GameEntity.Instantiate(scene, name, frame, true);
                    if (created == null || created.Pointer == UIntPtr.Zero || !CanEdit(created))
                        throw new InvalidOperationException("引擎未返回可编辑的独立素材。");
                    EnsureSimpleStaticPrefab(created);
                    created.UpdateTriadFrameForEditor(); created.UpdateTriadFrameForEditorForAllChildren();
                    var actual = EntityBounds(created);
                    if (!Policy.TryGetBox(SceneIdentity(), out approved) || !approved.Contains(actual))
                        throw new InvalidOperationException("放置后素材边界与检查结果不一致。");
                    model.EndOperation(logId, operation, "applied", name + " -> (" + x.ToString("R", CultureInfo.InvariantCulture) + "," +
                        y.ToString("R", CultureInfo.InvariantCulture) + "," + z.ToString("R", CultureInfo.InvariantCulture) + ")");
                    logged = true;
                    return new JObject { ["ok"] = true, ["id"] = EntityId(created), ["revision"] = Revision(created, actual), ["bounds"] = BoxJson(actual) };
                }
            }
            catch (Exception ex)
            {
                if (created != null && created.Pointer != UIntPtr.Zero) try { created.Remove(0); } catch (Exception) { }
                if (!logged) try { model.EndOperation(logId, operation, mutationAttempted ? "unknown" : "failed", ex.Message); logged = true; } catch (Exception) { }
                if (mutationAttempted) Policy.Pause();
                return Error(mutationAttempted ? "素材放置结果需要检查，编辑已暂停。" : ex.Message);
            }
            finally
            {
                if (scratch != null && scratch.Pointer != UIntPtr.Zero && scratch.Pointer != scene.Pointer &&
                    (CurrentScene() == null || scratch.Pointer != CurrentScene().Pointer)) try { scratch.ClearAll(); } catch (Exception) { }
            }
            JObject Reject(string reason) { model.EndOperation(logId, operation, "rejected", reason); logged = true; return Error(reason); }
        }

        private static JObject DuplicateObject(Scene scene, JObject args, AiEditTicket ticket)
        {
            const string operation = "duplicate_object";
            string logId = model.BeginOperation(operation, args.ToString(Formatting.None));
            bool mutationAttempted = false, logged = false;
            GameEntity copy = null;
            try
            {
                if ((Session.IsActive && !HostedRoom.IsRunning) || AutoBackup.IsWorking || DisconnectSave.IsWriteInProgress || MBEditor.IsEditorMissionOn())
                    return Reject("当前是协作加入者，或地图正在保存/运行；暂不能进行 AI 编辑。");
                if (Input.IsKeyDown(InputKey.LeftMouseButton)) return Reject("你正在使用鼠标；请等当前操作结束后重试。");
                string id = (string)args["id"], expected = (string)args["expectedRevision"];
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(expected) ||
                    !TryNumber(args["x"], out float x) || !TryNumber(args["y"], out float y) || !TryNumber(args["z"], out float z))
                    return Reject("物件标识、版本或目标位置无效。");
                var source = FindEditableEntity(scene, id);
                if (source == null) return Reject("物件不存在或身份无法唯一确认，请重新读取场景。");
                var original = EntityBounds(source); var frame = source.GetGlobalFrame();
                if (!string.Equals(Revision(source, original), expected, StringComparison.Ordinal)) return Reject("物件已发生变化，请重新读取后再决定。");
                double dx = x - frame.origin.x, dy = y - frame.origin.y, dz = z - frame.origin.z;
                var target = new AiBounds(original.MinX + dx, original.MinY + dy, original.MinZ + dz,
                    original.MaxX + dx, original.MaxY + dy, original.MaxZ + dz);
                if (!Policy.TryBeginObject(ticket, SceneIdentity(), target, original, out var lease)) return Reject("操作已暂停、场景或范围已改变，或物件会越出范围。");
                using (lease)
                {
                    mutationAttempted = true;
                    // CopyFrom creates an editor helper that is explicitly not
                    // saved in Bannerlord 1.5.7. Instantiate the same prefab at
                    // the validated target instead; instance-specific changes
                    // on the source are intentionally not promised as copied.
                    frame.origin = new Vec3(x, y, z);
                    copy = GameEntity.Instantiate(scene, source.GetPrefabName(), frame, true);
                    if (copy == null || copy.Pointer == UIntPtr.Zero || copy.Pointer == source.Pointer)
                    { copy = null; throw new InvalidOperationException("引擎未返回独立的复制物件。"); }
                    if (!CanEdit(copy))
                        throw new InvalidOperationException("复制结果不是可编辑的独立预制件（名称：" + (copy.GetPrefabName() ?? "") + "，标志：" + copy.EntityFlags + "）。");
                    if (!Policy.TryGetBox(SceneIdentity(), out var approved))
                        throw new InvalidOperationException("复制物件的范围无法确认。");
                    copy.UpdateTriadFrameForEditor(); copy.UpdateTriadFrameForEditorForAllChildren();
                    var after = EntityBounds(copy);
                    if (!approved.Contains(after)) throw new InvalidOperationException("复制物件的目标边界与预期不一致。");
                    string detail = copy.GetPrefabName() + "（基于预制件新建，不复制实例属性） -> (" + x.ToString("R", CultureInfo.InvariantCulture) + "," +
                        y.ToString("R", CultureInfo.InvariantCulture) + "," + z.ToString("R", CultureInfo.InvariantCulture) + ")";
                    model.EndOperation(logId, operation, "applied", detail); logged = true;
                    return new JObject { ["ok"] = true, ["id"] = EntityId(copy), ["revision"] = Revision(copy, after), ["bounds"] = BoxJson(after) };
                }
            }
            catch (Exception ex)
            {
                if (copy != null && copy.Pointer != UIntPtr.Zero)
                    try { copy.Remove(0); } catch (Exception) { }
                if (!logged)
                {
                    try { model.EndOperation(logId, operation, mutationAttempted ? "unknown" : "failed", ex.Message); logged = true; }
                    catch (Exception) { }
                }
                if (mutationAttempted) Policy.Pause();
                return Error(mutationAttempted ? "复制结果需要检查，编辑已暂停。" : ex.Message);
            }
            JObject Reject(string reason) { model.EndOperation(logId, operation, "rejected", reason); logged = true; return Error(reason); }
        }

        private static JObject InspectBox(Scene scene, JObject args)
        {
            if (!Policy.TryGetBox(SceneIdentity(), out var box)) return Error("请先在本对话设置有效 Box。");
            var queryToken = args["query"]; string query = null;
            if (queryToken != null && queryToken.Type != JTokenType.Null)
            {
                if (queryToken.Type != JTokenType.String || ((string)queryToken).Length > 128) return Error("物件筛选文字无效。");
                query = ((string)queryToken).Trim();
            }
            if (!TryPageNumber(args["offset"], 0, 0, 1000000, out int offset) ||
                !TryPageNumber(args["limit"], 50, 1, 100, out int limit)) return Error("物件分页参数无效。");
            var all = new List<GameEntity>(); scene.GetEntities(ref all);
            var result = new JArray(); bool truncated = false; int matched = 0, unreadable = 0;
            foreach (var entity in all)
            {
                if (entity == null || entity.Pointer == UIntPtr.Zero || (entity.Parent != null && entity.Parent.Pointer != UIntPtr.Zero) ||
                    (entity.EntityFlags & (EntityFlags.DontSaveToScene | EntityFlags.IsHelper)) != 0) continue;
                try
                {
                    string prefab = entity.GetPrefabName() ?? "", name = entity.Name ?? "";
                    if (!string.IsNullOrEmpty(query) && prefab.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0 &&
                        name.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    var bounds = EntityBounds(entity);
                    if (!box.Contains(bounds)) continue;
                    var frame = entity.GetGlobalFrame();
                    if (!box.ContainsPoint(frame.origin.x, frame.origin.y, frame.origin.z)) continue;
                    float[] values = { frame.origin.x, frame.origin.y, frame.origin.z, frame.rotation.s.x, frame.rotation.s.y, frame.rotation.s.z,
                        frame.rotation.f.x, frame.rotation.f.y, frame.rotation.f.z, frame.rotation.u.x, frame.rotation.u.y, frame.rotation.u.z };
                    if (values.Any(value => float.IsNaN(value) || float.IsInfinity(value) || Math.Abs(value) > 1000000)) { unreadable++; continue; }
                    if (matched++ < offset) continue;
                    if (result.Count == limit) { truncated = true; break; }
                    bool whole = box.Contains(bounds), editable = CanEdit(entity);
                    result.Add(new JObject { ["id"] = EntityId(entity), ["prefab"] = prefab, ["name"] = name,
                        ["position"] = new JArray(values[0], values[1], values[2]),
                        ["axes"] = new JArray(new JArray(values[3], values[4], values[5]), new JArray(values[6], values[7], values[8]), new JArray(values[9], values[10], values[11])),
                        ["scale"] = new JArray(Math.Sqrt((double)values[3] * values[3] + (double)values[4] * values[4] + (double)values[5] * values[5]),
                            Math.Sqrt((double)values[6] * values[6] + (double)values[7] * values[7] + (double)values[8] * values[8]),
                            Math.Sqrt((double)values[9] * values[9] + (double)values[10] * values[10] + (double)values[11] * values[11])),
                        ["bounds"] = BoxJson(bounds), ["fullyInside"] = whole, ["recognizedForEditing"] = editable,
                        ["revision"] = editable ? (JToken)new JValue(Revision(entity, bounds)) : JValue.CreateNull() });
                }
                catch (Exception) { unreadable++; }
            }
            return new JObject { ["ok"] = true, ["objects"] = result, ["unreadable"] = unreadable, ["truncated"] = truncated,
                ["nextOffset"] = truncated ? (JToken)new JValue(offset + result.Count) : JValue.CreateNull(),
                ["note"] = "只返回根物件和子项的完整合并包围盒均位于本对话真实 Box 内的物件；跨边界或边界无法确认的物件不返回。axes 是包含缩放的世界轴。独立植被及地表散射不属于此列表；分页期间场景可能变化。" };
        }

        private static JObject ListObjects(Scene scene, JObject args)
        {
            if (!Policy.TryGetBox(SceneIdentity(), out var box)) return Error("请先在面板设置当前场景的范围。");
            var queryToken = args["query"]; string query = null;
            if (queryToken != null && queryToken.Type != JTokenType.Null)
            {
                if (queryToken.Type != JTokenType.String || ((string)queryToken).Length > 128)
                    return Error("物件筛选文字无效。");
                query = ((string)queryToken).Trim();
            }
            if (!TryPageNumber(args["offset"], 0, 0, 1000000, out int offset) ||
                !TryPageNumber(args["limit"], 100, 1, 100, out int limit)) return Error("物件分页参数无效。");
            var all = new List<GameEntity>(); scene.GetEntities(ref all);
            var result = new JArray(); bool truncated = false; int matched = 0;
            foreach (var entity in all)
            {
                if (!CanEdit(entity)) continue;
                string prefab = entity.GetPrefabName(), instanceName = entity.Name ?? "";
                if (!string.IsNullOrEmpty(query) && prefab.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0 &&
                    instanceName.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var origin = entity.GetGlobalFrame().origin;
                if (!box.ContainsPoint(origin.x, origin.y, origin.z)) continue;
                AiBounds bounds;
                try { bounds = EntityBounds(entity); } catch (Exception) { continue; }
                if (!box.Contains(bounds)) continue;
                if (matched++ < offset) continue;
                if (result.Count == limit) { truncated = true; break; }
                var frame = entity.GetGlobalFrame();
                result.Add(new JObject { ["id"] = EntityId(entity), ["prefab"] = prefab, ["name"] = instanceName,
                    ["revision"] = Revision(entity, bounds), ["position"] = new JArray(frame.origin.x, frame.origin.y, frame.origin.z),
                    ["bounds"] = BoxJson(bounds) });
            }
            return new JObject { ["ok"] = true, ["objects"] = result, ["truncated"] = truncated,
                ["nextOffset"] = truncated ? (JToken)new JValue(offset + result.Count) : JValue.CreateNull(),
                ["note"] = "分页期间场景可能变化；编辑前须使用最新物件版本。" };
        }

        private static bool TryPageNumber(JToken token, int fallback, int minimum, int maximum, out int value)
        {
            value = fallback;
            return token == null || token.Type == JTokenType.Null || (token.Type == JTokenType.Integer &&
                int.TryParse(token.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value >= minimum && value <= maximum);
        }

        private static JObject MoveObject(Scene scene, JObject args, AiEditTicket ticket)
        {
            string operation = "move_object";
            string logId = model.BeginOperation(operation, args.ToString(Formatting.None));
            bool mutationAttempted = false, logged = false;
            try
            {
                if ((Session.IsActive && !HostedRoom.IsRunning) || AutoBackup.IsWorking || DisconnectSave.IsWriteInProgress || MBEditor.IsEditorMissionOn())
                    return Reject("当前是协作加入者，或地图正在保存/运行；暂不能进行 AI 编辑。");
                if (Input.IsKeyDown(InputKey.LeftMouseButton)) return Reject("你正在使用鼠标；请等当前操作结束后重试。");
                string id = (string)args["id"], expected = (string)args["expectedRevision"];
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(expected) ||
                    !TryNumber(args["x"], out float x) || !TryNumber(args["y"], out float y) || !TryNumber(args["z"], out float z))
                    return Reject("物件标识、版本或目标位置无效。");
                var item = FindEditableEntity(scene, id);
                if (item == null) return Reject("物件不存在或身份无法唯一确认，请重新读取场景。");
                var old = EntityBounds(item); var frame = item.GetGlobalFrame();
                if (!string.Equals(Revision(item, old), expected, StringComparison.Ordinal)) return Reject("物件已发生变化，请重新读取后再决定。");
                double dx = x - frame.origin.x, dy = y - frame.origin.y, dz = z - frame.origin.z;
                var target = new AiBounds(old.MinX + dx, old.MinY + dy, old.MinZ + dz, old.MaxX + dx, old.MaxY + dy, old.MaxZ + dz);
                if (!Policy.TryBeginObject(ticket, SceneIdentity(), target, old, out var lease)) return Reject("操作已暂停、场景或范围已改变，或物件会越出范围。");
                using (lease)
                {
                    frame.origin = new Vec3(x, y, z); mutationAttempted = true;
                    item.SetGlobalFrame(frame, true);
                    item.UpdateTriadFrameForEditor(); item.UpdateTriadFrameForEditorForAllChildren();
                    var after = EntityBounds(item);
                    if (!Policy.TryGetBox(SceneIdentity(), out var approved) || !approved.Contains(after))
                    { Policy.Pause(); return Unknown("引擎返回的物件边界与预期不一致，请检查地图。"); }
                    string detail = item.GetPrefabName() + " -> (" + x.ToString("R", CultureInfo.InvariantCulture) + "," +
                        y.ToString("R", CultureInfo.InvariantCulture) + "," + z.ToString("R", CultureInfo.InvariantCulture) + ")";
                    model.EndOperation(logId, operation, "applied", detail); logged = true;
                    return new JObject { ["ok"] = true, ["id"] = id, ["revision"] = Revision(item, after), ["bounds"] = BoxJson(after) };
                }
            }
            catch (Exception ex)
            {
                if (!logged)
                {
                    try { model.EndOperation(logId, operation, mutationAttempted ? "unknown" : "failed", ex.Message); logged = true; }
                    catch (Exception) { Policy.Pause(); }
                }
                if (mutationAttempted) Policy.Pause();
                return Error(mutationAttempted ? "执行结果不确定，编辑已暂停；请检查场景。" : ex.Message);
            }

            JObject Reject(string reason) { model.EndOperation(logId, operation, "rejected", reason); logged = true; return Error(reason); }
            JObject Unknown(string reason) { model.EndOperation(logId, operation, "unknown", reason); logged = true; return Error(reason); }
        }

        private static GameEntity FindEditableEntity(Scene scene, string id)
        {
            // Most scene entities are unrelated to this edit. Compare their
            // native identity first; querying prefab and editor flags for the
            // whole map makes every single-object edit unnecessarily costly.
            if (!ulong.TryParse(id, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var pointer) || pointer == 0) return null;
            var entities = new List<GameEntity>(); scene.GetEntities(ref entities);
            GameEntity found = null;
            foreach (var entity in entities)
            {
                if (entity == null || entity.Pointer == UIntPtr.Zero || entity.Pointer.ToUInt64() != pointer || !CanEdit(entity)) continue;
                if (found != null) return null;
                found = entity;
            }
            return found;
        }

        private static bool CanEdit(GameEntity entity)
        {
            if (entity == null || entity.Pointer == UIntPtr.Zero || (entity.Parent != null && entity.Parent.Pointer != UIntPtr.Zero) ||
                (entity.EntityFlags & (EntityFlags.DontSaveToScene | EntityFlags.NonModifiableFromEditor | EntityFlags.IsHelper)) != 0) return false;
            return ManagedScriptCatalogWire.ValidPrefabName(entity.GetPrefabName());
        }

        private static void EnsureSimpleStaticPrefab(GameEntity entity)
        {
            // The active engine definition may differ from the XML index (for
            // example after a mod reload), so check the loaded instance too.
            var children = new List<GameEntity>();
            entity.GetChildrenRecursive(ref children);
            if (children.Count != 0 || ManagedScriptCatalog.Requirements(entity).Length != 0)
                throw new InvalidOperationException("加载的素材包含脚本或子物件，暂不能自动创建；请更换素材。");
        }

        private static AiBounds EntityBounds(GameEntity entity)
        {
            // A prefab can have children extending beyond its root geometry.
            // Moving the root moves those children too, so include their bounds
            // and origins when deciding whether the entire edit fits the box.
            var all = new List<GameEntity> { entity };
            var children = new List<GameEntity>(); entity.GetChildrenRecursive(ref children);
            if (children.Count > 1024) throw new InvalidDataException("物件层级过大，无法确认范围。");
            all.AddRange(children);
            AiBounds? combined = null;
            foreach (var part in all)
            {
                if (part == null || part.Pointer == UIntPtr.Zero) throw new InvalidDataException("物件子项无法确认。");
                // Request a fresh native bounds calculation before using it
                // for the scene-bound edit check.
                part.SetBoundingboxDirty();
                var box = part.GetGlobalBoundingBox(); var origin = part.GetGlobalFrame().origin;
                bool empty = box.min.x == box.max.x && box.min.y == box.max.y && box.min.z == box.max.z;
                var bounds = empty ? new AiBounds(origin.x, origin.y, origin.z, origin.x, origin.y, origin.z) :
                    new AiBounds(Math.Min(box.min.x, origin.x), Math.Min(box.min.y, origin.y), Math.Min(box.min.z, origin.z),
                        Math.Max(box.max.x, origin.x), Math.Max(box.max.y, origin.y), Math.Max(box.max.z, origin.z));
                combined = combined == null ? bounds : new AiBounds(Math.Min(combined.Value.MinX, bounds.MinX), Math.Min(combined.Value.MinY, bounds.MinY),
                    Math.Min(combined.Value.MinZ, bounds.MinZ), Math.Max(combined.Value.MaxX, bounds.MaxX), Math.Max(combined.Value.MaxY, bounds.MaxY), Math.Max(combined.Value.MaxZ, bounds.MaxZ));
            }
            var result = combined.Value;
            if (result.MinX == result.MaxX && result.MinY == result.MaxY && result.MinZ == result.MaxZ) throw new InvalidDataException("物件边界不可确认。");
            return result;
        }
        private static string EntityId(GameEntity entity) => entity.Pointer.ToUInt64().ToString("x", CultureInfo.InvariantCulture);
        private static string Revision(GameEntity entity, AiBounds bounds)
        {
            var frame = entity.GetGlobalFrame();
            using (var stream = new MemoryStream())
            using (var writer = new System.IO.BinaryWriter(stream, Encoding.UTF8, true))
            using (var sha = SHA256.Create())
            {
                writer.Write(EntityId(entity)); writer.Write(entity.GetPrefabName());
                foreach (float value in new[] { frame.rotation.s.x, frame.rotation.s.y, frame.rotation.s.z, frame.rotation.f.x, frame.rotation.f.y,
                    frame.rotation.f.z, frame.rotation.u.x, frame.rotation.u.y, frame.rotation.u.z, frame.origin.x, frame.origin.y, frame.origin.z }) writer.Write(value);
                foreach (double value in new[] { bounds.MinX, bounds.MinY, bounds.MinZ, bounds.MaxX, bounds.MaxY, bounds.MaxZ }) writer.Write(value);
                writer.Flush(); return BitConverter.ToString(sha.ComputeHash(stream.ToArray())).Replace("-", "").ToLowerInvariant();
            }
        }
        private static bool TryNumber(JToken token, out float value)
        {
            value = 0;
            if (token == null || (token.Type != JTokenType.Integer && token.Type != JTokenType.Float)) return false;
            try { value = token.Value<float>(); return !float.IsNaN(value) && !float.IsInfinity(value) && Math.Abs(value) <= 1000000; }
            catch (Exception) { return false; }
        }
        private static JObject BoxJson(AiBounds box)
        {
            var result = new JObject { ["min"] = new JArray(box.MinX, box.MinY, box.MinZ), ["max"] = new JArray(box.MaxX, box.MaxY, box.MaxZ) };
            if (box.IsTransformed)
            {
                result["center"] = new JArray(box.CenterX, box.CenterY, box.CenterZ);
                result["axes"] = new JArray(new JArray(box.SX, box.SY, box.SZ), new JArray(box.FX, box.FY, box.FZ), new JArray(box.UX, box.UY, box.UZ));
                result["note"] = "min/max 是世界坐标的外包范围；真实 Box 由中心和三个完整轴向量确定，编辑必须留在真实 Box 内。";
            }
            return result;
        }
        private static JObject Error(string error) => new JObject { ["ok"] = false, ["error"] = error };
    }
}
