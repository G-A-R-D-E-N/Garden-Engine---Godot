using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Net.Protocol;

public readonly record struct FormKeyEntry(uint NetFormId, string FormKey);

public sealed class FormKeyTable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, uint> _keyToId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<uint, string> _idToKey = new();
    private readonly List<FormKeyEntry> _orderedEntries = new();
    private uint _nextId = 1u;
    private uint _highestAssignedId;
    private bool _exhausted;
    private uint _lastFlushedMaxId;

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _idToKey.Count;
            }
        }
    }

    public uint HighestAssignedId
    {
        get
        {
            lock (_gate)
            {
                return _highestAssignedId;
            }
        }
    }

    public uint Intern(string? formKey)
    {
        if (string.IsNullOrWhiteSpace(formKey))
        {
            return 0u;
        }
        var trimmed = formKey.Trim();
        lock (_gate)
        {
            if (_keyToId.TryGetValue(trimmed, out var existing))
            {
                return existing;
            }
            if (_exhausted || _nextId == 0u)
            {
                throw new InvalidOperationException("FormKeyTable NetFormId space is exhausted.");
            }
            var assigned = _nextId;
            if (_nextId == uint.MaxValue)
            {
                _exhausted = true;
            }
            else
            {
                _nextId++;
            }
            if (assigned > _highestAssignedId)
            {
                _highestAssignedId = assigned;
            }
            _keyToId[trimmed] = assigned;
            _idToKey[assigned] = trimmed;
            _orderedEntries.Add(new FormKeyEntry(assigned, trimmed));
            return assigned;
        }
    }

    public bool TryGetId(string? formKey, out uint netFormId)
    {
        if (string.IsNullOrWhiteSpace(formKey))
        {
            netFormId = 0u;
            return false;
        }
        lock (_gate)
        {
            return _keyToId.TryGetValue(formKey.Trim(), out netFormId);
        }
    }

    public bool TryGetFormKey(uint netFormId, out string formKey)
    {
        if (netFormId == 0u)
        {
            formKey = string.Empty;
            return false;
        }
        lock (_gate)
        {
            if (_idToKey.TryGetValue(netFormId, out var found))
            {
                formKey = found;
                return true;
            }
            formKey = string.Empty;
            return false;
        }
    }

    public IReadOnlyList<FormKeyEntry> CaptureAll()
    {
        lock (_gate)
        {
            if (_orderedEntries.Count == 0)
            {
                return Array.Empty<FormKeyEntry>();
            }
            return _orderedEntries.ToArray();
        }
    }

    public IReadOnlyList<FormKeyEntry> CaptureDeltaSince(uint lastSentMaxId)
    {
        lock (_gate)
        {
            var delta = new List<FormKeyEntry>();
            for (var i = 0; i < _orderedEntries.Count; i++)
            {
                var entry = _orderedEntries[i];
                if (entry.NetFormId > lastSentMaxId)
                {
                    delta.Add(entry);
                }
            }
            return delta;
        }
    }

    public IReadOnlyList<FormKeyEntry> FlushPendingDeltas()
    {
        lock (_gate)
        {
            var delta = new List<FormKeyEntry>();
            var maxSeen = _lastFlushedMaxId;
            for (var i = 0; i < _orderedEntries.Count; i++)
            {
                var entry = _orderedEntries[i];
                if (entry.NetFormId > _lastFlushedMaxId)
                {
                    delta.Add(entry);
                    if (entry.NetFormId > maxSeen)
                    {
                        maxSeen = entry.NetFormId;
                    }
                }
            }
            _lastFlushedMaxId = maxSeen;
            return delta;
        }
    }

    public bool ApplyDelta(IReadOnlyList<FormKeyEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        lock (_gate)
        {
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (entry.NetFormId == 0u || string.IsNullOrWhiteSpace(entry.FormKey))
                {
                    return false;
                }
                var trimmed = entry.FormKey.Trim();
                if (_idToKey.TryGetValue(entry.NetFormId, out var existingKey))
                {
                    if (!string.Equals(existingKey, trimmed, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                    continue;
                }
                if (_keyToId.TryGetValue(trimmed, out var existingId) && existingId != entry.NetFormId)
                {
                    return false;
                }
                _idToKey[entry.NetFormId] = trimmed;
                _keyToId[trimmed] = entry.NetFormId;
                _orderedEntries.Add(new FormKeyEntry(entry.NetFormId, trimmed));
                if (entry.NetFormId > _highestAssignedId)
                {
                    _highestAssignedId = entry.NetFormId;
                }
                if (entry.NetFormId == uint.MaxValue)
                {
                    _exhausted = true;
                    _nextId = uint.MaxValue;
                }
                else if (entry.NetFormId >= _nextId)
                {
                    _nextId = entry.NetFormId + 1u;
                }
                if (entry.NetFormId > _lastFlushedMaxId)
                {
                    _lastFlushedMaxId = entry.NetFormId;
                }
            }
            return true;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _keyToId.Clear();
            _idToKey.Clear();
            _orderedEntries.Clear();
            _nextId = 1u;
            _highestAssignedId = 0u;
            _exhausted = false;
            _lastFlushedMaxId = 0u;
        }
    }
}
