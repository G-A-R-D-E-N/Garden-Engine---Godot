using System.Collections.Generic;
using System;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Services.Ui.Hud;

public sealed class HudState
{
    public const double DamageFlashSeconds = 0.6;
    public const double ObjectiveBannerSeconds = 6;
    public const double ActionPointsDimDelaySeconds = 2;
    public const double ActionPointsDimAlpha = 1.0;

    private readonly List<CompassMarker> _markers = new();
    private bool _healthKnown;
    private double _flashTime;
    private double _flashIntensity;
    private double _bannerTime;
    private double _apIdle;
    private int _droppedTicks;
    private bool _ticked;
    private CrosshairState _crosshair = CrosshairState.Default;
    private CrosshairState _crosshairFrom = CrosshairState.Default;
    private double _crosshairTransitionTime;
    private bool _crosshairTransitionActive;
    private readonly HashSet<int> _hideTokens = new();
    private bool _forceHidden;
    private int _lastHideToken;

    public HudSettings Settings { get; } = new();

    public HudInstruments Instruments { get; } = new();

    public PowerArmorHudModel PowerArmor { get; } = new();

    public PowerArmorDashState PowerArmorDash { get; private set; }

    public VehicleHudModel Vehicle { get; } = new();

    public ScopeOverlayModel Scope { get; } = new();

    public HudExperience Experience { get; } = new();

    public HudHitMarker Hit { get; } = new();

    public HudCrosshairSpread CrosshairSpread { get; } = new();

    public HudDirectionalHitIndicator DirectionalHits { get; } = new();

    public HudExplosiveIndicatorModel Explosives { get; } = new();

    public HudLocation Location { get; } = new();

    public ToastQueue? Toasts { get; set; }

    public SubtitleQueue? Subtitles { get; set; }

    public double SubtitleSize { get; set; } = 1;

    public QuickContainerModel? QuickContainer { get; set; }

    public FavouritesCrossState FavouritesCross { get; } = new();

    public SquadHudModel Squad { get; } = new();

    public SquadCommandWheelModel SquadWheel { get; } = new();

    public bool ArtDrawn { get; set; }

    public bool Hidden
    {
        get => _forceHidden || _hideTokens.Count > 0;
        set => _forceHidden = value;
    }

    public bool MenuOpen { get; set; }

    public bool PipBoyOpen { get; set; }

    public bool SleepWaitMenuOpen { get; set; }

    public bool WideSubtitleActive { get; set; }

    public bool FirstPerson { get; set; } = true;

    public string PromptMessage { get; set; } = "";

    public bool IsWideSubtitleActive => WideSubtitleActive || (Subtitles is { HasWideVisible: true } && IsShown(HudElement.Subtitles));
    public bool IsLongSubtitleActive => IsWideSubtitleActive || (Subtitles is { HasLongVisible: true } && IsShown(HudElement.Subtitles));

    public int CharGenHudMode { get; set; }

    public bool CharGenLimited => CharGenHudMode is 1 or 2;

    private bool _creatorOpen;

    // Requires: menus draw over the HUD, so messages move above them in the character creator and for a script tip in any menu.
    public bool ToastsOverMenu
    {
        get => !PipBoyOpen && (_creatorOpen || MenuOpen && CharGenHudMode != 3 && Toasts?.ShowsHelp == true);
        set => _creatorOpen = value;
    }

    public double HealthCurrent { get; private set; } = 1;
    public double HealthMax { get; private set; } = 1;
    public double ActionPoints { get; private set; } = 1;
    public double ActionPointsMax { get; private set; } = 1;
    public double Breath { get; private set; } = 1;
    public double BreathMax { get; private set; } = 1;
    public bool BreathVisible { get; private set; }
    public AmmoReadout Ammo { get; private set; }
    public double CompassHeading { get; private set; }
    public IReadOnlyList<CompassMarker> Markers => _markers;
    public string ObjectiveText { get; private set; } = "";
    public CrosshairState Crosshair
    {
        get => _crosshair;
        set
        {
            if (value == _crosshair)
                return;
            if (_ticked)
            {
                _crosshairFrom = _crosshair;
                _crosshairTransitionTime = 0;
                _crosshairTransitionActive = true;
            }
            _crosshair = value;
        }
    }

