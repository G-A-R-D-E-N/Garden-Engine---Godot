using System;
using System.Globalization;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Player;

public sealed record PlayerActionPointsSettings
{
    public const string BaseSetting = "fAVDActionPointsBase";
    public const string PerAgilitySetting = "fAVDActionPointsMult";
    public const string SprintDrainSetting = "fActionPointsRunAndGunDrain";
    public const string SprintDrainMultSetting = "fSprintActionPointsDrainMult";
    public const string RestoreRateSetting = "fActionPointsRestoreRate";
    public const string RestoreDelaySetting = "fActionPointsRestoreDelay";
    public const string SprintEnduranceBaseSetting = "fSprintActionPointsEndBase";
    public const string SprintEnduranceMultSetting = "fSprintActionPointsEndMult";

    public PlayerActionPointsSettings(
        float baseActionPoints,
        float actionPointsPerAgility,
        float sprintDrainPerSecond,
        float restorePerSecond,
        float restoreDelaySeconds,
        float maxActionPoints,
        bool fromRecords = false)
    {
        BaseActionPoints = PositiveOr(baseActionPoints, 0f);
        ActionPointsPerAgility = PositiveOr(actionPointsPerAgility, 0f);
        SprintDrainPerSecond = NonNegativeOr(sprintDrainPerSecond, 0f);
        RestorePerSecond = NonNegativeOr(restorePerSecond, 0f);
        RestoreDelaySeconds = NonNegativeOr(restoreDelaySeconds, 0f);
        MaxActionPoints = PositiveOr(maxActionPoints, UnscaledMax(BaseActionPoints, ActionPointsPerAgility));
        FromRecords = fromRecords;
    }

    public float BaseActionPoints { get; }
    public float ActionPointsPerAgility { get; }
    public float SprintDrainPerSecond { get; }
    public float RestorePerSecond { get; }
    public float RestoreDelaySeconds { get; }
    public float MaxActionPoints { get; }
    public bool FromRecords { get; }
    public float SprintEnduranceBase { get; init; } = 1f;
    public float SprintEnduranceMult { get; init; }

    public static PlayerActionPointsSettings Unavailable { get; } = new(0f, 0f, 0f, 0f, 0f, 0f);
    public static PlayerActionPointsSettings Defaults { get; } = new(60f, 10f, 12f, 6f, 1f, 60f);

    public static PlayerActionPointsSettings? Read(IRecordReader reader, Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (!TryReadValues(reader, out var values))
        {
            LogUnreadable(log);
            return null;
        }
        return FromValues(values) with
        {
            SprintEnduranceBase = ReadEnduranceGmst(reader, SprintEnduranceBaseSetting, 1f, log),
            SprintEnduranceMult = ReadEnduranceGmst(reader, SprintEnduranceMultSetting, 0f, log),
        };
    }

