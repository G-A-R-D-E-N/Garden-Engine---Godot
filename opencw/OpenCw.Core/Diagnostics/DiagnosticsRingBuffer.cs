using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Core.Diagnostics;

public sealed class DiagnosticsRingBuffer
{
    public const int DefaultCapacity = 1024;

    private readonly object _gate = new();
    private readonly DiagnosticEvent[] _items;
    private int _head;
    private int _count;
    private long _totalRecorded;
    private long _droppedCount;

    public DiagnosticsRingBuffer(int capacity = DefaultCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _items = new DiagnosticEvent[capacity];
    }

    public int Capacity => _items.Length;

    public int Count
    {
        get
        {
            lock (_gate)
                return _count;
        }
    }

    public long TotalRecorded
    {
        get
        {
            lock (_gate)
                return _totalRecorded;
        }
    }

    public long DroppedCount
    {
        get
        {
            lock (_gate)
                return _droppedCount;
        }
    }

    public void Add(DiagnosticEvent entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (_gate)
        {
            _totalRecorded++;
            if (_count == _items.Length)
            {
                _items[_head] = entry;
                _head = (_head + 1) % _items.Length;
                _droppedCount++;
                return;
            }

            int index = (_head + _count) % _items.Length;
            _items[index] = entry;
            _count++;
        }
    }

    public IReadOnlyList<DiagnosticEvent> Snapshot(DiagnosticCategory filter = DiagnosticCategory.All, int maxCount = 0)
    {
        lock (_gate)
        {
            if (_count == 0 || filter == DiagnosticCategory.None)
                return Array.Empty<DiagnosticEvent>();

            var matched = new List<DiagnosticEvent>(_count);
            for (int i = 0; i < _count; i++)
            {
                var item = _items[(_head + i) % _items.Length];
                if ((item.Category & filter) != 0)
                    matched.Add(item);
            }

            if (maxCount > 0 && matched.Count > maxCount)
                return matched.GetRange(matched.Count - maxCount, maxCount);

            return matched;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            Array.Clear(_items, 0, _items.Length);
            _head = 0;
            _count = 0;
            _totalRecorded = 0;
            _droppedCount = 0;
        }
    }
}
