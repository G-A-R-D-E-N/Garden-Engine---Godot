namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::System.Numerics;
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

public enum CarryGrabMode
{
    ZKey = 0,
    Telekinesis = 1,
}

public readonly record struct CarrySpringPreset(
    float Damping,
    float Elasticity,
    float ObjectDamping,
    float MaxForce)
{
    public CarrySpringPreset Scaled(float elasticityScale, float forceScale)
    {
        var safeElasticity = float.IsFinite(elasticityScale) && elasticityScale >= 0f ? elasticityScale : 1f;
        var safeForce = float.IsFinite(forceScale) && forceScale >= 0f ? forceScale : 1f;
        return new CarrySpringPreset(
            Damping,
            Elasticity * safeElasticity,
            ObjectDamping,
            MaxForce * safeForce);
    }
}

public static class CarrySpringPresets
{
    // Vanilla Fallout 4 Z-key rigid-body spring defaults (fallback when GMST records are absent).
    public static readonly CarrySpringPreset ZKeyRigid = new(
        Damping: CarrySettings.DefaultSpringDamping,
        Elasticity: CarrySettings.DefaultSpringElasticity,
        ObjectDamping: CarrySettings.DefaultObjectDamping,
        MaxForce: CarrySettings.DefaultMaxForce);
    public static readonly CarrySpringPreset ZKeyRagdoll = new(Damping: 0.65f, Elasticity: 0.35f, ObjectDamping: 0.75f, MaxForce: 750f);
    public static readonly CarrySpringPreset TelekinesisRigid = new(Damping: 0.45f, Elasticity: 0.75f, ObjectDamping: 0.82f, MaxForce: 1500f);
    public static readonly CarrySpringPreset TelekinesisRagdoll = new(Damping: 0.55f, Elasticity: 0.5f, ObjectDamping: 0.78f, MaxForce: 1100f);

    public static CarrySpringPreset For(CarryGrabMode mode, bool isRagdoll) => (mode, isRagdoll) switch
    {
        (CarryGrabMode.Telekinesis, false) => TelekinesisRigid,
        (CarryGrabMode.Telekinesis, true) => TelekinesisRagdoll,
        (_, true) => ZKeyRagdoll,
        _ => ZKeyRigid,
    };
}

public sealed record CarrySettings
{
    public const string GrabDelaySetting = "fZKeyDelay:Controls";
    public const string ArmorExitDelaySetting = "fPowerArmorExitDelay:Controls";
    public const string MaxMassSetting = "fGrabMaxWeightWalking";
    public const string MaxMassRunningSetting = "fGrabMaxWeightRunning";
    public const string HeavyWeightSetting = "fZKeyHeavyWeight";
    public const string SpringDampingSetting = "fZKeySpringDamping";
    public const string SpringElasticitySetting = "fZKeySpringElasticity";
    public const string ObjectDampingSetting = "fZKeyObjectDamping";
    public const string MaxForceSetting = "fZKeyMaxForce";
    public const string MaxForceScaleLowSetting = "fZKeyMaxForceScaleLow";
    public const string MaxForceScaleHighSetting = "fZKeyMaxForceScaleHigh";
    public const string MaxForceWeightLowSetting = "fZKeyMaxForceWeightLow";
    public const string MaxForceWeightHighSetting = "fZKeyMaxForceWeightHigh";
    public const string MaxContactDistanceSetting = "fZKeyMaxContactDistance";
    public const string MaxContactMassRatioSetting = "fZKeyMaxContactMassRatio";
    public const string ThrowMultiplierSetting = "fPlayerGrabThrowStrengthMult:Gameplay";
    public const string ThrowImpulseMaxSetting = "fPlayerGrabThrowImpulseMax:Gameplay";
    public const string ThrowImpulseBaseSetting = "fPlayerGrabThrowImpulseBase:Gameplay";
    public const string TooHeavyMessageSetting = "sItemTooHeavy";

    public const float DefaultSpringDamping = 0.5f;
    public const float DefaultSpringElasticity = 0.2f;
    public const float DefaultObjectDamping = 0.75f;
    public const float DefaultMaxForce = 250.0f;

