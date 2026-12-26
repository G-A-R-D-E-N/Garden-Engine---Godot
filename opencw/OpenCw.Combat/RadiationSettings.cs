using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Combat;

public sealed record RadiationRule(float LethalRads, float Curve, float MinimumFraction)
{
    public float? HealthLimit(float permanentMaxHealth, float rads)
    {
        var floor = MinimumFraction * permanentMaxHealth;
        var remaining = (LethalRads - rads) / LethalRads;
        if (Curve != 1 && remaining < 0) remaining = 0;
        var limit = MathF.Pow(remaining, Curve) * (permanentMaxHealth - floor) + floor;
        if (float.IsNaN(limit) || float.IsPositiveInfinity(limit)) return null;
        return limit < 0 ? 0 : limit;
    }
}

public static class RadiationSettings
{
    public const string LethalRadsSetting = "fLethalRads";
    public const string HealthCurveSetting = "fRadiationHealthCurve";
    public const string HealthMinSetting = "fRadiationHealthMin";

    public static RadiationRule? Rule { get; private set; }

    public static Func<double, double>? PerkRads { get; set; }

    public static Func<bool>? PerkRadsUnread { get; set; }

    public static Func<double?>? PerkHealthPerRad { get; set; }

    public static bool Load(Func<string, float?> setting, ICollection<string>? missing = null)
    {
        ArgumentNullException.ThrowIfNull(setting);
        float? Value(string name)
        {
            var value = setting(name);
            if (value is null) missing?.Add(name);
            return value;
        }

        var lethal = Value(LethalRadsSetting);
        var curve = Value(HealthCurveSetting);
        var minimum = Value(HealthMinSetting);
        Rule = lethal is { } l && curve is { } c && minimum is { } m ? new RadiationRule(l, c, m) : null;
        return Rule is not null;
    }

    public static void Reset()
    {
        Rule = null;
        PerkRads = null;
        PerkRadsUnread = null;
        PerkHealthPerRad = null;
    }
}

public sealed record FatigueRule(float LethalFatigue, float Curve, float MinimumFraction)
{
    public float? ActionPointsLimit(float permanentMaxActionPoints, float fatigue)
    {
        if (LethalFatigue <= 0f) return null;
        var floor = MinimumFraction * permanentMaxActionPoints;
        var remaining = (LethalFatigue - fatigue) / LethalFatigue;
        if (Curve != 1f && remaining < 0f) remaining = 0f;
        var limit = MathF.Pow(remaining, Curve) * (permanentMaxActionPoints - floor) + floor;
        if (float.IsNaN(limit) || float.IsPositiveInfinity(limit)) return null;
        return limit < 0f ? 0f : limit;
    }
}

public static class FatigueSettings
{
    public const string LethalFatigueSetting = "fLethalFatigue";
    public const string ActionPointsCurveSetting = "fFatigueAPCurve";
    public const string ActionPointsMinSetting = "fFatigueAPMin";

    public static FatigueRule? Rule { get; private set; }

    public static Func<double, double>? PerkFatigue { get; set; }

    public static bool Load(Func<string, float?> setting, ICollection<string>? missing = null)
    {
        ArgumentNullException.ThrowIfNull(setting);
        float? Value(string name)
        {
            var value = setting(name);
            if (value is null) missing?.Add(name);
            return value;
        }

        var lethal = Value(LethalFatigueSetting);
        var curve = Value(ActionPointsCurveSetting);
        var minimum = Value(ActionPointsMinSetting);
        Rule = lethal is { } l && curve is { } c && minimum is { } m ? new FatigueRule(l, c, m) : null;
        return Rule is not null;
    }

    public static void Reset()
    {
        Rule = null;
        PerkFatigue = null;
    }
}
