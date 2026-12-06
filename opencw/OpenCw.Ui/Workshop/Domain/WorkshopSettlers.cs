using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Menus;

namespace OpenCommonwealth.Services.Ui.Workshop;

public sealed record SettlerFacts(bool Commandable, bool InWorkshop = true, bool Companion = false);

public sealed record CommandTarget(string ObjectId, bool AllowPlayerAssignment, bool RequiresActor, bool IsBed);

public enum CommandOutcome
{
    Ignored,
    Refused,
    Ended,
    Assigned,
}

public sealed record CommandResult(CommandOutcome Outcome, string? Displaced = null);

public sealed class SettlerCommandSession(SettlerAssignments assignments)
{
    public const double CheckSeconds = 5.0;

    private readonly SettlerAssignments _assignments = assignments ?? throw new ArgumentNullException(nameof(assignments));
    private bool _companion;
    private int _selfActivations;
    private double _elapsed;

    public string? Active { get; private set; }

    public bool Commanding => Active is not null && !_companion;

    public bool Start(string settlerId, SettlerFacts facts)
    {
        ArgumentException.ThrowIfNullOrEmpty(settlerId);
        ArgumentNullException.ThrowIfNull(facts);
        if (!facts.Commandable || !facts.InWorkshop) return false;
        Active = settlerId;
        _companion = facts.Companion;
        _selfActivations = 0;
        _elapsed = 0;
        return true;
    }

    public CommandResult Give(CommandTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrEmpty(target.ObjectId);
        if (Active is not { } settlerId || _companion) return new CommandResult(CommandOutcome.Ignored);
        if (!target.AllowPlayerAssignment) return new CommandResult(CommandOutcome.Refused);
        if ((target.RequiresActor || target.IsBed) && _assignments.Conflicts(target.ObjectId, target.IsBed)) return new CommandResult(CommandOutcome.Refused);
        Cancel();
        if (!target.RequiresActor && !target.IsBed) return new CommandResult(CommandOutcome.Ended);
        return new CommandResult(CommandOutcome.Assigned, _assignments.Assign(settlerId, target.ObjectId, target.IsBed));
    }

    public bool SelfActivate()
    {
        if (Active is null) return false;
        if (++_selfActivations <= 1) return false;
        Cancel();
        return true;
    }

    public bool Tick(double seconds, bool settlerInBuildArea) => Tick(seconds, () => settlerInBuildArea);

    public bool Tick(double seconds, Func<bool> settlerInBuildArea)
    {
        ArgumentNullException.ThrowIfNull(settlerInBuildArea);
        if (Active is null || !(seconds > 0)) return false;
        _elapsed += seconds;
        if (_elapsed < CheckSeconds) return false;
        _elapsed = 0;
        if (settlerInBuildArea()) return false;
        Cancel();
        return true;
    }

    public void Cancel()
    {
        Active = null;
        _companion = false;
        _selfActivations = 0;
        _elapsed = 0;
    }
}

public static class SettlerCommandText
{
    public const string AssignedText = "Settler assigned.";
    public const string RefusedText = "That can't be assigned.";
    public const string UnknownSettlerText = "another settler";

    public static string Unassigned(string? name) =>
        (string.IsNullOrWhiteSpace(name) ? "Another settler" : name) + " was unassigned.";

    private delegate string ToastBuilder(CommandResult result, Func<string, string?> nameOf);

    private static readonly Dictionary<CommandOutcome, ToastBuilder> ToastBuilders = new()
    {
        [CommandOutcome.Assigned] = (result, nameOf) => result.Displaced is { } displaced
            ? AssignedText + " " + Unassigned(nameOf(displaced)) : AssignedText,
        [CommandOutcome.Refused] = (_, _) => RefusedText,
    };

    public static string? Toast(CommandResult result, Func<string, string?> nameOf)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(nameOf);
        return ToastBuilders.TryGetValue(result.Outcome, out var build) ? build(result, nameOf) : null;
    }
}

public sealed class SettlerAssignmentsProvider : ISettlementProvider
{
    public const string NotAvailableText = "Not available.";
    public const string NotAssignableText = "That can't be assigned.";
    public const string NothingToUnassignText = "Nothing to unassign.";
    public const string NoBedToUnassignText = "No bed to unassign.";
    public const string ChangedText = "That changed.";

