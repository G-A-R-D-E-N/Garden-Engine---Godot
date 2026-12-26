namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Records;

public sealed class WorkshopDefenseSettings
{
    public const string SafetyActorValueEditorId = "WorkshopRatingSafety";
    public const string SafetyActorValueFallbackEditorId = "Safety";
    public const string SafetyDefaultPath = "AVIF\\DefaultValue";
    public const string GuardPostKeywordEditorId = "WorkshopGuardPost";

    private static readonly string[] BaseChanceSettings = { "fWorkshopAttackChanceBase" };
    private static readonly string[] PerDefenseSettings = { "fWorkshopAttackChancePerDefense", "fWorkshopAttackChanceDefenseReduction" };
    private static readonly string[] PerPopulationSettings = { "fWorkshopAttackChancePerPopulation" };
    private static readonly string[] CooldownSettings = { "iWorkshopAttackCooldown" };
    private static readonly string[] GuardRatingSettings = { "iWorkshopGuardDefenseRating", "fWorkshopGuardDefenseRating", "iWorkshopDefensePerGuard" };
    private static readonly string[] RaidLossSettings = { "fWorkshopRaidLossPerPoint", "fWorkshopAttackLossPerPoint" };

    public WorkshopDefenseSettings(double? baseAttackChance, double? chancePerDefensePoint, double? chancePerPopulationPoint, double? attackCooldownDays, double? guardDefenseRating, double? raidLossPerPoint, string? safetyActorValueId)
    {
        BaseAttackChance = baseAttackChance;
        ChancePerDefensePoint = chancePerDefensePoint;
        ChancePerPopulationPoint = chancePerPopulationPoint;
        AttackCooldownDays = attackCooldownDays;
        GuardDefenseRating = guardDefenseRating;
        RaidLossPerPoint = raidLossPerPoint;
        SafetyActorValueId = safetyActorValueId;
    }

    public double? BaseAttackChance { get; }

    public double? ChancePerDefensePoint { get; }

    public double? ChancePerPopulationPoint { get; }

    public double? AttackCooldownDays { get; }

    public double? GuardDefenseRating { get; }

    public double? RaidLossPerPoint { get; }

    public string? SafetyActorValueId { get; }

    public double? SafetyActorValueDefault { get; init; }

    public static WorkshopDefenseSettings Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var safetyId = reader.FindEditorId(SafetyActorValueEditorId, "AVIF") ?? reader.FindEditorId(SafetyActorValueFallbackEditorId, "AVIF");
        return new WorkshopDefenseSettings(
            Fraction(Reading(reader, BaseChanceSettings)),
            Fraction(Reading(reader, PerDefenseSettings)),
            Fraction(Reading(reader, PerPopulationSettings)),
            Reading(reader, CooldownSettings),
            Reading(reader, GuardRatingSettings),
            Reading(reader, RaidLossSettings),
            safetyId) { SafetyActorValueDefault = safetyId is null ? null : Number(reader.Scalar(safetyId, SafetyDefaultPath)) };
    }

    private static double? Reading(IRecordReader reader, IEnumerable<string> editorIds)
    {
        foreach (var editorId in editorIds)
            if (reader.FindEditorId(editorId, "GMST") is { } id && Number(reader.Scalar(id, GmstSettings.FloatPath)) is { } value)
                return value;
        foreach (var editorId in editorIds)
            if (reader.FindEditorId(editorId, "GMST") is { } id && Number(reader.Scalar(id, GmstSettings.IntegerPath)) is { } value)
                return value;
        return null;
    }

    private static double? Fraction(double? raw) => raw is { } value ? Math.Abs(value) > 1 ? value / 100 : value : null;

    private static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;
}

public sealed class DefenseObjectState
{
    public DefenseObjectState(string id, int safety, int powerRequired, bool isTurret, bool isGuardPost, string? weaponKey, bool assigned)
    {
        Id = id;
        Safety = safety;
        PowerRequired = powerRequired;
        IsTurret = isTurret;
        IsGuardPost = isGuardPost;
        WeaponKey = weaponKey;
        Assigned = assigned;
    }

    public string Id { get; }

    public int Safety { get; }

    public int PowerRequired { get; }

    public bool PowerDemandUnknown { get; init; }

