using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using ForgeLink.Protocol;
using Newtonsoft.Json.Linq;
using TaleWorlds.Engine;

namespace ForgeLink.Editor
{
    internal sealed class MaterialResumeState
    {
        internal readonly Dictionary<UIntPtr, Dictionary<string, MaterialResumeSlot>> Roots =
            new Dictionary<UIntPtr, Dictionary<string, MaterialResumeSlot>>();
    }
    internal sealed class MaterialResumeSlot
    {
        public MaterialSlotRef Slot;
        public string Confirmed, Sent;
        public bool InitialDue, RoomKnown, Paused;
    }

    // Tracks material resource assignments only. Texture files, shader edits,
    // and material parameter mutations are separate resources and are not sent.
    internal sealed class MaterialSynchronizer
    {
        private const int MaxSlotsPerRoot = 256, MaxNodesPerRoot = 512, MaxQueued = 4096;
        private sealed class Slot
        {
            public MaterialSlotRef Ref;
            public string Confirmed, Pending, Sent, ResumeSent;
            public bool InitialDue, RoomKnown, Paused, Resumed;
        }
        private sealed class Root
        {
            public readonly Dictionary<string, Slot> Slots = new Dictionary<string, Slot>(StringComparer.Ordinal);
            public bool FreshRemote, Unsupported, Dirty;
            public int FinalEpoch;
        }
        private sealed class Pending
        {
            public UIntPtr Root;
            public string Key, Id;
        }
        private sealed class Observed
        {
            public MaterialSlotRef Ref;
            public string Material;
            public Mesh Mesh;
        }
        private readonly Scene scene;
        private readonly Func<GameEntity, bool> eligible;
        private readonly Func<UIntPtr, string> identity;
        private readonly Func<string, GameEntity, bool> ensureShared;
        private readonly Func<bool> canQueue;
        private readonly Func<object, bool> send;
        private readonly Action changed;
        private readonly Dictionary<UIntPtr, Root> roots = new Dictionary<UIntPtr, Root>();
        private readonly Dictionary<string, Pending> pending = new Dictionary<string, Pending>(StringComparer.Ordinal);
        private readonly Queue<MaterialRecord> incoming = new Queue<MaterialRecord>();
        private readonly HashSet<UIntPtr> fresh = new HashSet<UIntPtr>();
        private readonly HashSet<UIntPtr> selected = new HashSet<UIntPtr>();
        private readonly MaterialResumeState resume;
        private int cursor, finalEpoch;
        private int totalRoots, indexedRoots;
        private bool indexedOnce;
        private long lastBusy = Stopwatch.GetTimestamp();
        private bool finalRequested;

        public MaterialSynchronizer(Scene scene, Func<GameEntity, bool> eligible, Func<UIntPtr, string> identity,
            Func<string, GameEntity, bool> ensureShared, Func<bool> canQueue, Func<object, bool> send, Action changed,
            MaterialResumeState resume = null)
        {
            this.scene = scene; this.eligible = eligible; this.identity = identity; this.ensureShared = ensureShared;
            this.canQueue = canQueue; this.send = send; this.changed = changed; this.resume = resume;
        }

