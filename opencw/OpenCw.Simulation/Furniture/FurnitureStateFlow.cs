using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services;

public enum FurnitureUse { None, Sit, Lay, Lean, Workbench }

public sealed record FurnitureMarker(int Index, FurnitureUse Pose, uint EntryPoints, bool Enabled);

public sealed class FurnitureOccupancy
{
    public static FurnitureOccupancy Shared { get; } = new();

    private readonly Dictionary<(ulong Furniture, int Slot), ulong> _held = new();
    private readonly Dictionary<ulong, (ulong Furniture, Action Exit)> _exits = new();
    private readonly Dictionary<ulong, Action> _syncs = new();

    public bool IsFree(ulong furniture, int slot, ulong asker) =>
        !_held.TryGetValue((furniture, slot), out var holder) || holder == asker;

    public bool TryReserve(ulong furniture, int slot, ulong occupant, Action? exit = null)
    {
        if (!IsFree(furniture, slot, occupant))
            return false;
        Release(occupant);
        _held[(furniture, slot)] = occupant;
        if (exit is not null)
            _exits[occupant] = (furniture, exit);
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
        var joined = new List<Action>(Math.Max(0, slots));
        for (int slot = 0; slot < slots; slot++)
        {
            if (_held.TryGetValue((furniture, slot), out var holder) && _syncs.TryGetValue(holder, out var other))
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
            State = FurnitureState.Posed;
        else if (State == FurnitureState.Posed)
            _syncing = false;
        else if (State == FurnitureState.Exiting)
            State = FurnitureState.None;
    }

    public void RequestExit(bool quick)
    {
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
