using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Ui.Menus;

namespace OpenCommonwealth.Services.Ui.Service;

internal static class SetupViewProjection
{
    private const int BarWidth = 20;

    private static readonly Dictionary<SetupStepState, string> StateTextBySetupStepState = new()
    {
        [SetupStepState.Invalid] = "needs attention",
        [SetupStepState.Running] = "running",
        [SetupStepState.Cancelled] = "cancelled",
        [SetupStepState.Done] = "done",
    };

    internal static string Summary(bool isRunning, bool isStopping, bool allDone, double fraction, IReadOnlyList<SetupStepRow> rows) =>
        isRunning
            ? (isStopping ? "Stopping after the current item" : "Running") + ", " + Percent(fraction)
            : allDone ? "All steps done" : FormattableString.Invariant($"{rows.Count(r => r.State == SetupStepState.Done)} of {rows.Count} steps done");

    internal static string DetailText(
        SetupStepRow? selected,
        SetupProgress? progress,
        IReadOnlyList<SetupItemResult> results,
        int maxResultLines,
        string status)
    {
        var text = new StringBuilder();
        if (selected is { } row)
        {
            text.AppendLine(row.Info.Title);
            text.AppendLine(row.Info.Description);
            if (row.Info.Editable) text.AppendLine("Value: " + row.Value);
            text.AppendLine("State: " + StateText(row.State));
            if (row.Message.Length > 0) text.AppendLine(row.Message);
            if (row.Info.Runs) AppendRun(text, progress, results, maxResultLines);
        }
        if (status.Length > 0) text.AppendLine().Append(status);
        return text.ToString().TrimEnd();
    }

    internal static string Bar(double fraction)
    {
        var filled = (int)Math.Round(Math.Clamp(fraction, 0, 1) * BarWidth);
        return "[" + new string('#', filled) + new string('-', BarWidth - filled) + "] " + Percent(fraction);
    }

    internal static IReadOnlyList<MenuHint> Hints(bool isRunning, SetupStepRow? selected)
    {
        if (isRunning)
            return [new MenuHint(MenuInputAction.Favourite, "Cancel run"), new MenuHint(MenuInputAction.Back, "Close and cancel")];
        var hints = new List<MenuHint>();
        if (selected is { } row)
        {
            hints.Add(new MenuHint(MenuInputAction.Accept, !row.Info.Runs ? "Confirm" : row.State == SetupStepState.Cancelled ? "Resume" : "Run"));
            if (row.Info.Editable) hints.Add(new MenuHint(MenuInputAction.Compare, "Edit value"));
        }
        hints.Add(new MenuHint(MenuInputAction.Back, "Close"));
        return hints;
    }

    internal static string RowText(List<SetupStepRow> rows, SetupStepRow row) =>
        (rows.IndexOf(row) + 1).ToString(CultureInfo.InvariantCulture) + ". " + row.Info.Title + " - " + StateText(row.State);

    private static string Percent(double fraction) =>
        FormattableString.Invariant($"{(int)Math.Round(Math.Clamp(fraction, 0, 1) * 100)}%");

    private static void AppendRun(StringBuilder text, SetupProgress? progress, IReadOnlyList<SetupItemResult> results, int maxResultLines)
    {
        if (progress is not null)
        {
            text.AppendLine(FormattableString.Invariant($"Phase {progress.PhaseIndex + 1} of {progress.PhaseCount}: {progress.Phase}, {progress.Done} of {progress.Total}"));
            if (progress.Item.Length > 0) text.AppendLine("Item: " + progress.Item);
            text.AppendLine(Bar(progress.Fraction));
        }
        if (results.Count == 0) return;
        text.AppendLine(FormattableString.Invariant($"Results ({results.Count}):"));
        var skip = Math.Max(0, results.Count - maxResultLines);
        if (skip > 0) text.AppendLine(FormattableString.Invariant($"  ... {skip} earlier result(s) not shown"));
        foreach (var item in results.Skip(skip))
            text.AppendLine("  " + item.Item + ": " + item.State + (item.Message.Length > 0 ? " - " + item.Message : string.Empty));
    }

    private static string StateText(SetupStepState state) =>
        StateTextBySetupStepState.GetValueOrDefault(state, "not done");
}
