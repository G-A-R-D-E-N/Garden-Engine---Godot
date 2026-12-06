namespace OpenCommonwealth.Services.Ui.Vats
{
public sealed record VatsShooter(
    float Perception,
    int CrippledArms,
    int ActionPoints,
    int MaxActionPoints,
    double Critical,
    bool CriticalReady,
    int WeaponType,
    float WeaponMaxRange,
    float? AimConeDegrees,
    float? WeaponAccuracy);

public sealed record VatsCandidate(
    string Id,
    string Name,
    int Level,
    double Health,
    bool Alive,
    string BaseKey,
    float Distance,
    IReadOnlyList<VatsResistance> Resistances);

public interface IVatsScene
{
    string? InitialTargetId { get; }

    VatsShooter? Shooter();

    IReadOnlyList<VatsCandidate> Candidates();

    VatsPartState? PartState(VatsCandidate candidate, VatsBodyPart part);

    bool StillValid();

    VatsPoint? ViewSize => null;
}

public sealed class VatsHost(IVatsScene scene, IBodyPartSource bodyParts, VatsChanceSettings settings) : IVatsTargets
{
    private readonly Dictionary<string, IReadOnlyList<VatsBodyPart>> _parts = new();

    private List<VatsPick> _offered = [];

    public string? InitialTargetId => VatsTargetPicker.Pick(scene.InitialTargetId, _offered);

    public VatsSnapshot Snapshot()
    {
        if (scene.Shooter() is not { } shooter)
            return new VatsSnapshot([], 0, 0, 0, false, false);
        var targets = new List<VatsTarget>();
        _offered = [];
        foreach (var c in scene.Candidates())
        {
            var parts = PartsOf(shooter, c);
            if (parts.Count > 0)
            {
                targets.Add(new VatsTarget(c.Id, c.Name, c.Level, c.Health, c.Alive, c.Resistances, parts));
                _offered.Add(new VatsPick(c.Id, c.Alive));
            }
        }
        var view = scene.ViewSize ?? new VatsPoint(1920, 1080);
        return new VatsSnapshot(targets, shooter.ActionPoints, shooter.MaxActionPoints, shooter.Critical, shooter.CriticalReady, scene.StillValid(), view.X, view.Y);
    }

    private IReadOnlyList<VatsPart> PartsOf(VatsShooter shooter, VatsCandidate c)
    {
        if (!c.Alive || shooter.WeaponAccuracy is not { } accuracy)
            return [];
        if (!_parts.TryGetValue(c.BaseKey, out var body))
            _parts[c.BaseKey] = body = VatsBodyParts.Targetable(bodyParts, c.BaseKey);
        var aim = new VatsAim(c.Distance, shooter.WeaponType, shooter.WeaponMaxRange, shooter.AimConeDegrees, accuracy, shooter.Perception, shooter.CrippledArms);
        return VatsPartChances.Build(settings, body, aim, part => scene.PartState(c, part)) ?? [];
    }
}
}

namespace OpenCommonwealth.Services.Ui.Vats
{
using global::System.Globalization;

public readonly record struct VatsAim(
    float Distance,
    int WeaponType,
    float WeaponMaxRange,
    float? AimModelMaxConeDegrees,
    float WeaponAccuracy,
    float Perception,
    int CrippledArmCount);

public readonly record struct VatsPartState(float Visibility, int ApCost, double Health, bool Crippled, VatsPoint? Screen);

public static class VatsPartChances
{
    public static IReadOnlyList<VatsPart>? Build(
        VatsChanceSettings settings, IReadOnlyList<VatsBodyPart> parts, in VatsAim aim, Func<VatsBodyPart, VatsPartState?> state)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentNullException.ThrowIfNull(state);
        if (aim.WeaponType < VatsChance.FirstRangedWeaponType)
            return null;
        var rows = new List<VatsPart>(parts.Count);
        foreach (var part in parts)
        {
            if (state(part) is not { } s)
                continue;
            var input = new VatsChanceInput(
                aim.Distance, aim.WeaponType, aim.WeaponMaxRange, aim.AimModelMaxConeDegrees, aim.WeaponAccuracy,
                aim.Perception, aim.CrippledArmCount, s.Visibility, (byte)Math.Clamp(part.BaseHitChance, 0, byte.MaxValue));
            if (VatsChance.Fraction(settings, input) is not { } fraction)
                return null;
            rows.Add(new VatsPart(
                part.PartType.ToString(CultureInfo.InvariantCulture), part.Name, VatsChance.Percent(fraction), s.Health, s.Crippled, s.ApCost, s.Screen));
        }
        return rows;
    }
}
}

namespace OpenCommonwealth.Services.Ui.Vats
{
using global::System;
using global::System.Collections.Generic;

public readonly record struct VatsPick(string Id, bool Alive);

public static class VatsTargetPicker
{
    public static string? Pick(string? preferredId, IEnumerable<VatsPick> candidates)
    {
        if (preferredId is null) return null;
        foreach (var c in candidates)
            if (c.Alive && c.Id == preferredId) return c.Id;
        return null;
    }

    public static T? Resolve<T>(VatsMenuModel model, Func<string, T?> target) where T : class
        => model.Focus is { } focus ? target(focus.Id) : null;

    public static void Follow<T>(VatsMenuModel model, Func<string, T?> target, Action<T> focused) where T : class
        => model.FocusChanged += id => { if (target(id) is { } node) focused(node); };
}
}
