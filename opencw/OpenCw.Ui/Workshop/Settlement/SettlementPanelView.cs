namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;

public enum SettlementTab
{
    Overview,
    Settlers,
    Routes,
}

public enum PanelLevel
{
    Settlements,
    Pane,
    Actions,
}

public sealed record PanelRow(string Key, string Text, bool Disabled = false, string Reason = "");

internal enum SettlementConfirmKind
{
    None,
    Unassign,
    RemoveRoute,
}

internal sealed record SettlementPanelSnapshot(
    ISettlementProvider Provider,
    PanelLevel Level,
    PanelLevel Floor,
    SettlementTab Tab,
    string SettlementId,
    string SubjectId,
    bool SubjectIsRoute,
    SettlementConfirmKind Confirming,
    int RowCount,
    PanelRow? Selected);

internal static class SettlementPanelView
{
    internal const string NoSettlementsText = "No settlements.";
    internal const string NoSettlersText = "No settlers here.";
    internal const string NoRoutesText = "No routes.";
    internal const string DoneText = "Done.";
    internal const string NoValue = "--";

    internal const string MoveKey = "move";
    internal const string CaravanKey = "caravan";
    internal const string JobKey = "job";
    internal const string UnassignKey = "unassign";
    internal const string RemoveKey = "remove";

    private static readonly Dictionary<SettlerJob, string> JobWords = new()
    {
        [SettlerJob.Food] = "Farming",
        [SettlerJob.Defense] = "Guarding",
        [SettlerJob.Provisioner] = "Provisioner",
        [SettlerJob.Scavenger] = "Scavenging",
        [SettlerJob.Vendor] = "Vending",
        [SettlerJob.Other] = "Working",
    };

    private static readonly Dictionary<PanelLevel, Func<SettlementPanelSnapshot, IReadOnlyList<MenuHint>>> HintBuilders = new()
    {
        [PanelLevel.Settlements] = _ => new[] { new MenuHint(MenuInputAction.Accept, "Open"), new MenuHint(MenuInputAction.Back, "Close") },
        [PanelLevel.Pane] = PaneHints,
    };

    private static readonly Dictionary<PanelLevel, Func<SettlementPanelSnapshot, IEnumerable<PanelRow>>> RowBuilders = new()
    {
        [PanelLevel.Settlements] = SettlementRows,
        [PanelLevel.Pane] = PaneRows,
    };

    private static readonly Dictionary<SettlementTab, Func<SettlementPanelSnapshot, IEnumerable<PanelRow>>> PaneRowBuilders = new()
    {
        [SettlementTab.Overview] = OverviewRows,
        [SettlementTab.Settlers] = SettlerRows,
    };

    private static readonly Dictionary<PanelLevel, Func<SettlementPanelSnapshot, IReadOnlyList<MenuTextLine>>> DetailBuilders = new()
    {
        [PanelLevel.Settlements] = state => SettlementLines(state.Provider, state.Selected?.Key ?? string.Empty),
        [PanelLevel.Pane] = PaneLines,
    };

    internal static string JobWord(SettlerJob job) => JobWords.GetValueOrDefault(job, "Unassigned");

    internal static string MetricText(SettlementMetric metric) =>
        metric.Label + ": " + (metric.Value is { } value ? value.ToString("0.##", CultureInfo.InvariantCulture) : NoValue);

    internal static SettlerInfo? FindSettler(ISettlementProvider provider, string id) =>
        provider.Settlers.FirstOrDefault(settler => settler.Id == id);

    internal static RouteInfo? FindRoute(ISettlementProvider provider, string id) =>
        provider.Routes.FirstOrDefault(route => route.Id == id);

