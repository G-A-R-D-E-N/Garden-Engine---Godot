namespace OpenCommonwealth.Services.Physics;

public sealed record SwimSettings(
    double? BreathBase,
    double? BreathMult,
    double? BreathDamage,
    double? SubmergedDepth,
    double? MoveSwimMult,
    double? MoveSwimRunMult)
{
    public const string BreathBaseSetting = "fActorSwimBreathTime";
    public const string BreathMultSetting = "fActorSwimBreathMult";
    public const string BreathDamageSetting = "fActorSwimBreathDamage";
    public const string SubmergedDepthSetting = "fSubmergedDepth";
    public const string MoveSwimMultSetting = "fMoveSwimMult";
    public const string MoveSwimRunMultSetting = "fMoveSwimRunMult";

    public static SwimSettings Empty { get; } = new(null, null, null, null, null, null);

    public static SwimSettings Read(Func<string, double?> gmstFloat)
    {
        if (gmstFloat is null) return Empty;
        return new SwimSettings(
            PositiveValue(gmstFloat(BreathBaseSetting)),
            PositiveValue(gmstFloat(BreathMultSetting)),
            PositiveValue(gmstFloat(BreathDamageSetting)),
            PositiveValue(gmstFloat(SubmergedDepthSetting)),
            PositiveValue(gmstFloat(MoveSwimMultSetting)),
            PositiveValue(gmstFloat(MoveSwimRunMultSetting)));
    }

    public bool HasBreath => PositiveValue(BreathBase) is not null;

    public double BreathCapacity(double endurance) =>
        PosD(HasValue(BreathBase) * (PositiveOr(BreathBase, null) + PositiveOr(BreathMult, null) * PosD(endurance)));

    public double DrowningDamagePerSecond => PositiveOr(BreathDamage, null);

    public double SubmergedDepthMeters(double fo4UnitsPerMeter) => Ratio(SubmergedDepth, fo4UnitsPerMeter);

    public double SwimSpeedMult(bool running) =>
        PositiveOr(Select(running, MoveSwimRunMult, null), MoveSwimMult);

    internal static double PosD(double value) => double.IsFinite(value) ? Math.Max(value, 0) : 0;

    private static int HasValue(double? value) => PositiveValue(value) is null ? 0 : 1;

    private static double Ratio(double? numerator, double denominator)
    {
        var scale = PosD(denominator);
        return scale > 0 ? PositiveOr(numerator, null) / scale : 0;
    }

    private static double? Select(bool condition, double? whenTrue, double? whenFalse) => condition ? whenTrue : whenFalse;

    private static double PositiveOr(double? primary, double? fallback) =>
        PositiveValue(primary) ?? PositiveValue(fallback) ?? 0;

    private static double? PositiveValue(double? value) =>
        value is { } number ? (PosD(number) > 0 ? number : null) : null;
}

public sealed record WaterTypeInfo(double DamagePerSecond, double RadiationPerSecond, uint Flags)
{
    public static WaterTypeInfo Empty { get; } = new(0, 0, 0);
}

public readonly record struct BreathTick(double Breath, double DrowningDamage, bool Submerged, bool Drowning, double Radiation = 0);

public sealed class BreathMeter
{
    private SwimSettings _settings;

    public BreathMeter(SwimSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
    }

    public double Breath { get; private set; } = double.PositiveInfinity;

    public double Capacity { get; private set; }

    public double BreathScale { get; set; } = 1.0;

    public bool IsSubmerged { get; private set; }

    public bool IsDrowning => IsSubmerged && Breath <= 0 && _settings.DrowningDamagePerSecond > 0;

    public SwimSettings Settings => _settings;

    public void UseSettings(SwimSettings next)
    {
        ArgumentNullException.ThrowIfNull(next);
        _settings = next;
        Capacity = _settings.BreathCapacity(LastEndurance) * SafeBreathScale();
        ClampBreathToCapacity();
    }

    private double SafeBreathScale() => double.IsFinite(BreathScale) && BreathScale > 0 ? BreathScale : 1.0;