    private readonly ISettlerRoster _roster;
    private readonly SettlerAssignments _assignments;
    private readonly Func<string, string?>? _nameOf;

    public SettlerAssignmentsProvider(ISettlerRoster roster, SettlerAssignments assignments, Func<string, string?>? nameOf = null)
    {
        _nameOf = nameOf;
        _roster = roster ?? throw new ArgumentNullException(nameof(roster));
        _assignments = assignments ?? throw new ArgumentNullException(nameof(assignments));
    }

    private Action? _changed;

    public event Action? Changed
    {
        add
        {
            if (_changed is null) _roster.Changed += OnRosterChanged;
            _changed += value;
        }
        remove
        {
            _changed -= value;
            if (_changed is null) _roster.Changed -= OnRosterChanged;
        }
    }

    private void OnRosterChanged() => _changed?.Invoke();

    public IReadOnlyList<SettlementInfo> Settlements => _roster.Settlements;

    public IReadOnlyList<SettlerInfo> Settlers => _roster.Settlers.Select(Overlay).ToList();

    public IReadOnlyList<RouteInfo> Routes => Array.Empty<RouteInfo>();

    public IReadOnlyList<JobTarget> ListJobTargets(string settlerId) =>
        _roster.Objects(settlerId).Where(item => item.AllowAssignment && (item.RequiresActor || item.IsBed))
            .Select(item => new JobTarget(item.Id, item.Name, item.RequiresActor, TakenBy(item.Id, settlerId))).ToList();

    public ActionResult AssignJob(string settlerId, string objectId)
    {
        if (_roster.Objects(settlerId).FirstOrDefault(item => item.Id == objectId) is not { } target)
            return new ActionResult(false, ChangedText);
        if (!target.AllowAssignment || !(target.RequiresActor || target.IsBed) || _assignments.Conflicts(objectId, target.IsBed))
            return new ActionResult(false, NotAssignableText);
        var displaced = _assignments.Assign(settlerId, objectId, target.IsBed);
        _changed?.Invoke();
        return displaced is null ? new ActionResult(true) : new ActionResult(true, SettlerCommandText.Unassigned(NameOf(displaced)));
    }

    public ActionResult Unassign(string settlerId)
    {
        if (!_assignments.Unassign(settlerId)) return new ActionResult(false, NothingToUnassignText);
        _changed?.Invoke();
        return new ActionResult(true);
    }

    public ActionResult UnassignBed(string settlerId)
    {
        if (!_assignments.UnassignBed(settlerId)) return new ActionResult(false, NoBedToUnassignText);
        _changed?.Invoke();
        return new ActionResult(true);
    }

    public ActionResult MoveHome(string settlerId, string settlementId) => new(false, NotAvailableText);

    public ActionResult AssignCaravan(string settlerId, string settlementId) => new(false, NotAvailableText);

    public ActionResult RemoveRoute(string routeId) => new(false, NotAvailableText);

    private SettlerInfo Overlay(SettlerInfo settler)
    {
        var moved = settler with { CanMove = false, MoveReason = NotAvailableText, CanCaravan = false, CaravanReason = NotAvailableText };
        if (_assignments.BedOf(settler.Id) is { } bed) moved = moved with { BedObject = ObjectName(settler.Id, bed) };
        if (_assignments.WorkObjectOf(settler.Id) is not { } work) return moved;
        return moved with { WorkObject = ObjectName(settler.Id, work), Job = settler.Job == SettlerJob.Unassigned ? SettlerJob.Other : settler.Job };
    }

    private string ObjectName(string settlerId, string objectId) =>
        _roster.Objects(settlerId).FirstOrDefault(item => item.Id == objectId)?.Name ?? objectId;

    private string TakenBy(string objectId, string settlerId)
    {
        if (_assignments.OwnerOf(objectId) is not { } owner || owner == settlerId) return string.Empty;
        return NameOf(owner) ?? SettlerCommandText.UnknownSettlerText;
    }

    private string? NameOf(string settlerId)
    {
        var name = _roster.Settlers.FirstOrDefault(settler => settler.Id == settlerId)?.Name;
        if (string.IsNullOrWhiteSpace(name)) name = _nameOf?.Invoke(settlerId);
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }
}