    internal static bool SameId(string? left, string? right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    internal static string SettlementName(ISettlementProvider provider, string id) =>
        provider.Settlements.FirstOrDefault(settlement => SameId(settlement.Id, id))?.Name
        ?? provider.Destinations.FirstOrDefault(settlement => SameId(settlement.Id, id))?.Name ?? id;

    internal static string SubjectName(ISettlementProvider provider, string subjectId, bool subjectIsRoute)
    {
        if (!subjectIsRoute) return FindSettler(provider, subjectId)?.Name ?? subjectId;
        var route = FindRoute(provider, subjectId);
        return route is null ? subjectId : SettlementName(provider, route.EndA) + " to " + SettlementName(provider, route.EndB);
    }

    internal static string BuildHeader(SettlementPanelSnapshot state)
    {
        if (state.Level == PanelLevel.Settlements) return string.Empty;
        var name = SettlementName(state.Provider, state.SettlementId);
        return state.Level == PanelLevel.Pane
            ? name + " - " + state.Tab
            : name + " - " + SubjectName(state.Provider, state.SubjectId, state.SubjectIsRoute);
    }

    internal static IReadOnlyList<MenuHint> BuildHints(SettlementPanelSnapshot state)
    {
        if (state.Confirming != SettlementConfirmKind.None)
            return new[] { new MenuHint(MenuInputAction.Accept, "Confirm"), new MenuHint(MenuInputAction.Back, "Cancel") };
        return HintBuilders.TryGetValue(state.Level, out var build) ? build(state) : ActionHints();
    }

    internal static IReadOnlyList<MenuTextLine> BuildDetailLines(SettlementPanelSnapshot state)
    {
        if (state.Confirming != SettlementConfirmKind.None)
            return new[] { new MenuTextLine(ConfirmText(state), LineTone.Heading) };
        if (state.RowCount == 0)
            return new[] { new MenuTextLine(EmptyText(state), LineTone.Muted) };
        return DetailBuilders.TryGetValue(state.Level, out var build) ? build(state) : ActionLines(state);
    }

    internal static List<PanelRow> BuildRows(SettlementPanelSnapshot state)
    {
        var rows = RowBuilders.TryGetValue(state.Level, out var build) ? build(state) : ActionRows(state);
        return rows.ToList();
    }

    private static string EmptyText(SettlementPanelSnapshot state) =>
        state.Level == PanelLevel.Settlements
            ? NoSettlementsText
            : state.Tab == SettlementTab.Routes ? NoRoutesText : NoSettlersText;

    private static string ConfirmText(SettlementPanelSnapshot state) =>
        state.Confirming == SettlementConfirmKind.Unassign
            ? "Take " + SubjectName(state.Provider, state.SubjectId, state.SubjectIsRoute) + " off their current task?"
            : "Remove the route " + SubjectName(state.Provider, state.SubjectId, state.SubjectIsRoute) + "?";

    private static MenuHint[] PaneHints(SettlementPanelSnapshot state) => new[]
    {
        new MenuHint(MenuInputAction.Accept, state.Tab == SettlementTab.Overview ? "Select" : "Actions"),
        new MenuHint(MenuInputAction.TabPrev, "Previous tab"),
        new MenuHint(MenuInputAction.TabNext, "Next tab"),
        new MenuHint(MenuInputAction.Back, state.Level == state.Floor ? "Close" : "Back"),
    };

    private static MenuHint[] ActionHints() =>
        new[] { new MenuHint(MenuInputAction.Accept, "Do it"), new MenuHint(MenuInputAction.Back, "Back") };

    private static IEnumerable<PanelRow> SettlementRows(SettlementPanelSnapshot state) =>
        state.Provider.Settlements.Select(settlement =>
            new PanelRow(settlement.Id, settlement.Raiders ? settlement.Name + " - Under attack" : settlement.Name));

    private static IEnumerable<PanelRow> PaneRows(SettlementPanelSnapshot state) =>
        PaneRowBuilders.TryGetValue(state.Tab, out var build) ? build(state) : RouteRows(state);

    private static IEnumerable<PanelRow> OverviewRows(SettlementPanelSnapshot state)
    {
        var info = state.Provider.Settlements.FirstOrDefault(settlement => SameId(settlement.Id, state.SettlementId));
        return (info?.Metrics ?? Array.Empty<SettlementMetric>())
            .Select(metric => new PanelRow(metric.Label, MetricText(metric)));
    }

    private static IEnumerable<PanelRow> SettlerRows(SettlementPanelSnapshot state) =>
        state.Provider.Settlers.Where(settler => SameId(settler.HomeId, state.SettlementId))
            .Select(settler => new PanelRow(settler.Id, settler.Name + " - " + JobWord(settler.Job)));

    private static IEnumerable<PanelRow> RouteRows(SettlementPanelSnapshot state) =>
        state.Provider.Routes.Where(route => SameId(route.EndA, state.SettlementId) || SameId(route.EndB, state.SettlementId))
            .Select(route => new PanelRow(route.Id, SettlementName(state.Provider, route.EndA) + " to " + SettlementName(state.Provider, route.EndB)));

    private static PanelRow[] ActionRows(SettlementPanelSnapshot state)
    {
        if (state.SubjectIsRoute) return new[] { new PanelRow(RemoveKey, "Remove route") };
        if (FindSettler(state.Provider, state.SubjectId) is not { } settler) return Array.Empty<PanelRow>();
        var assigned = settler.Job != SettlerJob.Unassigned || settler.RouteId.Length > 0;
        return new[]
        {
            new PanelRow(MoveKey, "Move to another settlement", !settler.CanMove, settler.MoveReason),
            new PanelRow(CaravanKey, "Assign caravan route", !settler.CanCaravan, settler.CaravanReason),
            new PanelRow(JobKey, "Assign job", !settler.CanCommand, settler.CommandReason),
            new PanelRow(UnassignKey, "Unassign", !assigned, "Nothing to unassign."),
        };
    }

    private static List<MenuTextLine> SettlementLines(ISettlementProvider provider, string id)
    {
        var info = provider.Settlements.FirstOrDefault(settlement => SameId(settlement.Id, id));
        if (info is null) return new List<MenuTextLine>();
        var lines = new List<MenuTextLine> { new(info.Name, LineTone.Heading) };
        if (info.Raiders) lines.Add(new MenuTextLine("Under attack", LineTone.Bad));
        lines.AddRange(info.Metrics.Select(metric => new MenuTextLine(MetricText(metric), ToneOf(metric.Rating))));
        var pooled = provider.SurplusFor(id);
        var localFood = MetricOf(info, "Food");
        var localWater = MetricOf(info, "Water");
        if (pooled.Food > localFood || pooled.Water > localWater)
        {
            lines.Add(new MenuTextLine("Shared surplus: Food " + pooled.Food.ToString("0.##", CultureInfo.InvariantCulture) + ", Water " + pooled.Water.ToString("0.##", CultureInfo.InvariantCulture), LineTone.Good));
        }
        return lines;
    }

    private static List<MenuTextLine> PaneLines(SettlementPanelSnapshot state)
    {
        var info = state.Provider.Settlements.FirstOrDefault(settlement => SameId(settlement.Id, state.SettlementId));
        if (state.Tab == SettlementTab.Overview)
        {
            var lines = new List<MenuTextLine>();
            if (info is { Raiders: true }) lines.Add(new MenuTextLine("Under attack", LineTone.Bad));
            if (state.Selected is { } row && info?.Metrics.FirstOrDefault(metric => metric.Label == row.Key) is { } selected)
                lines.Add(new MenuTextLine(MetricText(selected), ToneOf(selected.Rating)));
            return lines;
        }
        return SubjectLines(state.Provider, state.Selected?.Key ?? string.Empty, state.Tab == SettlementTab.Routes);
    }

    private static List<MenuTextLine> ActionLines(SettlementPanelSnapshot state)
    {
        var lines = SubjectLines(state.Provider, state.SubjectId, state.SubjectIsRoute);
        if (state.Selected is { Disabled: true } row)
            lines.Add(new MenuTextLine(row.Reason.Length > 0 ? row.Reason : DestinationPickerController.NotAvailableText, LineTone.Bad));
        return lines;
    }

    private static List<MenuTextLine> SubjectLines(ISettlementProvider provider, string id, bool route)
    {
        var lines = new List<MenuTextLine>();
        if (route)
        {
            if (FindRoute(provider, id) is not { } info) return lines;
            lines.Add(new MenuTextLine(SettlementName(provider, info.EndA) + " to " + SettlementName(provider, info.EndB), LineTone.Heading));
            if (FindSettler(provider, info.SettlerId) is { } runner) lines.Add(new MenuTextLine("Runs: " + runner.Name));
            return lines;
        }
        if (FindSettler(provider, id) is not { } settler) return lines;
        lines.Add(new MenuTextLine(settler.Name, LineTone.Heading));
        lines.Add(new MenuTextLine("Home: " + SettlementName(provider, settler.HomeId)));
        lines.Add(new MenuTextLine("Job: " + JobWord(settler.Job)));
        if (settler.WorkObject.Length > 0) lines.Add(new MenuTextLine("Works at: " + settler.WorkObject));
        if (settler.RouteId.Length > 0 && FindRoute(provider, settler.RouteId) is { } assigned)
            lines.Add(new MenuTextLine("Route: " + SettlementName(provider, assigned.EndA) + " to " + SettlementName(provider, assigned.EndB)));
        return lines;
    }

    private static double MetricOf(SettlementInfo info, string label)
    {
        var metric = info.Metrics.FirstOrDefault(row => string.Equals(row.Label, label, StringComparison.OrdinalIgnoreCase));
        return metric?.Value is { } value && double.IsFinite(value) ? Math.Max(0, value) : 0;
    }

    private static LineTone ToneOf(int rating) => rating < 0 ? LineTone.Bad : rating > 0 ? LineTone.Good : LineTone.Normal;
}

internal static class SettlementPanelPickers
{
    internal static DestinationPickerController? TryCreateSettlementPicker(
        ISettlementProvider provider,
        string settlerId,
        bool caravan,
        Func<bool> isAlive,
        Func<ActionResult, string, SettlerChange, ActionResult> report)
    {
        if (SettlementPanelView.FindSettler(provider, settlerId) is not { } settler) return null;
        var targets = caravan && provider is SettlerAssignmentsProvider caravanProvider
            ? caravanProvider.CaravanDestinations(settlerId)
            : provider.Destinations.Count > 0 ? provider.Destinations : provider.Settlements;
        var entries = targets
            .Where(settlement => !string.Equals(settlement.Id, settler.HomeId, StringComparison.OrdinalIgnoreCase))
            .Select(settlement => new DestinationEntry(settlement.Id, settlement.Name))
            .ToList();
        return DestinationPickerController.TryCreate(
            caravan ? "Assign route" : "Move settler",
            caravan ? "Set a route to {name}?" : "Send " + settler.Name + " to {name}?",
            entries,
            null,
            isAlive,
            id => report(
                caravan ? provider.AssignCaravan(settlerId, id) : provider.MoveHome(settlerId, id),
                settlerId,
                caravan ? SettlerChange.Route : SettlerChange.Home));
    }

    internal static DestinationPickerController? TryCreateJobPicker(
        ISettlementProvider provider,
        string settlerId,
        string subjectName,
        Func<bool> isAlive,
        Func<ActionResult, string, SettlerChange, ActionResult> report)
    {
        var entries = provider.ListJobTargets(settlerId)
            .Select(target => new DestinationEntry(target.ObjectId, target.TakenBy.Length > 0
                ? target.Name + " (in use by " + target.TakenBy + ")" : target.Name))
            .ToList();
        return DestinationPickerController.TryCreate(
            "Assign job",
            "Assign " + subjectName + " to {name}?",
            entries,
            null,
            isAlive,
            id => report(provider.AssignJob(settlerId, id), settlerId, SettlerChange.Job));
    }
}
}
