namespace OpenCommonwealth.Services.Papyrus.Actors
{
using System;
using System.Collections.Generic;
using System.Linq;
using Radicle.Interop;
public enum FurnitureActorState
{
    None,
    Entering,
    InFurniture,
    Exiting,
}

public readonly record struct FurnitureSeat(int Slot, FurnitureMarkerSides Sides, FurnitureAnimType Animation, FormKey? Keyword);

public sealed record FurnitureClipSet(string? Enter, string? Pose, string? Exit, string? QuickExit)
{
    public static readonly FurnitureClipSet None = new(null, null, null, null);

    public bool HasEnter => !string.IsNullOrWhiteSpace(Enter);

    public bool HasPose => !string.IsNullOrWhiteSpace(Pose);

    public bool HasExit => !string.IsNullOrWhiteSpace(Exit) || !string.IsNullOrWhiteSpace(QuickExit);

    public IEnumerable<string> Entries()
    {
        if (HasEnter) yield return Enter!;
        if (HasPose) yield return Pose!;
        if (!string.IsNullOrWhiteSpace(Exit)) yield return Exit!;
        if (!string.IsNullOrWhiteSpace(QuickExit)) yield return QuickExit!;
    }
}

public sealed record FurnitureDefinition(string FormKey, IReadOnlyList<FurnitureSeat> Seats, bool Sleep, bool PowerArmor)
{
    public const int InteractionPointBits = 22;

    public static FurnitureDefinition From(string formKey, FurnitureRecord typed, bool powerArmorKeyword = false)
    {
        ArgumentNullException.ThrowIfNull(typed);
        var seats = new List<FurnitureSeat>();
        var count = Math.Max(typed.MarkerParams.Count, typed.EntryPoints.Count);
        for (var slot = 0; slot < count; slot++)
        {
            if (typed.MarkerFlags is { } flags && (slot >= InteractionPointBits || (flags & (1u << slot)) == 0)) continue;
            var animation = slot < typed.EntryPoints.Count ? typed.EntryPoints[slot].Animation : FurnitureAnimType.None;
            var sides = slot < typed.MarkerParams.Count ? typed.MarkerParams[slot].Sides : FurnitureMarkerSides.None;
            FormKey? keyword = slot < typed.MarkerParams.Count ? typed.MarkerParams[slot].Keyword : null;
            foreach (var marker in typed.Markers)
                if (marker.Index == slot && marker.DisabledEntryPoints is { } disabled)
                    sides &= ~(FurnitureMarkerSides)(disabled & (ushort)(FurnitureEntryTypes.Front | FurnitureEntryTypes.Behind | FurnitureEntryTypes.Right | FurnitureEntryTypes.Left));
            seats.Add(new FurnitureSeat(slot, sides, animation, keyword));
        }
        return new FurnitureDefinition(formKey, seats, typed.IsSleepFurniture, powerArmorKeyword || typed.IsPowerArmor);
    }

    public FurnitureSeat? Seat(int slot)
    {
        foreach (var seat in Seats) if (seat.Slot == slot) return seat;
        return null;
    }
}

public readonly record struct FurniturePlacement(string FurnitureKey, int Slot, FurnitureAnimType Animation, FurnitureClipSet Clips)
{
    public static FurniturePlacement From(FurnitureDefinition definition, int slot, FurnitureClipSet clips)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(clips);
        return definition.Seat(slot) is { } seat
            ? new FurniturePlacement(definition.FormKey, slot, seat.Animation, clips)
            : throw new ArgumentOutOfRangeException(nameof(slot), slot, $"the furniture {definition.FormKey} has no enabled slot {slot}");
    }
}

public sealed record FurnitureTransition(string ActorKey, FurnitureActorState From, FurnitureActorState To, string Reason);

public sealed class ActorFurnitureStates
{
    public const int MaxActors = 256;
    public const int MaxTransitions = 1024;

    private sealed record Entry(FurniturePlacement Placement, FurnitureActorState State);

    private readonly Dictionary<string, Entry> _actors = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _slots = new(StringComparer.Ordinal);
    private readonly List<FurnitureTransition> _transitions = new();

    public event Action<FurnitureTransition>? Transitioned;

    public int Count => _actors.Count;

    public int OccupiedSlots => _slots.Count;

