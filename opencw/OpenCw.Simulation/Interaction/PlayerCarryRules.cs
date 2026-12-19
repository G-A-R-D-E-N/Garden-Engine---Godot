namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::System.Globalization;
using global::OpenCommonwealth.Services.Ui.Records;

public enum CarryRotateAxis
{
    Yaw = 0,
    Pitch = 1,
    Roll = 2,
}

public static class CarryRotateAxisSteps
{
    public static CarryRotateAxis Next(CarryRotateAxis axis) => axis switch
    {
        CarryRotateAxis.Yaw => CarryRotateAxis.Pitch,
        CarryRotateAxis.Pitch => CarryRotateAxis.Roll,
        _ => CarryRotateAxis.Yaw,
    };
}

public sealed record CarrySettings
{
    public const string HoldSecondsSetting = "fZKeyHoldTime";
    public const string MaxMassSetting = "fZKeyMaxMass";
    public const string MinDistanceSetting = "fZKeyMinDistance";
    public const string MaxDistanceSetting = "fZKeyMaxDistance";
    public const string StartDistanceSetting = "fZKeyDistance";
    public const string ThrowVelocitySetting = "fZKeyThrowVelocity";
    public const string ThrowSpinSetting = "fZKeyThrowSpin";
    public const string ActivateRangeSetting = "fZKeyActivateRange";
    public const string MouseRotateSetting = "fZKeyMouseRotateSpeed";
    public const string StickRotateSetting = "fZKeyStickRotateSpeed";
    public const string WheelStepSetting = "fZKeyWheelStep";
    public const string FollowSetting = "fZKeyFollowSpeed";

    public static readonly CarrySettings Default = new();

    public float HoldSeconds { get; init; } = 0.6f;
    public float MaxMass { get; init; } = 25f;
    public float MaxSizeMeters { get; init; } = 1.2f;
    public float MinDistanceMeters { get; init; } = 0.9f;
    public float MaxDistanceMeters { get; init; } = 3.5f;
    public float StartDistanceMeters { get; init; } = 1.6f;
    public float ThrowVelocityMeters { get; init; } = 9f;
    public float ThrowSpinRadPerSecond { get; init; } = 4f;
    public float ActivateRangeMeters { get; init; } = 2.5f;
    public float MouseRotateRadPerPixel { get; init; } = 0.004f;
    public float StickRotateRadPerSecond { get; init; } = 2f;
    public float WheelStepMeters { get; init; } = 0.25f;
    public float FollowPerSecond { get; init; } = 12f;

    public float HoldSecondsValue => NonNegative(HoldSeconds, Default.HoldSeconds);
    public float MaxMassValue => Positive(MaxMass, Default.MaxMass);
    public float MaxSizeValue => Positive(MaxSizeMeters, Default.MaxSizeMeters);
    public float MinDistanceValue => Positive(MinDistanceMeters, Default.MinDistanceMeters);
    public float MaxDistanceValue => AtLeast(MaxDistanceMeters, MinDistanceValue, Default.MaxDistanceMeters);
    public float StartDistanceValue => Math.Clamp(float.IsFinite(StartDistanceMeters) ? StartDistanceMeters : Default.StartDistanceMeters, MinDistanceValue, MaxDistanceValue);
    public float ThrowVelocityValue => NonNegative(ThrowVelocityMeters, Default.ThrowVelocityMeters);
    public float ThrowSpinValue => NonNegative(ThrowSpinRadPerSecond, Default.ThrowSpinRadPerSecond);
    public float ActivateRangeValue => Positive(ActivateRangeMeters, Default.ActivateRangeMeters);
    public float MouseRotateValue => NonNegative(MouseRotateRadPerPixel, Default.MouseRotateRadPerPixel);
    public float StickRotateValue => NonNegative(StickRotateRadPerSecond, Default.StickRotateRadPerSecond);
    public float WheelStepValue => Positive(WheelStepMeters, Default.WheelStepMeters);
    public float FollowValue => Positive(FollowPerSecond, Default.FollowPerSecond);

