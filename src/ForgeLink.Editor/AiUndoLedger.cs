using System;
using System.Collections.Generic;

namespace ForgeLink.Editor
{
    // One ledger per chat. Unsupported applied operations remain as barriers,
    // so undo can never silently skip past an operation it cannot restore.
    internal sealed class AiUndoLedger
    {
        internal sealed class Entry
        {
            internal string Operation, Unavailable;
            internal IAiUndoRecord Record;
            internal AiTerrainHeightUndo Height => Record as AiTerrainHeightUndo;
        }
        private const int MaxSteps = 128, MaxSamples = 500000;
        private readonly List<Entry> entries = new List<Entry>();
        private int samples;
        internal int Count => entries.Count;
        internal Entry Latest => entries.Count == 0 ? null : entries[entries.Count - 1];

        internal void AddHeight(string operation, AiTerrainHeightUndo record)
        {
            AddRecord(operation, record);
        }
        internal void AddRecord(string operation, IAiUndoRecord record)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));
            if (record.Samples < 1) throw new ArgumentException("撤回记录没有有效采样。", nameof(record));
            if (record.Samples > MaxSamples) { AddBarrier(operation, "该步骤的撤回记录超过容量上限。"); return; }
            Add(new Entry { Operation = operation, Record = record });
        }
        internal void AddBarrier(string operation, string reason)
        {
            Add(new Entry { Operation = operation, Unavailable = string.IsNullOrWhiteSpace(reason) ? "该类型的操作尚不能逐步撤回。" : reason });
        }
        private void Add(Entry item)
        {
            entries.Add(item); samples = checked(samples + (item.Record?.Samples ?? 0));
            while (entries.Count > MaxSteps || samples > MaxSamples)
            {
                samples -= entries[0].Record?.Samples ?? 0;
                entries.RemoveAt(0);
            }
        }
        internal void RemoveLatest(Entry expected)
        {
            if (expected == null || !ReferenceEquals(expected, Latest)) throw new InvalidOperationException("撤回记录在执行期间发生变化。");
            samples -= expected.Record?.Samples ?? 0; entries.RemoveAt(entries.Count - 1);
        }
        internal void Clear() { entries.Clear(); samples = 0; }
    }
}
