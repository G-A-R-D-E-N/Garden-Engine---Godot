namespace OpenCommonwealth.Services.Interaction
{
using global::System;
public interface ICompanionActivationHost
{
    bool CanOpen { get; }
    bool CanAsk(ActivationTarget target);
    NpcRoute RouteOf(ActivationTarget target);
    void Open(ActivationTarget target);
}

public sealed class CompanionActivation : IActivationHandler
{
    private readonly CompanionRoster _roster;
    private readonly ICompanionActivationHost _host;

    public CompanionActivation(CompanionRoster roster, ICompanionActivationHost host)
    {
        _roster = roster;
        _host = host;
    }

    public bool HandlesTarget(ActivationTarget target) =>
        _host.CanOpen && target.Groups.Contains("actors") && (_roster.IsCompanion(target.RefKey) || _host.CanAsk(target)) && _host.RouteOf(target) == NpcRoute.Talk;

    public ActivationResult ActivateTarget(ActivationTarget target)
    {
        if (_host.CanOpen) _host.Open(target);
        return new ActivationResult(ActivationStatus.Handled, "companion menu");
    }
}
}

namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::System.Collections.Generic;
public enum CompanionMenuEntry { Talk, Trade, Command, Follow, Wait, Distance, Stance, Dismiss, ComeWithMe, Revive }

[Flags]
public enum CompanionMenuLocks { None = 0, Trade = 1, Dismiss = 2, Dialogue = 4, Command = 8, All = 16 }

public static class CompanionCommandMenu
{
    public static IReadOnlyList<CompanionMenuEntry> Entries(bool companion, FollowerState state, bool canRecruit, CompanionMenuLocks locks) =>
        Entries(companion, state, canRecruit, locks, bleedoutRevive: false);

    public static IReadOnlyList<CompanionMenuEntry> Entries(bool companion, FollowerState state, bool canRecruit, CompanionMenuLocks locks, bool bleedoutRevive)
    {
        var candidates = companion
            ? CompanionEntries(state, bleedoutRevive)
            : canRecruit
                ? new[] { CompanionMenuEntry.Talk, CompanionMenuEntry.ComeWithMe }
                : new[] { CompanionMenuEntry.Talk };
        var result = new List<CompanionMenuEntry>(candidates.Length);
        for (var i = 0; i < candidates.Length; i++)
        {
            var entry = candidates[i];
            if ((locks & (CompanionMenuLocks.All | LockOf(entry))) == 0) result.Add(entry);
        }
        return result;
    }

    private static CompanionMenuEntry[] CompanionEntries(FollowerState state, bool bleedoutRevive = false)
    {
        var entries = new List<CompanionMenuEntry> { CompanionMenuEntry.Talk };
        if (bleedoutRevive) entries.Add(CompanionMenuEntry.Revive);
        entries.Add(CompanionMenuEntry.Command);
        entries.Add(CompanionMenuEntry.Trade);
        entries.Add(state == FollowerState.Wait ? CompanionMenuEntry.Follow : CompanionMenuEntry.Wait);
        entries.Add(CompanionMenuEntry.Distance);
        entries.Add(CompanionMenuEntry.Stance);
        entries.Add(CompanionMenuEntry.Dismiss);
        return entries.ToArray();
    }

    private static CompanionMenuLocks LockOf(CompanionMenuEntry entry) => entry switch
    {
        CompanionMenuEntry.Talk => CompanionMenuLocks.Dialogue,
        CompanionMenuEntry.Trade => CompanionMenuLocks.Trade,
        CompanionMenuEntry.Dismiss => CompanionMenuLocks.Dismiss,
        CompanionMenuEntry.ComeWithMe => CompanionMenuLocks.None,
        CompanionMenuEntry.Revive => CompanionMenuLocks.None,
        _ => CompanionMenuLocks.Command,
    };
}
}

namespace OpenCommonwealth.Services.Interaction
{
public static class CompanionCommands
{
    private delegate bool RosterCommand(CompanionRoster roster, string refKey, string baseKey, bool possibleCompanion);