    public static CarrySettings Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var d = Default;
        return new CarrySettings
        {
            HoldSeconds = Value(reader, HoldSecondsSetting, d.HoldSeconds),
            MaxMass = Value(reader, MaxMassSetting, d.MaxMass),
            // Constraint: FO4 has no fZKeyMaxSize GMST; keep the 1.2m carry-size cap explicit.
            MaxSizeMeters = d.MaxSizeMeters,
            MinDistanceMeters = Value(reader, MinDistanceSetting, d.MinDistanceMeters),
            MaxDistanceMeters = Value(reader, MaxDistanceSetting, d.MaxDistanceMeters),
            StartDistanceMeters = Value(reader, StartDistanceSetting, d.StartDistanceMeters),
            ThrowVelocityMeters = Value(reader, ThrowVelocitySetting, d.ThrowVelocityMeters),
            ThrowSpinRadPerSecond = Value(reader, ThrowSpinSetting, d.ThrowSpinRadPerSecond),
            ActivateRangeMeters = Value(reader, ActivateRangeSetting, d.ActivateRangeMeters),
            MouseRotateRadPerPixel = Value(reader, MouseRotateSetting, d.MouseRotateRadPerPixel),
            StickRotateRadPerSecond = Value(reader, StickRotateSetting, d.StickRotateRadPerSecond),
            WheelStepMeters = Value(reader, WheelStepSetting, d.WheelStepMeters),
            FollowPerSecond = Value(reader, FollowSetting, d.FollowPerSecond),
        };
    }

    private static float Value(IRecordReader reader, string editorId, float fallback) =>
        GmstSettings.Float(reader, editorId, fallback);

    private static float Positive(float value, float fallback) =>
        float.IsFinite(value) && value > 0f ? value : fallback;

    private static float NonNegative(float value, float fallback) =>
        float.IsFinite(value) && value >= 0f ? value : fallback;

    private static float AtLeast(float value, float min, float fallback) =>
        float.IsFinite(value) && value >= min ? value : MathF.Max(fallback, min);
}

public static class PlayerCarryRules
{
    public static float? TryMassOf(IRecordReader reader, string baseId)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (string.IsNullOrWhiteSpace(baseId) || reader.Signature(baseId) is not { } signature) return null;
        var weight = reader.Scalar(baseId, signature + "\\Weight");
        return float.TryParse(weight, NumberStyles.Float, CultureInfo.InvariantCulture, out var mass)
            && float.IsFinite(mass) && mass >= 0f ? mass : null;
    }

    public static float MassOf(IRecordReader reader, string baseId) => TryMassOf(reader, baseId) ?? 0f;

    public static bool FitsMass(CarrySettings settings, float mass)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return float.IsFinite(mass) && mass >= 0f && mass <= settings.MaxMassValue;
    }

    public static float ZoomDistance(CarrySettings settings, float current, float delta)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!float.IsFinite(current)) current = settings.StartDistanceValue;
        if (!float.IsFinite(delta)) delta = 0f;
        return Math.Clamp(current + delta, settings.MinDistanceValue, settings.MaxDistanceValue);
    }

    public static float ThrowSpeedFor(CarrySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.ThrowVelocityValue;
    }

    public static (float X, float Y, float Z) RotationDelta(CarryRotateAxis axis, float lookX, float lookY, float stickX, float stickY, float dt, CarrySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var mouse = settings.MouseRotateValue;
        var stick = settings.StickRotateValue;
        var safeDt = float.IsFinite(dt) && dt > 0f ? dt : 0f;
        var yaw = FiniteOrZero(FiniteOrZero(lookX) * mouse + FiniteOrZero(stickX) * stick * safeDt);
        var pitch = FiniteOrZero(FiniteOrZero(lookY) * mouse + FiniteOrZero(stickY) * stick * safeDt);
        return axis switch
        {
            CarryRotateAxis.Yaw => (0f, yaw, 0f),
            CarryRotateAxis.Pitch => (pitch, 0f, 0f),
            _ => (0f, 0f, pitch),
        };
    }

    private static float FiniteOrZero(float value) => float.IsFinite(value) ? value : 0f;
}
}
