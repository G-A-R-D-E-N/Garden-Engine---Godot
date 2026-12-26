using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Combat;

public sealed record VatsShotTimings(double CommandIntro, double MinTime, double IntroMelee, double IntroHit, double IntroMiss, double HitSeconds)
{
    public static VatsShotTimings? Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        double? Setting(string name) => GmstSettings.FloatOrNull(reader, name);
        return Setting("fVATSCommandIntroTime") is { } command && Setting("fVATSCameraMinTime") is { } min
            && Setting("fVATSCameraIntroMeleeSec") is { } melee && Setting("fVATSCameraIntroShootHitSec") is { } hit
            && Setting("fVATSCameraIntroShootMissSec") is { } miss && Setting("fVATSCameraHitSec") is { } hitSeconds
            ? new VatsShotTimings(command, min, melee, hit, miss, hitSeconds)
            : null;
    }
}

public sealed record VatsShotAction(bool Melee, bool Hit, double AttackSeconds, double MinimumSeconds = 0);

public sealed class VatsShotTimeline
{
    private readonly IReadOnlyList<CameraShot> _shots;
    private readonly VatsShotTimings _timings;
    private readonly double[]? _cuts;
    private readonly double _fireDelay;
    private double _actionSeconds;
    private bool _fired;
    private int _index;

    public VatsShotTimeline(IReadOnlyList<CameraShot> shots, bool dynamicTiming, VatsShotTimings timings, VatsShotAction action)
    {
        ArgumentNullException.ThrowIfNull(shots);
        ArgumentNullException.ThrowIfNull(timings);
        ArgumentNullException.ThrowIfNull(action);
        // Constraint: a VATS shot has no projectile in flight yet, so a fly shot has nothing to follow.
        _shots = shots.Where(shot => shot.Action != CameraShotAction.Fly).ToArray();
        _timings = timings;
        Retired = _shots.Count == 0;
        if (!dynamicTiming) return;
        _cuts = new double[_shots.Count];
        for (var i = 0; i < _shots.Count; i++)
        {
            var rate = _shots[i].PlayerTimeMultiplier is > 0 and var player ? player : 1;
            var attack = Math.Max(action.MinimumSeconds, action.AttackSeconds / rate);
            var intro = Intro(_shots[i], action);
            _cuts[i] = i + 1 < _shots.Count && _shots[i + 1] is { MaxTime: not 0, Action: not CameraShotAction.Zoom } next
                ? Math.Max(0, intro + next.MaxTime)
                : intro + attack + Math.Max(0, _shots[i].MinTime - intro - attack);
        }
        if (_shots.Count > 0) _fireDelay = Intro(_shots[0], action);
    }

    public CameraShot? Shot => _index < _shots.Count ? _shots[_index] : null;

    public double ShotSeconds { get; private set; }

    public bool Retired { get; private set; }

    public bool MayFire => Retired || _actionSeconds >= _fireDelay;

    public void Fired() => _fired = true;

    public void Advance(double seconds)
    {
        if (Retired || !double.IsFinite(seconds) || seconds <= 0) return;
        _actionSeconds += seconds;
        var step = Math.Min(seconds, _actionSeconds - _timings.CommandIntro);
        if (step <= 0) return;
        ShotSeconds += step;
        var shot = _shots[_index];
        if (_cuts is not null)
        {
            if (ShotSeconds >= _cuts[_index]) Next();
            return;
        }
        var minimum = ShotSeconds >= Math.Max(shot.MinTime, _timings.MinTime);
        if ((shot.MaxTime > 0 && ShotSeconds >= shot.MaxTime) || (minimum && _fired && shot.Action == CameraShotAction.Shoot && _index + 1 < _shots.Count))
            Next();
        else if (minimum && _fired)
            Retired = true;
    }

    private double Intro(CameraShot shot, VatsShotAction action) => shot.Action switch
    {
        CameraShotAction.Shoot => Math.Max(0, (action.Melee ? _timings.IntroMelee : action.Hit ? _timings.IntroHit : _timings.IntroMiss) + shot.MaxTime),
        CameraShotAction.Hit => _timings.HitSeconds,
        _ => 0,
    };

    private void Next()
    {
        ShotSeconds = 0;
        if (++_index >= _shots.Count) Retired = true;
    }
}