        internal bool IncomingIdle => incoming.Count == 0;
        internal string Progress => !indexedOnce ? "物件材质：准备中" :
            indexedRoots >= totalRoots && incoming.Count == 0 ? "物件材质：已就绪" :
            "物件材质：准备中（" + indexedRoots + "/" + totalRoots + "）";
        internal void BeginFinal() { finalRequested = true; finalEpoch++; }
        internal void CancelFinal() { finalRequested = false; }
        internal bool IsSettled(IReadOnlyList<GameEntity> all)
        {
            if (!finalRequested || pending.Count != 0 || incoming.Count != 0) return false;
            foreach (var entity in all)
            {
                if (!eligible(entity) || identity(entity.Pointer) == null) continue;
                if (!roots.TryGetValue(entity.Pointer, out var root) || root.FinalEpoch != finalEpoch) return false;
                if (root.Dirty || root.Slots.Values.Any(slot => !slot.Paused && (slot.Pending != null || slot.InitialDue))) return false;
            }
            return true;
        }
        internal MaterialResumeState ExportResume()
        {
            var result = new MaterialResumeState();
            foreach (var pair in roots)
            {
                var slots = new Dictionary<string, MaterialResumeSlot>(StringComparer.Ordinal);
                foreach (var item in pair.Value.Slots)
                    slots[item.Key] = new MaterialResumeSlot { Slot = item.Value.Ref, Confirmed = item.Value.Confirmed,
                        Sent = item.Value.Sent, InitialDue = item.Value.InitialDue, RoomKnown = item.Value.RoomKnown, Paused = item.Value.Paused };
                result.Roots[pair.Key] = slots;
            }
            return result;
        }
        internal void MarkRemoteFresh(GameEntity entity)
        {
            if (entity == null || entity.Pointer == UIntPtr.Zero) return;
            fresh.Add(entity.Pointer);
            try { Track(entity, Capture(entity)).FreshRemote = true; }
            catch (Exception ex)
            {
                roots[entity.Pointer] = new Root { Unsupported = true };
                Log.FileOnly("新物件材质检查跳过：" + ex.Message);
            }
        }
        internal void MarkLocalNew(GameEntity entity)
        {
            if (entity == null || entity.Pointer == UIntPtr.Zero) return;
            try
            {
                var captured = Capture(entity);
                var root = Track(entity, captured);
                foreach (var item in root.Slots.Values) { item.InitialDue = true; item.RoomKnown = false; item.Paused = false; }
            }
            catch (Exception ex) { Log.FileOnly("新物件材质初始化跳过：" + ex.Message); }
        }
        internal void Prioritize(IReadOnlyList<GameEntity> selection)
        {
            selected.Clear();
            if (selection == null) return;
            foreach (var item in selection)
            {
                var entity = item;
                for (int depth = 0; entity != null && entity.Pointer != UIntPtr.Zero && depth <= MaterialWire.MaxDepth; depth++)
                {
                    var parent = entity.Parent;
                    if (parent == null || parent.Pointer == UIntPtr.Zero) { selected.Add(entity.Pointer); break; }
                    entity = parent;
                }
            }
        }
        internal void ReceiveSnapshot(JArray values)
        {
            if (values == null) return;
            if (values.Count > 2048) throw new InvalidOperationException("房间材质记录过多。");
            foreach (var token in values) Enqueue(token?.ToObject<MaterialRecord>());
        }
        internal void Receive(JObject message)
        {
            var record = message["record"]?.ToObject<MaterialRecord>();
            if (!MaterialWire.ValidRecord(record)) throw new InvalidOperationException("房间材质记录无效。");
            string request = (string)message["requestId"];
            if (request != null && pending.TryGetValue(request, out var sent))
            {
                pending.Remove(request);
                if (!roots.TryGetValue(sent.Root, out var root) || !root.Slots.TryGetValue(sent.Key, out var slot)) return;
                if (sent.Id != record.Id || !MaterialWire.SameSlot(slot.Ref, record.Slot) || slot.Pending != request || slot.Sent != record.Material)
                { slot.Pending = slot.Sent = null; slot.Paused = true; return; }
                slot.Confirmed = record.Material; slot.RoomKnown = true; slot.InitialDue = false;
                slot.Pending = slot.Sent = slot.ResumeSent = null; slot.Resumed = false; return;
            }
            Enqueue(record);
        }
        internal bool Reject(string request)
        {
            if (request == null || !pending.TryGetValue(request, out var sent)) return false;
            pending.Remove(request);
            if (roots.TryGetValue(sent.Root, out var root) && root.Slots.TryGetValue(sent.Key, out var slot))
            { slot.Pending = slot.Sent = null; slot.InitialDue = false; slot.Paused = true; }
            return true;
        }
        private void Enqueue(MaterialRecord record)
        {
            if (!MaterialWire.ValidRecord(record)) throw new InvalidOperationException("房间材质记录无效。");
            if (incoming.Count >= MaxQueued) throw new InvalidOperationException("等待应用的材质记录过多。");
            incoming.Enqueue(record);
        }
        internal void Tick(List<GameEntity> all, bool allowSend = true)
        {
            if (all == null) return;
            long now = Stopwatch.GetTimestamp();
            if (MaterialInput.Busy)
            { lastBusy = now; return; }
            if (now - lastBusy < Stopwatch.Frequency / 4) return;
            // Tick is driven by the editor thread. Avoid reusing the same buffers
            // during a nested native callback, and never retain an entity between ticks.
            if (scanning) return;
            scanning = true;
            try { ScanMaterials(all, allowSend); }
            finally
            {
                live.Clear();
                byId.Clear();
                scanning = false;
            }
        }

        private bool scanning;
        private readonly Dictionary<UIntPtr, GameEntity> live = new Dictionary<UIntPtr, GameEntity>();
        private readonly Dictionary<string, GameEntity> byId = new Dictionary<string, GameEntity>(StringComparer.Ordinal);
        private readonly List<UIntPtr> scanOrder = new List<UIntPtr>();