    public const float ActivateRangeMeters = 2.5f;
    public const float MaxDistanceMeters = 3.5f;
    public const float WheelStepMeters = 0.25f;
    public const float MouseRotateRadPerPixel = 0.004f;
    public const float StickRotateRadPerSecond = 2f;

    public static readonly CarrySettings None = new();

    public float GrabDelaySeconds { get; init; }
    public float ArmorExitDelaySeconds { get; init; }
    public float MaxMass { get; init; }
    public float MaxMassRunning { get; init; }
    public float HeavyWeight { get; init; }
    public float SpringDamping { get; init; }
    public float SpringElasticity { get; init; }
    public float ObjectDamping { get; init; }
    public float MaxForce { get; init; }
    public float MaxForceScaleLow { get; init; }
    public float MaxForceScaleHigh { get; init; }
    public float MaxForceWeightLow { get; init; }
    public float MaxForceWeightHigh { get; init; }
    public float MaxContactDistance { get; init; }
    public float MaxContactMassRatio { get; init; }
    public bool HasSpringSettings { get; init; }
    public float ThrowMultiplier { get; init; }
    public float ThrowImpulseMax { get; init; }
    public float ThrowImpulseBase { get; init; }

    public bool CanGrab => GrabDelaySeconds > 0f && MaxMass > 0f;

    public CarrySpringPreset PresetFor(CarryGrabMode mode, bool isRagdoll)
    {
        if (mode == CarryGrabMode.ZKey && !isRagdoll
            && (HasSpringSettings || SpringDamping > 0f || SpringElasticity > 0f || ObjectDamping > 0f || MaxForce > 0f))
        {
            return new CarrySpringPreset(SpringDamping, SpringElasticity, ObjectDamping, MaxForce);
        }
        return CarrySpringPresets.For(mode, isRagdoll);
    }

    public static CarrySettings Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        bool hasSpring = false;
        float Value(string editorId) => GmstSettings.FloatValue(reader, editorId) is { } value && value > 0 ? (float)value : 0f;
        float SpringValue(string editorId, float fallback)
        {
            var raw = GmstSettings.FloatValue(reader, editorId);
            if (!raw.HasValue) return fallback;
            hasSpring = true;
            return double.IsFinite(raw.Value) && raw.Value >= 0 ? (float)raw.Value : fallback;
        }
        return new CarrySettings
        {
            GrabDelaySeconds = Value(GrabDelaySetting),
            ArmorExitDelaySeconds = Value(ArmorExitDelaySetting),
            MaxMass = Value(MaxMassSetting),
            MaxMassRunning = Value(MaxMassRunningSetting),
            HeavyWeight = Value(HeavyWeightSetting),
            SpringDamping = SpringValue(SpringDampingSetting, DefaultSpringDamping),
            SpringElasticity = SpringValue(SpringElasticitySetting, DefaultSpringElasticity),
            ObjectDamping = SpringValue(ObjectDampingSetting, DefaultObjectDamping),
            MaxForce = SpringValue(MaxForceSetting, DefaultMaxForce),
            MaxForceScaleLow = Value(MaxForceScaleLowSetting),
            MaxForceScaleHigh = Value(MaxForceScaleHighSetting),
            MaxForceWeightLow = Value(MaxForceWeightLowSetting),
            MaxForceWeightHigh = Value(MaxForceWeightHighSetting),
            MaxContactDistance = Value(MaxContactDistanceSetting),
            MaxContactMassRatio = Value(MaxContactMassRatioSetting),
            HasSpringSettings = hasSpring,
            ThrowMultiplier = Value(ThrowMultiplierSetting),
            ThrowImpulseMax = Value(ThrowImpulseMaxSetting),
            ThrowImpulseBase = Value(ThrowImpulseBaseSetting),
        };
    }
}

public static class CarrySpring
{
    public static Vector3 Step(Vector3 error, Vector3 velocity, float dt, CarrySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return Step(error, velocity, dt, new CarrySpringPreset(settings.SpringDamping, settings.SpringElasticity, settings.ObjectDamping, settings.MaxForce));
    }

