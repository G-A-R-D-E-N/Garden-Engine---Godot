namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::OpenCommonwealth.Core;

public sealed class TapOrHold
{
    private readonly double? _delaySeconds;
    private double? _since;
    private bool _held;

    public TapOrHold(double? delaySeconds) => _delaySeconds = delaySeconds;

    private static double? _sessionReloadDelay;

    public static TapOrHold Reload() => new(_sessionReloadDelay ??= ThrowHold.SessionDelay("fReloadReadyDelay"));

    public (bool Tap, bool Hold) Poll(bool down, double nowSeconds)
    {
        if (_delaySeconds is not { } delay)
        {
            var pressed = down && _since is null;
            _since = down ? nowSeconds : null;
            return (pressed, false);
        }
        if (down)
        {
            _since ??= nowSeconds;
            if (_held || nowSeconds - _since < delay) return default;
            _held = true;
            return (false, true);
        }
        var tap = _since is not null && !_held;
        Reset();
        return (tap, false);
    }

    public void Reset()
    {
        _since = null;
        _held = false;
    }
}

public sealed class ThrowHold
{
    private double _held;
    private double _rawHeld;
    private double _cooldown;
    private object? _item;

    public ThrowHold(double? delaySeconds) => DelaySeconds = delaySeconds;

    public double? DelaySeconds { get; }

    public bool Armed => DelaySeconds is { } delay && _held > 0 && _held >= delay;

    public bool HoldExceeded => DelaySeconds is { } delay && _rawHeld > 0 && _rawHeld >= delay;

    private static readonly Lazy<Fo4IniDocument> SessionIni = new(() => Fo4IniService.Instance.LoadLayered(Fo4IniPaths.DefaultDirectory()));
    private static double? _sessionDelay;

    public static double? UserDelay() => _sessionDelay ??= SessionDelay("fThrowDelay");

    internal static double? SessionDelay(string setting) =>
        DelayFrom(SessionIni.Value, global::OpenCommonwealth.Services.EngineDefaultSettings.Number, setting);

    public static double? DelayFrom(Fo4IniDocument ini, Func<string, double?>? engineDefault = null, string setting = "fThrowDelay") =>
        Valid(ini.TryGetDouble("Controls", setting, out var seconds) ? seconds : null) ?? Valid(engineDefault?.Invoke(setting + ":Controls"));

    private static double? Valid(double? seconds) => seconds is { } value && double.IsFinite(value) && value >= 0 ? value : null;

    public bool Tick(bool held, bool released, double dt, object? item = null, bool canArm = true)
    {
        if (!Equals(item, _item)) _held = 0;
        _item = item;
        _cooldown = Math.Max(0, _cooldown - dt);
        if (released)
        {
            var thrown = Armed;
            _held = 0;
            _rawHeld = 0;
            return thrown;
        }
        _rawHeld = held ? _rawHeld + dt : 0;
        _held = held && canArm && _cooldown <= 0 ? _held + dt : 0;
        return false;
    }

    public void Cool(double seconds) => _cooldown = seconds;

    public void Reset()
    {
        _held = 0;
        _rawHeld = 0;
    }
}

public sealed class SharedBashThrowGesture
{
    private bool _held;
    private bool _sawBash;

    public (bool ThrowableHeld, bool ThrowableReleased, bool WantBash) Poll(bool bashDown, bool throwDown)
    {
        var held = bashDown || throwDown;
        if (bashDown) _sawBash = true;
        if (held)
        {
            _held = true;
            return (true, false, false);
        }
        var released = _held;
        var wantBash = released && _sawBash;
        _held = false;
        _sawBash = false;
        return (false, released, wantBash);
    }

    public void Reset()
    {
        _held = false;
        _sawBash = false;
    }
}
}