        private void UpdateScanOrder()
        {
            // Equal counts alone miss a removal followed by an insertion.
            // Numeric keys are only used to look up this tick's live wrappers.
            if (scanOrder.Count == live.Count)
            {
                int i = 0;
                while (i < scanOrder.Count && live.ContainsKey(scanOrder[i])) i++;
                if (i == scanOrder.Count) return;
            }
            scanOrder.Clear();
            scanOrder.AddRange(live.Keys);
            scanOrder.Sort((a, b) => a.ToUInt64().CompareTo(b.ToUInt64()));
        }

        private void ScanMaterials(List<GameEntity> all, bool allowSend)
        {
            foreach (var entity in all)
            {
                if (!eligible(entity)) continue;
                string id = identity(entity.Pointer);
                if (id == null || live.ContainsKey(entity.Pointer) || byId.ContainsKey(id)) continue;
                live.Add(entity.Pointer, entity); byId.Add(id, entity);
            }
            foreach (var pointer in roots.Keys.Where(value => !live.ContainsKey(value)).ToArray())
            {
                roots.Remove(pointer); fresh.Remove(pointer);
                foreach (string key in pending.Where(value => value.Value.Root == pointer).Select(value => value.Key).ToArray()) pending.Remove(key);
            }
            totalRoots = live.Count; indexedOnce = true;
            // A costly pointer-ownership scan is needed only when the
            // material actually differs. Keep work bounded per editor tick.
            var applyTimer = Stopwatch.StartNew(); int applied = 0;
            while (incoming.Count != 0 && applied < 8 && (applied == 0 || applyTimer.ElapsedMilliseconds < 5))
            {
                applied++;
                var record = incoming.Dequeue();
                if (byId.TryGetValue(record.Id, out var entity))
                    try { ApplyRecord(entity, record); }
                    catch (Exception ex) { Log.FileOnly("物件材质同步跳过：" + ex.Message); }
            }
            UpdateScanOrder();
            if (scanOrder.Count == 0) { cursor = 0; indexedRoots = 0; return; }
            // Keep local baselines and drain received records while alone,
            // but do not send material edits until someone starts joining.
            int sendBudget = allowSend ? 8 : 0;
            foreach (var pointer in selected.ToArray())
                if (live.TryGetValue(pointer, out var entity)) ScanRoot(entity, ref sendBudget);
            var timer = Stopwatch.StartNew(); int scanned = 0;
            while (scanned < Math.Min(96, scanOrder.Count) && (scanned == 0 || timer.ElapsedMilliseconds < 5))
            {
                if (cursor >= scanOrder.Count) cursor = 0;
                var pointer = scanOrder[cursor++]; scanned++;
                if (!selected.Contains(pointer)) ScanRoot(live[pointer], ref sendBudget);
            }
            indexedRoots = roots.Count;
        }
        private Root Track(GameEntity entity, Dictionary<string, Observed> observed)
        {
            if (roots.TryGetValue(entity.Pointer, out var existing)) return existing;
            var root = new Root { FreshRemote = fresh.Contains(entity.Pointer) };
            Dictionary<string, MaterialResumeSlot> previous = null;
            resume?.Roots.TryGetValue(entity.Pointer, out previous);
            foreach (var pair in observed)
            {
                MaterialResumeSlot prior = null;
                previous?.TryGetValue(pair.Key, out prior);
                if (prior != null && !MaterialWire.SameSlot(prior.Slot, pair.Value.Ref)) prior = null;
                root.Slots[pair.Key] = new Slot { Ref = pair.Value.Ref, Confirmed = prior?.Confirmed ?? pair.Value.Material,
                    InitialDue = prior?.InitialDue ?? false, RoomKnown = prior?.RoomKnown ?? false, Paused = prior?.Paused ?? false,
                    ResumeSent = prior?.Sent, Resumed = prior != null };
            }
            roots.Add(entity.Pointer, root);
            return root;
        }
        private void ScanRoot(GameEntity entity, ref int budget)
        {
            try
            {
                if (roots.TryGetValue(entity.Pointer, out var disabled) && disabled.Unsupported)
                { disabled.FinalEpoch = finalEpoch; return; }
                var observed = Capture(entity);
                var root = Track(entity, observed); root.FinalEpoch = finalEpoch; root.Dirty = false;
                if (root.Unsupported) return;
                string id = identity(entity.Pointer);
                if (id == null) return;
                foreach (var pair in root.Slots)
                {
                    var slot = pair.Value;
                    if (slot.Paused || slot.Pending != null || !observed.TryGetValue(pair.Key, out var current) ||
                        !MaterialWire.SameSlot(slot.Ref, current.Ref)) continue;
                    string after = slot.InitialDue ? slot.Confirmed : current.Material;
                    if (!slot.InitialDue && after == slot.Confirmed) continue;
                    root.Dirty = true;
                    if (budget == 0 || !canQueue()) return;
                    if (!Available(after)) { slot.Paused = true; slot.InitialDue = false; continue; }
                    if (!ensureShared(id, entity)) return;
                    var request = Guid.NewGuid().ToString("D");
                    var edit = new MaterialEdit { Slot = slot.Ref, Initial = slot.InitialDue,
                        Before = slot.InitialDue ? null : slot.Confirmed, After = after };
                    if (!MaterialWire.ValidEdit(edit)) { slot.Paused = true; slot.InitialDue = false; continue; }
                    var wireSlot = new { path = edit.Slot.Path, childNames = edit.Slot.ChildNames, childPositions = edit.Slot.ChildPositions,
                        component = edit.Slot.Component, mesh = edit.Slot.Mesh, metaName = edit.Slot.MetaName, meshName = edit.Slot.MeshName };
                    if (!send(new { type = "material_update", id, requestId = request,
                        materialEdit = new { slot = wireSlot, before = edit.Before, after = edit.After, initial = edit.Initial } })) return;
                    slot.Pending = request; slot.Sent = after; pending.Add(request, new Pending { Root = entity.Pointer, Key = pair.Key, Id = id });
                    changed(); budget--;
                }
            }
            catch (Exception ex)
            {
                if (!roots.TryGetValue(entity.Pointer, out var root)) { root = new Root(); roots[entity.Pointer] = root; }
                if (!root.Unsupported) Log.FileOnly("物件材质检查跳过：" + ex.Message);
                root.Unsupported = true; root.FinalEpoch = finalEpoch;
            }
        }
        private void ApplyRecord(GameEntity entity, MaterialRecord record)
        {
            var observed = Capture(entity); var root = Track(entity, observed);
            string key = MaterialWire.Key(record.Slot);
            if (!observed.TryGetValue(key, out var current) || !root.Slots.TryGetValue(key, out var slot) ||
                !MaterialWire.SameSlot(current.Ref, record.Slot) || !MaterialWire.SameSlot(slot.Ref, record.Slot)) return;
            if (slot.Pending != null) { slot.Paused = true; return; }
            if (slot.Resumed && current.Material != slot.Confirmed &&
                (record.Material == slot.Confirmed || record.Material == slot.ResumeSent))
            {
                // Keep the unsent local value and let the ordinary scan resend it.
                slot.Confirmed = record.Material; slot.RoomKnown = true; slot.InitialDue = false;
                slot.Resumed = false; slot.ResumeSent = null; return;
            }
            if (!slot.RoomKnown)
            {
                if (record.Initial && !root.FreshRemote && current.Material != record.Material) { slot.Paused = true; return; }
                if (!record.Initial && current.Material != record.Anchor && current.Material != record.Material)
                { slot.Paused = true; return; }
            }
            if (current.Material != slot.Confirmed && current.Material != record.Material)
            { slot.Paused = true; return; }
            if (current.Material != record.Material)
            {
                var material = Material.GetFromResource(record.Material);
                if (material == null || !material.IsValid || material.Name != record.Material ||
                    !IsUniqueMesh(scene, current.Mesh)) { slot.Paused = true; return; }
                current.Mesh.SetMaterial(material);
                var applied = current.Mesh.GetMaterial();
                if (applied == null || !applied.IsValid || applied.Name != record.Material)
                { slot.Paused = true; return; }
                changed();
            }
            slot.Confirmed = record.Material; slot.RoomKnown = true; slot.InitialDue = false;
            slot.Paused = false; slot.Resumed = false; slot.ResumeSent = null;
        }
        private static bool Available(string name)
        {
            if (!ManagedScriptCatalogWire.ValidName(name)) return false;
            var material = Material.GetFromResource(name);
            return material != null && material.IsValid && material.Name == name;
        }
        private static Dictionary<string, Observed> Capture(GameEntity root)
        {
            var result = new Dictionary<string, Observed>(StringComparer.Ordinal);
            var visited = new HashSet<UIntPtr>(); int nodes = 0;
            Walk(root, Array.Empty<int>(), Array.Empty<string>(), Array.Empty<float>(), result, visited, ref nodes);
            return result;
        }
        private static void Walk(GameEntity entity, int[] path, string[] childNames, float[] childPositions,
            Dictionary<string, Observed> result, HashSet<UIntPtr> visited, ref int nodes)
        {
            if (entity == null || entity.Pointer == UIntPtr.Zero || !visited.Add(entity.Pointer) || ++nodes > MaxNodesPerRoot)
                throw new InvalidOperationException("物件层级无法安全识别。");
            int components = entity.MultiMeshComponentCount;
            if (components < 0 || components > MaterialWire.MaxIndex + 1) throw new InvalidOperationException("物件网格过多。");
            for (int c = 0; c < components; c++)
            {
                var meta = entity.GetMetaMesh(c);
                if (meta == null || !meta.IsValid) continue;
                string metaName = meta.GetName() ?? "";
                if ((metaName.Length != 0 && !ManagedScriptCatalogWire.ValidName(metaName)) ||
                    meta.MeshCount < 0 || meta.MeshCount > MaterialWire.MaxIndex + 1) continue;
                for (int m = 0; m < meta.MeshCount; m++)
                {
                    var mesh = meta.GetMeshAtIndex(m);
                    if (mesh == null || !mesh.IsValid || mesh.Pointer == UIntPtr.Zero) continue;
                    var material = mesh.GetMaterial(); string name = material?.Name;
                    if (material == null || !material.IsValid || !ManagedScriptCatalogWire.ValidName(name) || !ManagedScriptCatalogWire.ValidName(mesh.Name)) continue;
                    var slot = new MaterialSlotRef { Path = path, ChildNames = childNames, ChildPositions = childPositions,
                        Component = c, Mesh = m, MetaName = metaName, MeshName = mesh.Name };
                    if (!MaterialWire.ValidSlot(slot)) continue;
                    if (result.Count >= MaxSlotsPerRoot) throw new InvalidOperationException("单个物件材质槽过多。");
                    result.Add(MaterialWire.Key(slot), new Observed { Ref = slot, Material = name, Mesh = mesh });
                }
            }
            int children = entity.ChildCount;
            if (children < 0 || children > MaterialWire.MaxIndex + 1 || (children != 0 && path.Length >= MaterialWire.MaxDepth))
                throw new InvalidOperationException("物件子层级过大。");
            for (int i = 0; i < children; i++)
            {
                var next = new int[path.Length + 1]; Array.Copy(path, next, path.Length); next[path.Length] = i;
                var child = entity.GetChild(i);
                if (child == null || child.Pointer == UIntPtr.Zero) throw new InvalidOperationException("物件子层级无效。");
                var names = new string[childNames.Length + 1]; Array.Copy(childNames, names, childNames.Length);
                names[names.Length - 1] = child.Name ?? "";
                var position = child.GetLocalFrame().origin;
                var positions = new float[childPositions.Length + 3]; Array.Copy(childPositions, positions, childPositions.Length);
                positions[positions.Length - 3] = position.x; positions[positions.Length - 2] = position.y; positions[positions.Length - 1] = position.z;
                Walk(child, next, names, positions, result, visited, ref nodes);
            }
        }
        private static bool IsUniqueMesh(Scene scene, Mesh target)
        {
            if (target == null || !target.IsValid) return false;
            UIntPtr pointer = target.Pointer;
            if (pointer == UIntPtr.Zero) return false;
            // Do not modify a cached resource mesh itself, even if this scene
            // currently contains only one visible instance of it.
            if (ManagedScriptCatalogWire.ValidName(target.Name))
            {
                var resource = Mesh.GetFromResource(target.Name);
                if (resource != null && resource.IsValid && resource.Pointer == pointer) return false;
            }
            var all = new List<GameEntity>(); scene.GetEntities(ref all);
            var seen = new HashSet<UIntPtr>(); int matches = 0;
            var stack = new Stack<GameEntity>(all);
            while (stack.Count != 0)
            {
                var entity = stack.Pop();
                if (entity == null || entity.Pointer == UIntPtr.Zero || !seen.Add(entity.Pointer)) continue;
                if (seen.Count > 100000) return false;
                int components = entity.MultiMeshComponentCount;
                if (components < 0 || components > MaterialWire.MaxIndex + 1) return false;
                for (int i = 0; i < components; i++)
                {
                    var meta = entity.GetMetaMesh(i);
                    if (meta == null || !meta.IsValid) continue;
                    if (meta.MeshCount < 0 || meta.MeshCount > MaterialWire.MaxIndex + 1) return false;
                    for (int j = 0; j < meta.MeshCount; j++)
                    {
                        var mesh = meta.GetMeshAtIndex(j);
                        if (mesh != null && mesh.Pointer == pointer && ++matches > 1) return false;
                    }
                }
                if (entity.ChildCount < 0 || entity.ChildCount > 4096) return false;
                for (int i = 0; i < entity.ChildCount; i++) stack.Push(entity.GetChild(i));
            }
            return matches == 1;
        }
    }
}
