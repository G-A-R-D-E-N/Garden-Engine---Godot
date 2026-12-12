using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Ui.Hud;

public sealed class QuickLootBuffer
{
    private readonly List<string> _entries = new();

    public string Title { get; private set; } = string.Empty;

    public int Selected { get; set; }

    public int Count => _entries.Count;

    public IReadOnlyList<string> Entries => _entries;

    public void Open(string title, string? rawContents)
    {
        Title = title;
        Selected = 0;
        _entries.Clear();
        if (string.IsNullOrEmpty(rawContents))
        {
            return;
        }
        foreach (string part in rawContents.Split('|'))
        {
            if (!string.IsNullOrWhiteSpace(part))
            {
                _entries.Add(part.Trim());
            }
        }
    }

    public void MoveSelection(int step)
    {
        Selected = Math.Clamp(Selected + step, 0, Math.Max(0, _entries.Count - 1));
    }

    public bool TryTakeSelected(out string entry)
    {
        if (_entries.Count == 0)
        {
            entry = string.Empty;
            return false;
        }
        int index = Math.Clamp(Selected, 0, _entries.Count - 1);
        entry = _entries[index];
        _entries.RemoveAt(index);
        Selected = index;
        return true;
    }

    public string[] TakeAll()
    {
        if (_entries.Count == 0)
        {
            return Array.Empty<string>();
        }
        string[] taken = _entries.ToArray();
        _entries.Clear();
        return taken;
    }

    public string SerializeContents() => string.Join("|", _entries);

    public void Clear()
    {
        _entries.Clear();
    }

    public static string ResolveLabel(string? baseName, string? baseEditorId, string fallbackName) =>
        baseName ?? baseEditorId ?? fallbackName;
}
