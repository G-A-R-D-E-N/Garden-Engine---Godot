namespace OpenCommonwealth.Services.Ui.Character
{
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Ui.Menus;

public enum PipState { Filled, Outlined, Empty }

public enum PerkChartMode { Browse, Spend }

public sealed record ChartColumn(int Index, string Title, int? Value, IReadOnlyList<PerkChartEntry> Rows);

internal static class PerkChartProjection
{
    public const int AttributeColumns = 7;
    public const int OtherColumn = 7;
    public const string NoPerksMessage = "No perks are available yet.";
    public const string NothingAvailableMessage = "Nothing is available to take";

    private static readonly IReadOnlyDictionary<UnmetKind, string> RequirementFormats = new Dictionary<UnmetKind, string>
    {
        [UnmetKind.Level] = "Requires level {1} (you are {2})",
        [UnmetKind.Attribute] = "Requires {0} {1} (you have {2})",
        [UnmetKind.Perk] = "Requires {0} rank {1}",
    };

    public static string F(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    public static string Badge(PerkChartEntry e) =>
        e.CurrentRank >= e.MaxRank ? "OWNED" : e.CurrentRank > 0 ? "IN PROGRESS" : e.Available ? "AVAILABLE" : "LOCKED";

    public static string? RankText(PerkChartEntry e) => e.MaxRank > 1 ? F($"{e.CurrentRank} / {e.MaxRank}") : null;

    public static int CostOf(PerkChartEntry e) => Math.Max(1, e.Ranks[Math.Min(e.CurrentRank, e.MaxRank - 1)].Cost);

    public static int ColumnKey(PerkChartEntry e) => e.Column is >= 0 and < AttributeColumns ? e.Column.Value : OtherColumn;

    public static int DefaultViewedRank(PerkChartEntry? e) =>
        e is null ? 1 : (e.CurrentRank < e.MaxRank ? e.CurrentRank + 1 : e.MaxRank);

    public static bool StillConfirmable(PerkChartEntry? selected, int viewed, int perkPoints) =>
        selected is { } e && e.Available && e.CurrentRank < e.MaxRank && viewed == e.CurrentRank + 1 && perkPoints >= CostOf(e);

    public static string Describe(UnmetRequirement u) => RequirementFormats.TryGetValue(u.Kind, out var format)
        ? string.Format(CultureInfo.InvariantCulture, format, u.Name, u.Needed, u.Have)
        : "Requires " + u.Name;

    public static string? EmptyMessage(IReadOnlyList<PerkChartEntry> valid, bool availableOnly)
    {
        if (valid.Count == 0) return NoPerksMessage;
        return availableOnly && !valid.Any(e => e.Kind == PerkChartKind.Perk && e.Available) ? NothingAvailableMessage : null;
    }

    public static string ConfirmPrompt(PerkChartEntry? selected, int viewed, int perkPoints) =>
        selected is { } e ? F($"Take {e.Name} rank {viewed}? Points after: {perkPoints - CostOf(e)}") : string.Empty;

    public static string? ViewingLine(PerkChartEntry? selected, int viewed)
    {
        if (selected is not { } e || e.MaxRank < 1 || viewed == e.CurrentRank + 1) return null;
        var note = viewed > e.CurrentRank + 1 ? " (not your next rank)" : viewed <= e.CurrentRank ? " (already taken)" : string.Empty;
        return F($"Viewing rank {viewed} of {e.MaxRank}") + note;
    }

    public static IReadOnlyList<string> RequirementLines(PerkChartEntry? selected, int viewed, bool confirming, int perkPoints)
    {
        if (confirming) return new[] { ConfirmPrompt(selected, viewed, perkPoints) };
        if (selected is not { } e || viewed <= e.CurrentRank || viewed > e.MaxRank) return Array.Empty<string>();
        return e.Ranks[viewed - 1].UnmetOrEmpty.Select(Describe).ToArray();
    }

    public static IReadOnlyList<PipState> BuildPips(PerkChartEntry? selected, PerkChartMode mode, int perkPoints)
    {
        if (selected is not { } e || e.MaxRank <= 1) return Array.Empty<PipState>();
        var outline = mode == PerkChartMode.Spend && e.Available && perkPoints >= CostOf(e);
        return Enumerable.Range(1, e.MaxRank)
            .Select(r => r <= e.CurrentRank ? PipState.Filled : r == e.CurrentRank + 1 && outline ? PipState.Outlined : PipState.Empty)
            .ToArray();
    }

    public static IReadOnlyList<MenuHint> BuildHints(PerkChartEntry? selected, PerkChartMode mode, bool confirming, bool availableOnly)
    {
        var hints = new List<MenuHint>();
        if (confirming)
        {
            hints.Add(new MenuHint(MenuInputAction.Accept, "Confirm"));
            hints.Add(new MenuHint(MenuInputAction.Back, "Cancel"));
            return hints;
        }
        if (mode == PerkChartMode.Spend && selected is { } e && e.CurrentRank < e.MaxRank) hints.Add(new MenuHint(MenuInputAction.Accept, "Choose"));
        hints.Add(new MenuHint(MenuInputAction.Back, "Close"));
        hints.Add(new MenuHint(MenuInputAction.TabPrev, "Previous rank"));
        hints.Add(new MenuHint(MenuInputAction.TabNext, "Next rank"));
        hints.Add(new MenuHint(MenuInputAction.Compare, availableOnly ? "Show all" : "Show only available"));
        return hints;
    }

    public static List<PerkChartEntry> ValidateEntries(
        IReadOnlyList<PerkChartEntry> entries, HashSet<string> reported, Action<string>? onRejected)
    {
        var seen = new HashSet<string>();
        var valid = new List<PerkChartEntry>();
        foreach (var e in entries)
        {
            var ok = !string.IsNullOrEmpty(e.Id) && !string.IsNullOrWhiteSpace(e.Name) && e.MaxRank >= 1 && e.CurrentRank >= 0
                && e.CurrentRank <= e.MaxRank && e.Ranks.Count == e.MaxRank && seen.Add(e.Id);
            if (ok) valid.Add(e);
            else if (reported.Add(e.Id ?? string.Empty)) onRejected?.Invoke(e.Id ?? string.Empty);
        }
        return valid;
    }

    public static List<ChartColumn> BuildColumns(
        List<PerkChartEntry> valid, IReadOnlyList<int> attributes, bool availableOnly)
    {
        var visible = valid.Where(e => !availableOnly || e.Kind == PerkChartKind.Attribute || e.Available);
        return visible.GroupBy(ColumnKey).OrderBy(g => g.Key).Select(g =>
        {
            var head = valid.Find(e => e.Kind == PerkChartKind.Attribute && ColumnKey(e) == g.Key);
            var title = g.Key == OtherColumn ? "Other" : head?.Name ?? F($"Column {g.Key + 1}");
            int? value = g.Key < attributes.Count && g.Key < OtherColumn ? attributes[g.Key] : null;
            var rows = g.OrderBy(e => e.Kind == PerkChartKind.Attribute ? 0 : 1)
                .ThenBy(e => e.Kind == PerkChartKind.Attribute ? 0 : e.Ranks[0].RequiredAttribute?.Amount ?? 0)
                .ThenBy(e => e.Kind == PerkChartKind.Attribute ? 0 : e.Ranks[0].RequiredLevel)
                .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            return new ChartColumn(g.Key, title, value, rows);
        }).ToList();
    }

    public static (int Col, int Row)? FindPosition(List<ChartColumn> columns, string id)
    {
        for (var c = 0; c < columns.Count; c++)
        {
            for (var r = 0; r < columns[c].Rows.Count; r++)
            {
                if (columns[c].Rows[r].Id == id) return (c, r);
            }
        }
        return null;
    }

    public static string? MoveTarget(List<ChartColumn> columns, string? selectedId, int dx, int dy)
    {
        if (selectedId is null || FindPosition(columns, selectedId) is not { } pos) return null;
        var col = Math.Clamp(pos.Col + dx, 0, columns.Count - 1);
        var row = dx != 0 ? Math.Min(pos.Row, columns[col].Rows.Count - 1) : Math.Clamp(pos.Row + dy, 0, columns[col].Rows.Count - 1);
        return col == pos.Col && row == pos.Row ? null : columns[col].Rows[row].Id;
    }

    public static string? ResolveSelection(List<ChartColumn> columns, PerkChartEntry? before, int column, int row)
    {
        if (before is not null && FindPosition(columns, before.Id) is not null) return before.Id;
        if (before is not null && columns.Find(c => c.Index == column) is { Rows.Count: > 0 } same)
            return same.Rows[Math.Min(row, same.Rows.Count - 1)].Id;
        return columns.Count > 0 ? columns[0].Rows[0].Id : null;
    }

    public static (string? Error, string? Sound) AcceptBlocker(PerkChartEntry e, int perkPoints)
    {
        if (perkPoints < CostOf(e)) return ("No perk points to spend", null);
        if (!e.Available) return ("Requirements not met", "cancel");
        return (null, null);
    }

    public static string? PerkSoundOf(PerkChartEntry? entry) =>
        entry is { Kind: PerkChartKind.Perk, SoundId.Length: > 0 } ? entry.SoundId : null;
}
}
