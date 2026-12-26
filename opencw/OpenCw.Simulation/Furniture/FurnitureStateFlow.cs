using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services;

public enum FurnitureUse { None, Sit, Lay, Lean, Workbench }

public sealed record FurnitureMarker(int Index, FurnitureUse Pose, uint EntryPoints, bool Enabled);

public readonly record struct FurnitureLoadActor(ulong Occupant, int PreferredSlot, Action? Exit = null, Action? RagdollDetach = null);

public readonly record struct FurnitureLoadAssignment(ulong Occupant, int AssignedSlot);

public sealed class FurnitureOccupancy
{
    public static FurnitureOccupancy Shared { get; } = new();

    private readonly Dictionary<(ulong Furniture, int Slot), ulong> _held = new();
    private readonly Dictionary<ulong, (ulong Furniture, Action Exit)> _exits = new();
    private readonly Dictionary<ulong, (ulong Furniture, Action Detach)> _ragdollDetaches = new();
    private readonly Dictionary<ulong, Action> _syncs = new();

    public ulong? FurnitureOf(ulong occupant)
    {
        foreach (var pair in _held)
            if (pair.Value == occupant) return pair.Key.Furniture;
        return null;
    }

    public bool IsFree(ulong furniture, int slot, ulong asker) =>
        !_held.TryGetValue((furniture, slot), out var holder) || holder == asker;

    public bool IsMarkerOccupied(ulong furniture, int slot) =>
        _held.ContainsKey((furniture, slot));

    public IReadOnlyList<int> OccupiedSlots(ulong furniture)
    {
        var slots = new List<int>();
        foreach (var key in _held.Keys)
        {
            if (key.Furniture == furniture) slots.Add(key.Slot);
        }
        slots.Sort();
        return slots;
    }

    public IReadOnlyList<FurnitureLoadAssignment> ReconcileLoad(
        ulong furniture,
        IReadOnlyList<FurnitureLoadActor> actors,
        IReadOnlyList<int> availableSlots)
    {
        var results = new List<FurnitureLoadAssignment>(actors.Count);
        var availableSet = new HashSet<int>(availableSlots);
        var occupied = new HashSet<int>();
        foreach (var key in _held.Keys)
        {
            if (key.Furniture == furniture) occupied.Add(key.Slot);
        }

        for (int i = 0; i < actors.Count; i++)
        {
            var actor = actors[i];
            int chosen = -1;
            if (actor.PreferredSlot >= 0
                && availableSet.Contains(actor.PreferredSlot)
                && !occupied.Contains(actor.PreferredSlot))
            {
                chosen = actor.PreferredSlot;
            }
            else
            {
                for (int s = 0; s < availableSlots.Count; s++)
                {
                    int candidate = availableSlots[s];
                    if (candidate >= 0 && !occupied.Contains(candidate))
                    {
                        chosen = candidate;
                        break;
                    }
                }
            }

            if (chosen >= 0 && TryReserve(furniture, chosen, actor.Occupant, actor.Exit, actor.RagdollDetach))
            {
                occupied.Add(chosen);
                results.Add(new FurnitureLoadAssignment(actor.Occupant, chosen));
            }
            else
            {
                results.Add(new FurnitureLoadAssignment(actor.Occupant, -1));
            }
        }
        return results;
    }

    public ulong? DetachForRagdoll(ulong occupant)
    {
        ulong? furniture = FurnitureOf(occupant);
        Action? detach = null;
        if (_ragdollDetaches.TryGetValue(occupant, out var detachEntry))
        {
            furniture ??= detachEntry.Furniture;
            detach = detachEntry.Detach;
        }
        else if (_exits.TryGetValue(occupant, out var exitEntry))
        {
            furniture ??= exitEntry.Furniture;
        }
        if (furniture is null) return null;
        Release(occupant);
        detach?.Invoke();
        return furniture;
    }

    public bool IsHeld(ulong furniture)
    {
        foreach (var held in _held.Keys)
        {
            if (held.Furniture == furniture) return true;
        }
        foreach (var use in _exits.Values)
        {
            if (use.Furniture == furniture) return true;
        }
        return false;
    }

    public bool TryReserve(ulong furniture, int slot, ulong occupant, Action? exit = null, Action? ragdollDetach = null)
    {
        if (!IsFree(furniture, slot, occupant))
            return false;
        Release(occupant);
        _held[(furniture, slot)] = occupant;
        if (exit is not null)
            _exits[occupant] = (furniture, exit);
        if (ragdollDetach is not null)
            _ragdollDetaches[occupant] = (furniture, ragdollDetach);
        return true;
    }

    public void Track(ulong furniture, ulong occupant, Action exit)
    {
        Release(occupant);
        _exits[occupant] = (furniture, exit);
    }

