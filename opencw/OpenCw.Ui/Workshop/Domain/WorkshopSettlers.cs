using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;

namespace OpenCommonwealth.Services.Ui.Workshop;

public sealed record SettlerFacts(bool Commandable, bool InWorkshop = true, bool Companion = false);

public sealed record CommandTarget(string ObjectId, bool AllowPlayerAssignment, bool RequiresActor, bool IsBed, SettlerJob Job = SettlerJob.Other, double WorkRating = 0);

public enum CommandOutcome
{
    Ignored,
    Refused,
    Ended,
    Assigned,
}

public sealed record CommandResult(CommandOutcome Outcome, string? Displaced = null, bool RouteRemoved = false);

public sealed class SettlerCommandSession
{
    public const double CheckSeconds = 5.0;

    private readonly SettlerAssignments _assignments;
    private readonly SettlementRoutes? _routes;
    private readonly SupplyLineGraph? _supply;
    private bool _companion;
    private int _selfActivations;
    private double _elapsed;

    public SettlerCommandSession(
        SettlerAssignments assignments,
        SettlementRoutes? routes = null,
        SupplyLineGraph? supply = null)
    {
        _assignments = assignments ?? throw new ArgumentNullException(nameof(assignments));
        _routes = routes;
        _supply = supply;
    }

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
        if (!target.IsBed && SettlerAssignments.IsMultiObjectJob(target.Job) && target.WorkRating > SettlerAssignments.MaxWorkRatingPerSettler + 1e-6)
            return new CommandResult(CommandOutcome.Refused);
        Cancel();
        if (!target.RequiresActor && !target.IsBed) return new CommandResult(CommandOutcome.Ended);
        var displaced = _assignments.Assign(settlerId, target.ObjectId, target.IsBed, target.Job, target.WorkRating);
        var unlinked = target.RequiresActor && DropRoute(_routes, _supply, settlerId);
        return new CommandResult(CommandOutcome.Assigned, displaced, unlinked);
    }

    internal static bool DropRoute(SettlementRoutes? routes, SupplyLineGraph? supply, string settlerId)
    {
        var dropped = routes?.RouteOf(settlerId) is { } route && routes.RemoveRoute(route.Id);
        return supply?.RemoveByProvisioner(settlerId) == true || dropped;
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
    public const string RouteRemovedText = "Their supply route was removed.";

    public static string Unassigned(string? name) =>
        (string.IsNullOrWhiteSpace(name) ? "Another settler" : name) + " was unassigned.";

    private delegate string ToastBuilder(CommandResult result, Func<string, string?> nameOf);

    private static readonly Dictionary<CommandOutcome, ToastBuilder> ToastBuilders = new()
    {
        [CommandOutcome.Assigned] = (result, nameOf) => AssignedText
            + (result.Displaced is { } displaced ? " " + Unassigned(nameOf(displaced)) : "")
            + (result.RouteRemoved ? " " + RouteRemovedText : ""),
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
    private readonly SettlementRoutes _routes;
    private readonly Func<string, string?>? _nameOf;
    private readonly SupplyLineGraph? _supply;
    private readonly Func<IReadOnlyList<SettlementInfo>>? _destinations;
    private readonly Func<bool>? _canAssignCaravan;

    public SettlerAssignmentsProvider(ISettlerRoster roster, SettlerAssignments assignments, Func<string, string?>? nameOf = null, SupplyLineGraph? supply = null, Func<IReadOnlyList<SettlementInfo>>? destinations = null, Func<bool>? canAssignCaravan = null)
        : this(roster, assignments, new SettlementRoutes(), nameOf, supply, destinations, canAssignCaravan)
    {
    }

    public SettlerAssignmentsProvider(ISettlerRoster roster, SettlerAssignments assignments, SettlementRoutes routes, Func<string, string?>? nameOf = null, SupplyLineGraph? supply = null, Func<IReadOnlyList<SettlementInfo>>? destinations = null, Func<bool>? canAssignCaravan = null)
    {
        _nameOf = nameOf;
        _roster = roster ?? throw new ArgumentNullException(nameof(roster));
        _assignments = assignments ?? throw new ArgumentNullException(nameof(assignments));
        _routes = routes ?? throw new ArgumentNullException(nameof(routes));
        _supply = supply;
        _destinations = destinations;
        _canAssignCaravan = canAssignCaravan;
        SeedHomes();
    }

    public Action<string, string>? CaravanAssigned { get; set; }

    public Action<string, string>? HomeMoved { get; set; }

    private void SeedHomes()
    {
        foreach (var settler in _roster.Settlers)
            if (settler.HomeId.Length > 0) _routes.NoteHome(settler.Id, settler.HomeId, seeded: true);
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

    public IReadOnlyList<SettlementInfo> Destinations =>
        (_destinations?.Invoke() ?? _roster.Settlements)
            .GroupBy(row => row.Id, StringComparer.Ordinal).Select(group => group.First()).ToArray();

    public IReadOnlyList<SettlerInfo> Settlers => _roster.Settlers.Select(settler => Overlay(settler)!).ToList();

    public IReadOnlyList<RouteInfo> Routes => AllRoutes();

    private IReadOnlyList<RouteInfo> AllRoutes()
    {
        if (_supply is null) return _routes.AllRoutes;
        var routes = new List<RouteInfo>(_routes.AllRoutes);
        var seen = new HashSet<string>(routes.Select(RouteKey), StringComparer.Ordinal);
        foreach (var link in _supply.Links)
        {
            var shown = new RouteInfo(link.Id, link.EndA, link.EndB, link.ProvisionerId);
            if (seen.Add(RouteKey(shown))) routes.Add(shown);
        }
        return routes;
    }

    private static string RouteKey(RouteInfo route) =>
        route.SettlerId + "|" + string.Join("|", new[] { route.EndA, route.EndB }.OrderBy(part => part, StringComparer.Ordinal));

    public SettlementSurplus SurplusFor(string settlementId) => SharedWorkshopPool.SurplusFor(settlementId, LocalSurplus, _supply ?? new SupplyLineGraph());

    private SettlementSurplus LocalSurplus(string settlementId)
    {
        var info = Settlements.FirstOrDefault(row => row.Id == settlementId) ?? Destinations.FirstOrDefault(row => row.Id == settlementId);
        if (info is null) return new SettlementSurplus(0, 0);
        var people = Metric(info, "People");
        return new SettlementSurplus(Math.Max(0, Metric(info, "Food") - people), Math.Max(0, Metric(info, "Water") - people));
    }

    private static double Metric(SettlementInfo info, string label)
    {
        var metric = info.Metrics.FirstOrDefault(row => string.Equals(row.Label, label, StringComparison.OrdinalIgnoreCase));
        return metric?.Value is { } value && double.IsFinite(value) ? Math.Max(0, value) : 0;
    }

    private string CaravanBlockReason(string settlerId)
    {
        if (_canAssignCaravan is not null && !_canAssignCaravan()) return SupplyLineGate.LocalLeaderText;
        var settler = _roster.Settlers.FirstOrDefault(row => row.Id == settlerId);
        if (settler is null) return NotAvailableText;
        var home = _routes.HomeOf(settler.Id) ?? settler.HomeId;
        return home.Length == 0 || !Known(home) ? NotAvailableText : string.Empty;
    }

    private bool Known(string settlementId) => Destinations.Any(settlement => string.Equals(settlement.Id, settlementId, StringComparison.OrdinalIgnoreCase));

    public IReadOnlyList<JobTarget> ListJobTargets(string settlerId) =>
        _roster.Objects(settlerId).Where(item => item.AllowAssignment && (item.RequiresActor || item.IsBed))
            .Select(item => new JobTarget(item.Id, item.Name, item.RequiresActor, TakenBy(item.Id, settlerId))).ToList();

    public ActionResult AssignJob(string settlerId, string objectId)
    {
        if (_roster.Objects(settlerId).FirstOrDefault(item => item.Id == objectId) is not { } target)
            return new ActionResult(false, ChangedText);
        if (!target.AllowAssignment || !(target.RequiresActor || target.IsBed) || _assignments.Conflicts(objectId, target.IsBed))
            return new ActionResult(false, NotAssignableText);
        if (!target.IsBed && SettlerAssignments.IsMultiObjectJob(target.Job) && target.WorkRating > SettlerAssignments.MaxWorkRatingPerSettler + 1e-6)
            return new ActionResult(false, NotAssignableText);
        var displaced = _assignments.Assign(settlerId, objectId, target.IsBed, target.Job, target.WorkRating);
        var unlinked = target.RequiresActor && SettlerCommandSession.DropRoute(_routes, _supply, settlerId);
        _changed?.Invoke();
        var notice = displaced is null ? string.Empty : SettlerCommandText.Unassigned(NameOf(displaced));
        if (unlinked) notice = (notice + " " + SettlerCommandText.RouteRemovedText).TrimStart();
        return new ActionResult(true, notice);
    }

    public ActionResult Unassign(string settlerId)
    {
        var cleared = _assignments.Unassign(settlerId);
        if (_routes.RouteOf(settlerId) is { } route) cleared = _routes.RemoveRoute(route.Id) || cleared;
        if (_supply?.RemoveByProvisioner(settlerId) == true) cleared = true;
        if (!cleared) return new ActionResult(false, NothingToUnassignText);
        _changed?.Invoke();
        return new ActionResult(true);
    }

    public ActionResult UnassignBed(string settlerId)
    {
        if (!_assignments.UnassignBed(settlerId)) return new ActionResult(false, NoBedToUnassignText);
        _changed?.Invoke();
        return new ActionResult(true);
    }

    public ActionResult MoveHome(string settlerId, string settlementId)
    {
        if (!_roster.Settlers.Any(settler => settler.Id == settlerId)) return new ActionResult(false, ChangedText);
        var priorHome = HomeOf(settlerId);
        if (!_routes.MoveHome(settlerId, settlementId, Known(settlementId))) return new ActionResult(false, ChangedText);
        var notice = string.Empty;
        if (!string.Equals(priorHome, settlementId, StringComparison.Ordinal))
        {
            _assignments.Unassign(settlerId);
            _assignments.UnassignBed(settlerId);
            notice = SyncSupplyRouteAfterMove(settlerId);
            // The move event unassigns the settler, so a route that survived the move is sent again after it.
            HomeMoved?.Invoke(settlerId, settlementId);
            if (_routes.RouteOf(settlerId) is { } kept)
                CaravanAssigned?.Invoke(settlerId, kept.EndA == settlementId ? kept.EndB : kept.EndA);
        }
        _changed?.Invoke();
        return new ActionResult(true, notice);
    }

    private string SyncSupplyRouteAfterMove(string settlerId)
    {
        if (_supply is null) return string.Empty;
        var linked = _supply.RemoveByProvisioner(settlerId);
        if (_routes.RouteOf(settlerId) is not { } rebased)
            return linked ? SettlerCommandText.RouteRemovedText : string.Empty;
        var why = SupplyLineGate.LocalLeaderText;
        if (_canAssignCaravan?.Invoke() != false && _supply.TryAdd(rebased.EndA, rebased.EndB, settlerId, out _, out why))
            return string.Empty;
        _routes.RemoveRoute(rebased.Id);
        return SettlerCommandText.RouteRemovedText + " " + why;
    }

    public ActionResult AssignCaravan(string settlerId, string settlementId)
    {
        if (CaravanBlockReason(settlerId) is { Length: > 0 } reason) return new ActionResult(false, reason);
        var home = HomeOf(settlerId);
        if (_supply is not null)
        {
            if (home is null || settlementId.Length == 0 || settlementId == home || !Known(settlementId))
                return new ActionResult(false, NotAvailableText);
            if (_supply.RouteOf(settlerId) is not null && _supply.RouteOf(settlerId)!.EndA == home && _supply.RouteOf(settlerId)!.EndB == settlementId)
                return new ActionResult(true);
            var existing = _supply.RouteOf(settlerId);
            var otherProvisioner = existing is null ? null : _supply.Links.FirstOrDefault(link => link.ProvisionerId != settlerId && SupplyLineGraph.EdgeKey(link.EndA, link.EndB) == SupplyLineGraph.EdgeKey(home, settlementId));
            if (otherProvisioner is not null) return new ActionResult(false, "Those settlements are already linked.");
            _supply.RemoveByProvisioner(settlerId);
            if (!_supply.TryAdd(home, settlementId, settlerId, out _, out var why))
            {
                if (existing is not null) _supply.TryAdd(existing.EndA, existing.EndB, existing.ProvisionerId, out _, out _);
                return new ActionResult(false, why);
            }
            _routes.AssignCaravan(settlerId, home, settlementId, true);
            _assignments.Unassign(settlerId);
            CaravanAssigned?.Invoke(settlerId, settlementId);
            _changed?.Invoke();
            return new ActionResult(true);
        }
        if (home is null || !_routes.AssignCaravan(settlerId, home, settlementId, Known(settlementId)))
            return new ActionResult(false, ChangedText);
        _assignments.Unassign(settlerId);
        CaravanAssigned?.Invoke(settlerId, settlementId);
        _changed?.Invoke();
        return new ActionResult(true);
    }

    public ActionResult RemoveRoute(string routeId)
    {
        var removed = false;
        var shown = AllRoutes().FirstOrDefault(route => route.Id == routeId);
        if (shown is not null)
        {
            removed = _routes.RemoveRoute(_routes.RouteOf(shown.SettlerId)?.Id ?? routeId);
            if (_supply?.Remove(routeId) == true) removed = true;
            if (_supply?.RemoveByProvisioner(shown.SettlerId) == true) removed = true;
        }
        else
        {
            removed = _routes.RemoveRoute(routeId);
            if (_supply?.Remove(routeId) == true) removed = true;
        }
        if (!removed) return new ActionResult(false, _supply is not null ? NotAvailableText : ChangedText);
        _changed?.Invoke();
        return new ActionResult(true);
    }

    public IReadOnlyList<SettlementInfo> CaravanDestinations(string settlerId) =>
        CaravanBlockReason(settlerId).Length == 0 ? Destinations : [];

    private string? HomeOf(string settlerId)
    {
        var overlaid = Overlay(_roster.Settlers.FirstOrDefault(settler => settler.Id == settlerId));
        return overlaid?.HomeId;
    }

    private SettlerInfo? Overlay(SettlerInfo? settler)
    {
        if (settler is null) return null;
        var home = _routes.HomeOf(settler.Id) ?? settler.HomeId;
        var caravanReason = CaravanBlockReason(settler.Id);
        var supplyRoute = _supply?.RouteOf(settler.Id);
        var route = _routes.RouteOf(settler.Id);
        var canMove = home.Length > 0 && settler.CanMove && Destinations.Any(row => row.Id != home);
        var moveReason = canMove
            ? string.Empty
            : !string.IsNullOrEmpty(settler.MoveReason) ? settler.MoveReason : NotAvailableText;
        var moved = settler with
        {
            HomeId = home,
            CanMove = canMove,
            MoveReason = moveReason,
            CanCaravan = caravanReason.Length == 0,
            CaravanReason = caravanReason,
            Job = supplyRoute is null && route is null ? settler.Job : SettlerJob.Provisioner,
            RouteId = route?.Id ?? supplyRoute?.Id ?? settler.RouteId,
        };
        if (_assignments.BedOf(settler.Id) is { } bed) moved = moved with { BedObject = ObjectName(settler.Id, bed) };
        if (route is not null)
            moved = moved with { RouteId = route.Id, Job = SettlerJob.Provisioner };
        var workIds = _assignments.WorkObjectsOf(settler.Id);
        if (workIds.Count == 0) return moved;
        var workLabel = string.Join(", ", workIds.Select(id => ObjectName(settler.Id, id)));
        var job = moved.Job;
        if (job == SettlerJob.Unassigned)
        {
            var assignedJob = _assignments.JobOf(settler.Id);
            if (assignedJob is SettlerJob.Unassigned or SettlerJob.Other)
            {
                var objects = _roster.Objects(settler.Id);
                foreach (var id in workIds)
                {
                    if (objects.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase)) is { Job: not (SettlerJob.Unassigned or SettlerJob.Other) } matched)
                    {
                        assignedJob = matched.Job;
                        break;
                    }
                }
            }
            job = assignedJob == SettlerJob.Unassigned ? SettlerJob.Other : assignedJob;
        }
        return moved with { WorkObject = workLabel, Job = job };
    }

    private string ObjectName(string settlerId, string objectId) =>
        _roster.Objects(settlerId).FirstOrDefault(item => item.Id == objectId)?.Name ?? objectId;

    private string TakenBy(string objectId, string settlerId)
    {
        if (_assignments.OwnerOf(objectId) is not { } owner || string.Equals(owner, settlerId, StringComparison.OrdinalIgnoreCase)) return string.Empty;
        return NameOf(owner) ?? SettlerCommandText.UnknownSettlerText;
    }

    private string? NameOf(string settlerId)
    {
        var name = _roster.Settlers.FirstOrDefault(settler => string.Equals(settler.Id, settlerId, StringComparison.OrdinalIgnoreCase))?.Name;
        if (string.IsNullOrWhiteSpace(name)) name = _nameOf?.Invoke(settlerId);
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }
}
