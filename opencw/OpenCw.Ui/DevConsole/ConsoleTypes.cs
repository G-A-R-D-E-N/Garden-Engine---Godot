using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Physics;

namespace OpenCommonwealth.Services.Ui.DevConsole;

public readonly record struct CocEntryCandidate(
    string Key,
    string? BaseEditorId,
    string? BaseSignature,
    bool HasTeleport,
    double X,
    double Y);

public static class CocEntrySelector
{
    public const double CellSizeFo4 = 4096.0;

    public static bool IsInCellBounds(double x, double y, int gridX, int gridY)
    {
        var minX = gridX * CellSizeFo4;
        var minY = gridY * CellSizeFo4;
        return x >= minX && x < minX + CellSizeFo4 && y >= minY && y < minY + CellSizeFo4;
    }

    public static int Priority(CocEntryCandidate candidate)
    {
        if (string.Equals(candidate.BaseEditorId, SpawnFloorSearchRules.CocMarkerEditorId, StringComparison.OrdinalIgnoreCase))
            return 0;
        if (candidate.HasTeleport && !IsHiddenDoor(candidate.BaseEditorId))
            return 1;
        if (string.Equals(candidate.BaseEditorId, "MapMarker", StringComparison.OrdinalIgnoreCase)
            || string.Equals(candidate.BaseEditorId, "XMarkerHeading", StringComparison.OrdinalIgnoreCase))
            return 2;
        if (IsNonWalkableMarker(candidate.BaseSignature) || IsHiddenDoor(candidate.BaseEditorId))
            return 4;
        return 3;
    }

    private static bool IsHiddenDoor(string? editorId) =>
        editorId is not null
        && (editorId.Contains("Hidden", StringComparison.OrdinalIgnoreCase)
            || editorId.Contains("Invisible", StringComparison.OrdinalIgnoreCase)
            || editorId.Contains("Autoload", StringComparison.OrdinalIgnoreCase));

    public static string? Pick(IEnumerable<CocEntryCandidate> candidates)
    {
        string? best = null;
        var bestPriority = int.MaxValue;
        foreach (var candidate in candidates)
        {
            var priority = Priority(candidate);
            if (priority < bestPriority)
            {
                best = candidate.Key;
                bestPriority = priority;
                if (bestPriority == 0)
                    return best;
            }
        }
        return best;
    }

    private static bool IsNonWalkableMarker(string? signature) =>
        signature is "SOUN" or "LIGH" or "TXST" or "ASPC" or "BNDS";
}

public enum ConsoleSeverity
{
    Info,
    Warning,
    Error,
    Echo,
}

public sealed record ConsoleLine(ConsoleSeverity Severity, string Text);

public sealed record ConsoleTarget(
    string Id,
    string Name,
    string? BaseFormId = null,
    string? EditorId = null,
    string? PluginName = null,
    string? RecordType = null);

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
