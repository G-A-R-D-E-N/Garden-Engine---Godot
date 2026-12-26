using System;

namespace OpenCommonwealth.Services.Ui.PipBoy;

public sealed class QuestTabNoticeState
{
    public const int MaxNoteTitleLength = 32;

    private double _remaining;
    private int _selectedIndex;

    public string? Text { get; private set; }

    public bool HasNotice => Text is not null;

    public bool IsTicking => _remaining > 0.0;

    public void Show(string? text, double durationSeconds, int selectedIndex)
    {
        Text = text;
        _remaining = text is not null && double.IsFinite(durationSeconds) && durationSeconds > 0.0 ? durationSeconds : 0.0;
        _selectedIndex = selectedIndex;
    }

    public bool Tick(double delta)
    {
        if (_remaining <= 0.0)
        {
            return false;
        }
        _remaining -= delta;
        if (_remaining > 0.0)
        {
            return false;
        }
        _remaining = 0.0;
        Text = null;
        return true;
    }

    public bool ClearIfSelectionChanged(int? selectedIndex)
    {
        if (Text is null || selectedIndex == _selectedIndex)
        {
            return false;
        }
        Text = null;
        _remaining = 0.0;
        return true;
    }

    public void Clear()
    {
        Text = null;
        _remaining = 0.0;
    }

    public static string FormatQuestGroupLine(string group, bool completed, bool tracked)
    {
        string suffix = completed ? ", completed" : tracked ? ", tracked" : string.Empty;
        return group + suffix;
    }

    public static string FormatObjectiveLine(string text, bool completed, bool optional)
    {
        string mark = completed ? "[x] " : "[ ] ";
        return mark + text + (optional ? " (optional)" : string.Empty);
    }

    public static bool TryBuildNote(string rawText, out string title, out string body)
    {
        string trimmed = rawText.Trim();
        if (trimmed.Length == 0)
        {
            title = string.Empty;
            body = string.Empty;
            return false;
        }
        title = trimmed.Length > MaxNoteTitleLength ? trimmed[..MaxNoteTitleLength] : trimmed;
        body = trimmed;
        return true;
    }
}