    private static readonly Dictionary<CompanionMenuEntry, RosterCommand> Commands =
        new()
        {
            [CompanionMenuEntry.ComeWithMe] = (roster, key, baseKey, possible) => CompanionRecruit.Ask(possible, roster, key, baseKey),
            [CompanionMenuEntry.Dismiss] = (roster, key, _, _) => roster.Dismiss(key),
            [CompanionMenuEntry.Follow] = (roster, key, _, _) => Configure(roster, key, held => held with { State = CompanionState.Follow }),
            [CompanionMenuEntry.Wait] = (roster, key, _, _) => Configure(roster, key, held => held with { State = CompanionState.Wait }),
            [CompanionMenuEntry.Distance] = (roster, key, _, _) => Configure(roster, key, held => held with { Distance = NextDistance(held.Distance) }),
            [CompanionMenuEntry.Stance] = (roster, key, _, _) => Configure(roster, key, held => held with { Stance = NextStance(held.Stance) }),
        };

    public static bool Apply(CompanionMenuEntry entry, CompanionRoster roster, string refKey, string baseKey, bool possibleCompanion) =>
        Commands.TryGetValue(entry, out var command) && command(roster, refKey, baseKey, possibleCompanion);

    private static bool Configure(CompanionRoster roster, string refKey, Func<CompanionEntry, CompanionEntry> update)
    {
        if (roster.Current is not { } held || held.RefKey != refKey) return false;
        var next = update(held);
        return roster.Configure(refKey, next.State, next.Distance, next.Stance);
    }

    public static IReadOnlyList<(string Label, int Id)> Menu(CompanionRoster roster, string refKey, bool canRecruit, CompanionMenuLocks locks) =>
        Menu(roster, refKey, canRecruit, locks, bleedoutRevive: false);

    public static IReadOnlyList<(string Label, int Id)> Menu(CompanionRoster roster, string refKey, bool canRecruit, CompanionMenuLocks locks, bool bleedoutRevive)
    {
        var held = roster.IsCompanion(refKey) ? roster.Current : null;
        var state = held is null ? FollowerState.Follow : CompanionFollowRules.StateOf(held.State);
        var entries = CompanionCommandMenu.Entries(held is not null, state, canRecruit, locks, bleedoutRevive);
        var result = new List<(string Label, int Id)>(entries.Count);
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            result.Add((Label(entry, held), (int)entry));
        }
        return result;
    }

    public static string? Notice(CompanionMenuEntry entry) => entry switch
    {
        CompanionMenuEntry.ComeWithMe => "Companion recruited.",
        CompanionMenuEntry.Dismiss => "Companion dismissed.",
        _ => null,
    };

    public static string Label(CompanionMenuEntry entry, CompanionEntry? held) => entry switch
    {
        CompanionMenuEntry.Talk => "Talk",
        CompanionMenuEntry.Command => "Command",
        CompanionMenuEntry.Trade => "Trade",
        CompanionMenuEntry.Follow => "Follow me",
        CompanionMenuEntry.Wait => "Wait here",
        CompanionMenuEntry.Distance => held is null ? "Distance" : $"Distance: {held.Distance}",
        CompanionMenuEntry.Stance => held is null ? "Stance" : $"Stance: {held.Stance}",
        CompanionMenuEntry.Dismiss => "Dismiss",
        CompanionMenuEntry.Revive => "Revive (use stimpak)",
        _ => "Come with me",
    };

    private static CompanionDistance NextDistance(CompanionDistance distance) => distance switch
    {
        CompanionDistance.Near => CompanionDistance.Medium,
        CompanionDistance.Medium => CompanionDistance.Far,
        _ => CompanionDistance.Near,
    };

    private static CompanionStance NextStance(CompanionStance stance) =>
        stance == CompanionStance.Defensive ? CompanionStance.Aggressive : CompanionStance.Defensive;
}
}

namespace OpenCommonwealth.Services.Interaction
{
public enum CompanionFollowTick { Inactive, YieldCombat, YieldBlocked, PlanFollow, WaitRetry }

public static class CompanionFollowProcess
{
    public static bool Controls(bool companion, bool sceneBound) => companion && !sceneBound;

    public static CompanionFollowTick Phase(bool active, bool combatControls, bool movementBlocked, bool planDue, bool sceneBound = false)
    {
        if (!active) return CompanionFollowTick.Inactive;
        if (combatControls || sceneBound) return CompanionFollowTick.YieldCombat;
        if (movementBlocked) return CompanionFollowTick.YieldBlocked;
        if (planDue) return CompanionFollowTick.PlanFollow;
        return CompanionFollowTick.WaitRetry;
    }
}
}

namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::System.Numerics;
public static class CompanionFollowRules
{
    public static float StartUnits(CompanionDistance distance) => distance switch
    {
        CompanionDistance.Near => FollowDistances.Near,
        CompanionDistance.Medium => FollowDistances.Medium,
        CompanionDistance.Far => FollowDistances.Far,
        _ => throw new ArgumentOutOfRangeException(nameof(distance)),
    };

    public static FollowerState StateOf(CompanionState state) => state switch
    {
        CompanionState.Follow => FollowerState.Follow,
        CompanionState.Wait => FollowerState.Wait,
        _ => throw new ArgumentOutOfRangeException(nameof(state)),
    };

    public static float PlaceUnits(CompanionDistance distance, FollowTunables tunables) =>
        StartUnits(distance) * tunables.StopRatio * FollowPlanner.ArrivalInset;

    public const string BarredCellFlag = "Player Followers Can't Travel Here";

    public static float[] LineDistances(float playerRadius, float[] radii, float spacing)
    {
        var along = new float[radii.Length];
        var running = playerRadius;
        for (var i = 0; i < radii.Length; i++)
        {
            along[i] = running + radii[i] + spacing;
            running = along[i] + radii[i];
        }
        return along;
    }

    public static Vector3 PointAlong(Vector3[] path, float distance)
    {
        for (var i = 1; i < path.Length; i++)
        {
            var step = Vector3.Distance(path[i - 1], path[i]);
            if (step > 0f && distance <= step) return Vector3.Lerp(path[i - 1], path[i], distance / step);
            distance -= step;
        }
        return path[^1];
    }

    public static bool Carries(CompanionEntry? entry, string refKey, bool alive) =>
        alive && refKey.Length > 0 && entry is { State: CompanionState.Follow } && entry.RefKey == refKey;

    public static bool SkipsMarker(string markerRefKey, bool puppetPresent) => puppetPresent && markerRefKey.Length > 0;

    public static bool NeedsRespawn(CompanionEntry? entry, bool puppetPresent, bool enabled, string? playerCell = null) =>
        enabled && !puppetPresent && entry is not null && (entry.State == CompanionState.Follow
            || entry.Spot is { } spot && string.Equals(spot.Cell, playerCell, StringComparison.OrdinalIgnoreCase));

    public static Vector3[] Candidates(Vector3 player, float yawRadians, float meters)
    {
        if (!float.IsFinite(meters) || meters <= 0f) throw new ArgumentOutOfRangeException(nameof(meters));
        if (!float.IsFinite(yawRadians)) throw new ArgumentOutOfRangeException(nameof(yawRadians));
        var forward = new Vector3(-MathF.Sin(yawRadians), 0f, -MathF.Cos(yawRadians));
        var right = new Vector3(MathF.Cos(yawRadians), 0f, -MathF.Sin(yawRadians));
        return [player + right * meters, player - right * meters, player - forward * meters];
    }
}
}

namespace OpenCommonwealth.Services.Interaction
{
public static class CompanionRecruit
{
    public static bool CanAsk(bool possibleCompanion, CompanionRoster roster, string refKey) =>
        possibleCompanion && refKey.Length > 0 && !roster.IsDisallowed(refKey) && !roster.IsCompanion(refKey);

    public static bool Ask(bool possibleCompanion, CompanionRoster roster, string refKey, string baseKey) =>
        CanAsk(possibleCompanion, roster, refKey) && roster.Recruit(refKey, baseKey);
}
}

namespace OpenCommonwealth.Services.Interaction
{
public static class TeammateAssistRules
{
    public static string? Foe(string selfKey, string playerKey, float range, IEnumerable<(string RefKey, string? Fighting, float Distance)> others)
    {
        string? foe = null;
        var nearest = range;
        foreach (var other in others)
        {
            if (other.RefKey == selfKey || other.Distance > nearest || other.Fighting != playerKey && other.Fighting != selfKey) continue;
            foe = other.RefKey;
            nearest = other.Distance;
        }
        return foe;
    }
}

public static class CompanionRelations
{
    public static bool AlliedWithPlayer(bool observerCompanion, bool observerPlayer, bool targetCompanion, bool targetPlayer) =>
        (observerCompanion && targetPlayer) || (targetCompanion && observerPlayer);
}
}

namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::System.Numerics;
public enum FollowAction { Idle, GoTo, Stop }

public enum FollowGait { Walk, Run }

public enum FollowerState { Follow = 1, Wait = 2 }

public static class FollowDistances
{
    public const float Near = 150f;
    public const float Medium = 300f;
    public const float Far = 600f;
}

