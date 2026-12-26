using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ForgeLink.Editor
{
    // Bounded observations of one mouse interaction; these are samples, not a
    // complete or authoritative replay of an editor command.
    internal sealed class AiTerrainStrokeObservation
    {
        private const int MaxPoints = 24;
        private sealed class Point
        {
            internal string Phase, Utc;
            internal AiObservedTerrainSample First;
        }
        private readonly List<Point> points = new List<Point>();
        private readonly HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
        private readonly string started = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        private readonly JObject brush;
        private int omitted, failed;
        internal string Id { get; } = Guid.NewGuid().ToString("N");

        internal AiTerrainStrokeObservation(JObject brush)
        { this.brush = brush == null ? null : (JObject)brush.DeepClone(); }

        internal void Capture(double x, double y, string phase, Func<double, double, AiObservedTerrainSample> read)
        {
            if (read == null || double.IsNaN(x) || double.IsInfinity(x) || double.IsNaN(y) || double.IsInfinity(y)) return;
            // Half-unit quantization bounds duplicate samples during a held or
            // slowly moving stroke. The release sample uses the same point.
            x = Math.Round(x * 2) / 2; y = Math.Round(y * 2) / 2;
            string key = x.ToString("R", CultureInfo.InvariantCulture) + "," + y.ToString("R", CultureInfo.InvariantCulture);
            if (seen.Contains(key)) return;
            if (points.Count >= MaxPoints) { omitted++; return; }
            try
            {
                var sample = read(x, y);
                if (sample == null || sample.X != x || sample.Y != y) { failed++; return; }
                Store(key, sample, phase, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            }
            catch (Exception) { failed++; }
        }

        internal void CaptureExisting(AiObservedTerrainSample sample, string phase, string observedUtc)
        {
            if (sample == null || string.IsNullOrWhiteSpace(observedUtc) || double.IsNaN(sample.X) || double.IsInfinity(sample.X) ||
                double.IsNaN(sample.Y) || double.IsInfinity(sample.Y)) return;
            string key = sample.X.ToString("R", CultureInfo.InvariantCulture) + "," + sample.Y.ToString("R", CultureInfo.InvariantCulture);
            if (seen.Contains(key)) return;
            if (points.Count >= MaxPoints) { omitted++; return; }
            Store(key, sample, phase, observedUtc);
        }

        private void Store(string key, AiObservedTerrainSample sample, string phase, string observedUtc)
        { seen.Add(key); points.Add(new Point { First = sample, Phase = phase, Utc = observedUtc }); }

        internal IReadOnlyList<JObject> Finish(Func<double, double, AiObservedTerrainSample> read, string completion)
        {
            const int TargetPageCharacters = 32000;
            var pages = new List<JArray> { new JArray() }; int pageCharacters = 0, unavailableAtEnd = 0;
            foreach (var point in points)
            {
                AiObservedTerrainSample end = null;
                try { end = read?.Invoke(point.First.X, point.First.Y); }
                catch (Exception) { }
                if (end == null || end.X != point.First.X || end.Y != point.First.Y) { end = null; unavailableAtEnd++; }
                var pair = new JObject { ["firstPhase"] = point.Phase, ["firstUtc"] = point.Utc,
                    ["firstObserved"] = point.First.ToJson(), ["endObserved"] = end?.ToJson() };
                int length = pair.ToString(Formatting.None).Length;
                if (pages[pages.Count - 1].Count > 0 && pageCharacters + length > TargetPageCharacters)
                { pages.Add(new JArray()); pageCharacters = 0; }
                pages[pages.Count - 1].Add(pair); pageCharacters += length;
            }
            string ended = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            var result = new List<JObject>(pages.Count);
            for (int index = 0; index < pages.Count; index++)
                result.Add(new JObject { ["interactionId"] = Id, ["startedUtc"] = started, ["endedUtc"] = ended, ["completion"] = completion,
                    ["brushAtPress"] = brush?.DeepClone(), ["sampleCount"] = points.Count, ["partIndex"] = index + 1, ["partCount"] = pages.Count,
                    ["sampleLimit"] = MaxPoints, ["omittedAfterLimit"] = omitted, ["firstSamplesUnavailable"] = failed,
                    ["endSamplesUnavailable"] = unavailableAtEnd, ["samples"] = pages[index],
                    ["note"] = "仅比较按下前、按下时或拖动时首次采到的位置与结束时同一位置；按下前采样可能已过期，其他首次采样可能已发生编辑，途中和并发变化可能漏记或无法归因，不能作为完整回放。" });
            return result;
        }
    }
}
