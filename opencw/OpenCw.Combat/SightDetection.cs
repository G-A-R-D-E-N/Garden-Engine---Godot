using System;

namespace OpenCommonwealth.Services.Combat;

public sealed record SightRules
{
    public required float MaxDistance { get; init; }
    public required float ExteriorDistanceMult { get; init; }
    public required float TargetObservedDistanceMult { get; init; }
    public required float FlyingDistanceMult { get; init; }
    public required float LargeActorDistanceMult { get; init; }
    public required float CombatNonTargetDistanceMult { get; init; }
    public required float LosDistanceAngle { get; init; }
    public required float LosDistanceMultExterior { get; init; }
    public required float LosDistanceMultInterior { get; init; }
    public required float ViewCone { get; init; }
    public required float VerticalUpMinAngle { get; init; }
    public required float VerticalUpMaxAngle { get; init; }
    public required float VerticalUpMult { get; init; }
    public required float VerticalDownMinAngle { get; init; }
    public required float VerticalDownMaxAngle { get; init; }
    public required float VerticalDownMult { get; init; }
    public required float LightLevelMax { get; init; }
    public required float NightEyeMult { get; init; }
    public required float DistanceExponent { get; init; }
    public required float VisualBaseValue { get; init; }
    public required float PerceptionSkillMin { get; init; }
    public required float PerceptionSkillMax { get; init; }
    public required float AlertMod { get; init; }
    public required float CombatMod { get; init; }
    public required float AmbushTargetMod { get; init; }
    public required float AgilitySkillMin { get; init; }
    public required float AgilitySkillMax { get; init; }
    public required float SkillMult { get; init; }
    public required float LightExteriorMult { get; init; }
    public required float LightInteriorMult { get; init; }
    public required float SneakLightMod { get; init; }
    public required float LightMoveMult { get; init; }
    public required float LightRunMult { get; init; }
    public required float StealthBoyMult { get; init; }
    public required float VisualMinValue { get; init; }
    public required float VisualMinAngle { get; init; }
    public required float VisualMinDistanceMin { get; init; }
    public required float VisualMinDistanceMax { get; init; }
}

public sealed record SightQuery
{
    public float Distance { get; init; }
    public float Angle { get; init; }
    public float Elevation { get; init; }
    public float Light { get; init; }
    public bool Exterior { get; init; }
    public bool Flying { get; init; }
    public bool TargetIsPlayer { get; init; }
    public bool CombatTarget { get; init; }
    public bool Observed { get; init; }
    public bool InCombat { get; init; }
    public bool Alert { get; init; }
    public bool Ambush { get; init; }
    public bool Sneaking { get; init; }
    public bool Moving { get; init; }
    public bool Running { get; init; }
    public float Perception { get; init; }
    public float Agility { get; init; }
    public float SneakValue { get; init; }
    public float Blindness { get; init; }
    public float Invisibility { get; init; }
    public float NightEye { get; init; }
    public float SizeMult { get; init; } = 1f;
    public float LightScale { get; init; } = 1f;
    public float MovementScale { get; init; } = 1f;

    public bool FullyInvisible => Invisibility >= 100f;
}

public readonly record struct SightReading(bool Sees, float Level)
{
    public bool Detected => Sees && Level > 0f;
}

public static class SightValues
{
    public static float? Resolve(float? held, float bonus, Func<float?> stored, Func<float?> spawned)
        => held ?? (stored() ?? spawned()) + bonus;
}

public static class SightFormula
{
    public static float Range(SightRules rules, SightQuery query)
    {
        float range = rules.MaxDistance;
        if (query.Exterior) range *= rules.ExteriorDistanceMult;
        if (query.CombatTarget && query.Observed) range *= rules.TargetObservedDistanceMult;
        if (query.Flying) range *= rules.FlyingDistanceMult;
        if (query.SizeMult > 1f) range *= rules.LargeActorDistanceMult * query.SizeMult;
        if (!query.TargetIsPlayer && query.InCombat && !query.CombatTarget) range *= rules.CombatNonTargetDistanceMult;
        return range;
    }

    public static bool InRange(SightRules rules, SightQuery query) => query.Distance < Range(rules, query);

    public static float LineRange(SightRules rules, SightQuery query)
    {
        float range = Range(rules, query);
        if (query.CombatTarget || query.Angle <= rules.LosDistanceAngle) return range;
        float end = query.Exterior ? rules.LosDistanceMultExterior : rules.LosDistanceMultInterior;
        return range * Ramp(query.Angle, rules.LosDistanceAngle, 180f, end);
    }

    public static bool InCone(SightRules rules, float angle) => angle < rules.ViewCone / 2f;

    public static float VisualRange(SightRules rules, SightQuery query)
    {
        float range = Range(rules, query);
        if (!query.Alert && query.TargetIsPlayer && !query.Flying) range *= VerticalMult(rules, query.Elevation);
        if (query.Invisibility > 0f && !query.FullyInvisible) range *= (100f - query.Invisibility) / 100f;
        return range;
    }

    public static float LightLevel(SightRules rules, SightQuery query)
    {
        float level = TunableMath.Clamp01(query.Light) * rules.LightLevelMax;
        if (query.NightEye > 0f) level *= rules.NightEyeMult;
        return Math.Min(level, rules.LightLevelMax) * query.LightScale;
    }

