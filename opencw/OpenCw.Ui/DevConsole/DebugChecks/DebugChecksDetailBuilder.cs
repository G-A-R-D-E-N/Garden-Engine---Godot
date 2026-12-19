using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Ui.Character;

namespace OpenCommonwealth.Services.Ui.DevConsole.DebugChecks;

public sealed record CheckRow(string Id, string Text, string? Box);

internal readonly record struct DebugChecksDetailInput(
    string? RunLabel,
    string Phase,
    string Status,
    string? Tier,
    RdfBox? SelectedBox,
    CheckRow? SelectedRow,
    string? LiveBox,
    IReadOnlyList<RdfEvent> Live,
    IReadOnlyDictionary<string, List<string>> TestNames,
    int Focus,
    string? ResultsRoot,
    int MaxTestLines,
    int MaxFailingLines,
    int MaxLiveLines);

internal static class DebugChecksDetailBuilder
{
    public static IReadOnlyList<MenuTextLine> Build(DebugChecksDetailInput input)
    {
        var lines = new List<MenuTextLine>();
        if (input.RunLabel is not null)
            lines.Add(new MenuTextLine("Running " + input.RunLabel + (input.Phase.Length > 0 ? " - " + input.Phase : "..."), LineTone.Heading));
        lines.Add(new MenuTextLine(input.Status, LineTone.Muted));
        if (input.SelectedBox is { } box)
        {
            lines.Add(new MenuTextLine(box.Title + " (" + box.Id + ")", LineTone.Heading));
            lines.Add(new MenuTextLine("Kind: " + box.Kind + (box.Tags.Count > 0 ? "   Tags: " + string.Join(", ", box.Tags) : string.Empty)));
            lines.Add(new MenuTextLine("Tiers: " + string.Join("  ", box.Tiers.Select(t => t == input.Tier ? "[" + t + "]" : t))));
            lines.Add(new MenuTextLine("Last: " + box.Last.Text + (box.Last.Sha is { Length: > 0 } sha ? "  " + sha : string.Empty) + (box.Last.At is { Length: > 0 } at ? "  " + at : string.Empty), ToneOf(box.Last.Status)));
            foreach (var failing in box.Last.Failing.Take(input.MaxFailingLines))
                lines.Add(new MenuTextLine("FAIL " + failing, LineTone.Bad));
            if (box.Last.Failing.Count > input.MaxFailingLines)
                lines.Add(new MenuTextLine("... " + (box.Last.Failing.Count - input.MaxFailingLines) + " more", LineTone.Muted));
            AddTests(lines, box, input);
        }
        else if (input.SelectedRow is { } action)
        {
            lines.Add(new MenuTextLine(action.Text, LineTone.Heading));
        }
        if (input.LiveBox is null && input.Live.Count > 0)
        {
            lines.Add(new MenuTextLine("Live run", LineTone.Heading));
            foreach (var evt in input.Live.TakeLast(input.MaxLiveLines))
                lines.Add(new MenuTextLine(evt.Describe(), evt.IsFailure ? LineTone.Bad : LineTone.Normal));
        }
        lines.Add(new MenuTextLine("Results folder: " + (input.ResultsRoot is { Length: > 0 } root ? root : "unknown"), LineTone.Muted));
        return lines;
    }

    private static void AddTests(List<MenuTextLine> lines, RdfBox box, DebugChecksDetailInput input)
    {
        if (!input.TestNames.TryGetValue(box.Id, out var names) || names.Count == 0)
        {
            lines.Add(new MenuTextLine("Press Tab to list the tests of this box.", LineTone.Muted));
            return;
        }
        lines.Add(new MenuTextLine("Tests (Tab focuses one, Accept re-runs it)", LineTone.Heading));
        var start = Math.Clamp(input.Focus - input.MaxTestLines / 2, 0, Math.Max(0, names.Count - input.MaxTestLines));
        for (var i = start; i < Math.Min(names.Count, start + input.MaxTestLines); i++)
        {
            var result = input.LiveBox == box.Id ? input.Live.FirstOrDefault(e => e.Name == names[i]) : null;
            var text = (i == input.Focus ? "> " : "  ") + names[i] + (result is null ? string.Empty : "  " + result.Status + " " + result.Seconds.ToString("0.##", CultureInfo.InvariantCulture) + "s");
            lines.Add(new MenuTextLine(text, result is null ? LineTone.Normal : result.IsFailure ? LineTone.Bad : result.IsSkip ? LineTone.Muted : LineTone.Good));
        }
    }

    private static LineTone ToneOf(string status) => status switch
    {
        "PASS" => LineTone.Good,
        "FAIL" => LineTone.Bad,
        _ => LineTone.Muted,
    };
}
