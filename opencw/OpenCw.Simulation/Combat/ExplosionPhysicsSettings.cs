using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Combat;

public sealed record ExplosionPhysicsSettings(
    double ClutterUpBias = ExplosionPhysics.DefaultUpwardBias,
    double MaxImpulseFo4 = ExplosionPhysics.MaxImpulseFo4,
    double WaterRadiusRatio = ExplosionPhysics.WaterRadiusRatio,
    double LosBufferFo4 = ExplosionPhysics.LosBufferFo4,
    double LosDistanceMarginFo4 = ExplosionPhysics.LosDistanceMarginFo4)
{
    public const string ClutterUpBiasSetting = "fExplosionForceClutterUpBias";
    public const string MaxImpulseSetting = "fExplosionMaxImpulse";
    public const string WaterRadiusRatioSetting = "fExplosionWaterRadiusRatio";
    public const string LosBufferSetting = "fExplosionLOSBuffer";
    public const string LosBufferDistanceSetting = "fExplosionLOSBufferDistance";

    public static readonly ExplosionPhysicsSettings Default = new();

    public double MaxImpulseGodot => ExplosionPhysics.ToGodotImpulse(MaxImpulseFo4);
    public double LosBufferGodot => LosBufferFo4 / WorldScale.UnitsPerMeter;
    public double LosDistanceMarginGodot => LosDistanceMarginFo4 / WorldScale.UnitsPerMeter;

    public static ExplosionPhysicsSettings Read(IRecordReader? reader)
    {
        if (reader is null) return Default;

        double FiniteOr(string editorId, double fallback) =>
            GmstSettings.FloatValue(reader, editorId) is { } value && double.IsFinite(value) ? value : fallback;

        double PositiveOr(string editorId, double fallback) =>
            GmstSettings.FloatValue(reader, editorId) is { } value && double.IsFinite(value) && value > 0.0 ? value : fallback;

        double NonNegativeOr(string editorId, double fallback) =>
            GmstSettings.FloatValue(reader, editorId) is { } value && double.IsFinite(value) && value >= 0.0 ? value : fallback;

        return new ExplosionPhysicsSettings(
            ClutterUpBias: FiniteOr(ClutterUpBiasSetting, ExplosionPhysics.DefaultUpwardBias),
            MaxImpulseFo4: PositiveOr(MaxImpulseSetting, ExplosionPhysics.MaxImpulseFo4),
            WaterRadiusRatio: PositiveOr(WaterRadiusRatioSetting, ExplosionPhysics.WaterRadiusRatio),
            LosBufferFo4: NonNegativeOr(LosBufferSetting, ExplosionPhysics.LosBufferFo4),
            LosDistanceMarginFo4: NonNegativeOr(LosBufferDistanceSetting, ExplosionPhysics.LosDistanceMarginFo4));
    }
}
