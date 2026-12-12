namespace OpenCommonwealth.Services.Combat
{
public enum FootstepCategory
{
    Walking,
    Running,
    Sprinting,
    Sneaking,
    Jumping,
    Landing,
}

public static class FootstepRules
{
    public const double MaxLevelFactor = 8.0;
    public const float SneakSpeed = 1.5f;
    public const float RunSpeed = 5f;

    public static bool IsRunning(float speed)
        => float.IsFinite(speed) && speed > SneakSpeed && speed <= RunSpeed;

    public static bool IsSprinting(float speed)
        => float.IsFinite(speed) && speed > RunSpeed;

    public static FootstepCategory CategoryOf(bool sneaking, bool sprinting, bool walking) =>
        sneaking ? FootstepCategory.Sneaking : sprinting ? FootstepCategory.Sprinting : walking ? FootstepCategory.Walking : FootstepCategory.Running;

    public static FootstepCategory CategoryOf(bool sneaking, bool sprinting, bool walking, bool jumping, bool landing) =>
        landing ? FootstepCategory.Landing : jumping ? FootstepCategory.Jumping : CategoryOf(sneaking, sprinting, walking);

    public static FootstepCategory FallbackCategory(FootstepCategory category) =>
        category == FootstepCategory.Jumping ? FootstepCategory.Walking
        : category == FootstepCategory.Landing ? FootstepCategory.Running
        : category;

    public static double IntervalSeconds(FootstepCategory category) =>
        category == FootstepCategory.Sprinting ? 0.32
        : category == FootstepCategory.Sneaking ? 0.7
        : category == FootstepCategory.Jumping || category == FootstepCategory.Landing ? 0.0
        : 0.48;

    public static float ScaledLoudness(float baseLoudness, double? soundLevel)
    {
        if (!float.IsFinite(baseLoudness) || baseLoudness <= 0f) return 0f;
        if (soundLevel is not { } level || !double.IsFinite(level) || level <= 0.0) return baseLoudness;
        double scaled = baseLoudness * Math.Min(level, MaxLevelFactor);
        return scaled >= float.MaxValue ? float.MaxValue : (float)scaled;
    }

    public static T? PickStepImpact<T>(IReadOnlyList<(T? Material, T? Impact)> pairs, T? material, Func<T, T?> parentOf)
        where T : struct, IEquatable<T> =>
        CombatSoundRules.PickImpact(pairs, material, parentOf) ?? CombatSoundRules.PickImpact(pairs, null, parentOf);
}
}
