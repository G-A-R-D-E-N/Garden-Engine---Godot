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
    float? WeaponAccuracy,
    VatsMagazine? Magazine = null);

public sealed record VatsCandidate(
    string Id,
    string Name,
    int Level,
    double Health,
    bool Alive,
    string BaseKey,
    float Distance,
    IReadOnlyList<VatsResistance> Resistances)
{
    public VatsMeleeTargetState MeleeTargetState { get; init; }
}

public interface IVatsScene
{
    string? InitialTargetId { get; }

    VatsShooter? Shooter();

    IReadOnlyList<VatsCandidate> Candidates();

    VatsPartState? PartState(VatsCandidate candidate, VatsBodyPart part);

    bool StillValid();

    VatsPoint? ViewSize => null;
}

public sealed class VatsHost(
    IVatsScene scene,
    IBodyPartSource bodyParts,
    VatsChanceSettings settings,
    Func<double>? hitChanceFactor = null,
    Func<byte, double, double>? hitChancePerk = null,
    Func<double, double>? meleeMaxDistance = null) : IVatsTargets
{
    private readonly Dictionary<string, IReadOnlyList<VatsBodyPart>> _parts = new(StringComparer.OrdinalIgnoreCase);

    private List<VatsPick> _offered = [];

    public string? InitialTargetId => VatsPick.Pick(scene.InitialTargetId, _offered);

    public VatsSnapshot Snapshot()
    {
        _offered = [];
        if (scene.Shooter() is not { } shooter)
            return new VatsSnapshot([], 0, 0, 0, false, false);
        var targets = new List<VatsTarget>();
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
        return new VatsSnapshot(targets, shooter.ActionPoints, shooter.MaxActionPoints, shooter.Critical, shooter.CriticalReady, scene.StillValid(), view.X, view.Y, shooter.Magazine, VatsChance.DisplayCap(settings));
    }

    private IReadOnlyList<VatsPart> PartsOf(VatsShooter shooter, VatsCandidate c)
    {
        if (!c.Alive || shooter.WeaponAccuracy is not { } accuracy)
            return [];
        if (!_parts.TryGetValue(c.BaseKey, out var body))
            _parts[c.BaseKey] = body = VatsBodyParts.Targetable(bodyParts, c.BaseKey);
        float? effectiveMeleeMax = settings.MeleeMaxDistance is { } baseMax && meleeMaxDistance is not null
            ? (float)meleeMaxDistance(baseMax)
            : settings.MeleeMaxDistance;
        var aim = new VatsAim(c.Distance, shooter.WeaponType, shooter.WeaponMaxRange, shooter.AimConeDegrees, accuracy, shooter.Perception, shooter.CrippledArms)
        {
            MeleeMaxDistance = effectiveMeleeMax,
            TargetState = c.MeleeTargetState,
        };
        if (hitChancePerk is not null)
            return VatsPartChances.Build(settings, body, aim, part => scene.PartState(c, part), hitChancePerk) ?? [];
        var perkFactor = hitChanceFactor?.Invoke() ?? 1.0;
        return VatsPartChances.Build(settings, body, aim, part => scene.PartState(c, part), perkFactor) ?? [];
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
    float? AimModelMinConeDegrees,
    float WeaponAccuracy,
    float Perception,
    int CrippledArmCount)
{
    public float? MeleeMaxDistance { get; init; }

    public VatsMeleeTargetState TargetState { get; init; }
}

public readonly record struct VatsPartState(float Visibility, int ApCost, double Health, bool Crippled, VatsPoint? Screen);

public static class VatsPartChances
{
    private readonly record struct VatsPerkPolicy(double MeleeFactor, Func<byte, double, double>? Ranged);

    public static IReadOnlyList<VatsPart>? Build(
        VatsChanceSettings settings, IReadOnlyList<VatsBodyPart> parts, in VatsAim aim, Func<VatsBodyPart, VatsPartState?> state) =>
        Build(settings, parts, aim, state, (Func<byte, double, double>?)null);

    public static IReadOnlyList<VatsPart>? Build(
        VatsChanceSettings settings, IReadOnlyList<VatsBodyPart> parts, in VatsAim aim, Func<VatsBodyPart, VatsPartState?> state, double perkFactor)
    {
        var factor = double.IsFinite(perkFactor) && perkFactor >= 0 ? perkFactor : 1.0;
        return BuildCore(settings, parts, aim, state, new VatsPerkPolicy(factor, (_, chance) => chance * factor));
    }

    public static IReadOnlyList<VatsPart>? Build(
        VatsChanceSettings settings, IReadOnlyList<VatsBodyPart> parts, in VatsAim aim, Func<VatsBodyPart, VatsPartState?> state, Func<byte, double, double>? applyPerk) =>
        BuildCore(settings, parts, aim, state, new VatsPerkPolicy(1.0, applyPerk));

    private static IReadOnlyList<VatsPart>? BuildCore(
        VatsChanceSettings settings,
        IReadOnlyList<VatsBodyPart> parts,
        in VatsAim aim,
        Func<VatsBodyPart, VatsPartState?> state,
        VatsPerkPolicy perks)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentNullException.ThrowIfNull(state);
        var melee = aim.WeaponType < VatsChance.FirstRangedWeaponType;
        float? meleeChance = null;
        if (melee)
        {
            meleeChance = VatsChance.MeleeFraction(settings, aim.Distance, aim.MeleeMaxDistance, aim.TargetState, perks.MeleeFactor);
            if (meleeChance is null)
                return null;
            if (!(meleeChance.Value > 0f))
                return [];
        }
        var maxChance = VatsChance.DisplayCap(settings);
        var rows = new List<VatsPart>(parts.Count);
        foreach (var part in parts)
        {
            if (state(part) is not { } s)
                continue;
            var input = new VatsChanceInput(
                aim.Distance, aim.WeaponType, aim.WeaponMaxRange, aim.AimModelMinConeDegrees, aim.WeaponAccuracy,
                aim.Perception, aim.CrippledArmCount, s.Visibility, (byte)Math.Clamp(part.BaseHitChance, 0, byte.MaxValue));
            var chance = melee
                ? meleeChance
                : VatsChance.FractionWithPerks(settings, input, perks.Ranged is null ? null : c => perks.Ranged(part.PartType, c));
            if (chance is not { } fraction)
                return null;
            var percent = VatsMenuModel.DisplayChance(VatsChance.Percent(fraction), maxChance);
            rows.Add(new VatsPart(
                part.PartType.ToString(CultureInfo.InvariantCulture), part.Name, percent, s.Health, s.Crippled, s.ApCost, s.Screen));
        }
        return rows;
    }
}
}