    public bool TryGetCrosshairTransition(out CrosshairState from, out CrosshairState to, out double elapsedSeconds)
    {
        if (_crosshairTransitionActive)
        {
            from = _crosshairFrom;
            to = _crosshair;
            elapsedSeconds = _crosshairTransitionTime;
            return true;
        }
        from = _crosshair;
        to = _crosshair;
        elapsedSeconds = 0;
        return false;
    }
    public InteractionPrompt? Interaction { get; private set; }

    public double HealthFraction => Fraction(HealthCurrent, HealthMax);

    public double ActionPointsFraction => Fraction(ActionPoints, ActionPointsMax);

    public double BreathFraction => Fraction(Breath, BreathMax);

    public bool ShowBreath => BreathVisible && !Hidden && BreathMax > 0;

    public double DamageFlashAlpha => _flashTime <= 0 ? 0 : _flashTime / DamageFlashSeconds * _flashIntensity;

    public double ObjectiveEmphasis => Math.Min(1, _bannerTime);

    public double ActionPointsAlpha =>
        ActionPointsMax > 0 && ActionPoints >= ActionPointsMax && _apIdle >= ActionPointsDimDelaySeconds ? ActionPointsDimAlpha : 1;

    public bool PowerArmorActive => PowerArmor.Visible && !Hidden && !CharGenLimited && Instruments.IsGroupVisible(HudGroup.PowerArmor);

    public bool PowerArmorDialMode => PowerArmorActive && PowerArmor.DialMode;

    public double PowerArmorHealthFill => PowerArmor.HealthFill ?? HealthFraction;

    public double PowerArmorActionPointsFill => PowerArmor.ActionPointsFill ?? ActionPointsFraction;

    public bool IsPowerArmorDrawn => PowerArmor.Alpha > 0 && !Hidden && !CharGenLimited && Instruments.IsGroupVisible(HudGroup.PowerArmor);

    public bool VehicleActive => Vehicle.Visible && !Hidden;

    public bool IsVehicleDrawn => Vehicle.Alpha > 0 && !Hidden && OpenCommonwealth.Services.Ui.Mods.VehicleModSettings.HudTelemetryEnabled;

    public bool PowerArmorDashReady { get; set; }

    public void UpdatePowerArmorDash(bool firstPerson, bool pipBoyLightOn = false, double fatigue = 0.0, int coreCount = 0, double maxFatigue = PowerArmorDashModel.DefaultMaxFatigue) =>
        PowerArmorDash = PowerArmorDashModel.FromHud(this, firstPerson, pipBoyLightOn, fatigue, coreCount, maxFatigue);

    public double EffectsOffsetX => PowerArmorActive ? PowerArmor.EffectsOffsetX : 0;

    public double EffectsOffsetY => PowerArmorActive ? PowerArmor.EffectsOffsetY : 0;

    public bool IsScopeDrawn => Scope.Alpha > 0 && !Hidden;

    public int PushHidden()
    {
        int token = ++_lastHideToken;
        _hideTokens.Add(token);
        return token;
    }

    public void PopHidden(int token) => _hideTokens.Remove(token);

    public void SetHealth(double current, double max)
    {
        if (!double.IsFinite(current) || !double.IsFinite(max)) return;
        max = Math.Max(0, max);
        current = Math.Clamp(current, 0, max);
        double dropped = _healthKnown && HealthMax > 0 ? (HealthCurrent - current) / HealthMax : 0;
        HealthCurrent = current;
        HealthMax = max;
        _healthKnown = true;
        if (dropped > 0) FlashDamage(dropped);
    }