    private void ClampBreathToCapacity()
    {
        if (HasFiniteBreath) Breath = Math.Min(Breath, Capacity);
    }

    private double LastEndurance { get; set; }

    public BreathTick Tick(double dt, bool headSubmerged, double endurance, WaterTypeInfo? water = null, bool inWater = false, bool waterBreathing = false)
    {
        LastEndurance = SwimSettings.PosD(endurance);
        if (!ValidDt(dt)) return Snapshot(0, 0);
        Capacity = _settings.BreathCapacity(LastEndurance) * SafeBreathScale();
        IsSubmerged = headSubmerged && !waterBreathing && Capacity > 0;
        var damage = WaterHazard(water, inWater, dt);
        if (Capacity <= 0) return TickWithoutBreath(water, inWater, dt, damage);
        EnsureBreathSeeded();
        ClampBreathToCapacity();
        damage += ApplyBreath(dt);
        return Snapshot(damage, WaterRads(water, inWater, dt));
    }

    private BreathTick TickWithoutBreath(WaterTypeInfo? water, bool inWater, double dt, double damage)
    {
        Breath = double.PositiveInfinity;
        return Snapshot(damage, WaterRads(water, inWater, dt));
    }

    private static bool ValidDt(double dt) => SwimSettings.PosD(dt) > 0;

    private void EnsureBreathSeeded()
    {
        if (!double.IsFinite(Breath)) Breath = Capacity;
    }

    private double ApplyBreath(double dt) => IsSubmerged ? DrainBreath(dt) : RecoverBreath(dt);

    private double DrainBreath(double dt)
    {
        var before = Breath;
        Breath = Math.Max(0, Breath - dt);
        var atZero = dt - Math.Min(dt, before);
        return DrowningDamageFor(atZero);
    }

    private double DrowningDamageFor(double atZero) =>
        atZero > 0 ? _settings.DrowningDamagePerSecond * atZero : 0;

    private double RecoverBreath(double dt)
    {
        Breath = Math.Min(Capacity, Breath + dt);
        return 0;
    }

    public void Reset()
    {
        Breath = Capacity > 0 ? Capacity : double.PositiveInfinity;
        IsSubmerged = false;
    }

    public double Fraction => HasFiniteBreath ? Math.Clamp(Breath / Capacity, 0, 1) : 1;

    public bool Visible => IsSubmerged || SwimSettings.PosD(Capacity - Breath) > 0;

    private bool HasFiniteBreath => Capacity > 0 && double.IsFinite(Breath);

    private static double WaterHazard(WaterTypeInfo? water, bool inWater, double dt) =>
        HazardRate(water, inWater, wet => wet.DamagePerSecond) * dt;

    private static double WaterRads(WaterTypeInfo? water, bool inWater, double dt) =>
        HazardRate(water, inWater, wet => wet.RadiationPerSecond) * dt;

    private static double HazardRate(WaterTypeInfo? water, bool inWater, Func<WaterTypeInfo, double> rate)
    {
        var wet = water ?? WaterTypeInfo.Empty;
        return SwimSettings.PosD(rate(wet)) * Active(inWater);
    }

    private static int Active(bool value) => value ? 1 : 0;

    private BreathTick Snapshot(double damage, double rads) =>
        new(Breath, damage, IsSubmerged, IsDrowning, rads);
}

public static class SwimRules
{
    public static bool HeadSubmerged(double eyeY, double surfaceY, double submergedDepthMeters)
    {
        if (!double.IsFinite(eyeY) || !double.IsFinite(surfaceY)) return false;
        var depth = CleanDepth(submergedDepthMeters);
        return eyeY < surfaceY - depth;
    }

    public static double BuoyantTargetY(double surfaceY, double eyeHeight, double submergedDepthMeters)
    {
        if (!double.IsFinite(surfaceY) || !double.IsFinite(eyeHeight)) return double.NaN;
        var depth = CleanDepth(submergedDepthMeters);
        return surfaceY - eyeHeight + depth;
    }

    private static double CleanDepth(double value) => SwimSettings.PosD(value);
}
