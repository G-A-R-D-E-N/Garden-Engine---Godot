using System;

namespace OpenCommonwealth.Services.Ui.Hud;

public enum VehicleGear
{
    Park,
    Reverse,
    Neutral,
    Drive,
}

public enum VehicleDomain
{
    Car,
    Bus,
    Tank,
    Train,
    Plane,
    Vtol,
    Airship,
    Boat,
}

public sealed record VehicleTelemetry(
    string DisplayName,
    double SpeedMph,
    double MaxSpeedMph,
    double ReactorOutput,
    VehicleGear Gear,
    bool HasCore,
    double CoreCharge,
    int CoreMinutesRemaining,
    double HullIntegrity,
    bool HeadlightsOn,
    bool HandbrakeOn,
    string RadioStation,
    string WarningText = "",
    VehicleDomain Domain = VehicleDomain.Car,
    double AltitudeFeet = 0,
    double PitchDegrees = 0,
    double RollDegrees = 0,
    double HeadingDegrees = 0,
    double VerticalSpeedFpm = 0,
    double ThrottlePercent = 0);

public interface IVehicleSource
{
    VehicleTelemetry? Current { get; }
    string? ResolveBinding(string role);
}

public sealed class VehicleHudModel
{
    public const double FadeInSeconds = 0.3;
    public const double FadeOutSeconds = 0.2;
    public const double WarningFadeOutSeconds = 0.2;
    public const double WarnRepeatSeconds = 20;
    public const double PulseHz = 1.2;
    public const double PulseLowAlpha = 0.35;
    public const double LowCoreFraction = 0.15;
    public const double CriticalHullFraction = 0.25;
    public const double NeedleResponseHz = 8.0;
    public const string WarnCue = "ui.warn";

    public const string NoCoreWarning = "NO FUSION CORE";
    public const string LowCoreWarning = "FUSION CORE LOW";
    public const string CriticalHullWarning = "REACTOR CRITICAL — EVACUATE";
    public const string StallWarningText = "STALL — NOSE DOWN";

    private sealed record View(
        string DisplayName,
        double SpeedMph,
        double MaxSpeedMph,
        double ReactorOutput,
        VehicleGear Gear,
        bool HasCore,
        double CoreCharge,
        int CoreMinutesRemaining,
        double HullIntegrity,
        bool HeadlightsOn,
        bool HandbrakeOn,
        string RadioStation,
        string Warning,
        VehicleDomain Domain,
        double AltitudeFeet,
        double PitchDegrees,
        double RollDegrees,
        double HeadingDegrees,
        double VerticalSpeedFpm,
        double ThrottlePercent)
    {
        public bool ReactorCritical => HullIntegrity <= CriticalHullFraction;

        public bool CoreLow => HasCore && CoreCharge <= LowCoreFraction;

        public bool StallWarning => Domain == VehicleDomain.Plane && AltitudeFeet > 25 && SpeedMph < 35;

        public bool WarningActive => !HasCore || CoreLow || ReactorCritical || StallWarning;

        public bool SameAs(View other) =>
            DisplayName == other.DisplayName
            && SpeedMph == other.SpeedMph
            && MaxSpeedMph == other.MaxSpeedMph
            && ReactorOutput == other.ReactorOutput
            && Gear == other.Gear
            && HasCore == other.HasCore
            && CoreCharge == other.CoreCharge
            && CoreMinutesRemaining == other.CoreMinutesRemaining
            && HullIntegrity == other.HullIntegrity
            && HeadlightsOn == other.HeadlightsOn
            && HandbrakeOn == other.HandbrakeOn
            && RadioStation == other.RadioStation
            && Warning == other.Warning
            && Domain == other.Domain
            && AltitudeFeet == other.AltitudeFeet
            && PitchDegrees == other.PitchDegrees
            && RollDegrees == other.RollDegrees
            && HeadingDegrees == other.HeadingDegrees
            && VerticalSpeedFpm == other.VerticalSpeedFpm
            && ThrottlePercent == other.ThrottlePercent;
    }