    public void FlashDamage(double fractionOfHealth)
    {
        if (double.IsNaN(fractionOfHealth)) return;
        double intensity = Math.Clamp(0.3 + 2 * Math.Max(0, fractionOfHealth), 0.3, 1);
        _flashIntensity = Math.Max(intensity, DamageFlashAlpha);
        _flashTime = DamageFlashSeconds;
    }

    public void SetActionPoints(double current, double max)
    {
        if (!double.IsFinite(current) || !double.IsFinite(max)) return;
        max = Math.Max(0, max);
        double next = Math.Clamp(current, 0, max);
        if (next != ActionPoints || max != ActionPointsMax) _apIdle = 0;
        ActionPoints = next;
        ActionPointsMax = max;
    }

    public void SetBreath(double current, double max, bool visible)
    {
        if (!double.IsFinite(current) || !double.IsFinite(max)) return;
        BreathMax = Math.Max(0, max);
        Breath = Math.Clamp(current, 0, BreathMax);
        BreathVisible = visible && BreathMax > 0;
    }

    public void ClearBreath()
    {
        Breath = 1;
        BreathMax = 1;
        BreathVisible = false;
    }

    public void SetAmmo(int clip, int reserve, bool infinite = false) =>
        Ammo = new AmmoReadout(true, Math.Max(0, clip), Math.Max(0, reserve), infinite);

    public void ClearAmmo() => Ammo = default;

    public void SetHeading(double degrees)
    {
        if (!double.IsFinite(degrees)) return;
        CompassHeading = CompassModel.Normalize360(degrees);
    }

    public void SetMarkers(IReadOnlyList<CompassMarker> markers)
    {
        _markers.Clear();
        for (int i = 0; i < markers.Count && _markers.Count < CompassMarkerProjection.MaxHudMarkers; i++)
        {
            var marker = markers[i];
            if (double.IsFinite(marker.Bearing)) _markers.Add(marker);
        }
    }

    public void SetObjective(string? text)
    {
        string trimmed = text?.Trim() ?? "";
        if (trimmed == ObjectiveText) return;
        ObjectiveText = trimmed;
        _bannerTime = trimmed.Length > 0 ? ObjectiveBannerSeconds : 0;
    }

    public void SetInteraction(string verb, string target, string keyLabel, double holdProgress = 0, string icon = "", string notice = "", string detail = "") =>
        Interaction = new InteractionPrompt(verb, target, keyLabel, double.IsFinite(holdProgress) ? Math.Clamp(holdProgress, 0, 1) : 0, icon, notice, detail);

    public void ClearInteraction() => Interaction = null;

    private static readonly Dictionary<HudElement, HudGroup> ElementGroups = new()
    {
        [HudElement.Health] = HudGroup.Vitals,
        [HudElement.ActionPoints] = HudGroup.Vitals,
        [HudElement.Ammo] = HudGroup.Ammo,
        [HudElement.Compass] = HudGroup.Compass,
        [HudElement.Crosshair] = HudGroup.Centre,
        [HudElement.Interaction] = HudGroup.Centre,
    };

    private interface IVisibilityRule
    {
        bool IsVisible(HudState state);
    }

    private sealed class AmmoVisibility : IVisibilityRule
    {
        public bool IsVisible(HudState state) => state.Ammo.HasWeapon;
    }

    private sealed class CrosshairVisibility : IVisibilityRule
    {
        public bool IsVisible(HudState state) => state.Crosshair != CrosshairState.Hidden && !state.MenuOpen;
    }

    private sealed class ObjectiveVisibility : IVisibilityRule
    {
        public bool IsVisible(HudState state) => state.ObjectiveText.Length > 0;
    }

    private sealed class InteractionVisibility : IVisibilityRule
    {
        public bool IsVisible(HudState state) => state.Interaction.HasValue && !state.MenuOpen;
    }

    private sealed class CompassVisibility : IVisibilityRule
    {
        public bool IsVisible(HudState state) => !state.SleepWaitMenuOpen && !state.IsLongSubtitleActive;
    }

    private sealed class WideSubtitleHiddenVisibility : IVisibilityRule
    {
        public bool IsVisible(HudState state) => !state.IsWideSubtitleActive;
    }

