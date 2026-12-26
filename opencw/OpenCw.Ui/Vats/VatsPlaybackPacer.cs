namespace OpenCommonwealth.Services.Ui.Vats
{
using global::System;
using global::OpenCommonwealth.Core;

public static class VatsIniSettings
{
    public const string Section = "VATS";

    public static double? Number(Fo4IniDocument ini, Func<string, double?> engineDefault, string key) =>
        ini.TryGetDouble(Section, key, out var user) ? user : engineDefault(key + ":" + Section);
}

public interface IVatsPlaybackActor
{
    bool CanTarget(string targetId);

    bool NeedsReload { get; }

    bool StartReload();

    bool Reloading { get; }

    void AdvanceWeapon(double seconds);

    double AttackSeconds => 0;
}

public interface IVatsPlaybackCamera
{
    void Begin(int index);

    void Advance(double seconds);

    bool MayFire { get; }

    void Fired(bool skipped);

    bool Retired { get; }

    double WorldMultiplier => 1;

    double PlayerMultiplier => 1;
}

public sealed class VatsPlaybackPacer
{
    // Constraint: a non-zero run interval keeps the playback open after the last shot until the pacer steps it again.
    public const double Interval = double.Epsilon;

    private readonly VatsMenuModel _model;
    private readonly IVatsPlaybackActor _actor;
    private readonly Action<double> _run;
    private readonly double? _reloadTimeout;
    private readonly double _minimumAttack;
    private readonly IVatsPlaybackCamera? _camera;
    private readonly VatsTimeScale? _time;
    private double _world = 1;
    private int _filmed = -1;
    private int _seen;
    private double _attack;
    private int _prepared = -1;
    private bool _reloading;
    private bool _aborting;
    private double _reloadSeconds;
    private double _held;

    public VatsPlaybackPacer(VatsMenuModel model, IVatsPlaybackActor actor, Action<double> run, double? reloadTimeout = null, double? minimumAttackSeconds = null, IVatsPlaybackCamera? camera = null, VatsTimeScale? time = null)
    {
        _time = time;
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(run);
        _model = model;
        _actor = actor;
        _run = run;
        _reloadTimeout = reloadTimeout is > 0 and var limit && double.IsFinite(limit) ? limit : null;
        _minimumAttack = Seconds(minimumAttackSeconds ?? 0);
        _camera = camera;
        model.PlaybackAbortRequested += () => _aborting = true;
        model.CriticalRequested += () => { if (_filmed == _model.Shots.Count) _filmed = -1; };
    }

    public static Func<double> RollAtQueue(VatsMenuModel model, Func<double> source)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(source);
        var rolls = Array.Empty<double>();
        model.Accepted += queue => rolls = queue.Select(_ => source()).ToArray();
        return () => model.Shots.Count < rolls.Length ? rolls[model.Shots.Count] : source();
    }

    public bool Reloading => _reloading;

    public void Tick(double seconds)
    {
        if (_model.Phase != VatsPhase.Playback || !double.IsFinite(seconds) || seconds < 0) return;
        Step(seconds / _world);
        if (_time is null) return;
        var world = _model.Phase == VatsPhase.Playback ? _camera?.WorldMultiplier ?? 1 : 1;
        if (world == _world) return;
        _world = world;
        if (world == 1) _time.Restore();
        else _time.Set(world);
    }

    private void Step(double seconds)
    {
        _camera?.Advance(seconds);
        var player = seconds * (_camera?.PlayerMultiplier ?? 1);
        _actor.AdvanceWeapon(player);
        var index = _model.Shots.Count;
        if (index != _seen)
        {
            _seen = index;
            var skipped = _model.Shots[index - 1].Result == VatsShotResult.Skipped;
            _attack = skipped ? 0 : Math.Max(_minimumAttack, Seconds(_actor.AttackSeconds));
            if (_filmed == index - 1) _camera?.Fired(skipped);
        }
        _attack -= player;
        if (_attack > 0 || Filming(index) || (!_aborting && index < _model.Queue.Count && (Holding(index, seconds) || Waiting(index))))
        {
            _held += seconds;
            return;
        }
        var elapsed = seconds + _held;
        _held = 0;
        _run(elapsed);
    }

    private bool Filming(int index) => _filmed >= 0 && _filmed == index - 1 && _camera is { Retired: false };

    private bool Waiting(int index)
    {
        if (_camera is null || !_actor.CanTarget(_model.Queue[index].TargetId)) return false;
        if (_filmed != index)
        {
            _filmed = index;
            _camera.Begin(index);
        }
        return !_camera.MayFire;
    }

    private static double Seconds(double value) => double.IsFinite(value) && value > 0 ? value : 0;

    private bool Holding(int index, double seconds)
    {
        if (index != _prepared)
        {
            _prepared = index;
            _reloadSeconds = 0;
            _reloading = _actor.CanTarget(_model.Queue[index].TargetId) && (_actor.Reloading || _actor.NeedsReload);
        }
        else if (_reloading)
        {
            _reloadSeconds += seconds;
        }
        if (!_reloading) return false;
        if (_actor.NeedsReload) _actor.StartReload();
        _reloading = (_actor.Reloading || _actor.NeedsReload) && !(_reloadSeconds >= _reloadTimeout);
        return _reloading;
    }
}
}
