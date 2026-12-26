using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace OpenCommonwealth.Core.Mods;

/// <summary>
/// Native display-name override store (replaces Rename Anything F4SE):
/// lets players rename items, settlers, containers, and workshop objects at runtime.
/// </summary>
public sealed class CustomNameRegistry
{
    public const int MaxNameLength = 96;

    public static CustomNameRegistry Current { get; } = new();

    private readonly ConcurrentDictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _names.Count;

    public bool SetName(string targetKey, string newName)
    {
        if (string.IsNullOrWhiteSpace(targetKey) || string.IsNullOrWhiteSpace(newName))
            return false;

        var trimmed = newName.Trim();
        if (trimmed.Length > MaxNameLength)
            trimmed = trimmed[..MaxNameLength];

        _names[targetKey.Trim()] = trimmed;
        return true;
    }

    public string? GetName(string? targetKey) =>
        !string.IsNullOrWhiteSpace(targetKey) && _names.TryGetValue(targetKey.Trim(), out var name) ? name : null;

    public string ResolveName(string? targetKey, string fallbackName) =>
        GetName(targetKey) ?? fallbackName;

    public bool ClearName(string? targetKey) =>
        !string.IsNullOrWhiteSpace(targetKey) && _names.TryRemove(targetKey.Trim(), out _);

    public void ClearAll() => _names.Clear();

    public IReadOnlyDictionary<string, string> ExportSnapshot() =>
        new Dictionary<string, string>(_names, StringComparer.OrdinalIgnoreCase);

    public void ImportSnapshot(IReadOnlyDictionary<string, string>? entries)
    {
        _names.Clear();
        if (entries is null)
            return;
        foreach (var (key, value) in entries)
            SetName(key, value);
    }
}
