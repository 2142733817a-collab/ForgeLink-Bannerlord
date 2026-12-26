using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace ForgeLink.Editor
{
    // Provider-neutral configuration; actual writes must additionally resolve
    // resources and confirm the affected layer is inside the authorized Box.
    internal sealed class AiLayerFloraSpec
    {
        public string Name { get; private set; }
        public float Density { get; private set; }
        public int Seed { get; private set; }
        public float MinSize { get; private set; }
        public float MaxSize { get; private set; }

        public static AiLayerFloraSpec[] Parse(JToken value)
        {
            var entries = value as JArray;
            if (entries == null || entries.Count < 1 || entries.Count > 8)
                throw new ArgumentException("请提供 1 到 8 种图层植被及其密度。");
            var result = new List<AiLayerFloraSpec>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in entries)
            {
                if (!(item is JObject entry) || entry.Properties().Any(property =>
                    property.Name != "name" && property.Name != "density" && property.Name != "seed" && property.Name != "sizeMin" && property.Name != "sizeMax"))
                    throw new ArgumentException("图层植被配置格式无效。");
                string name = (string)entry["name"];
                if (string.IsNullOrEmpty(name) || name.Length > 128 || name.Any(c => !((c >= 'a' && c <= 'z') ||
                    (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-' || c == '.')) || !names.Add(name))
                    throw new ArgumentException("图层植被名称无效或重复，请重新搜索素材。");
                float density = Number(entry["density"], float.NaN);
                float minimum = Number(entry["sizeMin"], 1), maximum = Number(entry["sizeMax"], 1);
                int seed = result.Count;
                if (entry["seed"] != null && (entry["seed"].Type != JTokenType.Integer || !int.TryParse(entry["seed"].ToString(), out seed)))
                    throw new ArgumentException("植被随机种子无效。");
                if (!Finite(density) || density < 0 || density > 120 || !Finite(minimum) || !Finite(maximum) ||
                    minimum < .1f || maximum > 5 || minimum > maximum || seed < 0 || seed > 1024)
                    throw new ArgumentException("植被密度、大小或种子超出可用范围。");
                result.Add(new AiLayerFloraSpec { Name = name, Density = density, Seed = seed, MinSize = minimum, MaxSize = maximum });
            }
            return result.ToArray();
        }

        private static float Number(JToken value, float fallback)
        {
            if (value == null || value.Type == JTokenType.Null) return fallback;
            if (value.Type != JTokenType.Integer && value.Type != JTokenType.Float) throw new ArgumentException("植被参数必须是数字。");
            return (float)(double)value;
        }
        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
