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
    Swimming,
}

public static class FootstepRules
{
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

    public static FootstepCategory? ListedCategory(FootstepCategory moving, Func<FootstepCategory, bool> lists)
    {
        foreach (var category in new[] { moving, FootstepCategory.Walking, FootstepCategory.Running, FootstepCategory.Sprinting })
            if (lists(category)) return category;
        return null;
    }

    public static bool TagFits(FootstepCategory category, string? tag)
    {
        bool up = string.Equals(tag, "JumpUp", StringComparison.OrdinalIgnoreCase);
        bool down = string.Equals(tag, "JumpDown", StringComparison.OrdinalIgnoreCase);
        return category == FootstepCategory.Jumping ? up : category == FootstepCategory.Landing ? down : !up && !down;
    }

    public static bool MayUseAnyTag(FootstepCategory category) =>
        category == FootstepCategory.Jumping || category == FootstepCategory.Landing;

    public static double IntervalSeconds(FootstepCategory category) =>
        category == FootstepCategory.Sprinting ? 0.32
        : category == FootstepCategory.Sneaking ? 0.7
        : category == FootstepCategory.Jumping || category == FootstepCategory.Landing ? 0.0
        : 0.48;

    public static T? PickStepImpact<T>(IReadOnlyList<(T? Material, T? Impact)> pairs, T? material, Func<T, T?> parentOf)
        where T : struct, IEquatable<T> =>
        CombatSoundRules.PickImpact(pairs, material, parentOf) ?? CombatSoundRules.PickImpact(pairs, null, parentOf);
}
}