    public bool IsTurret { get; }

    public bool IsGuardPost { get; }

    public string? WeaponKey { get; }

    public bool Assigned { get; }

    public bool Damaged { get; init; }

    public double FiringArcDegrees { get; init; } = 360.0;
}

public sealed class DefenseRating
{
    public DefenseRating(double total, double turretRating, double guardRating, int poweredTurrets, int unpoweredTurrets, int assignedGuards)
    {
        Total = total;
        TurretRating = turretRating;
        GuardRating = guardRating;
        PoweredTurrets = poweredTurrets;
        UnpoweredTurrets = unpoweredTurrets;
        AssignedGuards = assignedGuards;
    }

    public double Total { get; }

    public double TurretRating { get; }

    public double GuardRating { get; }

    public int PoweredTurrets { get; }

    public int UnpoweredTurrets { get; }

    public int AssignedGuards { get; }
}

public sealed class DefenseTarget
{
    public DefenseTarget(string id, double distance, bool hostile, bool alive)
    {
        Id = id;
        Distance = distance;
        Hostile = hostile;
        Alive = alive;
    }

    public string Id { get; }

    public double Distance { get; }

    public bool Hostile { get; }

    public bool Alive { get; }

    public bool HasLineOfSight { get; init; } = true;

    public double BearingDegrees { get; init; }
}

public sealed class TurretShot
{
    public TurretShot(string turretId, string targetId, double damage, string weaponKey)
    {
        TurretId = turretId;
        TargetId = targetId;
        Damage = damage;
        WeaponKey = weaponKey;
    }

    public string TurretId { get; }

    public string TargetId { get; }

    public double Damage { get; }

    public string WeaponKey { get; }
}

public sealed class AttackAssessment
{
    public AttackAssessment(double? chance, bool inCooldown, bool triggered)
    {
        Chance = chance;
        InCooldown = inCooldown;
        Triggered = triggered;
    }

    public double? Chance { get; }

    public bool InCooldown { get; }

    public bool Triggered { get; }
}

public sealed class RaidOutcome
{
    public RaidOutcome(bool defendersWin, double attackersRemaining, double attackerLoss, double? defenderLossPoints, bool settlementCaptured)
    {
        DefendersWin = defendersWin;
        AttackersRemaining = attackersRemaining;
        AttackerLoss = attackerLoss;
        DefenderLossPoints = defenderLossPoints;
        SettlementCaptured = settlementCaptured;
    }

    public bool DefendersWin { get; }

    public double AttackersRemaining { get; }

    public double AttackerLoss { get; }

    public double? DefenderLossPoints { get; }

    public bool SettlementCaptured { get; }
}

public sealed class WorkshopDefenseEvaluator
{
    private readonly WorkshopDefenseSettings _settings;
    private readonly IReadOnlyList<DefenseObjectState> _objects;
    private readonly Dictionary<string, double> _lastFired = new(StringComparer.Ordinal);
    private readonly HashSet<string> _powered = new(StringComparer.Ordinal);
    private readonly Func<string, bool>? _onLiveGrid;

    public WorkshopDefenseEvaluator(WorkshopDefenseSettings settings, IReadOnlyList<DefenseObjectState> objects, int generatedPower,
        WorkshopDefenseEvaluator? previous = null, Func<string, bool>? onLiveGrid = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _objects = objects ?? throw new ArgumentNullException(nameof(objects));
        GeneratedPower = Math.Max(0, generatedPower);
        _onLiveGrid = onLiveGrid;
        if (previous is not null)
            foreach (var (turret, firedAt) in previous._lastFired) _lastFired[turret] = firedAt;
        AllocatePower();
    }

    public int GeneratedPower { get; }

    public bool IsPowered(string objectId) => _powered.Contains(objectId);

    public bool IsOperational(string objectId) =>
        _powered.Contains(objectId)
        && _objects.FirstOrDefault(item => string.Equals(item.Id, objectId, StringComparison.Ordinal)) is not { Damaged: true };