public sealed record FollowTunables(float StopRatio = 0.5f, float RunRatio = 2f, float RepathSeconds = 0.5f, float MoveUnits = 69.99125f)
{
    public static FollowTunables Default { get; } = new();
}

public readonly record struct FollowMemory(bool HasGoal, Vector3 Goal, Vector3 PlayerAtIssue, float IssuedAt)
{
    public static FollowMemory None => default;
}

public readonly record struct FollowStep(FollowAction Action, FollowGait Gait, FollowMemory Memory);

public static class FollowPlanner
{
    public const float ArrivalInset = 0.9f;

    public static FollowStep Step(Vector3 self, Vector3 player, FollowerState state, float startUnits, float now, FollowMemory memory, FollowTunables tunables)
    {
        if (!float.IsFinite(startUnits) || startUnits <= 0f) throw new ArgumentOutOfRangeException(nameof(startUnits));
        if (!(tunables.StopRatio > 0f && tunables.StopRatio < 1f)) throw new ArgumentOutOfRangeException(nameof(tunables));
        if (!(tunables.RunRatio > 1f)) throw new ArgumentOutOfRangeException(nameof(tunables));
        if (state == FollowerState.Wait) return new FollowStep(FollowAction.Stop, FollowGait.Walk, FollowMemory.None);
        float distance = Horizontal(self - player);
        if (!float.IsFinite(distance)) return new FollowStep(FollowAction.Stop, FollowGait.Walk, FollowMemory.None);
        float stopUnits = startUnits * tunables.StopRatio;
        FollowGait gait = distance > startUnits * tunables.RunRatio ? FollowGait.Run : FollowGait.Walk;
        if (memory.HasGoal)
        {
            if (distance <= stopUnits) return new FollowStep(FollowAction.Stop, FollowGait.Walk, FollowMemory.None);
            if (now >= memory.IssuedAt && (now - memory.IssuedAt < tunables.RepathSeconds || Horizontal(player - memory.PlayerAtIssue) <= tunables.MoveUnits))
                return new FollowStep(FollowAction.GoTo, gait, memory);
        }
        else if (distance <= startUnits)
        {
            return new FollowStep(FollowAction.Idle, FollowGait.Walk, FollowMemory.None);
        }
        var away = new Vector3(self.X - player.X, 0f, self.Z - player.Z);
        var goal = player + away * (stopUnits * ArrivalInset / distance);
        return new FollowStep(FollowAction.GoTo, gait, new FollowMemory(true, goal, player, now));
    }

    private static float Horizontal(Vector3 v) => MathF.Sqrt(v.X * v.X + v.Z * v.Z);
}
}

namespace OpenCommonwealth.Services.Interaction
{
public enum PathOwner { None, Follow, Combat }

public sealed class PathOwnership
{
    public PathOwner Owner { get; private set; }

    public void Claim(PathOwner owner) => Owner = owner;

    public void Release() => Owner = PathOwner.None;

    public bool YieldFollow(bool moving) => moving && Owner == PathOwner.Follow;
}
}

namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;
public sealed class PlayerTeammates
{
    private readonly HashSet<string> _teammates = new(StringComparer.Ordinal);
    private readonly HashSet<string> _xpGivers = new(StringComparer.Ordinal);
    private readonly HashSet<string> _recruits = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public int Count
    {
        get { lock (_gate) return CountLocked(); }
    }

    public int CountWith(string? extraRefKey) => CountWith(extraRefKey, isExempt: null);

    public int CountWith(string? extraRefKey, Func<string, bool>? isExempt)
    {
        lock (_gate)
        {
            var count = CountLocked(isExempt);
            var countsExtra = extraRefKey is not null
                && extraRefKey.Length > 0
                && !(_teammates.Contains(extraRefKey) || _recruits.Contains(extraRefKey))
                && isExempt?.Invoke(extraRefKey) != true;
            return countsExtra ? count + 1 : count;
        }
    }

    private int CountLocked(Func<string, bool>? isExempt = null)
    {
        var count = 0;
        foreach (var member in _teammates)
            if (isExempt?.Invoke(member) != true) count++;
        foreach (var recruit in _recruits)
            if (!_teammates.Contains(recruit) && isExempt?.Invoke(recruit) != true) count++;
        return count;
    }

    public void Recruit(string refKey, string? displaced)
    {
        ArgumentException.ThrowIfNullOrEmpty(refKey);
        lock (_gate)
        {
            if (displaced is not null && _recruits.Remove(displaced) && !_teammates.Contains(displaced)) _xpGivers.Remove(displaced);
            _recruits.Add(refKey);
        }
    }