    public IReadOnlyList<FurnitureTransition> Transitions => _transitions;

    public FurnitureActorState StateOf(string? actorKey) =>
        actorKey is not null && _actors.TryGetValue(actorKey, out var entry) ? entry.State : FurnitureActorState.None;

    public FurniturePlacement? PlacementOf(string? actorKey) =>
        actorKey is not null && _actors.TryGetValue(actorKey, out var entry) ? entry.Placement : null;

    public string? OccupantOf(string furnitureKey, int slot) =>
        _slots.TryGetValue(SlotKey(furnitureKey, slot), out var actor) ? actor : null;

    public bool IsSlotFree(string furnitureKey, int slot) => !_slots.ContainsKey(SlotKey(furnitureKey, slot));

    public bool TryEnter(string actorKey, FurniturePlacement placement)
    {
        if (string.IsNullOrWhiteSpace(actorKey) || string.IsNullOrWhiteSpace(placement.FurnitureKey)) return false;
        if (placement.Slot < 0) return false;
        if (_actors.ContainsKey(actorKey) || !IsSlotFree(placement.FurnitureKey, placement.Slot)) return false;
        if (_actors.Count >= MaxActors) return false;
        _slots[SlotKey(placement.FurnitureKey, placement.Slot)] = actorKey;
        var next = placement.Clips.HasEnter ? FurnitureActorState.Entering : FurnitureActorState.InFurniture;
        _actors[actorKey] = new Entry(placement, next);
        Record(actorKey, FurnitureActorState.None, next,
            placement.Clips.HasEnter ? "the enter clip started" : "there is no enter clip, so the actor is posed at once");
        return true;
    }

    public bool ClipFinished(string? actorKey)
    {
        if (actorKey is null || !_actors.TryGetValue(actorKey, out var entry)) return false;
        switch (entry.State)
        {
            case FurnitureActorState.Entering:
                Set(actorKey, FurnitureActorState.InFurniture, "the enter clip finished");
                return true;
            case FurnitureActorState.Exiting:
                Remove(actorKey, "the exit clip finished");
                return true;
            default:
                return false;
        }
    }

    public bool TryExit(string? actorKey, bool quick = false)
    {
        if (actorKey is null || !_actors.TryGetValue(actorKey, out var entry)) return false;
        if (entry.State is not (FurnitureActorState.Entering or FurnitureActorState.InFurniture)) return false;
        var primary = quick ? entry.Placement.Clips.QuickExit : entry.Placement.Clips.Exit;
        var fallback = quick ? entry.Placement.Clips.Exit : entry.Placement.Clips.QuickExit;
        var exit = !string.IsNullOrWhiteSpace(primary) ? primary : !string.IsNullOrWhiteSpace(fallback) ? fallback : null;
        if (exit is null)
        {
            Remove(actorKey, "no exit clip is known, so the actor left at once");
            return true;
        }
        Set(actorKey, FurnitureActorState.Exiting, quick ? "the quick exit clip started" : "the exit clip started");
        return true;
    }

    public bool TryLeave(string? actorKey)
    {
        if (actorKey is null || !_actors.ContainsKey(actorKey)) return false;
        Remove(actorKey, "the actor was removed from furniture");
        return true;
    }

    public void Clear()
    {
        _actors.Clear();
        _slots.Clear();
    }

    private static string SlotKey(string furnitureKey, int slot) => $"{furnitureKey.ToLowerInvariant()}#{slot}";

    private void Set(string actorKey, FurnitureActorState next, string reason)
    {
        var entry = _actors[actorKey];
        _actors[actorKey] = entry with { State = next };
        Record(actorKey, entry.State, next, reason);
    }

    private void Remove(string actorKey, string reason)
    {
        var entry = _actors[actorKey];
        _actors.Remove(actorKey);
        _slots.Remove(SlotKey(entry.Placement.FurnitureKey, entry.Placement.Slot));
        Record(actorKey, entry.State, FurnitureActorState.None, reason);
    }

    private void Record(string actorKey, FurnitureActorState from, FurnitureActorState to, string reason)
    {
        var transition = new FurnitureTransition(actorKey, from, to, reason);
        if (_transitions.Count >= MaxTransitions) _transitions.RemoveAt(0);
        _transitions.Add(transition);
        Transitioned?.Invoke(transition);
    }
}
}