    public static float LightTerm(SightRules rules, float lightLevel, bool exterior)
        => lightLevel * (exterior ? rules.LightExteriorMult : rules.LightInteriorMult) + rules.SneakLightMod;

    public static float Falloff(float range, float distance, float exponent)
        => range > 0f && distance < range ? MathF.Pow((range - distance) / range, exponent) : 0f;

    public static float Level(SightRules rules, SightQuery query, bool sees)
    {
        float level = rules.VisualBaseValue;
        if (!sees) return level;
        float light = LightLevel(rules, query);
        float falloff = Falloff(VisualRange(rules, query), query.Distance, rules.DistanceExponent);
        level += falloff * Awareness(rules, query) * rules.SkillMult;
        level -= Darkness(rules, light) * SneakSkill(rules, query) * rules.SkillMult;
        level += Visibility(rules, query) * falloff * LightTerm(rules, light, query.Exterior);
        return CloseRangeFloor(rules, query, level);
    }

    public static SightReading Evaluate(SightRules rules, SightQuery query, Func<bool> hasLine)
    {
        if (!InRange(rules, query)) return default;
        bool sees = InCone(rules, query.Angle) && LineRange(rules, query) >= query.Distance && hasLine();
        return new SightReading(sees, Level(rules, query, sees));
    }

    public static float Strength(SightRules rules, SightReading reading)
    {
        if (!reading.Detected) return 0f;
        return rules.VisualMinValue > 0f ? TunableMath.Clamp01(reading.Level / rules.VisualMinValue) : 1f;
    }

    public static float YawDegrees(float forwardX, float forwardZ, float towardX, float towardZ)
    {
        float cross = forwardX * towardZ - forwardZ * towardX;
        float dot = forwardX * towardX + forwardZ * towardZ;
        return MathF.Abs(MathF.Atan2(cross, dot)) * 180f / MathF.PI;
    }

    public static float ElevationDegrees(float rise, float targetHeight, float run)
    {
        float toBase = MathF.Atan2(rise, run) * 180f / MathF.PI;
        if (toBase >= 0f) return toBase;
        return MathF.Min(0f, MathF.Atan2(rise + targetHeight, run) * 180f / MathF.PI);
    }

    private static float VerticalMult(SightRules rules, float elevation)
    {
        bool up = elevation > 0f;
        float angle = MathF.Abs(elevation);
        float start = MathF.Abs(up ? rules.VerticalUpMinAngle : rules.VerticalDownMinAngle);
        if (!(angle > start)) return 1f;
        float end = MathF.Abs(up ? rules.VerticalUpMaxAngle : rules.VerticalDownMaxAngle);
        return Ramp(angle, start, end, up ? rules.VerticalUpMult : rules.VerticalDownMult);
    }

    private static float Ramp(float value, float start, float end, float endMult)
    {
        float t = end > start ? Math.Clamp((value - start) / (end - start), 0f, 1f) : 1f;
        return 1f + (endMult - 1f) * t;
    }

    private static float Awareness(SightRules rules, SightQuery query)
    {
        float mods = 1f
            + (query.Alert ? rules.AlertMod : 0f)
            + (query.Alert && !query.CombatTarget ? rules.CombatMod : 0f)
            + (query.Ambush ? rules.AmbushTargetMod : 0f);
        return mods * (rules.PerceptionSkillMin + (rules.PerceptionSkillMax - rules.PerceptionSkillMin) * query.Perception * 0.1f);
    }

    private static float SneakSkill(SightRules rules, SightQuery query)
        => query.Sneaking
            ? rules.AgilitySkillMin + (rules.AgilitySkillMax - rules.AgilitySkillMin) * query.Agility * 0.1f + query.SneakValue
            : 0f;

    private static float Darkness(SightRules rules, float lightLevel)
        => rules.LightLevelMax > 0f ? Math.Max(0f, (rules.LightLevelMax - lightLevel) / rules.LightLevelMax) : 0f;

    private static float Visibility(SightRules rules, SightQuery query)
    {
        float movement = 1f + ((query.Moving ? rules.LightMoveMult : 0f) + (query.Running ? rules.LightRunMult : 0f)) * query.MovementScale;
        float vision = (100f - query.Blindness) * 0.01f;
        float invisible = query.FullyInvisible ? rules.StealthBoyMult : 1f;
        return movement * vision * invisible * rules.LargeActorDistanceMult * query.SizeMult;
    }

    private static float CloseRangeFloor(SightRules rules, SightQuery query, float level)
    {
        bool applies = !query.FullyInvisible
            && level < rules.VisualMinValue
            && query.Distance > 0f
            && query.Distance < rules.VisualMinDistanceMax
            && query.Angle < rules.VisualMinAngle;
        if (!applies) return level;
        float span = rules.VisualMinDistanceMin - rules.VisualMinDistanceMax;
        float t = span < 0f ? Math.Clamp((query.Distance - rules.VisualMinDistanceMax) / span, 0f, 1f) : 1f;
        return level + (rules.VisualMinValue - level) * t;
    }
}