    // Constraint: raised only by Set(false); loading and clearing must not dismiss the saved companion.
    public event Action<string>? Revoked;

    // Constraint: raised only by Set(true); loading must keep the saved waiting state.
    public event Action<string>? Granted;

    public Func<string, bool>? IsWaiting { get; set; }

    public void Set(string refKey, bool teammate)
    {
        ArgumentException.ThrowIfNullOrEmpty(refKey);
        lock (_gate)
        {
            if (teammate) _teammates.Add(refKey);
            else
            {
                _teammates.Remove(refKey);
                _recruits.Remove(refKey);
                _xpGivers.Remove(refKey);
                Revoked?.Invoke(refKey);
            }
        }
        if (teammate) Granted?.Invoke(refKey);
    }

    public void SetGivesXp(string refKey, bool gives)
    {
        ArgumentException.ThrowIfNullOrEmpty(refKey);
        lock (_gate)
        {
            if (gives && (_teammates.Contains(refKey) || _recruits.Contains(refKey))) _xpGivers.Add(refKey);
            else _xpGivers.Remove(refKey);
        }
    }

    public bool GivesXp(string refKey)
    {
        lock (_gate) return refKey.Length > 0 && _xpGivers.Contains(refKey);
    }

    public bool IsTeammate(string refKey)
    {
        lock (_gate) return refKey.Length > 0 && (_teammates.Contains(refKey) || _recruits.Contains(refKey));
    }

    public bool IsScriptGranted(string refKey)
    {
        lock (_gate) return refKey.Length > 0 && _teammates.Contains(refKey);
    }

    public IReadOnlyList<string> Followers(CompanionEntry? companion)
    {
        string[] all;
        lock (_gate)
            all = (companion is null ? _teammates : _teammates.Append(companion.RefKey)).Distinct()
                .Where(key => companion is not { State: CompanionState.Wait } || key != companion.RefKey)
                .Order(StringComparer.Ordinal).ToArray();
        return IsWaiting is { } waiting ? [.. all.Where(key => !waiting(key))] : all;
    }

    public void Clear()
    {
        lock (_gate)
        {
            _teammates.Clear();
            _xpGivers.Clear();
            _recruits.Clear();
        }
    }

    public void ForgetGrants()
    {
        lock (_gate)
        {
            _teammates.Clear();
            _recruits.Clear();
        }
    }

    public (string[] Grants, string[] XpGivers, string[] Recruits) Capture()
    {
        lock (_gate) return ([.. _teammates], [.. _xpGivers], [.. _recruits]);
    }

    public void Restore((string[] Grants, string[] XpGivers, string[] Recruits) held)
    {
        lock (_gate)
        {
            _teammates.Clear();
            _xpGivers.Clear();
            _recruits.Clear();
            _teammates.UnionWith(held.Grants);
            _xpGivers.UnionWith(held.XpGivers);
            _recruits.UnionWith(held.Recruits);
        }
    }

    public const string SectionName = "actor.teammates.json";

    private sealed record Saved(string[] Teammates, string[] GivesXp);

    public IReadOnlyDictionary<string, byte[]> Sections() => _teammates.Count == 0
        ? new Dictionary<string, byte[]>()
        : new Dictionary<string, byte[]>
        {
            [SectionName] = global::System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new Saved(
                _teammates.OrderBy(key => key, StringComparer.Ordinal).ToArray(),
                _xpGivers.OrderBy(key => key, StringComparer.Ordinal).ToArray())),
        };

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var saved = sections.TryGetValue(SectionName, out var payload) ? Read(payload) : new Saved([], []);
        Clear();
        lock (_gate) _teammates.UnionWith(saved.Teammates);
        foreach (var key in saved.GivesXp) SetGivesXp(key, true);
    }

    private static Saved Read(byte[] payload)
    {
        try
        {
            if (global::System.Text.Json.JsonSerializer.Deserialize<Saved>(payload) is { Teammates: { } held, GivesXp: { } xp } saved
                && held.All(key => !string.IsNullOrEmpty(key)) && xp.All(key => !string.IsNullOrEmpty(key))) return saved;
        }
        catch (global::System.Text.Json.JsonException ex)
        {
            throw new FormatException("teammate save is malformed", ex);
        }
        throw new FormatException("teammate save is malformed");
    }
}
}