    private static float ReadEnduranceGmst(IRecordReader reader, string editorId, float fallback, Action<string>? log)
    {
        var failures = reader.FailureCount;
        if (reader.FindEditorId(editorId, GmstSettings.Signature) is not { } id)
        {
            if (reader.FailureCount != failures) log?.Invoke($"GMST {editorId} could not be read; using {fallback}.");
            return fallback;
        }
        if (float.TryParse(reader.Scalar(id, GmstSettings.FloatPath), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && float.IsFinite(value))
            return value;
        log?.Invoke($"GMST {editorId} is unreadable; using {fallback}.");
        return fallback;
    }

    private enum GmstReadState { Missing, Valid, Invalid }

    private readonly record struct GmstField(GmstReadState State, float Value);

    private static bool TryReadValues(IRecordReader reader, out RawValues values)
    {
        var baseField = ReadField(reader, BaseSetting, requirePositive: true);
        var perAgilityField = ReadField(reader, PerAgilitySetting, requirePositive: true);
        var drainField = ReadDrainField(reader);
        var restoreField = ReadField(reader, RestoreRateSetting, requirePositive: false);
        var delayField = ReadField(reader, RestoreDelaySetting, requirePositive: false);
        if (HasInvalid(baseField, perAgilityField, drainField, restoreField, delayField)
            || !HasAnyValid(baseField, perAgilityField, drainField, restoreField, delayField))
        {
            values = default;
            return false;
        }
        values = new RawValues(
            Resolve(baseField, Defaults.BaseActionPoints),
            Resolve(perAgilityField, Defaults.ActionPointsPerAgility),
            Resolve(drainField, Defaults.SprintDrainPerSecond),
            Resolve(restoreField, Defaults.RestorePerSecond),
            Resolve(delayField, Defaults.RestoreDelaySeconds));
        return true;
    }

    private static bool HasInvalid(params GmstField[] fields)
    {
        foreach (var field in fields)
            if (field.State == GmstReadState.Invalid) return true;
        return false;
    }

    private static bool HasAnyValid(params GmstField[] fields)
    {
        foreach (var field in fields)
            if (field.State == GmstReadState.Valid) return true;
        return false;
    }

    private static float Resolve(GmstField field, float fallback) =>
        field.State == GmstReadState.Valid ? field.Value : fallback;

    private static GmstField ReadDrainField(IRecordReader reader)
    {
        if (reader.FindEditorId(SprintDrainSetting, GmstSettings.Signature) is null
            && reader.FindEditorId(SprintDrainMultSetting, GmstSettings.Signature) is not null)
            return ReadField(reader, SprintDrainMultSetting, requirePositive: false);
        var primary = ReadField(reader, SprintDrainSetting, requirePositive: false);
        return primary.State != GmstReadState.Missing ? primary : ReadField(reader, SprintDrainMultSetting, requirePositive: false);
    }

    private static GmstField ReadField(IRecordReader reader, string editorId, bool requirePositive)
    {
        float value;
        var failures = reader.FailureCount;
        if (reader.FindEditorId(editorId, GmstSettings.Signature) is not { } id)
        {
            if (reader.FailureCount != failures || EngineSettingDefaults.Number(editorId) is not { } engine) return new GmstField(GmstReadState.Missing, 0f);
            value = (float)engine;
        }
        else if (!float.TryParse(reader.Scalar(id, GmstSettings.FloatPath), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            || !float.IsFinite(value))
            return new GmstField(GmstReadState.Invalid, 0f);
        var ok = requirePositive ? value > 0f : value >= 0f;
        return ok ? new GmstField(GmstReadState.Valid, value) : new GmstField(GmstReadState.Invalid, 0f);
    }

    private static PlayerActionPointsSettings FromValues(RawValues values) => new(
        values.BaseActionPoints,
        values.ActionPointsPerAgility,
        values.SprintDrainPerSecond,
        values.RestorePerSecond,
        values.RestoreDelaySeconds,
        UnscaledMax(values.BaseActionPoints, values.ActionPointsPerAgility),
        true);

    private static void LogUnreadable(Action<string>? log) =>
        log?.Invoke($"GMST {BaseSetting}, {PerAgilitySetting}, {SprintDrainSetting}/{SprintDrainMultSetting}, {RestoreRateSetting} or {RestoreDelaySetting} missing or unreadable; action point settings are unreadable.");

    public float MaxFor(float agility)
    {
        var scaled = UnscaledMax(BaseActionPoints, ActionPointsPerAgility, CleanAgility(agility));
        return float.IsFinite(scaled) && scaled > 0f ? scaled : MaxActionPoints;
    }

    public PlayerActionPointsSettings ForAgility(float agility) => new(
        BaseActionPoints,
        ActionPointsPerAgility,
        SprintDrainPerSecond,
        RestorePerSecond,
        RestoreDelaySeconds,
        MaxFor(agility),
        FromRecords) { SprintEnduranceBase = SprintEnduranceBase, SprintEnduranceMult = SprintEnduranceMult };

    public PlayerActionPointsSettings ForEndurance(float endurance) => !float.IsFinite(endurance) || endurance <= 0f
        ? this
        : new(BaseActionPoints, ActionPointsPerAgility, MathF.Max(0f, SprintDrainPerSecond * (SprintEnduranceBase + SprintEnduranceMult * endurance)),
            RestorePerSecond, RestoreDelaySeconds, MaxActionPoints, FromRecords);

    internal static float PositiveOr(float value, float fallback) => float.IsFinite(value) && value > 0f ? value : fallback;

    internal static float NonNegativeOr(float value, float fallback) => float.IsFinite(value) && value >= 0f ? value : fallback;

    internal static float CleanAgility(float agility) => float.IsFinite(agility) && agility > 0f ? agility : 0f;

    internal static float UnscaledMax(float baseActionPoints, float perAgility) => UnscaledMax(baseActionPoints, perAgility, 0f);

    internal static float UnscaledMax(float baseActionPoints, float perAgility, float agility) => baseActionPoints + perAgility * agility;

    private readonly struct RawValues
    {
        public RawValues(float baseActionPoints, float actionPointsPerAgility, float sprintDrainPerSecond, float restorePerSecond, float restoreDelaySeconds)
        {
            BaseActionPoints = baseActionPoints;
            ActionPointsPerAgility = actionPointsPerAgility;
            SprintDrainPerSecond = sprintDrainPerSecond;
            RestorePerSecond = restorePerSecond;
            RestoreDelaySeconds = restoreDelaySeconds;
        }

        public float BaseActionPoints { get; }
        public float ActionPointsPerAgility { get; }
        public float SprintDrainPerSecond { get; }
        public float RestorePerSecond { get; }
        public float RestoreDelaySeconds { get; }
    }
}

public readonly record struct PlayerActionPointTick
{
    public PlayerActionPointTick(float actionPoints, float recoveryDelay, bool drainedToEmpty)
    {
        ActionPoints = actionPoints;
        RecoveryDelay = recoveryDelay;
        DrainedToEmpty = drainedToEmpty;
    }

    public float ActionPoints { get; }
    public float RecoveryDelay { get; }
    public bool DrainedToEmpty { get; }
}

public static class PlayerActionPointsCalculator
{
    public static PlayerActionPointTick Tick(
        float currentActionPoints,
        float recoveryDelay,
        float deltaSeconds,
        bool sprinting,
        PlayerActionPointsSettings settings,
        float maxActionPoints)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var max = PlayerActionPointsSettings.PositiveOr(maxActionPoints, settings.MaxActionPoints);
        var current = ClampCurrent(currentActionPoints, max);
        var dt = float.IsFinite(deltaSeconds) && deltaSeconds > 0f ? deltaSeconds : 0f;
        if (sprinting) return SprintTick(current, dt, settings);
        if (float.IsFinite(recoveryDelay) && recoveryDelay > 0f)
            return new PlayerActionPointTick(current, MathF.Max(0f, recoveryDelay - dt), false);
        var restored = MathF.Min(max, current + MathF.Max(0f, settings.RestorePerSecond) * dt);
        return new PlayerActionPointTick(restored, 0f, false);
    }

    public static PlayerActionPointTick Spend(
        float currentActionPoints,
        float recoveryDelay,
        float cost,
        PlayerActionPointsSettings settings,
        float maxActionPoints)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var max = PlayerActionPointsSettings.PositiveOr(maxActionPoints, settings.MaxActionPoints);
        var current = ClampCurrent(currentActionPoints, max);
        var delay = PlayerActionPointsSettings.NonNegativeOr(recoveryDelay, 0f);
        if (!float.IsFinite(cost) || cost <= 0f) return new PlayerActionPointTick(current, delay, false);
        return new PlayerActionPointTick(MathF.Max(0f, current - cost), settings.RestoreDelaySeconds, false);
    }

    private static PlayerActionPointTick SprintTick(float current, float dt, PlayerActionPointsSettings settings)
    {
        var remaining = MathF.Max(0f, current - MathF.Max(0f, settings.SprintDrainPerSecond) * dt);
        return new PlayerActionPointTick(remaining, settings.RestoreDelaySeconds, remaining <= 0f);
    }

    private static float ClampCurrent(float current, float max) =>
        float.IsFinite(current) ? Math.Clamp(current, 0f, max) : max;
}