    private static readonly Dictionary<HudElement, IVisibilityRule> ElementVisibility = new()
    {
        [HudElement.Health] = new WideSubtitleHiddenVisibility(),
        [HudElement.ActionPoints] = new WideSubtitleHiddenVisibility(),
        [HudElement.Compass] = new CompassVisibility(),
        [HudElement.Ammo] = new AmmoVisibility(),
        [HudElement.Crosshair] = new CrosshairVisibility(),
        [HudElement.Objective] = new ObjectiveVisibility(),
        [HudElement.Interaction] = new InteractionVisibility(),
    };

    private bool InCharGenHudMode(HudElement element) => element switch
    {
        HudElement.Crosshair or HudElement.Interaction or HudElement.Toasts or HudElement.Subtitles => true,
        HudElement.ActionPoints or HudElement.Compass => CharGenHudMode == 2,
        _ => false,
    };

    public bool IsShown(HudElement element)
    {
        if (!Settings.IsEnabled(element)) return false;
        if (element == HudElement.Subtitles && !Settings.GeneralSubtitles && (!Settings.DialogueSubtitles || Subtitles?.HasConversationVisible != true)) return false;
        if (CharGenLimited && !InCharGenHudMode(element)) return false;
        if (ElementGroups.TryGetValue(element, out var group) && !Instruments.IsGroupVisible(group)) return false;
        if (PipBoyOpen && element == HudElement.Toasts) return false;
        if (Hidden) return element == HudElement.Subtitles || element == HudElement.Toasts && ToastsOverMenu;
        return !ElementVisibility.TryGetValue(element, out var rule) || rule.IsVisible(this);
    }

    public void Tick(double dt)
    {
        if (!double.IsFinite(dt))
        {
            if (_droppedTicks++ == 0) GardenLog.Warn($"[HudState] dropped a non-finite HUD tick delta ({dt}); HUD timers hold until the next finite tick");
            return;
        }
        if (_droppedTicks > 0)
        {
            GardenLog.Warn($"[HudState] HUD ticks resumed after {_droppedTicks} non-finite deltas");
            _droppedTicks = 0;
        }
        if (dt <= 0) return;
        _ticked = true;
        if (Subtitles is not null)
        {
            Subtitles.GeneralEnabled = Settings.GeneralSubtitles;
            Subtitles.DialogueEnabled = Settings.DialogueSubtitles;
        }
        if (_crosshairTransitionActive)
            _crosshairTransitionTime += dt;
        _flashTime = Math.Max(0, _flashTime - dt);
        _bannerTime = Math.Max(0, _bannerTime - dt);
        _apIdle += dt;
        Instruments.Tick(dt);
        PowerArmor.Tick(dt);
        Vehicle.Tick(dt);
        Scope.Tick(dt);
        Experience.Tick(dt);
        Location.Tick(dt);
        Hit.Tick(dt);
        CrosshairSpread.Tick(dt);
        DirectionalHits.Tick(dt);
        FavouritesCross.Tick(dt);
        Squad.Tick(dt);
    }

    private static double Fraction(double current, double max) => max > 0 ? Math.Clamp(current / max, 0, 1) : 0;
}

public sealed class QuickContainerModel
{
    private readonly List<string> _items = new();
    private int _selected;

    public string Name { get; private set; } = "";

    public IReadOnlyList<string> Items => _items;

    public int Selected => _selected;

    public int First { get; set; }

    public bool Controller { get; set; }

    public bool CanTransfer { get; set; }

    public Func<string, string>? Words { get; set; }

    public void Set(string name, IEnumerable<string> items, int selected)
    {
        Name = name;
        _items.Clear();
        _items.AddRange(items);
        _selected = _items.Count == 0 ? 0 : Math.Clamp(selected, 0, _items.Count - 1);
    }

    public void Move(int step)
    {
        if (_items.Count > 0)
            _selected = Math.Clamp(_selected + step, 0, _items.Count - 1);
    }
}
