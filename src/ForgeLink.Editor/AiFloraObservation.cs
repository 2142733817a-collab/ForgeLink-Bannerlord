using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace ForgeLink.Editor
{
    internal sealed class AiFloraRenderSample
    {
        internal string Kind, RotationRaw;
        internal float X, Y, Z, SizeHint;
        internal JObject ToJson() => new JObject { ["kind"] = Kind, ["position"] = new JArray(X, Y, Z),
            ["sizeHint"] = SizeHint, ["rotationRaw"] = RotationRaw };
    }

    // No stable per-plant identifier is available. Compare multisets of
    // renderer samples without inferring a move, deletion, or its author.
    internal static class AiFloraObservation
    {
        private const int PageSize = 32;
        private const string Note = "仅为一个季节的独立植被渲染采样，不是完整清单；出现或消失不等同于创建、删除或移动，不能确定操作者。rotationRaw 为未解码的原始字段。";

        private readonly struct Key : IEquatable<Key>
        {
            private readonly string kind, rotation;
            private readonly float x, y, z, size;
            internal Key(AiFloraRenderSample item) { kind = item.Kind; rotation = item.RotationRaw; x = item.X; y = item.Y; z = item.Z; size = item.SizeHint; }
            public bool Equals(Key other) => kind == other.kind && rotation == other.rotation && x == other.x && y == other.y && z == other.z && size == other.size;
            public override bool Equals(object other) => other is Key key && Equals(key);
            public override int GetHashCode()
            {
                unchecked { int hash = kind?.GetHashCode() ?? 0; hash = hash * 31 + (rotation?.GetHashCode() ?? 0);
                    hash = hash * 31 + x.GetHashCode(); hash = hash * 31 + y.GetHashCode(); hash = hash * 31 + z.GetHashCode(); return hash * 31 + size.GetHashCode(); }
            }
        }

        private sealed class Counted { internal AiFloraRenderSample Sample; internal int Count; }

        internal static IReadOnlyList<JObject> Baseline(AiFloraRenderSample[] samples, string utc)
        {
            var grouped = Group(samples);
            var details = grouped.Values.Select(value => new JObject { ["sample"] = value.Sample.ToJson(), ["count"] = value.Count }).ToArray();
            return Pages(details, utc, null, samples.Length);
        }

        internal static IReadOnlyList<JObject> Changes(AiFloraRenderSample[] before, AiFloraRenderSample[] after, string beforeUtc, string afterUtc)
        {
            var old = Group(before); var current = Group(after); var details = new List<JObject>();
            foreach (var pair in old)
            {
                int remaining = current.TryGetValue(pair.Key, out var value) ? value.Count : 0;
                if (pair.Value.Count > remaining) details.Add(new JObject { ["change"] = "sample_disappeared", ["count"] = pair.Value.Count - remaining, ["sample"] = pair.Value.Sample.ToJson() });
            }
            foreach (var pair in current)
            {
                int prior = old.TryGetValue(pair.Key, out var value) ? value.Count : 0;
                if (pair.Value.Count > prior) details.Add(new JObject { ["change"] = "sample_appeared", ["count"] = pair.Value.Count - prior, ["sample"] = pair.Value.Sample.ToJson() });
            }
            return details.Count == 0 ? Array.Empty<JObject>() : Pages(details.ToArray(), afterUtc, beforeUtc, after.Length);
        }

        private static Dictionary<Key, Counted> Group(AiFloraRenderSample[] samples)
        {
            if (samples == null) throw new ArgumentNullException(nameof(samples));
            var result = new Dictionary<Key, Counted>();
            foreach (var sample in samples)
            {
                if (sample == null) throw new ArgumentException("植被采样包含空项。");
                var key = new Key(sample);
                if (!result.TryGetValue(key, out var value)) result.Add(key, value = new Counted { Sample = sample });
                value.Count++;
            }
            return result;
        }

        private static IReadOnlyList<JObject> Pages(JObject[] details, string capturedUtc, string beforeUtc, int totalSamples)
        {
            int parts = Math.Max(1, (details.Length + PageSize - 1) / PageSize); var result = new List<JObject>(parts);
            for (int page = 0; page < parts; page++)
                result.Add(new JObject { ["beforeUtc"] = beforeUtc, ["capturedUtc"] = capturedUtc, ["sampleCount"] = totalSamples,
                    ["partIndex"] = page + 1, ["partCount"] = parts, ["details"] = new JArray(details.Skip(page * PageSize).Take(PageSize)), ["note"] = Note });
            return result;
        }
    }
}
