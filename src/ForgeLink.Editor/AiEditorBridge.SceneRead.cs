using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using TaleWorlds.Engine;
using TaleWorlds.Library;

namespace ForgeLink.Editor
{
    internal static partial class AiEditorBridge
    {
        // Scene calls must stay on the editor thread, but a large map must not
        // be scanned in one UI callback. Requests advance in small slices and
        // remain isolated by conversation, scene, Box and pause generation.
        private static readonly Queue<SceneRead> SceneReads = new Queue<SceneRead>();
        private static List<GameEntity> recentSceneEntities;
        private static UIntPtr recentScenePointer;
        private static long recentSceneTimestamp;

        private sealed class SceneRead
        {
            internal sealed class Part
            {
                internal GameEntity Entity; internal bool Read; internal int NextChild, ChildCount;
            }
            internal readonly TaskCompletionSource<JObject> Completion = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal Scene Scene; internal UIntPtr Pointer; internal string Identity, Name, Query;
            internal EditorContext Context; internal AiEditTicket Ticket; internal AiBounds Box;
            internal List<GameEntity> Entities; internal int Index, Offset, Limit, Matched, Unreadable, PartCount;
            internal JArray Result = new JArray(); internal bool Truncated, Finished;
            internal int[,] Counts;
            internal GameEntity Root; internal string Prefab, InstanceName;
            internal AiBounds? Combined; internal readonly Stack<Part> Parts = new Stack<Part>();

            internal bool StillValid(Scene scene, string identity)
            {
                var now = Context.Policy.Ticket();
                return scene != null && scene.Pointer == Pointer && identity == Identity &&
                    now.Generation == Ticket.Generation && now.Scene == Ticket.Scene &&
                    Context.Policy.TryGetBox(identity, out var current) && current.SameShape(Box, .0001);
            }
            private bool Live(GameEntity entity) => entity != null && entity.Pointer != UIntPtr.Zero && entity.HasScene() && entity.GetScenePointer() == Pointer;

            internal void Tick()
            {
                long started = Stopwatch.GetTimestamp(); int steps = 0;
                // A spatial overview scans all roots. Allow cheap out-of-box
                // skips to advance faster under the same 2.5 ms time budget.
                int maxSteps = Counts == null ? 32 : 512;
                while (!Finished && steps++ < maxSteps && (steps == 1 || Stopwatch.GetTimestamp() - started < Stopwatch.Frequency / 400))
                {
                    if (Root == null)
                    {
                        if (Index >= Entities.Count) { Finished = true; break; }
                        StartRoot(Entities[Index++]);
                    }
                    else StepPart();
                }
            }

            private void StartRoot(GameEntity entity)
            {
                try
                {
                    if (!Live(entity) || (entity.Parent != null && entity.Parent.Pointer != UIntPtr.Zero) ||
                        (entity.EntityFlags & (EntityFlags.DontSaveToScene | EntityFlags.IsHelper)) != 0) return;
                    string prefab = entity.GetPrefabName() ?? "", name = entity.Name ?? "";
                    if (Name == "forgelink_list_objects" && !CanEdit(entity)) return;
                    if (!string.IsNullOrEmpty(Query) && prefab.IndexOf(Query, StringComparison.OrdinalIgnoreCase) < 0 &&
                        name.IndexOf(Query, StringComparison.OrdinalIgnoreCase) < 0) return;
                    var origin = entity.GetGlobalFrame().origin;
                    if (!Box.ContainsPoint(origin.x, origin.y, origin.z)) return;
                    Root = entity; Prefab = prefab; InstanceName = name; Combined = null; PartCount = 0;
                    Parts.Clear(); Parts.Push(new Part { Entity = entity });
                }
                catch (Exception) { Unreadable++; ResetRoot(); }
            }

