using System;
using System.Numerics;

namespace OpenCommonwealth.Services.Combat;

public sealed record CombatMemoryRules
{
    public required float KnownSeconds { get; init; }
    public required float KnownDistance { get; init; }
    public required float LostSeconds { get; init; }
    public required float RemoveSeconds { get; init; }
    public required float FleeingRemoveSeconds { get; init; }
    public required float CheckDistance { get; init; }
    public required float StateExpireSeconds { get; init; }
}

public enum CombatMemoryState { Untracked, Tracked, Lost, Dropped }

public sealed class CombatTargetMemory
{
    private readonly CombatMemoryRules _rules;
    private Vector3 _detectedAt;
    private double _detectedTime;
    private double _knownTime;
    private double _newest;
    private bool _seeing;

    public CombatTargetMemory(CombatMemoryRules rules, Vector3 position, double now)
    {
        _rules = rules;
        _detectedAt = LastKnownPosition = position;
        _detectedTime = _knownTime = _newest = now;
    }

    public Vector3 LastKnownPosition { get; private set; }
    public bool Known { get; private set; }
    public bool Lost { get; private set; }
    public double UpdatedAt => _newest;

    public void Detect(Vector3 position, double now)
    {
        _detectedAt = LastKnownPosition = position;
        _detectedTime = _knownTime = _newest = now;
        _seeing = true;
        Known = true;
        Lost = false;
    }

    public void Report(Vector3 position, double now)
    {
        LastKnownPosition = position;
        _knownTime = _newest = now;
    }

    public void Update(Vector3 observer, Vector3 target, bool sees, double now)
    {
        if (sees)
        {
            Detect(target, now);
            return;
        }
        if (_seeing)
        {
            _seeing = false;
            Report(target, now);
            Lost = true;
        }
        if (Known)
        {
            if (now - _detectedTime <= _rules.KnownSeconds && Vector3.Distance(target, _detectedAt) <= _rules.KnownDistance)
                Report(target, now);
            else
                Known = false;
        }
        if (!Known && !Lost && (now - _knownTime > _rules.LostSeconds || Vector3.Distance(observer, LastKnownPosition) <= _rules.CheckDistance))
            Lost = true;
    }

    public CombatMemoryState State(double now, bool fleeing)
    {
        if (Known || !Lost) return CombatMemoryState.Tracked;
        float limit = fleeing ? Math.Min(_rules.FleeingRemoveSeconds, _rules.RemoveSeconds) : _rules.RemoveSeconds;
        return now - _newest > limit ? CombatMemoryState.Dropped : CombatMemoryState.Lost;
    }
}
