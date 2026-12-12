using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;

namespace OpenCommonwealth.Services.Ui.Workshop;

public enum CommandLevel
{
    Settlers,
    Commands,
    Targets,
}

public sealed record CommandRow(string Key, string Text, bool Disabled = false, string Reason = "");

internal static class SettlerCommandView
{
    public const string CommandKey = "command";
    public const string MoveKey = "move";
    public const string CaravanKey = "caravan";
    public const string UnassignKey = "unassign";
    public const string UnassignBedKey = "unassign_bed";
    public const string NoSettlersText = "No settlers here.";
    public const string NoTargetsText = "Nothing to work on.";
    public const string NotAvailableText = "Not available.";

    public static SettlerInfo? FindSettler(ISettlementProvider provider, string id) =>
        provider.Settlers.FirstOrDefault(settler => settler.Id == id);

    public static string SettlerName(ISettlementProvider provider, string settlerId) =>
        FindSettler(provider, settlerId)?.Name ?? settlerId;

    public static string HomeName(ISettlementProvider provider, string homeId) =>
        provider.Settlements.FirstOrDefault(settlement => settlement.Id == homeId)?.Name
        ?? provider.Destinations.FirstOrDefault(settlement => settlement.Id == homeId)?.Name ?? homeId;

    public static string Header(CommandLevel level, string settlerName) => level switch
    {
        CommandLevel.Settlers => string.Empty,
        CommandLevel.Commands => settlerName,
        _ => "Choose a task for " + settlerName + ".",
    };

    public static IReadOnlyList<MenuHint> Hints(CommandLevel level, CommandLevel floor) => level switch
    {
        CommandLevel.Settlers => new[] { new MenuHint(MenuInputAction.Accept, "Select"), new MenuHint(MenuInputAction.Back, "Close") },
        CommandLevel.Commands => new[]
        {
            new MenuHint(MenuInputAction.Accept, "Choose"),
            new MenuHint(MenuInputAction.Back, floor == CommandLevel.Commands ? "Close" : "Back"),
        },
        _ => new[] { new MenuHint(MenuInputAction.Accept, "Assign"), new MenuHint(MenuInputAction.Back, "Cancel") },
    };

    public static List<CommandRow> BuildRows(
        CommandLevel level,
        ISettlementProvider provider,
        string settlerId,
        IReadOnlyList<JobTarget> targets) => level switch
    {
        CommandLevel.Settlers => provider.Settlers
            .Select(settler => new CommandRow(settler.Id, settler.Name + " - " + HomeName(provider, settler.HomeId)))
            .ToList(),
        CommandLevel.Commands => CommandRows(provider, settlerId),
        _ => targets
            .Select(target => new CommandRow(target.ObjectId, target.TakenBy.Length > 0 ? target.Name + " - in use" : target.Name))
            .ToList(),
    };

    public static IReadOnlyList<MenuTextLine> BuildDetailLines(
        CommandLevel level,
        int rowCount,
        CommandRow? selected,
        ISettlementProvider provider,
        string settlerId,
        IReadOnlyList<JobTarget> targets)
    {
        var lines = new List<MenuTextLine>();
        if (rowCount == 0)
        {
            lines.Add(new MenuTextLine(level == CommandLevel.Settlers ? NoSettlersText : NoTargetsText, LineTone.Muted));
            return lines;
        }
        switch (level)
        {
            case CommandLevel.Settlers:
                if (FindSettler(provider, selected?.Key ?? string.Empty) is { } picked)
                    AddCard(lines, picked);
                break;
            case CommandLevel.Commands:
                if (FindSettler(provider, settlerId) is { } subject)
                    AddCard(lines, subject);
                if (selected is { Disabled: true } blocked)
                    lines.Add(new MenuTextLine(blocked.Reason.Length > 0 ? blocked.Reason : NotAvailableText, LineTone.Bad));
                break;
            default:
                if (targets.FirstOrDefault(t => t.ObjectId == selected?.Key) is { } found)
                    AddTarget(lines, found);
                break;
        }
        return lines;
    }

    private static List<CommandRow> CommandRows(ISettlementProvider provider, string settlerId)
    {
        if (FindSettler(provider, settlerId) is not { } settler)
            return new List<CommandRow>();
        return new List<CommandRow>
        {
            new(CommandKey, "Command", !settler.CanCommand, Or(settler.CommandReason, settler.Name + " won't take orders from you.")),
            new(MoveKey, "Move", !settler.CanMove, Or(settler.MoveReason, settler.Name + " can't be moved from this settlement.")),
            new(CaravanKey, "Caravan", !settler.CanCaravan, Or(settler.CaravanReason, settler.Name + " can't be sent on a caravan route.")),
            new(UnassignKey, "Clear work", settler.WorkObject.Length == 0, settler.Name + " has no work assignment."),
            new(UnassignBedKey, "Clear bed", settler.BedObject.Length == 0, settler.Name + " has no bed assigned."),
        };
    }

    private static void AddCard(List<MenuTextLine> lines, SettlerInfo settler)
    {
        lines.Add(new MenuTextLine(settler.Name, LineTone.Heading));
        lines.Add(new MenuTextLine(SettlementPanelView.JobWord(settler.Job)
            + (settler.WorkObject.Length > 0 ? " - " + settler.WorkObject : string.Empty)));
    }

    private static void AddTarget(List<MenuTextLine> lines, JobTarget target)
    {
        lines.Add(new MenuTextLine(target.Name, LineTone.Heading));
        lines.Add(new MenuTextLine("Needs a worker: " + (target.NeedsWorker ? "yes" : "no")));
        if (target.TakenBy.Length == 0) return;
        lines.Add(new MenuTextLine("In use by " + target.TakenBy, LineTone.Bad));
        lines.Add(new MenuTextLine("Assigning it takes it from " + target.TakenBy + ".", LineTone.Muted));
    }

    private static string Or(string reason, string fallback) => reason.Length > 0 ? reason : fallback;
}