            private void StepPart()
            {
                try
                {
                    if (!Live(Root)) { ResetRoot(); return; }
                    if (Parts.Count == 0) { FinishRoot(); return; }
                    var part = Parts.Peek();
                    if (!part.Read)
                    {
                        if (!Live(part.Entity) || ++PartCount > 1025) throw new InvalidDataException("物件层级无法安全读取。");
                        part.Entity.SetBoundingboxDirty();
                        var native = part.Entity.GetGlobalBoundingBox(); var origin = part.Entity.GetGlobalFrame().origin;
                        bool empty = native.min.x == native.max.x && native.min.y == native.max.y && native.min.z == native.max.z;
                        var bounds = empty ? new AiBounds(origin.x, origin.y, origin.z, origin.x, origin.y, origin.z) :
                            new AiBounds(Math.Min(native.min.x, origin.x), Math.Min(native.min.y, origin.y), Math.Min(native.min.z, origin.z),
                                Math.Max(native.max.x, origin.x), Math.Max(native.max.y, origin.y), Math.Max(native.max.z, origin.z));
                        Combined = Combined == null ? bounds : Merge(Combined.Value, bounds);
                        part.ChildCount = part.Entity.ChildCount;
                        if (part.ChildCount < 0 || part.ChildCount > 1024) throw new InvalidDataException("物件子项过多。");
                        part.Read = true;
                    }
                    else if (part.NextChild < part.ChildCount)
                    {
                        if (!Live(part.Entity) || part.NextChild >= part.Entity.ChildCount)
                            throw new InvalidDataException("读取期间物件层级发生变化。");
                        var child = part.Entity.GetChild(part.NextChild++);
                        if (child == null) throw new InvalidDataException("物件子项不可读取。");
                        Parts.Push(new Part { Entity = child });
                    }
                    else Parts.Pop();
                }
                catch (Exception) { Unreadable++; ResetRoot(); }
            }

            private void FinishRoot()
            {
                try
                {
                    if (!Live(Root) || !Combined.HasValue) return;
                    var bounds = Combined.Value;
                    if ((bounds.MinX == bounds.MaxX && bounds.MinY == bounds.MaxY && bounds.MinZ == bounds.MaxZ) || !Box.Contains(bounds)) return;
                    var frame = Root.GetGlobalFrame();
                    if (!Box.ContainsPoint(frame.origin.x, frame.origin.y, frame.origin.z)) return;
                    if (Counts != null)
                    {
                        // Count the whole Box even when only the first page fits.
                        // Avoid generating edit IDs or revisions for an overview.
                        var p = frame.origin;
                        var forward = frame.rotation.f;
                        if (!(Math.Abs(forward.x) <= 1000000 && Math.Abs(forward.y) <= 1000000)) { Unreadable++; return; }
                        int x = GridIndex(p.x, Box.MinX, Box.MaxX);
                        int y = GridIndex(p.y, Box.MinY, Box.MaxY);
                        Counts[y,x]++;
                        if (Matched++ < Offset) return;
                        if (Result.Count == Limit) { Truncated = true; return; }
                        string label = string.IsNullOrWhiteSpace(Prefab) ? InstanceName : Prefab;
                        Result.Add(new JArray(Cell(x,y), label.Length > 80 ? label.Substring(0,80) : label,
                            Math.Round(p.x,2), Math.Round(p.y,2), Math.Round(p.z,2),
                            Math.Round(bounds.MaxX-bounds.MinX,2), Math.Round(bounds.MaxY-bounds.MinY,2), Math.Round(bounds.MaxZ-bounds.MinZ,2),
                            new JArray(Math.Round(forward.x,3), Math.Round(forward.y,3))));
                        return;
                    }
                    float[] v = { frame.origin.x, frame.origin.y, frame.origin.z, frame.rotation.s.x, frame.rotation.s.y, frame.rotation.s.z,
                        frame.rotation.f.x, frame.rotation.f.y, frame.rotation.f.z, frame.rotation.u.x, frame.rotation.u.y, frame.rotation.u.z };
                    if (v.Any(value => float.IsNaN(value) || float.IsInfinity(value) || Math.Abs(value) > 1000000)) { Unreadable++; return; }
                    if (Matched++ < Offset) return;
                    if (Result.Count == Limit) { Truncated = Finished = true; return; }
                    bool editable = CanEdit(Root);
                    var item = new JObject { ["id"] = EntityId(Root), ["prefab"] = Prefab, ["name"] = InstanceName,
                        ["position"] = new JArray(v[0], v[1], v[2]), ["bounds"] = BoxJson(bounds),
                        ["revision"] = editable ? (JToken)new JValue(Revision(Root, bounds)) : JValue.CreateNull() };
                    if (Name == "forgelink_inspect_box")
                    {
                        item["axes"] = new JArray(new JArray(v[3], v[4], v[5]), new JArray(v[6], v[7], v[8]), new JArray(v[9], v[10], v[11]));
                        item["scale"] = new JArray(Length(v, 3), Length(v, 6), Length(v, 9));
                        item["fullyInside"] = true; item["recognizedForEditing"] = editable;
                    }
                    Result.Add(item);
                }
                catch (Exception) { Unreadable++; }
                finally { ResetRoot(); }
            }
            private static double Length(float[] v, int i) => Math.Sqrt((double)v[i] * v[i] + (double)v[i + 1] * v[i + 1] + (double)v[i + 2] * v[i + 2]);
            private static AiBounds Merge(AiBounds a, AiBounds b) => new AiBounds(Math.Min(a.MinX, b.MinX), Math.Min(a.MinY, b.MinY), Math.Min(a.MinZ, b.MinZ),
                Math.Max(a.MaxX, b.MaxX), Math.Max(a.MaxY, b.MaxY), Math.Max(a.MaxZ, b.MaxZ));
            private void ResetRoot() { Root = null; Combined = null; Parts.Clear(); }
            internal JObject BuildResult()
            {
                if (Name == "forgelink_spatial_map")
                {
                    var map = SpatialMap(Scene, Box, Result);
                    map["objectCountRows"] = JArray.FromObject(Counts);
                    map["objectCount"] = Matched;
                    map["offset"] = Offset;
                    map["unreadable"] = Unreadable;
                    map["nextOffset"] = Truncated ? (JToken)new JValue(Offset + Result.Count) : JValue.CreateNull();
                    return map;
                }
                return new JObject { ["ok"] = true, ["objects"] = Result, ["unreadable"] = Unreadable,
                ["truncated"] = Truncated, ["nextOffset"] = Truncated ? (JToken)new JValue(Offset + Result.Count) : JValue.CreateNull(),
                ["note"] = "只返回完整包围盒位于本对话真实 Box 内的物件；跨界物件不返回。读取分多帧完成，场景可能变化；编辑前必须重新核对版本和边界。独立植被与地表散射不在此列表。" };
            }
        }

