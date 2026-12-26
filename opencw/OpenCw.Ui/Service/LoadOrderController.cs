using System;
using System.Collections.Generic;
using System.IO;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;

namespace OpenCommonwealth.Services.Ui.LoadOrder;

public enum LoadOrderKind
{
    Master,
    Plugin,
    Light,
}

public sealed record LoadOrderRow(string Key, string Text, string FileName, LoadOrderKind Kind, int? Index, string SkippedReason, bool Suppressed = false);

public static class LoadOrderRows
{
    public static IReadOnlyList<LoadOrderRow> Build(IReadOnlyList<string> paths, IReadOnlyList<string> skipped,
        IReadOnlyDictionary<string, bool>? eslFlags = null, IReadOnlyList<string>? suppressed = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(skipped);
        var suppressedList = suppressed ?? Array.Empty<string>();
        var rows = new List<LoadOrderRow>(paths.Count + suppressedList.Count + skipped.Count);
        var suppressedRows = new List<LoadOrderRow>(suppressedList.Count);
        var skippedRows = new List<LoadOrderRow>(skipped.Count);
        var excludedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < suppressedList.Count; i++)
        {
            var (name, reason) = SplitEntry(suppressedList[i]);
            excludedNames.Add(name);
            suppressedRows.Add(new LoadOrderRow("u" + i, "--  " + name + " (auto-suppressed)", name, KindOf(name, eslFlags), null, reason, Suppressed: true));
        }
        for (var i = 0; i < skipped.Count; i++)
        {
            var (name, reason) = SplitEntry(skipped[i]);
            excludedNames.Add(name);
            skippedRows.Add(new LoadOrderRow("s" + i, "--  " + name + " (skipped)", name, KindOf(name, eslFlags), null, reason, Suppressed: false));
        }
        var index = 0;
        foreach (var path in paths)
        {
            var name = Path.GetFileName(path);
            if (excludedNames.Contains(name)) continue;
            rows.Add(new LoadOrderRow("p" + index, $"{index:X2}  {name}", name, KindOf(name, eslFlags), index, string.Empty));
            index++;
        }
        rows.AddRange(suppressedRows);
        rows.AddRange(skippedRows);
        return rows;
    }

    private static (string Name, string Reason) SplitEntry(string entry)
    {
        var colon = entry.IndexOf(':');
        var name = colon > 0 ? entry[..colon].Trim() : entry.Trim();
        var reason = colon > 0 ? entry[(colon + 1)..].Trim() : string.Empty;
        return (name, reason);
    }

    public static LoadOrderKind KindOf(string fileName) => KindOf(fileName, null);

    private static LoadOrderKind KindOf(string fileName, IReadOnlyDictionary<string, bool>? eslFlags)
    {
        if (eslFlags is not null && eslFlags.TryGetValue(fileName, out var isEsl) && isEsl) return LoadOrderKind.Light;
        return Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".esm" => LoadOrderKind.Master,
            ".esl" => LoadOrderKind.Light,
            _ => LoadOrderKind.Plugin,
        };
    }

    public static string KindText(LoadOrderKind kind) => kind switch
    {
        LoadOrderKind.Master => "Master file",
        LoadOrderKind.Light => "Light plugin",
        _ => "Plugin",
    };
}

public sealed class LoadOrderController : ListDetailController<LoadOrderRow>
{
    public const string EmptyText = "No plugins are loaded.";

    private readonly int _loaded;
    private readonly int _suppressed;
    private readonly int _skipped;

    public LoadOrderController(IReadOnlyList<LoadOrderRow> rows)
        : base(new PlainListModel<LoadOrderRow>(row => row.Key, row => row.Text))
    {
        ArgumentNullException.ThrowIfNull(rows);
        foreach (var row in rows)
        {
            if (row.Index is not null) _loaded++;
            else if (row.Suppressed) _suppressed++;
            else _skipped++;
        }
        Rows.ReplaceRows(rows);
    }

    public override string Title => "Load order";

    public override string Header
    {
        get
        {
            if (_loaded == 0 && _suppressed == 0 && _skipped == 0) return EmptyText;
            var text = _loaded + (_loaded == 1 ? " plugin" : " plugins");
            if (_suppressed > 0) text += ", " + _suppressed + " auto-suppressed";
            if (_skipped > 0) text += ", " + _skipped + " skipped";
            return text;
        }
    }

    public override IReadOnlyList<MenuHint> Hints => new[] { new MenuHint(MenuInputAction.Back, "Back") };

    public override IReadOnlyList<MenuTextLine> DetailLines
    {
        get
        {
            if (Rows.Selected is not { } row) return Array.Empty<MenuTextLine>();
            var lines = new List<MenuTextLine>
            {
                new(row.FileName, LineTone.Heading),
                new(LoadOrderRows.KindText(row.Kind)),
            };
            if (row.Index is { } index) lines.Add(new MenuTextLine("Load order " + index.ToString("X2"), LineTone.Muted));
            else if (row.Suppressed) lines.Add(new MenuTextLine(row.SkippedReason.Length > 0 ? row.SkippedReason : "Auto-suppressed.", LineTone.Muted));
            else lines.Add(new MenuTextLine(row.SkippedReason.Length > 0 ? row.SkippedReason : "Not loaded.", LineTone.Bad));
            return lines;
        }
    }

    public override bool Handle(MenuInputAction action)
    {
        if (IsFinished) return false;
        if (action == MenuInputAction.Back)
        {
            Finish(false);
            return true;
        }
        return Rows.Handle(action);
    }
}
