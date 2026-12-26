using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Worldspace;

public sealed class HlodRetirements<TSlot> where TSlot : class
{
    private sealed class Entry
    {
        public TSlot Slot = null!;
        public double At;
        public double Started;
    }

    private readonly List<Entry> _entries = new();

    public int Count => _entries.Count;

    public void Add(TSlot slot, double at, double started) =>
        _entries.Add(new Entry { Slot = slot, At = at, Started = started });

    public void Finish(bool force, double clock, Func<TSlot, double, bool> retain,
        Func<TSlot, double> delay, double minimumDelay, Action<TSlot> release, int maxPerFrame = int.MaxValue)
    {
        int released = 0;
        for (int i = _entries.Count - 1; i >= 0; i--)
        {
            var entry = _entries[i];
            if (!force && entry.At > clock) continue;
            if (!force && retain(entry.Slot, entry.Started))
            {
                entry.At = clock + Math.Max(minimumDelay, delay(entry.Slot));
                continue;
            }
            _entries.RemoveAt(i);
            release(entry.Slot);
            released++;
            if (!force && released >= maxPerFrame) break;
        }
    }
}