    private View? _view;
    private Func<string, string?>? _resolver;
    private IVehicleSource? _resolverOwner;
    private double _alpha;
    private double _displayedMph;
    private double _displayedReactorOutput;
    private double _displayedAltitudeFeet;
    private double _warnFade;
    private double _pulseClock;
    private double _repeatClock;
    private bool _warnActive;

    public event Action<string>? SoundRequested;

    public bool Visible { get; private set; }

    public double Alpha => _alpha;

    public string DisplayName => _view?.DisplayName ?? "";

    public double TargetMph => _view?.SpeedMph ?? 0;

    public double DisplayedMph => _displayedMph;

    public double MaxSpeedMph => _view?.MaxSpeedMph ?? 0;

    public double ReactorOutput => _view?.ReactorOutput ?? 0;

    public double DisplayedReactorOutput => _displayedReactorOutput;

    public VehicleGear Gear => _view?.Gear ?? VehicleGear.Park;

    public bool HasCore => _view?.HasCore ?? false;

    public bool NoCore => _view is { HasCore: false };

    public double CoreFill => _view is { HasCore: true } v ? v.CoreCharge : 0;

    public int CorePercent => (int)Math.Round(CoreFill * 100, MidpointRounding.AwayFromZero);

    public string CoreMinutesText => _view is { HasCore: true, CoreMinutesRemaining: >= 0 } v ? $"{v.CoreMinutesRemaining} min" : "";

    public double HullIntegrity => _view?.HullIntegrity ?? 0;

    public bool ReactorCritical => _view?.ReactorCritical ?? false;

    public bool HeadlightsOn => _view?.HeadlightsOn ?? false;

    public bool HandbrakeOn => _view?.HandbrakeOn ?? false;

    public string RadioStation => _view?.RadioStation ?? "";

    public VehicleDomain Domain => _view?.Domain ?? VehicleDomain.Car;

    public bool IsAirborne => Domain is VehicleDomain.Plane or VehicleDomain.Vtol or VehicleDomain.Airship;

    public double AltitudeFeet => _view?.AltitudeFeet ?? 0;

    public double DisplayedAltitudeFeet => _displayedAltitudeFeet;

    public double PitchDegrees => _view?.PitchDegrees ?? 0;

    public double RollDegrees => _view?.RollDegrees ?? 0;

    public double HeadingDegrees => _view?.HeadingDegrees ?? 0;

    public double VerticalSpeedFpm => _view?.VerticalSpeedFpm ?? 0;

    public double ThrottlePercent => _view?.ThrottlePercent ?? 0;

    public bool StallWarning => Domain == VehicleDomain.Plane && AltitudeFeet > 25 && TargetMph < 35;

    public bool WarningActive => _warnActive;

    public bool WarningVisible => _view is not null && _warnFade > 0;

    public double WarningAlpha => !WarningVisible ? 0
        : _warnFade * _alpha * (PulseLowAlpha + (1 - PulseLowAlpha) * (0.5 + 0.5 * Math.Cos(2 * Math.PI * PulseHz * _pulseClock)));

    public string WarningText
    {
        get
        {
            if (_view is null) return "";
            if (_view.Warning.Length > 0) return _view.Warning;
            if (_view.ReactorCritical) return CriticalHullWarning;
            if (_view.StallWarning) return StallWarningText;
            if (!_view.HasCore) return NoCoreWarning;
            if (_view.CoreLow) return LowCoreWarning;
            return "";
        }
    }

    public string? ResolveBinding(string role) => _resolver?.Invoke(role);

    public void SetBindingResolver(Func<string, string?>? resolver)
    {
        _resolver = resolver;
        _resolverOwner = null;
    }