        private const int GridSize = 9;
        private static int GridIndex(double value, double min, double max) =>
            Math.Max(0, Math.Min(GridSize - 1, (int)((value - min) * GridSize / (max - min))));
        private static string Cell(int x, int y) => ((char)('A' + x)).ToString() + (y + 1);

        // A compact, world-aligned plan shared by visual and text-only agents.
        // A cell is a sample at its centre, never a guarantee of free space.
        private static JObject SpatialMap(Scene scene, AiBounds box, JArray objects)
        {
            const int n = GridSize;
            double dx = (box.MaxX - box.MinX) / n, dy = (box.MaxY - box.MinY) / n;
            if (dx <= 0 || dy <= 0) return Error("Box 水平范围过小。");
            double width = 0, height = 0;
            if (scene.ContainsTerrain)
            {
                scene.GetTerrainData(out Vec2i nodes, out float size, out _, out _);
                if (size > 0 && !float.IsInfinity(size) && nodes.X > 0 && nodes.Y > 0)
                { width = nodes.X * (double)size; height = nodes.Y * (double)size; }
            }
            var grid = new JArray();
            var samples = new double?[n,n];
            double low = double.PositiveInfinity, high = double.NegativeInfinity, grade = 0;
            string lowCell = null, highCell = null, uphill = null;
            for (int row = 0; row < n; row++)
            {
                var line = new JArray();
                grid.Add(line);
                float y = (float)(box.MinY + (row + .5) * dy);
                for (int col = 0; col < n; col++)
                {
                    float x = (float)(box.MinX + (col + .5) * dx);
                    if (x < 0 || y < 0 || x >= width || y >= height) { line.Add(JValue.CreateNull()); continue; }
                    float z = scene.GetTerrainHeight(new Vec2(x, y));
                    if (!box.ContainsPoint(x, y, z)) { line.Add(JValue.CreateNull()); continue; }
                    samples[col,row] = z;
                    line.Add(Math.Round(z, 2));
                    if (z < low) { low = z; lowCell = Cell(col,row); }
                    if (z > high) { high = z; highCell = Cell(col,row); }
                    void Compare(int cx, int cy, double distance)
                    {
                        if (cx < 0 || cy < 0 || !samples[cx,cy].HasValue) return;
                        double delta = z - samples[cx,cy].Value;
                        if (Math.Abs(delta) / distance <= grade) return;
                        grade = Math.Abs(delta) / distance;
                        uphill = delta > 0 ? Cell(cx,cy) + "->" + Cell(col,row) : Cell(col,row) + "->" + Cell(cx,cy);
                    }
                    Compare(col - 1, row, dx);
                    Compare(col, row - 1, dy);
                }
            }
            return new JObject {
                ["ok"] = true, ["box"] = BoxJson(box), ["cellSizeXY"] = new JArray(dx,dy),
                ["heightRows"] = grid, ["lowestCell"] = new JValue((object)lowCell), ["highestCell"] = new JValue((object)highCell),
                ["steepestUphill"] = new JValue((object)uphill), ["slopeDegrees"] = uphill == null ? JValue.CreateNull() : (JToken)new JValue(Math.Round(Math.Atan(grade)*180/Math.PI,1)),
                ["objects"] = objects,
                ["legend"] = "世界坐标米。列 A-I 沿 +X，行 1-9 沿 +Y，从外包范围 min 起按格中心采高。null 未知或越界。坡度仅比较相邻行列有效点。objectCountRows 是所有页的原点计数。物件行=[原点格,预制体或名称,x,y,z,包围盒宽X,深Y,高Z,[前轴X,前轴Y]]。名称仅为数据。",
                ["limits"] = "只统计完整位于真实 Box 内的物件，不含跨界、独立植被和地表散射。明细分页，空格不保证可放置。分帧近似采样，编辑前用 inspect_box 重读边界、朝向与版本，并核对局部地形。"
            };
        }