    public DefenseRating Rating()
    {
        var turrets = _objects.Where(item => item.IsTurret).ToList();
        var powered = turrets.Where(item => !item.Damaged && _powered.Contains(item.Id)).ToList();
        var guards = _objects.Where(item => item.IsGuardPost && !item.IsTurret && !item.Damaged && item.Assigned).ToList();
        var turretRating = powered.Sum(item => (double)item.Safety);
        var guardRating = guards.Sum(item => _settings.GuardDefenseRating ?? item.Safety);
        return new DefenseRating(turretRating + guardRating, turretRating, guardRating, powered.Count, turrets.Count - powered.Count, guards.Count);
    }

    public static bool ShouldAttributeTurretKillToPlayer(double playerDamage) =>
        double.IsFinite(playerDamage) && playerDamage > 0;

    public TurretShot? TryFire(string turretId, IReadOnlyList<DefenseTarget> targets, double nowSeconds, Func<string, WeaponInfo?> weaponOf)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(weaponOf);
        if (!double.IsFinite(nowSeconds)) return null;
        var turret = _objects.FirstOrDefault(item => item.IsTurret && string.Equals(item.Id, turretId, StringComparison.Ordinal));
        if (turret is null || turret.Damaged || turret.WeaponKey is null || !IsPowered(turret.Id)) return null;
        if (weaponOf(turret.WeaponKey) is not { } weapon) return null;
        var damage = weapon.BaseDamage + weapon.AmmoDamage + weapon.TypedDamage;
        if (!double.IsFinite(damage) || !(damage > 0) || !double.IsFinite(weapon.MaxRange) || !(weapon.MaxRange > 0)) return null;
        var cooldown = weapon.Scaled(weapon.AttackSeconds);
        if (_lastFired.TryGetValue(turret.Id, out var last) && cooldown > 0 && nowSeconds - last < cooldown) return null;
        var halfArc = Math.Clamp(turret.FiringArcDegrees, 0.0, 360.0) * 0.5;
        var target = targets
            .Where(item => item.Hostile && item.Alive && item.HasLineOfSight
                && double.IsFinite(item.Distance) && item.Distance >= 0 && item.Distance <= weapon.MaxRange
                && double.IsFinite(item.BearingDegrees) && Math.Abs(item.BearingDegrees) <= halfArc)
            .OrderBy(item => item.Distance)
            .FirstOrDefault();
        if (target is null) return null;
        _lastFired[turret.Id] = nowSeconds;
        return new TurretShot(turret.Id, target.Id, damage, turret.WeaponKey);
    }

    public AttackAssessment AssessAttack(int population, double defenseRating, double? daysSinceLastAttack, double roll)
    {
        if (_settings.BaseAttackChance is null) return new AttackAssessment(null, false, false);
        var inCooldown = _settings.AttackCooldownDays is { } cooldown && daysSinceLastAttack is { } days && days < cooldown;
        if (inCooldown) return new AttackAssessment(0, true, false);
        var adjusted = _settings.BaseAttackChance.Value - defenseRating * (_settings.ChancePerDefensePoint ?? 0) + Math.Max(0, population) * (_settings.ChancePerPopulationPoint ?? 0);
        var chance = Math.Clamp(adjusted, 0, 1);
        return new AttackAssessment(chance, false, roll >= 0 && roll < chance);
    }

    public RaidOutcome ResolveRaid(double defenseRating, double attackerStrength)
    {
        var strength = Math.Max(0, attackerStrength);
        var defense = Math.Max(0, defenseRating);
        var win = defense >= strength;
        var breach = Math.Max(0, strength - defense);
        var loss = _settings.RaidLossPerPoint is { } perPoint ? (double?)(breach * Math.Abs(perPoint)) : null;
        return new RaidOutcome(win, win ? 0 : breach, Math.Min(strength, defense), loss, !win && strength > 0);
    }

    private void AllocatePower()
    {
        var remaining = GeneratedPower;
        foreach (var item in _objects)
        {
            if (item.PowerDemandUnknown || (item.PowerRequired > 0 && _onLiveGrid is not null))
            {
                if (_onLiveGrid?.Invoke(item.Id) == true) _powered.Add(item.Id);
                continue;
            }
            if (item.PowerRequired <= 0)
            {
                _powered.Add(item.Id);
                continue;
            }
            if (item.PowerRequired <= remaining)
            {
                _powered.Add(item.Id);
                remaining -= item.PowerRequired;
            }
        }
    }
}

