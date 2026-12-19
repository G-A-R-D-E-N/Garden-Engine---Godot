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

public sealed class VatsHost(IVatsScene scene, IBodyPartSource bodyParts, VatsChanceSettings settings, Func<double>? hitChanceFactor = null) : IVatsTargets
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
        return new VatsSnapshot(targets, shooter.ActionPoints, shooter.MaxActionPoints, shooter.Critical, shooter.CriticalReady, scene.StillValid(), view.X, view.Y, shooter.Magazine);
    }

    private IReadOnlyList<VatsPart> PartsOf(VatsShooter shooter, VatsCandidate c)
    {
        if (!c.Alive || shooter.WeaponAccuracy is not { } accuracy)
            return [];
        if (!_parts.TryGetValue(c.BaseKey, out var body))
            _parts[c.BaseKey] = body = VatsBodyParts.Targetable(bodyParts, c.BaseKey);
        var aim = new VatsAim(c.Distance, shooter.WeaponType, shooter.WeaponMaxRange, shooter.AimConeDegrees, accuracy, shooter.Perception, shooter.CrippledArms);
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
    float? AimModelMaxConeDegrees,
    float WeaponAccuracy,
    float Perception,
    int CrippledArmCount);

public readonly record struct VatsPartState(float Visibility, int ApCost, double Health, bool Crippled, VatsPoint? Screen);

public static class VatsPartChances
{
    public static IReadOnlyList<VatsPart>? Build(
        VatsChanceSettings settings, IReadOnlyList<VatsBodyPart> parts, in VatsAim aim, Func<VatsBodyPart, VatsPartState?> state) =>
        Build(settings, parts, aim, state, 1.0);

    public static IReadOnlyList<VatsPart>? Build(
        VatsChanceSettings settings, IReadOnlyList<VatsBodyPart> parts, in VatsAim aim, Func<VatsBodyPart, VatsPartState?> state, double perkFactor)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentNullException.ThrowIfNull(state);
        var melee = aim.WeaponType < VatsChance.FirstRangedWeaponType;
        if (melee && (settings.MeleeChanceToHit is null || settings.MeleeMaxDistance is null))
            return null;
        if (melee && !(aim.Distance <= settings.MeleeMaxDistance))
            return [];
        var rows = new List<VatsPart>(parts.Count);
        foreach (var part in parts)
        {
            if (state(part) is not { } s)
                continue;
            var input = new VatsChanceInput(
                aim.Distance, aim.WeaponType, aim.WeaponMaxRange, aim.AimModelMaxConeDegrees, aim.WeaponAccuracy,
                aim.Perception, aim.CrippledArmCount, s.Visibility, (byte)Math.Clamp(part.BaseHitChance, 0, byte.MaxValue));
            var chance = melee
                ? VatsChance.WithPerk(settings.MeleeChanceToHit!.Value, perkFactor)
                : VatsChance.FractionWithPerk(settings, input, perkFactor);
            if (chance is not { } fraction)
                return null;
            rows.Add(new VatsPart(
                part.PartType.ToString(CultureInfo.InvariantCulture), part.Name, VatsChance.Percent(fraction), s.Health, s.Crippled, s.ApCost, s.Screen));
        }
        return rows;
    }
}
}