    public void Evict(ulong furniture)
    {
        List<(ulong Occupant, Action? Exit)>? evicted = null;
        HashSet<ulong>? seen = null;
        foreach (var pair in _exits)
        {
            if (pair.Value.Furniture != furniture)
                continue;
            evicted ??= new List<(ulong, Action?)>();
            seen ??= new HashSet<ulong>();
            if (seen.Add(pair.Key))
                evicted.Add((pair.Key, pair.Value.Exit));
        }
        foreach (var pair in _held)
        {
            if (pair.Key.Furniture != furniture)
                continue;
            evicted ??= new List<(ulong, Action?)>();
            seen ??= new HashSet<ulong>();
            if (seen.Add(pair.Value))
                evicted.Add((pair.Value, null));
        }
        if (evicted is null)
            return;
        for (int i = 0; i < evicted.Count; i++)
            Release(evicted[i].Occupant);
        for (int i = 0; i < evicted.Count; i++)
            evicted[i].Exit?.Invoke();
    }

    public void JoinSync(ulong furniture, int slots, ulong occupant, Action sync)
    {
        _syncs[occupant] = sync;
        if (slots <= 0)
            return;
        var joined = new List<Action>(slots);
        foreach (var pair in _held)
        {
            if (pair.Key.Furniture == furniture && _syncs.TryGetValue(pair.Value, out var other))
                joined.Add(other);
        }
        if (joined.Count != slots)
            return;
        for (int i = 0; i < joined.Count; i++)
            joined[i]();
    }

    public void Release(ulong occupant)
    {
        _exits.Remove(occupant);
        _ragdollDetaches.Remove(occupant);
        _syncs.Remove(occupant);
        List<(ulong Furniture, int Slot)>? keys = null;
        foreach (var pair in _held)
        {
            if (pair.Value != occupant)
                continue;
            keys ??= new List<(ulong, int)>();
            keys.Add(pair.Key);
        }
        if (keys is null)
            return;
        for (int i = 0; i < keys.Count; i++)
            _held.Remove(keys[i]);
    }

    public int HeldBy(ulong occupant)
    {
        int count = 0;
        foreach (var holder in _held.Values)
        {
            if (holder == occupant)
                count++;
        }
        return count;
    }

    public int Count => _held.Count;
}

public enum FurnitureState { None, Entering, Posed, Exiting }

public sealed class FurnitureSequence
{
    private FurnitureClips _clips = new(null, null, null, null);
    private string? _exit;
    private bool _syncing;

    public FurnitureState State { get; private set; }

    public string? Current
    {
        get
        {
            if (State == FurnitureState.Entering)
                return _clips.Enter;
            if (State == FurnitureState.Posed)
                return _syncing ? _clips.Sync : _clips.Pose;
            if (State == FurnitureState.Exiting)
                return _exit;
            return null;
        }
    }

    public bool Loop => State == FurnitureState.Posed && !_syncing;

    public void Begin(FurnitureClips clips, bool skipEnter = false)
    {
        if (State != FurnitureState.None)
            return;
        _clips = clips;
        _exit = null;
        _syncing = false;
        if (!skipEnter && clips.Enter is not null)
            State = FurnitureState.Entering;
        else
            State = clips.Pose is not null ? FurnitureState.Posed : FurnitureState.None;
    }

    public bool StartSync()
    {
        if (State != FurnitureState.Posed || _syncing || _clips.Sync is null)
            return false;
        return _syncing = true;
    }

    public void Finished()
    {
        if (State == FurnitureState.Entering)
        {
            if (_clips.Pose is not null)
                State = FurnitureState.Posed;
            else if (_clips.Exit is not null)
            {
                _exit = _clips.Exit;
                State = FurnitureState.Exiting;
            }
            else
                State = FurnitureState.None;
        }
        else if (State == FurnitureState.Posed)
            _syncing = false;
        else if (State == FurnitureState.Exiting)
            State = FurnitureState.None;
    }

    public void RequestExit(bool quick)
    {
        if (State == FurnitureState.Exiting)
        {
            if (quick && _clips.QuickExit is { } quickExit && _exit != quickExit)
                _exit = quickExit;
            return;
        }
        if (State is not (FurnitureState.Entering or FurnitureState.Posed))
            return;
        _syncing = false;
        _exit = quick ? (_clips.QuickExit ?? _clips.Exit) : (_clips.Exit ?? _clips.QuickExit);
        State = _exit is null ? FurnitureState.None : FurnitureState.Exiting;
    }
}

public enum SeatTick { Idle, Complete, Abort }

public sealed class PlayerSeatFlow
{
    private bool _leaving;

    public void Begin() => _leaving = false;

    public bool Hold(FurnitureState state, Func<FurnitureState> requestExit)
    {
        if (state is FurnitureState.Entering or FurnitureState.Posed)
            state = requestExit();
        _leaving = state == FurnitureState.Exiting;
        return _leaving;
    }

    public SeatTick Tick(FurnitureState state, bool seated)
    {
        if (state == FurnitureState.None)
        {
            bool done = _leaving;
            _leaving = false;
            return done ? SeatTick.Complete : SeatTick.Idle;
        }
        if (seated)
            return SeatTick.Idle;
        _leaving = false;
        return SeatTick.Abort;
    }
}
