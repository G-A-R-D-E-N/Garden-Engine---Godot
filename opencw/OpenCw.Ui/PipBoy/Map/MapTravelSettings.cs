namespace OpenCommonwealth.Services.Ui.PipBoy
{
using global::System;
using global::System.Globalization;
using global::OpenCommonwealth.Core;
using global::OpenCommonwealth.Services.Ui.Records;

public readonly record struct FastTravelSpeed(
    float Multiplier,
    float WalkSpeedUnitsPerSecond,
    float TimeScale)
{
    public double HoursFor(double distanceUnits)
    {
        if (!double.IsFinite(distanceUnits) || distanceUnits <= 0 || !(WalkSpeedUnitsPerSecond > 0) || !(Multiplier > 0) || !(TimeScale > 0)) return 0;
        var secondsPerHour = TimeSpan.TicksPerHour / (double)TimeSpan.TicksPerSecond;
        var gameSeconds = distanceUnits / (WalkSpeedUnitsPerSecond * Multiplier) * TimeScale;
        return double.IsFinite(gameSeconds) ? gameSeconds / secondsPerHour : 0;
    }
}

public readonly record struct FastTravelLimits(
    float MaxDistanceUnits,
    int? MaxDistanceInCombatSeconds)
{
    public bool WithinMaxDistance(double distanceUnits) => float.IsPositiveInfinity(MaxDistanceUnits) || distanceUnits <= MaxDistanceUnits;
}

public readonly record struct FastTravelRestrictions(
    bool DisableInCombat,
    bool DisableWhenOverencumbered,
    bool SurvivalDisablesFastTravel,
    bool IsSurvival)
{
    public bool SurvivalGate => SurvivalDisablesFastTravel && IsSurvival;
}

public sealed record FastTravelSettings(
    FastTravelSpeed Speed,
    FastTravelLimits Limits,
    FastTravelRestrictions Restrictions)
{
    public const string SpeedMultiplierSetting = "fFastTravelSpeedMult";
    public const string MaxDistanceSetting = "fMapMarkerMaxDistance";
    public const string MaxDistanceInCombatSetting = "iMapMarkerMaxDistanceInCombat";
    public const string DisableInCombatSetting = "bFastTravelDisableInCombat";
    public const string DisableWhenOverencumberedSetting = "bFastTravelDisableWhenOverencumbered";
    public const string SurvivalSetting = "bSurvivalModeDisablesFastTravel";
    public const string TimeScaleSetting = "TimeScale";
    public const string GlobalValuePath = "GLOB\\Value";

    public static readonly FastTravelSettings Fallback = new(
        new FastTravelSpeed(1f, 0f, 1f),
        new FastTravelLimits(float.PositiveInfinity, null),
        new FastTravelRestrictions(false, false, false, false));

    public float SpeedMultiplier => Speed.Multiplier;

    public float WalkSpeedUnitsPerSecond => Speed.WalkSpeedUnitsPerSecond;

    public float TimeScale => Speed.TimeScale;

    public float MaxDistanceUnits => Limits.MaxDistanceUnits;

    public int? MaxDistanceInCombatSeconds => Limits.MaxDistanceInCombatSeconds;

    public bool DisableInCombat => Restrictions.DisableInCombat;

    public bool DisableWhenOverencumbered => Restrictions.DisableWhenOverencumbered;

    public bool SurvivalDisablesFastTravel => Restrictions.SurvivalDisablesFastTravel;

    public bool IsSurvival => Restrictions.IsSurvival;

    public bool SurvivalGate => Restrictions.SurvivalGate;

    public static FastTravelSettings Read(IRecordReader records, Func<MovementTypeSpeeds?>? walkSpeeds = null) =>
        Read(records, walkSpeeds, GameDifficulty.IsSurvival);

    public static FastTravelSettings Read(IRecordReader records, Func<MovementTypeSpeeds?>? walkSpeeds, bool isSurvival)
    {
        ArgumentNullException.ThrowIfNull(records);
        var fallback = Fallback;
        var settings = new FastTravelSettings(
            new FastTravelSpeed(
                GmstSettings.Float(records, SpeedMultiplierSetting, fallback.SpeedMultiplier),
                walkSpeeds?.Invoke()?.Forward.Walk ?? 0,
                GlobalFloat(records, TimeScaleSetting, fallback.TimeScale)),
            new FastTravelLimits(
                GmstSettings.Float(records, MaxDistanceSetting, fallback.MaxDistanceUnits),
                GmstSettings.Int(records, MaxDistanceInCombatSetting)),
            new FastTravelRestrictions(
                GmstSettings.Int(records, DisableInCombatSetting) is { } combat && combat != 0,
                GmstSettings.Int(records, DisableWhenOverencumberedSetting) is { } burden && burden != 0,
                GmstSettings.Int(records, SurvivalSetting) is { } survival && survival != 0,
                isSurvival));
        return ValidSpeed(settings) ? settings : fallback with { Speed = new FastTravelSpeed(fallback.SpeedMultiplier, settings.WalkSpeedUnitsPerSecond, settings.TimeScale) };
    }

    public const string GlobalSignature = "GLOB";

    private static bool ValidSpeed(FastTravelSettings settings) => settings.SpeedMultiplier > 0 && float.IsFinite(settings.SpeedMultiplier);

    private static float GlobalFloat(IRecordReader records, string editorId, float fallback)
    {
        try
        {
            return records.FindEditorId(editorId, GlobalSignature) is { } id
                && float.TryParse(records.Scalar(id, GlobalValuePath), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                && float.IsFinite(value) ? value : fallback;
        }
        catch (Exception)
        {
            return fallback;
        }
    }

    public double HoursFor(double distanceUnits) => Speed.HoursFor(distanceUnits);

    public double DistanceUnits(double fromX, double fromY, double toX, double toY)
    {
        var dx = toX - fromX;
        var dy = toY - fromY;
        return double.IsFinite(dx + dy) ? Math.Sqrt(dx * dx + dy * dy) : double.PositiveInfinity;
    }

    public bool WithinMaxDistance(double distanceUnits) => Limits.WithinMaxDistance(distanceUnits);
}

public readonly record struct FastTravelContext(
    bool Discovered,
    bool CanFastTravel,
    bool Enabled,
    bool InCombat,
    bool Overencumbered,
    bool Survival,
    bool CellForbids,
    double DistanceUnits,
    double PlayerX = double.NaN,
    double PlayerY = double.NaN,
    bool SurvivalWhitelisted = false);

public sealed class GmstMapTravelRules : IMapTravelRules
{
    public const string NotEnabledReason = "Fast travel is disabled";
    public const string CellReason = "You cannot fast travel from this location";
    public const string CombatReason = "You cannot fast travel while in combat";
    public const string EncumberedReason = "You cannot fast travel while overencumbered";
    public const string SurvivalReason = "Fast travel is disabled in Survival mode";
    public const string TooFarReason = "That location is too far away";

    private readonly FastTravelSettings _settings;
    private readonly Func<MapMarker, FastTravelContext?> _context;
    private readonly bool _executorAvailable;

    public GmstMapTravelRules(FastTravelSettings settings, Func<FastTravelContext?> context, bool executorAvailable = true)
        : this(settings, _ => context(), executorAvailable)
    {
    }

    public GmstMapTravelRules(FastTravelSettings settings, Func<MapMarker, FastTravelContext?> context, bool executorAvailable = true)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _executorAvailable = executorAvailable;
    }

    public FastTravelSettings Settings => _settings;

    public TravelVerdict CanFastTravel(MapMarker marker)
    {
        ArgumentNullException.ThrowIfNull(marker);
        if (!marker.Discovered || !marker.CanFastTravel) return TravelVerdict.No();
        if (!_executorAvailable) return TravelVerdict.No(MapTravelRules.NoExecutorReason);
        var context = _context(marker);
        if (context is not { } now) return TravelVerdict.No(MapTravelRules.NoExecutorReason);
        if (!now.Discovered || !now.CanFastTravel) return TravelVerdict.No();
        if (ContextRefusal(now, marker.Id) is { } refusal) return refusal;
        if (!_settings.WithinMaxDistance(TravelDistance(now, marker))) return TravelVerdict.No(TooFarReason);
        return TravelVerdict.Yes;
    }

    private TravelVerdict? ContextRefusal(FastTravelContext now, string? markerId)
    {
        if (!now.Enabled) return TravelVerdict.No(GameText.Of("sNoFastTravelDefault", NotEnabledReason));
        if (now.CellForbids) return TravelVerdict.No(GameText.Of("sNoFastTravelCell", CellReason));
        if (_settings.DisableInCombat && now.InCombat) return TravelVerdict.No(GameText.Of("sNoFastTravelCombat", CombatReason));
        if (_settings.DisableWhenOverencumbered && now.Overencumbered) return TravelVerdict.No(GameText.Of("sNoFastTravelOverencumbered", EncumberedReason));
        if (_settings.SurvivalDisablesFastTravel && now.Survival && !now.SurvivalWhitelisted && !SurvivalGate.IsFastTravelWhitelisted(markerId))
            return TravelVerdict.No(GameText.Of("sNoFastTravelSurvivalMode", SurvivalReason));
        return null;
    }

    private double TravelDistance(FastTravelContext now, MapMarker marker) =>
        double.IsFinite(now.DistanceUnits) ? now.DistanceUnits
            : double.IsFinite(now.PlayerX + now.PlayerY + marker.X + marker.Y) ? _settings.DistanceUnits(now.PlayerX, now.PlayerY, marker.X, marker.Y) : now.DistanceUnits;

    public double HoursFor(FastTravelContext context) => _settings.HoursFor(context.DistanceUnits);
}
}
