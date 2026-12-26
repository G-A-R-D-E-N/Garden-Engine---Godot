using System;
using System.Globalization;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Combat;

public readonly record struct FallLandingResult(
    double RawDamage,
    double FinalDamage,
    double LeftLegDamage,
    double RightLegDamage);

public sealed record FallDamageSettings(
    double HeightMin,
    double Mult,
    double Exponent,
    double SubmergedLimit = double.PositiveInfinity,
    double HeightMinMult = 1.0,
    double LegDamageMult = 1.0,
    double? NpcHeightMin = null,
    double? NpcMult = null,
    double? NpcExponent = null)
{
    public const string HeightMinSetting = "fJumpFallHeightMin";
    public const string MultSetting = "fJumpFallHeightMult";
    public const string ExponentSetting = "fJumpFallHeightExponent";
    public const string NpcHeightMinSetting = "fJumpFallHeightMinNPC";
    public const string NpcMultSetting = "fJumpFallHeightMultNPC";
    public const string NpcExponentSetting = "fJumpFallHeightExponentNPC";
    public const string SubmergedSetting = "fShouldersUnderwaterThreshold";
    public const double DefaultLegCrippleChance = 0.5;

    public double Damage(double heightUnits, double submergedFraction) =>
        Damage(heightUnits, submergedFraction, noFallDamage: false, isNpc: false);

    public double Damage(double heightUnits, double submergedFraction, bool noFallDamage, bool isNpc = false)
    {
        if (noFallDamage || submergedFraction >= SubmergedLimit) return 0;
        var min = isNpc && NpcHeightMin is { } npcMin ? npcMin : HeightMin;
        var mult = isNpc && NpcMult is { } npcMult ? npcMult : Mult;
        var exponent = isNpc && NpcExponent is { } npcExp ? npcExp : Exponent;
        var minMult = double.IsFinite(HeightMinMult) && HeightMinMult > 0 ? HeightMinMult : 1.0;
        var effectiveMin = min * minMult;
        if (!(heightUnits > effectiveMin)) return 0;
        var damage = Math.Pow((heightUnits - effectiveMin) * mult, exponent);
        return double.IsFinite(damage) && damage > 0 ? damage : 0;
    }

    public FallLandingResult Evaluate(
        double heightUnits,
        double submergedFraction,
        bool noFallDamage = false,
        bool inPowerArmor = false,
        Func<double, double>? perkModifier = null,
        Func<double>? roll = null,
        bool isNpc = false)
    {
        if (noFallDamage || inPowerArmor) return default;
        var raw = Damage(heightUnits, submergedFraction, noFallDamage: false, isNpc: isNpc);
        if (!(raw > 0)) return default;
        var final = perkModifier is not null ? perkModifier(raw) : raw;
        if (!double.IsFinite(final) || !(final > 0)) return new FallLandingResult(raw, 0, 0, 0);
        var legMult = double.IsFinite(LegDamageMult) && LegDamageMult > 0 ? LegDamageMult : 1.0;
        var nextRoll = roll ?? Random.Shared.NextDouble;
        var leftLeg = nextRoll() < DefaultLegCrippleChance ? final * legMult : 0;
        var rightLeg = nextRoll() < DefaultLegCrippleChance ? final * legMult : 0;
        return new FallLandingResult(raw, final, leftLeg, rightLeg);
    }

    public static FallDamageSettings? Read(IRecordReader reader)
    {
        double? Value(string name) => GmstSettings.FloatOrNull(reader, name) is { } value ? double.Parse(value.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture) : null;
        if (Value(HeightMinSetting) is not { } min || Value(MultSetting) is not { } mult || Value(ExponentSetting) is not { } exponent) return null;
        return new(
            min,
            mult,
            exponent,
            Value(SubmergedSetting) ?? double.PositiveInfinity,
            1.0,
            1.0,
            Value(NpcHeightMinSetting),
            Value(NpcMultSetting),
            Value(NpcExponentSetting));
    }
}

public sealed class FallTracker
{
    private double? _peak;

    public double? Update(bool onFloor, double height)
    {
        if (!onFloor)
        {
            _peak = Math.Max(_peak ?? height, height);
            return null;
        }
        var drop = _peak - height;
        _peak = null;
        return drop > 0 ? drop : null;
    }

    public void Reset() => _peak = null;
}
