using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;

namespace ForgeLink.Editor
{
    // Temporarily opt visible Box entities into the secondary renderer. The
    // native bit is version-pinned and restored; preparation and restoration
    // are sliced across editor frames to keep user input responsive.
    internal sealed class AiBoxVisibility : IDisposable
    {
        private sealed class Part { internal GameEntity Entity; internal bool Read; internal int NextChild, ChildCount; }
        private readonly Scene scene;
        private readonly UIntPtr scenePointer;
        private readonly AiBounds bounds;
        private readonly List<GameEntity> entities, changed = new List<GameEntity>();
        private readonly HashSet<UIntPtr> seen = new HashSet<UIntPtr>();
        private readonly Stack<Part> parts = new Stack<Part>();
        private readonly List<Exception> restoreErrors = new List<Exception>();
        private int index, candidates, restoreIndex;
        private bool prepared, disposed;

        private AiBoxVisibility(Scene scene, AiBounds bounds, List<GameEntity> entities)
        { this.scene = scene; scenePointer = scene.Pointer; this.bounds = bounds; this.entities = entities; }

        internal static AiBoxVisibility Begin(Scene scene, AiBounds bounds)
        {
            NativePaintSurface.AssertImageProfile();
            if (scene == null || scene.Pointer == UIntPtr.Zero) throw new InvalidOperationException("场景已关闭，无法观察。");
            var entities = new List<GameEntity>(); scene.GetEntities(ref entities);
            return new AiBoxVisibility(scene, bounds, entities);
        }
        private bool CurrentScene => scene != null && scene.Pointer == scenePointer && scenePointer != UIntPtr.Zero &&
            MBEditor._editorScene != null && MBEditor._editorScene.Pointer == scenePointer;
        private bool Live(GameEntity entity) => entity != null && entity.Pointer != UIntPtr.Zero && entity.HasScene() && entity.GetScenePointer() == scenePointer;

        internal bool PrepareStep()
        {
            if (disposed) throw new ObjectDisposedException(nameof(AiBoxVisibility));
            if (!CurrentScene) throw new InvalidOperationException("观察期间场景已改变。");
            if (prepared) return true;
            long started = Stopwatch.GetTimestamp(); int steps = 0;
            while (steps++ < 32 && (steps == 1 || Stopwatch.GetTimestamp() - started < Stopwatch.Frequency / 400))
            {
                if (parts.Count == 0)
                {
                    if (index >= entities.Count) { prepared = true; entities.Clear(); return true; }
                    parts.Push(new Part { Entity = entities[index++] });
                    continue;
                }
                var part = parts.Peek();
                if (!part.Read)
                {
                    if (!Live(part.Entity) || !seen.Add(part.Entity.Pointer)) { parts.Pop(); continue; }
                    if (seen.Count > 100000) throw new InvalidOperationException("场景物件过多，无法安全观察。");
                    part.ChildCount = part.Entity.ChildCount;
                    if (part.ChildCount < 0 || part.ChildCount > 1024) throw new InvalidOperationException("物件子项过多，无法安全观察。");
                    part.Read = true;
                    if ((part.Entity.EntityFlags & (EntityFlags.DontSaveToScene | EntityFlags.IsHelper)) != 0 || !Visible(part.Entity)) continue;
                    var area = part.Entity.GetGlobalBoundingBox();
                    if (area.max.x < bounds.MinX || area.min.x > bounds.MaxX || area.max.y < bounds.MinY || area.min.y > bounds.MaxY ||
                        area.max.z < bounds.MinZ || area.min.z > bounds.MaxZ) continue;
                    if (++candidates > 10000) throw new InvalidOperationException("Box 内物件过多，无法一次安全观察；请缩小范围。");
                    if (NoVisibilityCheck(part.Entity)) continue;
                    changed.Add(part.Entity);
                    part.Entity.SetDoNotCheckVisibility(true);
                    if (!NoVisibilityCheck(part.Entity)) throw new InvalidOperationException("物件观察状态未生效。");
                }
                else if (part.NextChild < part.ChildCount)
                {
                    // The user can remove a parent or one of its children
                    // between frames while an observation is being prepared.
                    if (!Live(part.Entity)) { parts.Pop(); continue; }
                    if (part.NextChild >= part.Entity.ChildCount) { parts.Pop(); continue; }
                    var child = part.Entity.GetChild(part.NextChild++);
                    if (child != null) parts.Push(new Part { Entity = child });
                }
                else parts.Pop();
            }
            return false;
        }

        private static bool Visible(GameEntity entity)
        {
            int depth = 0;
            for (var current = entity; current != null && current.Pointer != UIntPtr.Zero; current = current.Parent)
                if (++depth > 128 || !current.GetVisibilityExcludeParents()) return false;
            return true;
        }
        internal static bool NoVisibilityCheck(GameEntity entity)
        {
            var ptr = new IntPtr(unchecked((long)entity.Pointer.ToUInt64()));
            var field = IntPtr.Add(ptr, 0x3dd);
            if (!NativePaintSurface.Readable(field, 1)) throw new InvalidOperationException("物件观察状态不可读取。");
            return (Marshal.ReadByte(field) & 0x40) != 0;
        }
        internal bool RestoreStep()
        {
            if (disposed) return true;
            if (!CurrentScene) { changed.Clear(); entities.Clear(); parts.Clear(); disposed = true; return true; }
            long started = Stopwatch.GetTimestamp(); int steps = 0;
            while (restoreIndex < changed.Count && steps++ < 32 && (steps == 1 || Stopwatch.GetTimestamp() - started < Stopwatch.Frequency / 400))
            {
                var entity = changed[restoreIndex++];
                try { if (Live(entity)) entity.SetDoNotCheckVisibility(false); }
                catch (Exception ex) { restoreErrors.Add(ex); }
            }
            if (restoreIndex < changed.Count) return false;
            changed.Clear(); entities.Clear(); parts.Clear(); disposed = true;
            if (restoreErrors.Count != 0) throw new AggregateException("部分物件观察状态未能恢复。", restoreErrors);
            return true;
        }
        public void Dispose() { while (!RestoreStep()) { } }
    }
}