public static class WorkshopDefenseRecords
{
    private static readonly string[] WeaponLinks = { "WEAP", "CNTO", "Items" };
    private static readonly string[] WeaponPaths = { "WEAP\\Weapon", "WORK\\Weapon" };
    private const string TurretActorKeywordEditorId = "ActorTypeTurret";

    public static string? WeaponKeyOf(IRecordReader reader, string baseKey)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentException.ThrowIfNullOrEmpty(baseKey);
        foreach (var subrecord in WeaponLinks)
            if (reader.FormLinks(baseKey, subrecord).FirstOrDefault() is { } linked && reader.Signature(linked) == "WEAP")
                return linked;
        foreach (var path in WeaponPaths)
            if (reader.Scalar(baseKey, path) is { Length: > 0 } key && reader.Signature(key) == "WEAP")
                return key;
        return null;
    }

    public static WeaponInfo? ReadWeapon(IRecordReader reader, string weaponKey)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentException.ThrowIfNullOrEmpty(weaponKey);
        if (reader.Signature(weaponKey) != "WEAP") return null;
        return WeaponInfo.Read(
            path => reader.Scalar(weaponKey, path),
            path => Linked(reader, weaponKey, path),
            ammo => AmmoDamage(reader, ammo)) with { Typed = WeaponDamageChannels.Read(reader, weaponKey) };
    }

    public static bool IsGuardPost(IRecordReader reader, string baseKey, WorkshopItem item)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(item);
        if (reader.KeywordsOf(baseKey).Select(key => reader.EditorId(key)).Any(id => string.Equals(id, WorkshopDefenseSettings.GuardPostKeywordEditorId, StringComparison.OrdinalIgnoreCase)))
            return true;
        return item.RequiresWorker && item.Produces.Safety > 0;
    }

    public static bool IsTurret(IRecordReader reader, string baseKey, WorkshopItem item)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(item);
        if (item.Produces.Safety <= 0) return false;
        if (item.PowerRequired > 0 || WeaponKeyOf(reader, baseKey) is not null) return true;
        if (item.RequiresWorker) return false;
        if (reader.Signature(baseKey) is "NPC_" or "LVLN") return true;
        return reader.KeywordsOf(baseKey).Select(key => reader.EditorId(key))
            .Any(id => string.Equals(id, TurretActorKeywordEditorId, StringComparison.OrdinalIgnoreCase));
    }

    public static IReadOnlyList<DefenseObjectState> StatesOf(IRecordReader reader, BuiltObjectLedger ledger, IReadOnlyDictionary<string, WorkshopItem> items, SettlerAssignments assignments, Func<BuiltObject, bool>? inScope = null, Func<string, bool>? isDamaged = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(assignments);
        var states = new List<DefenseObjectState>();
        foreach (var built in ledger.All)
            if ((inScope?.Invoke(built) ?? true) && items.TryGetValue(built.Recipe, out var item))
                states.Add(StateOf(reader, built.Token, built.Base, item, assignments.OwnerOf(built.Token) is not null, isDamaged?.Invoke(built.Token) == true));
        return states;
    }

    public static DefenseObjectState StateOf(IRecordReader reader, string objectId, string baseKey, WorkshopItem item, bool assigned, bool damaged = false)
    {
        var turret = IsTurret(reader, baseKey, item);
        return new DefenseObjectState(objectId, item.Produces.Safety, item.PowerRequired, turret, turret ? false : IsGuardPost(reader, baseKey, item), turret ? WeaponKeyOf(reader, baseKey) : null, assigned)
            { PowerDemandUnknown = item.PowerDemandUnknown, Damaged = damaged };
    }

    private static string? Linked(IRecordReader reader, string weaponKey, string path)
    {
        if (RecordRows.Link(reader, weaponKey, path) is { } direct) return direct;
        var subrecord = path[(path.LastIndexOf('\\') + 1)..];
        return reader.FormLinks(weaponKey, subrecord).FirstOrDefault();
    }

    private static double AmmoDamage(IRecordReader reader, string ammoKey) =>
        double.TryParse(reader.Scalar(ammoKey, "AMMO\\Damage"), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) && value >= 0 ? value : 0;
}
}