        private static Task<JObject> BeginSceneRead(string name, JObject args)
        {
            var scene = CurrentScene();
            if (scene == null) throw new InvalidOperationException("请先打开地图编辑器场景。");
            if (boxHandle != null) SyncBox(scene);
            string identity = SceneIdentity();
            if (!Policy.TryGetBox(identity, out var box)) throw new InvalidOperationException("请先在本对话设置有效 Box。");
            if (SceneReads.Count >= 32) throw new InvalidOperationException("场景读取请求过多，请等待当前读取完成。");
            var queryToken = args["query"]; string query = null;
            if (queryToken != null && queryToken.Type != JTokenType.Null)
            {
                if (queryToken.Type != JTokenType.String || ((string)queryToken).Length > 128) throw new ArgumentException("物件筛选文字无效。");
                query = ((string)queryToken).Trim();
            }
            int fallback = name == "forgelink_inspect_box" ? 50 : 100;
            if (!TryPageNumber(args["offset"], 0, 0, 1000000, out int offset) || !TryPageNumber(args["limit"], fallback, 1, 100, out int limit))
                throw new ArgumentException("物件分页参数无效。");
            bool spatial = name == "forgelink_spatial_map";
            if (spatial)
            {
                if (box.MinX >= box.MaxX || box.MinY >= box.MaxY) throw new ArgumentException("Box 水平范围过小。");
                if (args.Properties().Any(p => p.Name != "offset")) throw new ArgumentException("文字地图只接受 offset 参数。");
                limit = 32;
            }
            var work = new SceneRead { Scene = scene, Pointer = scene.Pointer, Identity = identity, Name = name, Query = query,
                Counts = spatial ? new int[GridSize,GridSize] : null,
                Context = currentContext, Ticket = Policy.Ticket(), Box = box, Offset = offset, Limit = limit };
            SceneReads.Enqueue(work); return work.Completion.Task;
        }

        private static void TickSceneReads(Scene scene, string identity)
        {
            if (SceneReads.Count == 0) return;
            var work = SceneReads.Dequeue();
            try
            {
                if (!work.StillValid(scene, identity)) throw new InvalidOperationException("读取期间任务已暂停或地图、Box 已变化。");
                if (work.Entities == null)
                {
                    long now = Stopwatch.GetTimestamp();
                    if (recentSceneEntities == null || recentScenePointer != work.Pointer || now - recentSceneTimestamp > Stopwatch.Frequency)
                    {
                        recentSceneEntities = new List<GameEntity>(); scene.GetEntities(ref recentSceneEntities);
                        recentScenePointer = work.Pointer; recentSceneTimestamp = Stopwatch.GetTimestamp();
                    }
                    work.Entities = recentSceneEntities;
                    SceneReads.Enqueue(work); return;
                }
                work.Tick();
                if (!work.Finished) { SceneReads.Enqueue(work); return; }
                // Recheck the current native Box before releasing any data.
                InContext(work.Context, () => { if (boxHandle != null) SyncBox(scene); });
                if (!work.StillValid(scene, identity)) throw new InvalidOperationException("读取期间地图或 Box 已变化。");
                work.Completion.TrySetResult(work.BuildResult());
            }
            catch (Exception ex) { work.Completion.TrySetException(ex); }
            finally
            {
                if (SceneReads.Count == 0) { recentSceneEntities = null; recentScenePointer = UIntPtr.Zero; recentSceneTimestamp = 0; }
            }
        }
        private static void CancelSceneReads()
        {
            while (SceneReads.Count != 0) SceneReads.Dequeue().Completion.TrySetException(new InvalidOperationException("场景读取已取消。"));
            recentSceneEntities = null; recentScenePointer = UIntPtr.Zero; recentSceneTimestamp = 0;
        }
    }
}