    public static Vector3 Step(Vector3 error, Vector3 velocity, float dt, CarrySpringPreset preset)
    {
        if (!(dt > 0f) || !float.IsFinite(dt)) return velocity;
        var damped = velocity * preset.ObjectDamping;
        var change = error * (preset.Elasticity / dt) - damped * preset.Damping;
        var limit = preset.MaxForce * dt;
        if (!float.IsFinite(limit) || limit < 0f) limit = 0f;
        var length = change.Length();
        if (length > limit && length > 0f) change *= limit / length;
        return damped + change;
    }
}

public static class PlayerCarryRules
{
    public const int SoftenedCollisionLayer = 14;
    public const float SoftenedLayerElasticityScale = 0.1f;
    public const float SoftenedLayerForceScale = 0.5f;
    public const float DefaultRagdollPivotUpOffsetMeters = 0.25f;
    public const float MinLimbMassRatio = 0.05f;

    public static bool FitsMass(float mass, float maxMass) => float.IsFinite(mass) && mass >= 0f && mass <= maxMass;

    public static float MaxMassFor(CarrySettings settings, bool isRunning)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return isRunning && settings.MaxMassRunning > 0f ? settings.MaxMassRunning : settings.MaxMass;
    }

    public static bool FitsMassForMovement(float mass, CarrySettings settings, bool isRunning) =>
        FitsMass(mass, MaxMassFor(settings, isRunning));

    public static bool CanGrabBody(bool isActiveProjectile) => !isActiveProjectile;

    public static CarrySpringPreset ScaleForLimbMass(CarrySpringPreset preset, float limbMass, float totalMass)
    {
        if (!float.IsFinite(limbMass) || !float.IsFinite(totalMass) || limbMass <= 0f || totalMass <= 0f)
            return preset;
        var ratio = Math.Clamp(limbMass / totalMass, MinLimbMassRatio, 1f);
        return preset.Scaled(ratio, ratio);
    }

    public static CarrySpringPreset ApplyLayerSoftening(CarrySpringPreset preset, int collisionLayer) =>
        collisionLayer == SoftenedCollisionLayer
            ? preset.Scaled(SoftenedLayerElasticityScale, SoftenedLayerForceScale)
            : preset;

    public static Vector3 RagdollGrabPivotOffset(Vector3 grabPoint, Vector3 upDirection, float offsetMeters = DefaultRagdollPivotUpOffsetMeters)
    {
        if (!float.IsFinite(offsetMeters) || offsetMeters == 0f) return grabPoint;
        var lenSq = upDirection.LengthSquared();
        if (!float.IsFinite(lenSq) || lenSq <= 1e-8f) return grabPoint;
        return grabPoint + (upDirection / MathF.Sqrt(lenSq)) * offsetMeters;
    }

    public sealed class CarryLifecycleEvents<T>
    {
        public event Action<T>? Grabbed;
        public event Action<T>? Released;

        public void RaiseGrabbed(T target) => Grabbed?.Invoke(target);
        public void RaiseReleased(T target) => Released?.Invoke(target);

        public void Clear()
        {
            Grabbed = null;
            Released = null;
        }
    }

    public static float ThrowImpulse(CarrySettings settings, float heldSeconds)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return MathF.Min(settings.ThrowMultiplier * MathF.Max(0f, heldSeconds), settings.ThrowImpulseMax) + settings.ThrowImpulseBase;
    }

    public static float ZoomDistance(float current, float delta, float minimum) =>
        Math.Clamp(current + FiniteOrZero(delta), minimum, MathF.Max(minimum, CarrySettings.MaxDistanceMeters));

    public static (float X, float Y, float Z) RotationDelta(CarryRotateAxis axis, float lookX, float lookY, float stickX, float stickY, float dt)
    {
        var safeDt = float.IsFinite(dt) && dt > 0f ? dt : 0f;
        var yaw = FiniteOrZero(FiniteOrZero(lookX) * CarrySettings.MouseRotateRadPerPixel + FiniteOrZero(stickX) * CarrySettings.StickRotateRadPerSecond * safeDt);
        var pitch = FiniteOrZero(FiniteOrZero(lookY) * CarrySettings.MouseRotateRadPerPixel + FiniteOrZero(stickY) * CarrySettings.StickRotateRadPerSecond * safeDt);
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
