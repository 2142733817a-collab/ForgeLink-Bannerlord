using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ForgeLink.Editor
{
    internal sealed class AiObservedObject
    {
        public string Id, Prefab, Name;
        public double[] Position, Basis;
        public bool Selected;
        public JObject ToJson() => new JObject { ["id"] = Id, ["prefab"] = Prefab, ["name"] = Name,
            ["position"] = new JArray(Position), ["basis"] = new JArray(Basis), ["selected"] = Selected };
    }

    internal sealed class AiObservedTerrainSample
    {
        public double X, Y, Height;
        public bool LayersCaptured;
        public Dictionary<string, double> Layers = new Dictionary<string, double>(StringComparer.Ordinal);
        public string Key => X.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "," + Y.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        public JObject ToJson() => new JObject { ["x"] = X, ["y"] = Y, ["height"] = Height,
            ["layersCaptured"] = LayersCaptured, ["layers"] = LayersCaptured ? JObject.FromObject(Layers) : null };
    }

    internal sealed class AiObservationState
    {
        public string Scene, CapturedUtc;
        public bool CompleteObjects;
        public string TerrainStatus;
        public JObject Brush;
        public JArray TerrainLayers;
        public JArray TerrainLayerSettings;
        public string TerrainLayerSettingsStatus;
        public readonly Dictionary<string, AiObservedObject> Objects = new Dictionary<string, AiObservedObject>(StringComparer.Ordinal);
        public readonly Dictionary<string, AiObservedTerrainSample> Terrain = new Dictionary<string, AiObservedTerrainSample>(StringComparer.Ordinal);
    }

    internal static class AiObservationDiff
    {
        private const int MaxDetails = 40, MaxPageDetailCharacters = 56000;
        public static JObject Compare(AiObservationState before, AiObservationState after)
            => ComparePages(before, after)[0];

        public static IReadOnlyList<JObject> ComparePages(AiObservationState before, AiObservationState after)
        {
            if (before == null || after == null || before.Scene != after.Scene) throw new ArgumentException("观察场景不一致。");
            var pages = new List<JArray>(); int count = 0, pageCharacters = 0;
            foreach (var pair in before.Objects)
            {
                if (!after.Objects.TryGetValue(pair.Key, out var next))
                {
                    if (after.CompleteObjects) Add(new JObject { ["change"] = "disappeared", ["before"] = pair.Value.ToJson() });
                    continue;
                }
                var old = pair.Value;
                if (old.Prefab != next.Prefab)
                    Add(new JObject { ["change"] = "identity_changed", ["before"] = old.ToJson(), ["after"] = next.ToJson() });
                else if (Different(old.Position, next.Position) || Different(old.Basis, next.Basis))
                    Add(new JObject { ["change"] = "transform_changed", ["before"] = old.ToJson(), ["after"] = next.ToJson() });
                else if (old.Name != next.Name)
                    Add(new JObject { ["change"] = "name_changed", ["before"] = old.ToJson(), ["after"] = next.ToJson() });
                else if (old.Selected != next.Selected)
                    Add(new JObject { ["change"] = "selection_changed", ["before"] = old.ToJson(), ["after"] = next.ToJson() });
            }
            if (before.CompleteObjects)
                foreach (var pair in after.Objects)
                    if (!before.Objects.ContainsKey(pair.Key)) Add(new JObject { ["change"] = "appeared", ["after"] = pair.Value.ToJson() });

            int comparedTerrain = 0;
            foreach (var pair in before.Terrain)
            {
                if (!after.Terrain.TryGetValue(pair.Key, out var next)) continue;
                comparedTerrain++;
                var old = pair.Value; bool changed = Math.Abs(old.Height - next.Height) > 0.01;
                if (old.LayersCaptured && next.LayersCaptured)
                    foreach (var layer in old.Layers)
                        if (next.Layers.TryGetValue(layer.Key, out double value) && Math.Abs(layer.Value - value) > 0.01) { changed = true; break; }
                if (changed) Add(new JObject { ["change"] = "terrain_sample_changed", ["before"] = old.ToJson(), ["after"] = next.ToJson() });
            }
            if (before.Brush != null && after.Brush != null && !JToken.DeepEquals(before.Brush, after.Brush))
                Add(new JObject { ["change"] = "brush_state_changed", ["before"] = before.Brush.DeepClone(), ["after"] = after.Brush.DeepClone() });
            if (before.TerrainLayers != null && after.TerrainLayers != null && !JToken.DeepEquals(before.TerrainLayers, after.TerrainLayers))
                Add(new JObject { ["change"] = "terrain_layer_list_changed", ["before"] = before.TerrainLayers.DeepClone(), ["after"] = after.TerrainLayers.DeepClone(),
                    ["note"] = "只观察图层名称和顺序，不能据此确定贴图或植被参数。" });
            if (SameLayerNames(before.TerrainLayerSettings, after.TerrainLayerSettings))
                for (int i = 0; i < before.TerrainLayerSettings.Count; i++)
                    if (!JToken.DeepEquals(before.TerrainLayerSettings[i], after.TerrainLayerSettings[i]))
                        Add(new JObject { ["change"] = "terrain_layer_settings_changed",
                            ["before"] = before.TerrainLayerSettings[i].DeepClone(), ["after"] = after.TerrainLayerSettings[i].DeepClone(),
                            ["note"] = "仅比较可读取的混合参数与植被层标记，不能确定其他图层参数或变化来源。" });
            if (pages.Count == 0) pages.Add(new JArray());
            var result = new List<JObject>(pages.Count);
            for (int index = 0; index < pages.Count; index++)
                result.Add(new JObject { ["beforeUtc"] = before.CapturedUtc, ["afterUtc"] = after.CapturedUtc,
                    ["changeCount"] = count, ["partIndex"] = index + 1, ["partCount"] = pages.Count,
                    ["details"] = pages[index], ["detailsTruncated"] = count > pages[index].Count,
                    ["objectsComplete"] = before.CompleteObjects && after.CompleteObjects,
                    ["terrainSamplesCompared"] = comparedTerrain, ["terrainStatus"] = after.TerrainStatus ?? "未采样",
                    ["note"] = "只比较采样时刻和采样点；多页合起来包含本次可识别的变化，来源不能仅凭差异确定。" });
            return result;

            void Add(JObject change)
            {
                int characters = change.ToString(Formatting.None).Length + 1;
                if (characters > MaxPageDetailCharacters) throw new InvalidOperationException("单项场景采样超过日志上限。");
                count++;
                if (pages.Count == 0 || pages[pages.Count - 1].Count == MaxDetails || pageCharacters + characters > MaxPageDetailCharacters)
                { pages.Add(new JArray()); pageCharacters = 0; }
                pages[pages.Count - 1].Add(change);
                pageCharacters += characters;
            }
        }

        internal static bool SameLayerNames(JArray before, JArray after) => before != null && after != null && before.Count == after.Count &&
            Enumerable.Range(0, before.Count).All(index => before[index] is JObject old && after[index] is JObject next &&
                (string)old["name"] != null && string.Equals((string)old["name"], (string)next["name"], StringComparison.Ordinal));

        private static bool Different(double[] a, double[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return true;
            for (int i = 0; i < a.Length; i++) if (Math.Abs(a[i] - b[i]) > 0.0001) return true;
            return false;
        }
    }
}
