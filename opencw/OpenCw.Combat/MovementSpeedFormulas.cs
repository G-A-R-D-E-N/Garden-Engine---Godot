using System;

namespace OpenCommonwealth.Services.Combat;

public sealed record MovementEncumbranceSettings(
    float WeightMin,
    float WeightMax,
    float EncumEffect,
    float EncumEffectNoWeapon,
    float MinWeightFactor)
{
    public const string WeightMinSetting = "fMoveWeightMin";
    public const string WeightMaxSetting = "fMoveWeightMax";
    public const string EncumEffectSetting = "fMoveEncumEffect";
    public const string EncumEffectNoWeaponSetting = "fMoveEncumEffectNoWeapon";
    public const string MinWeightFactorSetting = "fMoveWeightFactorSpeedPercentageMin";

    public static MovementEncumbranceSettings? Read(Func<string, float?> setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        var min = setting(WeightMinSetting);
        var max = setting(WeightMaxSetting);
        var encum = setting(EncumEffectSetting);
        var encumNoWeapon = setting(EncumEffectNoWeaponSetting);
        var minFactor = setting(MinWeightFactorSetting);
        if (min is not { } wMin || max is not { } wMax || encum is not { } e)
            return null;
        if (!float.IsFinite(wMin) || !float.IsFinite(wMax) || !(wMax > wMin) || !float.IsFinite(e))
            return null;
        var eNoWeapon = encumNoWeapon is { } nw && float.IsFinite(nw) ? nw : e;
        var factorMin = minFactor is { } mf && float.IsFinite(mf) && mf >= 0f ? mf : 0f;
        return new MovementEncumbranceSettings(wMin, wMax, e, eNoWeapon, factorMin);
    }

    public float EquippedWeightMultiplier(float equippedWeight, bool weaponDrawn)
    {
        if (!float.IsFinite(equippedWeight) || equippedWeight <= 0f || !(WeightMax > WeightMin) || equippedWeight <= WeightMin)
            return 1f;
        var clamped = MathF.Min(equippedWeight, WeightMax);
        var encumbrance = (clamped - WeightMin) / (WeightMax - WeightMin);
        var effect = weaponDrawn ? EncumEffect : EncumEffectNoWeapon;
        if (!float.IsFinite(effect) || effect <= 0f)
            return 1f;
        var raw = 1f - encumbrance * effect;
        var floor = float.IsFinite(MinWeightFactor) && MinWeightFactor > 0f ? Math.Min(MinWeightFactor, 1f) : 0f;
        return Math.Clamp(raw, floor, 1f);
    }
}

public static class MovementSpeedModifiers
{
    public static float SpeedMultFactor(float? speedMultActorValue)
    {
        if (speedMultActorValue is not { } value || !float.IsFinite(value))
            return 1f;
        var factor = value * 0.01f;
        return factor > 0f ? factor : 1f;
    }

    public static float CrippledLegMultiplier(bool leftLegCrippled, bool rightLegCrippled, float oneLegMult, float bothLegsMult) =>
        (leftLegCrippled, rightLegCrippled) switch
        {
            (true, true) => ValidMult(bothLegsMult),
            (false, false) => 1f,
            _ => ValidMult(oneLegMult),
        };

    public static float TotalMultiplier(
        float equippedWeight,
        bool weaponDrawn,
        float? speedMultActorValue,
        float crippledLegMult,
        MovementEncumbranceSettings? encumbrance)
    {
        var weightMult = encumbrance?.EquippedWeightMultiplier(equippedWeight, weaponDrawn) ?? 1f;
        var speedMult = SpeedMultFactor(speedMultActorValue);
        var legMult = ValidMult(crippledLegMult);
        return weightMult * speedMult * legMult;
    }

    private static float ValidMult(float value) =>
        float.IsFinite(value) && value > 0f ? value : 1f;
}
