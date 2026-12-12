using System.Collections.Generic;

namespace OpenCommonwealth.Services.Ui.DevConsole;

public enum ConsoleSeverity
{
    Info,
    Warning,
    Error,
    Echo,
}

public sealed record ConsoleLine(ConsoleSeverity Severity, string Text);

public sealed record ConsoleTarget(string Id, string Name);

public sealed record ConsoleResult(IReadOnlyList<ConsoleLine> Lines, ConsoleTarget? Target = null)
{
    public static ConsoleResult Info(string text, ConsoleTarget? target = null) =>
        new(new[] { new ConsoleLine(ConsoleSeverity.Info, text) }, target);

    public static ConsoleResult Error(string text) =>
        new(new[] { new ConsoleLine(ConsoleSeverity.Error, text) });
}

internal sealed class ConsoleHistory(int maxHistory)
{
    private readonly List<string> _entries = new();
    private string? _draft;
    private int _cursor = -1;

    public IReadOnlyList<string> Entries => _entries;

    public void ResetCursor()
    {
        _cursor = -1;
        _draft = null;
    }

    public void Record(string line)
    {
        _entries.Remove(line);
        _entries.Add(line);
        if (_entries.Count > maxHistory) _entries.RemoveAt(0);
        ResetCursor();
    }

    public bool TryPrevious(string currentValue, out string nextValue)
    {
        if (_entries.Count == 0)
        {
            nextValue = string.Empty;
            return false;
        }
        if (_cursor < 0)
        {
            _draft = currentValue;
            _cursor = _entries.Count - 1;
        }
        else if (_cursor > 0)
        {
            _cursor--;
        }
        nextValue = _entries[_cursor];
        return true;
    }

    public bool TryNext(out string nextValue)
    {
        if (_cursor < 0)
        {
            nextValue = string.Empty;
            return false;
        }
        if (_cursor < _entries.Count - 1)
        {
            _cursor++;
            nextValue = _entries[_cursor];
        }
        else
        {
            _cursor = -1;
            nextValue = _draft ?? string.Empty;
            _draft = null;
        }
        return true;
    }
}
