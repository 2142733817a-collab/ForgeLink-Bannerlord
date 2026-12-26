using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace ForgeLink.Editor
{
    // One layer page per observation tick keeps the user-facing editor
    // responsive. These snapshots describe differences, not their author.
    internal sealed class AiLayerFloraRecorder
    {
        private sealed class Snapshot
        {
            public string Layer, Revision, StartedUtc, FinishedUtc;
            public JArray Seasons, Entries;
        }
        private sealed class Pending
        {
            public string Layer, Revision, StartedUtc;
            public int NextOffset, Total = -1;
            public JArray Seasons, Entries = new JArray();
        }

        private readonly Dictionary<string, Snapshot> previous = new Dictionary<string, Snapshot>(StringComparer.Ordinal);
        private readonly HashSet<string> unavailable = new HashSet<string>(StringComparer.Ordinal);
        private string scene;
        private int cursor;
        private bool namesUnavailable;
        private Pending pending;

        internal void Capture(AiObservationJournal journal, string sceneId, JArray layerNames, string capturedUtc,
            Func<string, int, string, JObject> read)
        {
            if (journal == null || string.IsNullOrEmpty(sceneId) || read == null) throw new ArgumentException("图层植被记录状态无效。");
            if (scene != sceneId) { Reset(); scene = sceneId; }
            if (layerNames == null)
            {
                previous.Clear(); unavailable.Clear(); pending = null;
                if (!namesUnavailable) journal.Add("layer_flora_observation_unavailable", new JObject {
                    ["message"] = "当前地表层名称不可读取。", ["note"] = "植被设置可能漏记；恢复后重新建立基线。" });
                namesUnavailable = true; return;
            }
            string[] names = layerNames.Select(value => value.Type == JTokenType.String ? (string)value : null).ToArray();
            if (names.Length > 15 || names.Any(string.IsNullOrWhiteSpace) || names.Distinct(StringComparer.Ordinal).Count() != names.Length)
                throw new InvalidOperationException("观察到的地表层列表无效。");
            namesUnavailable = false;
            var valid = new HashSet<string>(names, StringComparer.Ordinal);
            foreach (string old in previous.Keys.Where(value => !valid.Contains(value)).ToArray()) previous.Remove(old);
            unavailable.RemoveWhere(value => !valid.Contains(value));
            if (pending != null && !valid.Contains(pending.Layer))
            {
                Incomplete(journal, "图层已从当前列表移除"); pending = null;
            }
            if (names.Length == 0) { cursor = 0; return; }
            if (pending == null)
            {
                if (cursor >= names.Length) cursor = 0;
                pending = new Pending { Layer = names[cursor++], StartedUtc = capturedUtc };
            }
            Pending current = pending; JObject page;
            try
            {
                page = read(current.Layer, current.NextOffset, current.Revision);
                Validate(page, current);
            }
            catch (Exception ex)
            {
                previous.Remove(current.Layer); pending = null;
                if (unavailable.Add(current.Layer)) journal.Add("layer_flora_observation_unavailable", new JObject {
                    ["layer"] = current.Layer, ["message"] = ex.Message,
                    ["note"] = "这段时间的该层植被设置可能漏记；恢复后重新建立基线，不跨缺失时段推断变化。" });
                return;
            }
            if (current.Revision == null)
            {
                current.Revision = (string)page["revision"]; current.Total = (int)page["total"];
                current.Seasons = (JArray)page["seasons"].DeepClone();
            }
            foreach (var item in (JArray)page["entries"]) current.Entries.Add(item.DeepClone());
            JToken next = page["nextOffset"];
            if (next.Type != JTokenType.Null) { current.NextOffset = (int)next; return; }
            var observed = new Snapshot { Layer = current.Layer, Revision = current.Revision, StartedUtc = current.StartedUtc,
                FinishedUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture), Seasons = current.Seasons, Entries = current.Entries };
            pending = null; unavailable.Remove(current.Layer);
            if (!previous.TryGetValue(current.Layer, out var before)) WritePages(journal, "baseline_layer_flora", null, "baseline", observed);
            else if (!string.Equals(before.Revision, observed.Revision, StringComparison.Ordinal))
            {
                string change = Guid.NewGuid().ToString("N");
                WritePages(journal, "layer_flora_settings_changed", change, "before", before);
                WritePages(journal, "layer_flora_settings_changed", change, "after", observed);
            }
            previous[current.Layer] = observed;
        }

        internal void Finish(AiObservationJournal journal)
        {
            if (pending != null && pending.NextOffset > 0) Incomplete(journal, "记录结束时分页尚未完成");
            pending = null;
        }

        internal void Reset()
        { previous.Clear(); unavailable.Clear(); scene = null; cursor = 0; namesUnavailable = false; pending = null; }

        private void Incomplete(AiObservationJournal journal, string reason)
        {
            journal.Add("layer_flora_snapshot_incomplete", new JObject { ["layer"] = pending.Layer, ["observedEntries"] = pending.Entries.Count,
                ["total"] = pending.Total >= 0 ? (JToken)new JValue(pending.Total) : JValue.CreateNull(), ["reason"] = reason,
                ["note"] = "不使用未完成的分页快照推断植物配置变化。" });
        }

        private static void Validate(JObject page, Pending state)
        {
            if (page == null || (bool?)page["ok"] != true || (string)page["layer"] != state.Layer ||
                page["offset"]?.Type != JTokenType.Integer || (int)page["offset"] != state.NextOffset ||
                page["total"]?.Type != JTokenType.Integer || (int)page["total"] < 0 || (int)page["total"] > 1024 ||
                page["seasons"] is not JArray seasons || page["entries"] is not JArray entries || entries.Count > 32 ||
                page["nextOffset"] == null || (page["nextOffset"].Type != JTokenType.Null && page["nextOffset"].Type != JTokenType.Integer))
                throw new InvalidOperationException("图层植被分页格式不受支持。");
            string revision = (string)page["revision"];
            if (revision == null || revision.Length != 64 || revision.Any(c => !((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))))
                throw new InvalidOperationException("图层植被分页版本无效。");
            int total = (int)page["total"], end = state.NextOffset + entries.Count;
            if (end > total || (page["nextOffset"].Type == JTokenType.Null ? end != total : entries.Count == 0 || (int)page["nextOffset"] != end || end >= total) ||
                (state.Revision != null && (state.Revision != revision || state.Total != total || !JToken.DeepEquals(state.Seasons, seasons))))
                throw new InvalidOperationException("图层植被分页期间发生变化或数据不完整。");
        }

        private static void WritePages(AiObservationJournal journal, string kind, string change, string phase, Snapshot snapshot)
        {
            const int pageSize = 32;
            int total = snapshot.Entries.Count, partCount = Math.Max(1, (total + pageSize - 1) / pageSize);
            for (int part = 0; part < partCount; part++)
            {
                int offset = part * pageSize;
                journal.Add(kind, new JObject { ["changeId"] = change, ["phase"] = phase, ["layer"] = snapshot.Layer,
                    ["startedUtc"] = snapshot.StartedUtc, ["finishedUtc"] = snapshot.FinishedUtc, ["revision"] = snapshot.Revision,
                    ["partIndex"] = part + 1, ["partCount"] = partCount, ["offset"] = offset, ["total"] = total,
                    ["seasons"] = snapshot.Seasons.DeepClone(), ["entries"] = new JArray(snapshot.Entries.Skip(offset).Take(pageSize).Select(value => value.DeepClone())),
                    ["note"] = "这是该层各季材质直接植物记录的轮询采样，父材质可能存在继承；比较前后不代表观察到了全部操作，也不能单凭时间确定操作者。" });
            }
        }
    }
}
