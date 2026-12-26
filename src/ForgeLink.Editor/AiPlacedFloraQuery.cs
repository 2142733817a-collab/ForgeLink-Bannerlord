using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;

namespace ForgeLink.Editor
{
    // These are read-only renderer samples, not stable plant identities. The
    // revision binds every page to the same scene, Box, and observed samples.
    internal static class AiPlacedFloraQuery
    {
        private const int PageSize = 32, MaxSamples = 8192;
        private sealed class CountedSample { internal AiFloraRenderSample Sample; internal int Count; }

        internal static JObject Page(AiFloraRenderSample[] samples, AiBounds box, string scene, int offset, string expectedRevision)
        {
            if (samples == null) throw new InvalidOperationException("独立植被渲染器尚未就绪，请稍后再试。");
            if (samples.Length > MaxSamples || string.IsNullOrEmpty(scene) || scene.Length > 1024 || offset < 0 || offset > MaxSamples ||
                (offset > 0 && string.IsNullOrEmpty(expectedRevision)) || (expectedRevision != null && expectedRevision.Length != 64))
                throw new ArgumentException("独立植被采样或分页参数无效。");
            if (samples.Any(value => value == null || string.IsNullOrEmpty(value.Kind) || value.Kind.Length > 128 ||
                value.RotationRaw == null || value.RotationRaw.Length > 32))
                throw new InvalidOperationException("独立植被采样包含无效记录。");

            var selected = samples.Where(value => box.ContainsPoint(value.X, value.Y, value.Z))
                .OrderBy(value => value.Kind, StringComparer.Ordinal).ThenBy(value => value.X).ThenBy(value => value.Y)
                .ThenBy(value => value.Z).ThenBy(value => value.SizeHint).ThenBy(value => value.RotationRaw, StringComparer.Ordinal).ToArray();
            var entries = new List<CountedSample>();
            foreach (var sample in selected)
            {
                var last = entries.Count == 0 ? null : entries[entries.Count - 1];
                if (last != null && Same(last.Sample, sample)) last.Count++;
                else entries.Add(new CountedSample { Sample = sample, Count = 1 });
            }
            if (offset > entries.Count) throw new ArgumentException("独立植被分页位置超出当前采样。");

            string revision;
            using (var data = new MemoryStream())
            {
                using (var writer = new BinaryWriter(data, Encoding.UTF8, true))
                {
                    writer.Write(scene); writer.Write(box.MinX); writer.Write(box.MinY); writer.Write(box.MinZ);
                    writer.Write(box.MaxX); writer.Write(box.MaxY); writer.Write(box.MaxZ);
                    for (int i = 0; i < 8; i++) { box.Corner(i, out double x, out double y, out double z); writer.Write(x); writer.Write(y); writer.Write(z); }
                    writer.Write(entries.Count);
                    foreach (var entry in entries)
                    {
                        var item = entry.Sample;
                        writer.Write(item.Kind); writer.Write(item.X); writer.Write(item.Y); writer.Write(item.Z);
                        writer.Write(item.SizeHint); writer.Write(item.RotationRaw); writer.Write(entry.Count);
                    }
                }
                data.Position = 0;
                using (var hash = SHA256.Create()) revision = BitConverter.ToString(hash.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
            }
            if (expectedRevision != null && !string.Equals(expectedRevision, revision, StringComparison.Ordinal))
                throw new InvalidOperationException("独立植被采样或 Box 已变化，请从第一页重新读取。");
            int returned = Math.Min(PageSize, entries.Count - offset);
            return new JObject { ["ok"] = true, ["seasonIndex"] = 0, ["sampleCount"] = selected.Length,
                ["total"] = entries.Count, ["offset"] = offset, ["revision"] = revision,
                ["entries"] = new JArray(entries.Skip(offset).Take(returned).Select(value => {
                    var item = value.Sample.ToJson(); item["count"] = value.Count; return item; })),
                ["nextOffset"] = offset + returned < entries.Count ? (JToken)new JValue(offset + returned) : JValue.CreateNull(),
                ["note"] = "只返回原点位于当前 Box 内的第 0 季独立植被渲染采样，非完整清单；不包含图层散射，也不能据此确认完整模型边界或稳定身份。rotationRaw 未解码，当前不能用此结果直接移动或删除植被。" };
        }

        private static bool Same(AiFloraRenderSample a, AiFloraRenderSample b) =>
            string.Equals(a.Kind, b.Kind, StringComparison.Ordinal) && a.X.Equals(b.X) && a.Y.Equals(b.Y) &&
            a.Z.Equals(b.Z) && a.SizeHint.Equals(b.SizeHint) && string.Equals(a.RotationRaw, b.RotationRaw, StringComparison.Ordinal);
    }
}
