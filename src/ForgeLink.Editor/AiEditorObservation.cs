using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using TaleWorlds.Engine;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace ForgeLink.Editor
{
    // Samples rather than hooks every native editor command. The resulting log
    // describes observations and time windows; it does not assert authorship.
    internal static class AiEditorObservation
    {
        private const int MaxObjects = 8192;
        private static AiObservationJournal journal;
        private static AiObservationState previous;
        private static bool lastDown, reportedError, layerSettingsUnavailableReported;
        private static long nextState, nextPath, nextFrame, nextHover, hoverAt, nextLayerFlora;
        private static JArray pointerPath;
        private static string interactionId;
        private static AiTerrainStrokeObservation terrainStroke;
        private static AiObservedTerrainSample hoverSample;
        private static string hoverUtc;
        private static UIntPtr hoverScene;
        private static AiFloraRenderSample[] previousFlora;
        private static string previousFloraScene, previousFloraUtc;
        private static bool floraUnavailable;
        private static readonly AiLayerFloraRecorder layerFloraRecorder = new AiLayerFloraRecorder();

        internal static void Tick(AiDockModel model, Scene scene)
        {
            var current = model.Observation;
            if (current == null || scene == null || scene.Pointer == UIntPtr.Zero) { Reset(); return; }
            if (!ReferenceEquals(journal, current))
            {
                Reset(); journal = current; nextState = 0; nextFrame = Stopwatch.GetTimestamp() + 10L * Stopwatch.Frequency;
            }
            try
            {
                long now = Stopwatch.GetTimestamp();
                bool down = Input.IsKeyDown(InputKey.LeftMouseButton);
                bool transition = down != lastDown;
                if (transition)
                {
                    var point = Cursor();
                    if (!down) FlushPath(current);
                    if (down)
                    {
                        BeginTerrainStroke(scene, point, ReadBrush(scene));
                        interactionId = terrainStroke?.Id ?? Guid.NewGuid().ToString("N");
                    }
                    var detail = new JObject { ["phase"] = down ? "pressed" : "released",
                        ["interactionId"] = interactionId, ["projectedGround"] = point, ["note"] = "输入与地面投影为采样，不保证窗口焦点或工具类型。" };
                    detail["modifiers"] = Modifiers();
                    if (previous != null)
                    {
                        if (previous.Brush != null) detail["brushBefore"] = previous.Brush.DeepClone();
                        var selected = new JArray(previous.Objects.Values.Where(value => value.Selected).Take(12).Select(value => value.ToJson()));
                        if (selected.Count != 0) detail["selectedBefore"] = selected;
                    }
                    current.Add("pointer", detail); nextPath = now + Stopwatch.Frequency / 4;
                    if (down) pointerPath = new JArray();
                    else FinishTerrainStroke(current, scene, "released");
                    if (down && now >= nextFrame - 7L * Stopwatch.Frequency)
                    { model.RecordObservationFrame("操作中"); nextFrame = now + 10L * Stopwatch.Frequency; }
                }
                else if (down && now >= nextPath)
                {
                    pointerPath = pointerPath ?? new JArray();
                    var point = Cursor();
                    pointerPath.Add(new JObject { ["utc"] = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture), ["projectedGround"] = point });
                    CaptureTerrainStrokePoint(scene, point, "drag");
                    if (pointerPath.Count >= 80) FlushPath(current);
                    nextPath = now + Stopwatch.Frequency / 4;
                }
                if (!down && !transition && now >= nextHover)
                { CaptureHover(scene, now); nextHover = now + Stopwatch.Frequency / 4; }
                lastDown = down;
                bool alt = Input.IsKeyDown(InputKey.LeftAlt) || Input.IsKeyDown(InputKey.RightAlt);
                bool ctrl = Input.IsKeyDown(InputKey.LeftControl) || Input.IsKeyDown(InputKey.RightControl);
                foreach (var key in new[] { InputKey.T, InputKey.R, InputKey.Y, InputKey.Space, InputKey.Delete, InputKey.Z, InputKey.D8, InputKey.D9 })
                    if ((key != InputKey.D8 && key != InputKey.D9 || alt) && (key != InputKey.Z || ctrl) && Input.IsKeyPressed(key))
                    {
                        InvalidateHover();
                        current.Add("shortcut_sample", new JObject { ["key"] = key.ToString(), ["modifiers"] = Modifiers(),
                            ["note"] = "观察到按键，不保证编辑器已接受，也不记录任意文字输入。" });
                    }
                if (transition || now >= nextState)
                {
                    Capture(current, scene);
                    nextState = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
                }
                if (transition && !down) interactionId = null;
                if (now >= nextFrame)
                { model.RecordObservationFrame("过程"); nextFrame = now + 10L * Stopwatch.Frequency; }
                reportedError = false;
            }
            catch (Exception ex)
            {
                if (ex is System.IO.IOException)
                {
                    try { model.StopRecording("记录写入失败", false); } catch (Exception) { }
                    Reset(); model.ReportObservationStatus("操作记录写入失败，已停止记录：" + ex.Message); return;
                }
                if (!reportedError)
                {
                    try { current.Add("observation_error", new JObject { ["message"] = ex.Message, ["note"] = "本段数据可能不完整。" }); } catch (Exception) { }
                    model.ReportObservationStatus("操作记录部分采样失败，记录仍在继续：" + ex.Message); reportedError = true;
                }
            }
        }

        internal static void Finish(AiDockModel model, Scene scene)
        {
            var current = model.Observation;
            if (current != null && (scene == null || scene.Pointer == UIntPtr.Zero) && ReferenceEquals(current, journal))
            { Abandon(model, "scene_unavailable_before_release"); return; }
            if (current != null && scene != null && scene.Pointer != UIntPtr.Zero && ReferenceEquals(current, journal))
            {
                try { FlushPath(current); FinishTerrainStroke(current, scene, "recording_stopped_before_release"); Capture(current, scene); layerFloraRecorder.Finish(current); }
                catch (Exception ex) { try { current.Add("observation_error", new JObject { ["message"] = ex.Message }); } catch (Exception) { } }
            }
            Reset();
        }

        internal static void Abandon(AiDockModel model, string completion)
        {
            var current = model.Observation;
            if (current != null && ReferenceEquals(current, journal))
            {
                try
                {
                    FlushPath(current);
                    var stroke = terrainStroke; terrainStroke = null;
                    if (stroke != null) foreach (var page in stroke.Finish(null, completion)) current.Add("terrain_interaction_samples", page);
                    layerFloraRecorder.Finish(current);
                }
                catch (Exception ex) { try { current.Add("observation_error", new JObject { ["message"] = ex.Message }); } catch (Exception) { } }
            }
            Reset();
        }

        internal static void Reset()
        { journal = null; previous = null; pointerPath = null; interactionId = null; terrainStroke = null; hoverSample = null; hoverUtc = null;
            hoverScene = UIntPtr.Zero; previousFlora = null; previousFloraScene = previousFloraUtc = null; floraUnavailable = false; layerSettingsUnavailableReported = false;
            layerFloraRecorder.Reset(); lastDown = reportedError = false; nextState = nextPath = nextFrame = nextHover = hoverAt = nextLayerFlora = 0; }

        private static void FlushPath(AiObservationJournal current)
        {
            if (pointerPath == null || pointerPath.Count == 0) return;
            current.Add("pointer_path", new JObject { ["interactionId"] = interactionId, ["samples"] = pointerPath, ["note"] = "地面投影按约 0.25 秒采样；不保证每个采样点都是笔刷位置。" });
            pointerPath = new JArray();
        }

        private static void BeginTerrainStroke(Scene scene, JArray point, JObject brush)
        {
            terrainStroke = null;
            int? tool = (int?)brush?["toolRaw"];
            if (scene == null || !scene.ContainsTerrain || point == null || point.Count < 2 || (tool != 1 && tool != 2)) { InvalidateHover(); return; }
            terrainStroke = new AiTerrainStrokeObservation(brush);
            double centerX = Math.Round((double)point[0] * 2) / 2, centerY = Math.Round((double)point[1] * 2) / 2;
            long age = Stopwatch.GetTimestamp() - hoverAt;
            if (hoverSample != null && hoverScene == scene.Pointer && age >= 0 && age <= 2L * Stopwatch.Frequency &&
                hoverSample.X == centerX && hoverSample.Y == centerY)
                terrainStroke.CaptureExisting(hoverSample, "pre_press", hoverUtc);
            InvalidateHover();
            CaptureTerrainStrokePoint(scene, point, "press");
            double? radius = (double?)brush["radius"];
            if (radius.HasValue && radius.Value > 0 && radius.Value <= 100 &&
                !double.IsNaN(radius.Value) && !double.IsInfinity(radius.Value))
            {
                double x = (double)point[0], y = (double)point[1], step = radius.Value / 2;
                foreach (var delta in new[] { new[] { step, 0d }, new[] { -step, 0d }, new[] { 0d, step }, new[] { 0d, -step } })
                    terrainStroke.Capture(x + delta[0], y + delta[1], "press_nearby", (px, py) => ReadTerrainPoint(scene, px, py));
            }
        }

        private static void CaptureHover(Scene scene, long now)
        {
            InvalidateHover();
            if (scene == null || scene.Pointer == UIntPtr.Zero || !scene.ContainsTerrain) return;
            var brush = ReadBrush(scene); int? tool = (int?)brush?["toolRaw"];
            if (tool != 1 && tool != 2) return;
            var point = Cursor(); if (point == null || point.Count < 2) return;
            double x = Math.Round((double)point[0] * 2) / 2, y = Math.Round((double)point[1] * 2) / 2;
            try
            {
                var sample = ReadTerrainPoint(scene, x, y);
                if (sample == null) return;
                hoverSample = sample; hoverUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
                hoverScene = scene.Pointer; hoverAt = now;
            }
            catch (Exception) { }
        }

        internal static void InvalidateHover()
        { hoverSample = null; hoverUtc = null; hoverScene = UIntPtr.Zero; hoverAt = 0; }

        private static void CaptureTerrainStrokePoint(Scene scene, JArray point, string phase)
        {
            if (terrainStroke == null || point == null || point.Count < 2) return;
            terrainStroke.Capture((double)point[0], (double)point[1], phase, (x, y) => ReadTerrainPoint(scene, x, y));
        }

        private static void FinishTerrainStroke(AiObservationJournal target, Scene scene, string completion)
        {
            var stroke = terrainStroke; terrainStroke = null;
            if (stroke == null) return;
            foreach (var page in stroke.Finish((x, y) => ReadTerrainPoint(scene, x, y), completion)) target.Add("terrain_interaction_samples", page);
        }

        private static AiObservedTerrainSample ReadTerrainPoint(Scene scene, double x, double y)
        {
            if (scene == null || scene.Pointer == UIntPtr.Zero || !scene.ContainsTerrain) return null;
            Vec2i nodes; float size; int layers, version;
            scene.GetTerrainData(out nodes, out size, out layers, out version);
            if (nodes.X < 1 || nodes.Y < 1 || size <= 0 || x < 0 || y < 0 || x >= nodes.X * (double)size || y >= nodes.Y * (double)size) return null;
            float height = scene.GetTerrainHeight(new Vec2((float)x, (float)y));
            if (float.IsNaN(height) || float.IsInfinity(height)) return null;
            var sample = new AiObservedTerrainSample { X = x, Y = y, Height = height };
            try { sample.Layers = NativePaintSurface.SamplePoint(scene, (float)x, (float)y); sample.LayersCaptured = true; }
            catch (Exception) { }
            return sample;
        }

        private static void Capture(AiObservationJournal target, Scene scene)
        {
            var state = ReadState(scene);
            if (previous == null)
            {
                target.Add("baseline", new JObject { ["scene"] = state.Scene, ["objectCount"] = state.Objects.Count,
                    ["objectsComplete"] = state.CompleteObjects, ["terrainSamples"] = state.Terrain.Count,
                    ["terrainStatus"] = state.TerrainStatus ?? "未采样", ["brush"] = state.Brush?.DeepClone(),
                    ["terrainLayers"] = state.TerrainLayers?.DeepClone(),
                    ["note"] = "物件基线另分多条保存，ID 仅在本次运行中用于追踪；地形只包含采样点。" });
                var objects = state.Objects.Values.OrderBy(value => value.Id, StringComparer.Ordinal).ToArray();
                for (int offset = 0; offset < objects.Length; offset += 40)
                    target.Add("baseline_objects", new JObject { ["offset"] = offset, ["total"] = objects.Length,
                        ["objectsComplete"] = state.CompleteObjects, ["objects"] = new JArray(objects.Skip(offset).Take(40).Select(value => value.ToJson())) });
                if (state.Terrain.Count != 0)
                    target.Add("baseline_terrain", new JObject { ["samples"] = new JArray(state.Terrain.Values.Select(value => value.ToJson())),
                        ["note"] = "仅是光标附近的有限采样，不是完整地形。" });
            }
            else if (previous.Scene == state.Scene)
            {
                var changes = AiObservationDiff.ComparePages(previous, state);
                foreach (var change in changes)
                    if ((int)change["changeCount"] != 0)
                    {
                        if (interactionId != null)
                        {
                            change["interactionId"] = interactionId;
                            change["interactionAssociation"] = "采样时间与鼠标交互相邻或重叠，不能仅凭此确定变化来源。";
                        }
                        target.Add("scene_changes", change);
                    }
            }
            if (state.TerrainLayerSettings == null)
            {
                if (!layerSettingsUnavailableReported)
                    target.Add("terrain_layer_settings_unavailable", new JObject { ["message"] = state.TerrainLayerSettingsStatus ?? "当前场景无可读取的地表设置。",
                        ["note"] = "这段时间的图层设置可能漏记；恢复后重建基线，不跨采样缺口推断变化。" });
                layerSettingsUnavailableReported = true;
            }
            else
            {
                if (previous == null || previous.Scene != state.Scene || !AiObservationDiff.SameLayerNames(previous.TerrainLayerSettings, state.TerrainLayerSettings))
                    for (int offset = 0; offset < state.TerrainLayerSettings.Count; offset += 4)
                        target.Add("baseline_layer_settings", new JObject { ["offset"] = offset, ["total"] = state.TerrainLayerSettings.Count,
                            ["layers"] = new JArray(state.TerrainLayerSettings.Skip(offset).Take(4).Select(value => value.DeepClone())),
                            ["note"] = "只记录可读取的混合参数和植被层标记；季节为原生索引，不含植物种类或密度。" });
                layerSettingsUnavailableReported = false;
            }
            previous = state;
            CaptureFlora(target, scene, state.Scene, state.CapturedUtc);
            if (Stopwatch.GetTimestamp() >= nextLayerFlora)
            {
                layerFloraRecorder.Capture(target, state.Scene, state.TerrainLayers, state.CapturedUtc,
                    (layer, offset, revision) => NativeTerrainFloraObservation.Read(scene, layer, offset, revision));
                nextLayerFlora = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
            }
        }

        private static void CaptureFlora(AiObservationJournal target, Scene scene, string sceneId, string capturedUtc)
        {
            AiFloraRenderSample[] samples = null; string failure = null;
            try { samples = NativeFloraObservation.Capture(scene); if (samples == null) failure = "植被渲染器尚未就绪。"; }
            catch (Exception ex) { failure = ex.Message; }
            if (failure != null)
            {
                previousFlora = null; previousFloraScene = previousFloraUtc = null;
                if (!floraUnavailable)
                    target.Add("flora_observation_unavailable", new JObject { ["message"] = failure,
                        ["note"] = "本时段独立植被渲染采样不可用；恢复后重新建立基线，不跨缺失时段推断变化。" });
                floraUnavailable = true; return;
            }
            bool baseline = previousFlora == null || previousFloraScene != sceneId;
            var pages = baseline ? AiFloraObservation.Baseline(samples, capturedUtc) :
                AiFloraObservation.Changes(previousFlora, samples, previousFloraUtc, capturedUtc);
            foreach (var page in pages)
            {
                if (!baseline && interactionId != null)
                { page["interactionId"] = interactionId; page["interactionAssociation"] = "采样时间与鼠标交互相邻或重叠，不能仅凭此确定变化来源。"; }
                target.Add(baseline ? "baseline_flora_render" : "flora_render_changes", page);
            }
            previousFlora = samples; previousFloraScene = sceneId; previousFloraUtc = capturedUtc; floraUnavailable = false;
        }

        private static AiObservationState ReadState(Scene scene)
        {
            var result = new AiObservationState { Scene = scene.GetName() + "|" + scene.Pointer.ToUInt64().ToString("x", CultureInfo.InvariantCulture),
                CapturedUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture), CompleteObjects = true };
            var entities = new List<GameEntity>(); scene.GetEntities(ref entities);
            foreach (var entity in entities)
            {
                if (entity == null || entity.Pointer == UIntPtr.Zero || (entity.Parent != null && entity.Parent.Pointer != UIntPtr.Zero) ||
                    (entity.EntityFlags & (EntityFlags.DontSaveToScene | EntityFlags.IsHelper)) != 0) continue;
                string prefab = entity.GetPrefabName() ?? "";
                string name = entity.Name ?? "";
                if (string.IsNullOrWhiteSpace(prefab) && string.IsNullOrWhiteSpace(name)) continue;
                if (prefab.Length > 128) prefab = prefab.Substring(0, 128);
                if (name.Length > 128) name = name.Substring(0, 128);
                if (result.Objects.Count == MaxObjects) { result.CompleteObjects = false; break; }
                var frame = entity.GetGlobalFrame();
                var position = new double[] { frame.origin.x, frame.origin.y, frame.origin.z };
                var basis = new double[] { frame.rotation.s.x, frame.rotation.s.y, frame.rotation.s.z, frame.rotation.f.x, frame.rotation.f.y,
                    frame.rotation.f.z, frame.rotation.u.x, frame.rotation.u.y, frame.rotation.u.z };
                if (position.Concat(basis).Any(value => double.IsNaN(value) || double.IsInfinity(value))) { result.CompleteObjects = false; continue; }
                string id = entity.Pointer.ToUInt64().ToString("x", CultureInfo.InvariantCulture);
                result.Objects[id] = new AiObservedObject { Id = id, Prefab = prefab, Name = name, Position = position, Basis = basis, Selected = entity.IsSelectedOnEditor() };
            }
            result.Brush = ReadBrush(scene);
            if (scene.ContainsTerrain)
            {
                try { result.TerrainLayers = new JArray(NativePaintSurface.ReadLayerNames(scene)); } catch (Exception) { }
                try { result.TerrainLayerSettings = NativeTerrainBlend.ObserveLayerSettings(scene); }
                catch (Exception ex) { result.TerrainLayerSettingsStatus = ex.Message; }
            }
            var cursor = Cursor();
            if (!scene.ContainsTerrain || cursor == null) { result.TerrainStatus = "无地形或光标投影不可用"; return result; }
            try
            {
                double cx = Math.Round((double)cursor[0] / 2) * 2, cy = Math.Round((double)cursor[1] / 2) * 2;
                Vec2i nodes; float nodeSize; int layers, version; scene.GetTerrainData(out nodes, out nodeSize, out layers, out version);
                foreach (var delta in new[] { new[] { 0, 0 }, new[] { 2, 0 }, new[] { -2, 0 }, new[] { 0, 2 }, new[] { 0, -2 } })
                {
                    double x = cx + delta[0], y = cy + delta[1];
                    if (x < 0 || y < 0 || x >= nodes.X * nodeSize || y >= nodes.Y * nodeSize) continue;
                    float height = scene.GetTerrainHeight(new Vec2((float)x, (float)y));
                    if (float.IsNaN(height) || float.IsInfinity(height)) continue;
                    var sample = new AiObservedTerrainSample { X = x, Y = y, Height = height };
                    if (delta[0] == 0 && delta[1] == 0)
                    {
                        try { sample.Layers = NativePaintSurface.SamplePoint(scene, (float)x, (float)y); sample.LayersCaptured = true; }
                        catch (Exception) { result.TerrainStatus = "高度已采样；中心地表图层不可读"; }
                    }
                    result.Terrain[sample.Key] = sample;
                }
                if (result.TerrainStatus == null) result.TerrainStatus = "光标附近最多 5 个高度点及中心地表层";
            }
            catch (Exception ex) { result.TerrainStatus = "地形采样不可用：" + ex.Message; }
            return result;
        }

        private static JObject ReadBrush(Scene scene)
        {
            if (scene == null || !scene.ContainsTerrain) return null;
            try
            {
                var brush = NativePaintSurface.ObserveBrush(scene);
                string toolName = brush.Tool == 1 ? "地表笔刷" : brush.Tool == 2 ? "地形笔刷" : null;
                string modeName = null;
                if (brush.Tool == 1 && brush.Mode == 0) modeName = "绘制";
                else if (brush.Tool == 1 && brush.Mode == 1) modeName = "擦除";
                else if (brush.Tool == 2 && brush.Mode == 0) modeName = "抬高";
                else if (brush.Tool == 2 && brush.Mode == 1) modeName = "降低";
                else if (brush.Tool == 2 && brush.Mode == 2) modeName = "平滑";
                else if (brush.Tool == 2 && brush.Mode == 3) modeName = "平整";
                return new JObject { ["toolRaw"] = brush.Tool, ["selectedLayerRaw"] = brush.SelectedLayer,
                    ["modeRaw"] = brush.Mode.HasValue ? (JToken)new JValue(brush.Mode.Value) : JValue.CreateNull(),
                    ["radius"] = brush.Radius.HasValue ? (JToken)new JValue(brush.Radius.Value) : JValue.CreateNull(),
                    ["strength"] = brush.Strength.HasValue ? (JToken)new JValue(brush.Strength.Value) : JValue.CreateNull(),
                    ["toolNameHint"] = toolName, ["modeNameHint"] = modeName,
                    ["note"] = "名称依据当前版本已验证的笔刷代码推断；原始字段保留，不能证明笔刷实际执行或选中层名。" };
            }
            catch (Exception) { return null; }
        }

        private static JArray Cursor()
        {
            try
            {
                Vec3 point = default(Vec3), normal = default(Vec3);
                var view = MBEditor.GetEditorSceneView();
                if (view == null || !view.ProjectedMousePositionOnGround(out point, out normal, true, BodyFlags.None, false)) return null;
                if (float.IsNaN(point.x) || float.IsInfinity(point.x) || float.IsNaN(point.y) || float.IsInfinity(point.y) || float.IsNaN(point.z) || float.IsInfinity(point.z)) return null;
                return new JArray(point.x, point.y, point.z);
            }
            catch (Exception) { return null; }
        }

        private static JArray Modifiers()
        {
            var result = new JArray();
            if (Input.IsKeyDown(InputKey.LeftShift) || Input.IsKeyDown(InputKey.RightShift)) result.Add("Shift");
            if (Input.IsKeyDown(InputKey.LeftControl) || Input.IsKeyDown(InputKey.RightControl)) result.Add("Ctrl");
            if (Input.IsKeyDown(InputKey.LeftAlt) || Input.IsKeyDown(InputKey.RightAlt)) result.Add("Alt");
            return result;
        }
    }
}
