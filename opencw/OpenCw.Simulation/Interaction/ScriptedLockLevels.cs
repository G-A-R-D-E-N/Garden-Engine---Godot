using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Interaction;

public sealed class ScriptedLockLevels
{
    private readonly Dictionary<string, int> _levels = new(StringComparer.OrdinalIgnoreCase);

    public static ScriptedLockLevels Current { get; private set; } = new();

    public static ScriptedLockLevels Begin() => Current = new();

    public bool TryGet(string refKey, out int level) => _levels.TryGetValue(refKey, out level);

    public void Set(string refKey, int level, int? recordLevel)
    {
        if (recordLevel == level) _levels.Remove(refKey);
        else _levels[refKey] = level;
    }

    public void Clear(string refKey) => _levels.Remove(refKey);
}

