using System;
using System.Collections.Generic;
using TaleWorlds.Engine;

namespace ForgeLink.Editor
{
    // The editor's bulk selection API writes to an unmanaged array without a
    // capacity argument. While navmesh points are selected, their selection
    // data is not necessarily a list of GameEntity pointers. Do not call the
    // bulk API: query the selection flag on entities already in this scene.
    internal static class EditorSelection
    {
        private static bool warnedFailure;

        internal static List<GameEntity> Capture(IReadOnlyList<GameEntity> sceneEntities)
        {
            var result = new List<GameEntity>(2);
            if (sceneEntities == null) return result;
            try
            {
                var selectedPointers = new HashSet<UIntPtr>();
                foreach (var entity in sceneEntities)
                {
                    if (ReferenceEquals(entity, null) || entity.Pointer == UIntPtr.Zero) continue;
                    if (!entity.IsSelectedOnEditor() || !selectedPointers.Add(entity.Pointer)) continue;
                    result.Add(entity);
                    // Callers only distinguish exactly one selection from all
                    // other counts, so avoid scanning the rest in this case.
                    if (result.Count == 2) break;
                }
                return result;
            }
            catch (Exception ex)
            {
                result.Clear();
                if (!warnedFailure)
                {
                    warnedFailure = true;
                    Log.FileOnly("读取编辑器选中物件失败，已跳过选中状态：" + (ex.InnerException?.Message ?? ex.Message));
                }
                return result;
            }
        }
    }
}