    public void Sync(IVehicleSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!ReferenceEquals(_resolverOwner, source))
        {
            _resolverOwner = source;
            _resolver = source.ResolveBinding;
        }
        Apply(source.Current);
    }

    public void Apply(VehicleTelemetry? state)
    {
        if (state is null)
        {
            Visible = false;
            _warnActive = false;
            _warnFade = 0;
            return;
        }
        var next = Normalise(state);
        if (Visible && _view is not null && next.SameAs(_view)) return;
        _view = next;
        Visible = true;
        SetWarning(next.WarningActive);
    }

    public void Tick(double dt)
    {
        if (!(dt > 0) || !double.IsFinite(dt)) return;
        _alpha = Visible ? Math.Min(1, _alpha + dt / FadeInSeconds) : Math.Max(0, _alpha - dt / FadeOutSeconds);

        double blend = 1.0 - Math.Exp(-NeedleResponseHz * dt);
        _displayedMph += (TargetMph - _displayedMph) * blend;
        _displayedReactorOutput += (ReactorOutput - _displayedReactorOutput) * blend;
        _displayedAltitudeFeet += (AltitudeFeet - _displayedAltitudeFeet) * blend;

        if (!_warnActive)
        {
            _warnFade = Math.Max(0, _warnFade - dt / WarningFadeOutSeconds);
            return;
        }
        _pulseClock = (_pulseClock + dt) % (1 / PulseHz);
        _repeatClock += dt;
        if (_repeatClock < WarnRepeatSeconds - 1e-9) return;
        _repeatClock %= WarnRepeatSeconds;
        SoundRequested?.Invoke(WarnCue);
    }

    private void SetWarning(bool active)
    {
        if (!active)
        {
            _warnActive = false;
            return;
        }
        if (_warnActive) return;
        _warnActive = true;
        _warnFade = 1;
        _pulseClock = 0;
        _repeatClock = 0;
        SoundRequested?.Invoke(WarnCue);
    }

    private static View Normalise(VehicleTelemetry state)
    {
        double maxSpeed = double.IsFinite(state.MaxSpeedMph) ? Math.Max(0, state.MaxSpeedMph) : 0;
        double speed = double.IsFinite(state.SpeedMph) ? Math.Max(0, state.SpeedMph) : 0;
        if (maxSpeed > 0) speed = Math.Min(speed, maxSpeed);

        bool hasCore = state.HasCore;
        double coreCharge = hasCore ? Clamp01(state.CoreCharge) : 0;
        double reactor = Clamp01(state.ReactorOutput);
        double hull = Clamp01(state.HullIntegrity);

        double altitudeFeet = double.IsFinite(state.AltitudeFeet) ? Math.Max(0, state.AltitudeFeet) : 0;
        double pitchDegrees = double.IsFinite(state.PitchDegrees) ? Math.Clamp(state.PitchDegrees, -90, 90) : 0;
        double rollDegrees = double.IsFinite(state.RollDegrees) ? Math.Clamp(state.RollDegrees, -180, 180) : 0;
        double headingDegrees = double.IsFinite(state.HeadingDegrees)
            ? ((state.HeadingDegrees % 360) + 360) % 360
            : 0;
        double verticalSpeedFpm = double.IsFinite(state.VerticalSpeedFpm) ? state.VerticalSpeedFpm : 0;
        double throttlePercent = double.IsFinite(state.ThrottlePercent) ? Math.Clamp(state.ThrottlePercent, 0, 100) : 0;

        return new View(
            state.DisplayName ?? "",
            speed,
            maxSpeed,
            reactor,
            state.Gear,
            hasCore,
            coreCharge,
            state.CoreMinutesRemaining,
            hull,
            state.HeadlightsOn,
            state.HandbrakeOn,
            state.RadioStation ?? "",
            state.WarningText ?? "",
            state.Domain,
            altitudeFeet,
            pitchDegrees,
            rollDegrees,
            headingDegrees,
            verticalSpeedFpm,
            throttlePercent);
    }

    private static double Clamp01(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
}
