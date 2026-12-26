using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using TaleWorlds.Engine;

namespace ForgeLink.TerrainEditorTrial
{
    // Read-only comparison of scene copies; no game object is altered.
    internal sealed class EntityGuidProbe
    {
        private sealed class Captured
        {
            public readonly Dictionary<string, List<string>> Anchors = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            public int Roots, ValidGuids, DuplicateGuids, Failures;
        }
        private readonly Captured first;
        public EntityGuidProbe(Scene scene) { first = Capture(scene); }
        public void Compare(Scene scene, Action<string> log)
        {
            var second = Capture(scene);
            int uniqueMatches = 0, stable = 0, changed = 0, unavailable = 0, duplicates = 0;
            foreach (var entry in first.Anchors)
            {
                if (entry.Value.Count != 1) { duplicates += entry.Value.Count; continue; }
                if (!second.Anchors.TryGetValue(entry.Key, out var other) || other.Count != 1) continue;
                uniqueMatches++;
                if (entry.Value[0] == null || other[0] == null) unavailable++;
                else if (entry.Value[0] == other[0]) stable++;
                else changed++;
            }
            log("entity GUID probe: roots=" + first.Roots + "/" + second.Roots + "; valid=" + first.ValidGuids + "/" + second.ValidGuids +
                "; duplicate GUIDs=" + first.DuplicateGuids + "/" + second.DuplicateGuids + "; errors=" + first.Failures + "/" + second.Failures +
                "; unique matching prefab/transform anchors=" + uniqueMatches + "; stable GUIDs=" + stable + "; changed GUIDs=" + changed +
                "; unavailable GUIDs=" + unavailable + "; ambiguous anchors=" + duplicates);
        }
        private static Captured Capture(Scene scene)
        {
            var result = new Captured(); var all = new List<GameEntity>(); var seen = new HashSet<string>(StringComparer.Ordinal);
            scene.GetEntities(ref all);
            foreach (var entity in all)
            {
                try
                {
                    if (entity == null || entity.Pointer == UIntPtr.Zero ||
                        (entity.Parent != null && entity.Parent.Pointer != UIntPtr.Zero) ||
                        (entity.EntityFlags & (EntityFlags.DontSaveToScene | EntityFlags.NonModifiableFromEditor | EntityFlags.IsHelper)) != 0) continue;
                    string prefab = entity.GetPrefabName();
                    if (string.IsNullOrWhiteSpace(prefab) || prefab.Length > 128 || prefab.Any(c => c >= 128 || !(char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.'))) continue;
                    var frame = entity.GetGlobalFrame();
                    float[] values = { frame.rotation.s.x, frame.rotation.s.y, frame.rotation.s.z, frame.rotation.f.x, frame.rotation.f.y, frame.rotation.f.z,
                        frame.rotation.u.x, frame.rotation.u.y, frame.rotation.u.z, frame.origin.x, frame.origin.y, frame.origin.z };
                    var key = new StringBuilder(prefab).Append('|');
                    foreach (float value in values) key.Append(BitConverter.ToString(BitConverter.GetBytes(value))).Append(';');
                    string guid = entity.IsGuidValid() ? entity.GetGuid() : null;
                    if (string.IsNullOrWhiteSpace(guid)) guid = null;
                    result.Roots++;
                    if (guid != null) { result.ValidGuids++; if (!seen.Add(guid)) result.DuplicateGuids++; }
                    if (!result.Anchors.TryGetValue(key.ToString(), out var group)) result.Anchors.Add(key.ToString(), group = new List<string>());
                    group.Add(guid);
                }
                catch (Exception) { result.Failures++; }
            }
            return result;
        }
    }
}
