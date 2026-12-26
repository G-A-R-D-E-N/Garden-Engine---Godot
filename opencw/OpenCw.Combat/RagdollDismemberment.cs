namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;

public sealed record BodyPartGoreData(
    string? LimbReplacementModel = null,
    float LimbReplacementScale = 1f,
    string? SeverableDebrisKey = null,
    byte? SeverableDebrisCount = null,
    float SeverableDebrisScale = 1f,
    string? SeverableExplosionKey = null,
    string? SeverableImpactDataSetKey = null,
    byte? SeverableDecalCount = null,
    string? ExplodableDebrisKey = null,
    byte? ExplodableDebrisCount = null,
    float ExplodableDebrisScale = 1f,
    string? ExplodableExplosionKey = null,
    string? ExplodableImpactDataSetKey = null,
    byte? ExplodableDecalCount = null,
    string? MeatCapTextureSetKey = null,
    string? DismemberBloodArtKey = null,
    string? GoreTargetBone = null)
{
    public bool HasAnyEffect =>
        !string.IsNullOrWhiteSpace(LimbReplacementModel)
        || (float.IsFinite(LimbReplacementScale) && LimbReplacementScale != 1f)
        || !string.IsNullOrWhiteSpace(SeverableDebrisKey)
        || SeverableDebrisCount is not null
        || (float.IsFinite(SeverableDebrisScale) && SeverableDebrisScale != 1f)
        || !string.IsNullOrWhiteSpace(SeverableExplosionKey)
        || !string.IsNullOrWhiteSpace(SeverableImpactDataSetKey)
        || SeverableDecalCount is not null
        || !string.IsNullOrWhiteSpace(ExplodableDebrisKey)
        || ExplodableDebrisCount is not null
        || (float.IsFinite(ExplodableDebrisScale) && ExplodableDebrisScale != 1f)
        || !string.IsNullOrWhiteSpace(ExplodableExplosionKey)
        || !string.IsNullOrWhiteSpace(ExplodableImpactDataSetKey)
        || ExplodableDecalCount is not null
        || !string.IsNullOrWhiteSpace(MeatCapTextureSetKey)
        || !string.IsNullOrWhiteSpace(DismemberBloodArtKey);
}

public sealed record RaceGoreData(
    string? MeatCapTextureSetKey = null,
    string? CollarTextureSetKey = null,
    string? DismemberBloodArtKey = null,
    string? SeverableDebrisKey = null,
    byte? SeverableDebrisCount = null,
    float SeverableDebrisScale = 1f,
    string? SeverableImpactDataSetKey = null,
    string? ExplodableDebrisKey = null,
    byte? ExplodableDebrisCount = null,
    float ExplodableDebrisScale = 1f,
    string? ExplodableImpactDataSetKey = null,
    bool SuppressBloodSpray = false,
    bool SuppressBloodDecal = false);

public sealed record GoreEffectPlan(
    bool SpawnSeveredProp,
    bool DiscardIntactLimb,
    bool HideSeparateHeadParts,
    bool ExplodeTorso,
    string? SpecialDebrisModel,
    float SpecialDebrisScale,
    string? DebrisKey,
    int DebrisCount,
    float DebrisScale,
    string? ExplosionKey,
    string? ImpactDataSetKey,
    int DecalCount,
    string? CapTextureSetKey,
    string? CollarTextureSetKey,
    string? BloodArtKey);

public static class GoreEffectPlanner
{
    public static GoreEffectPlan Plan(DismemberHit hit, RaceGoreData? race = null)
    {
        if (hit is null || !hit.IsDismember)
            return new GoreEffectPlan(false, false, false, false, null, 1f, null, 0, 1f, null, null, 0, null, null, null);

        bool exploded = hit.Kind == DismemberKind.Exploded;
        bool torso = hit.PartType == BodyPartData.TorsoPartType;
        bool head = BodyPartData.IsHeadPart(hit.PartType);
        var gore = hit.Gore;

        string? specialModel = exploded && !string.IsNullOrWhiteSpace(gore?.LimbReplacementModel)
            ? gore!.LimbReplacementModel
            : null;
        float specialScale = PositiveScale(gore?.LimbReplacementScale);

        string? debrisKey;
        int debrisCount;
        float debrisScale;
        string? explosionKey;
        string? impactKey;
        int decalCount;
        if (exploded)
        {
            debrisKey = FirstNonEmpty(gore?.ExplodableDebrisKey, race?.ExplodableDebrisKey);
            byte? rawDebrisCount = gore?.ExplodableDebrisCount ?? race?.ExplodableDebrisCount;
            debrisCount = rawDebrisCount ?? (debrisKey is not null ? 1 : 0);
            debrisScale = PositiveScale(gore?.ExplodableDebrisKey is not null ? gore.ExplodableDebrisScale : race?.ExplodableDebrisScale);
            explosionKey = NullIfEmpty(gore?.ExplodableExplosionKey);
            impactKey = FirstNonEmpty(gore?.ExplodableImpactDataSetKey, race?.ExplodableImpactDataSetKey);
            decalCount = gore?.ExplodableDecalCount ?? (impactKey is not null ? 1 : 0);
        }
        else
        {
            debrisKey = FirstNonEmpty(gore?.SeverableDebrisKey, race?.SeverableDebrisKey);
            byte? rawDebrisCount = gore?.SeverableDebrisCount ?? race?.SeverableDebrisCount;
            debrisCount = rawDebrisCount ?? (debrisKey is not null ? 1 : 0);
            debrisScale = PositiveScale(gore?.SeverableDebrisKey is not null ? gore.SeverableDebrisScale : race?.SeverableDebrisScale);
            explosionKey = NullIfEmpty(gore?.SeverableExplosionKey);
            impactKey = FirstNonEmpty(gore?.SeverableImpactDataSetKey, race?.SeverableImpactDataSetKey);
            decalCount = gore?.SeverableDecalCount ?? (impactKey is not null ? 1 : 0);
        }

        string? capTex = FirstNonEmpty(gore?.MeatCapTextureSetKey, race?.MeatCapTextureSetKey);
        string? collarTex = head ? NullIfEmpty(race?.CollarTextureSetKey) : null;
        string? bloodArt = FirstNonEmpty(gore?.DismemberBloodArtKey, race?.DismemberBloodArtKey);

        if (race?.SuppressBloodSpray == true)
            bloodArt = null;
        if (race?.SuppressBloodDecal == true)
            decalCount = 0;

        return new GoreEffectPlan(
            SpawnSeveredProp: !exploded && !torso,
            DiscardIntactLimb: exploded,
            HideSeparateHeadParts: head,
            ExplodeTorso: exploded && torso,
            SpecialDebrisModel: specialModel,
            SpecialDebrisScale: specialScale,
            DebrisKey: debrisKey,
            DebrisCount: debrisCount,
            DebrisScale: debrisScale,
            ExplosionKey: explosionKey,
            ImpactDataSetKey: impactKey,
            DecalCount: decalCount,
            CapTextureSetKey: capTex,
            CollarTextureSetKey: collarTex,
            BloodArtKey: bloodArt);
    }

    private static float PositiveScale(float? value) =>
        value is { } v && float.IsFinite(v) && v > 0f ? v : 1f;

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    private static string? FirstNonEmpty(string? first, string? second) =>
        !string.IsNullOrWhiteSpace(first) ? first : NullIfEmpty(second);
}

public sealed record BodyPartData(byte PartType, string? Node, string? Name, float DamageMult, byte Flags, byte HealthPercent, byte? GeometrySegmentIndex,
    byte ExplodableChance = 0, byte DismemberChance = 0, string? ActorValue = null, byte? ToHitChance = null,
    byte NonLethalDismembermentChance = 0, BodyPartGoreData? Gore = null)
{
    public const byte TorsoPartType = 0;
    public const byte Head1PartType = 1;
    public const byte Head2PartType = 5;
    public static bool IsHeadPart(byte partType) => partType is Head1PartType or Head2PartType;
    public bool Aimable => ToHitChance is not 0;
    public const byte SeverableFlag = 1 << 0;
    public const byte ExplodableFlag = 1 << 3;
    public const byte CutMeatCapSeverFlag = 1 << 4;
    public const byte ExplodableAbsoluteChanceFlag = 1 << 6;
    public bool Severable => (Flags & SeverableFlag) != 0;
    public bool IsSeverable => Severable;
    public bool Explodable => (Flags & ExplodableFlag) != 0;
    public bool ExplodableAbsoluteChance => (Flags & ExplodableAbsoluteChanceFlag) != 0;
    public bool CutMeatCapSever => (Flags & CutMeatCapSeverFlag) != 0;
    public float DamageMultValue => float.IsFinite(DamageMult) && DamageMult > 0f ? DamageMult : 1f;
}

public sealed record DismemberSettings(
    int DismemberPartChance,
    int ExplodePartChance,
    int MessDismemberChance,
    int MessTorsoExplodeChance,
    int MessTargetedExplodeChance,
    int MessCrippledExplodeChance,
    int MessIntactExplodeChance)
{
    public const string DismemberPartSetting = "iCombatDismemberPartChance";
    public const string ExplodePartSetting = "iCombatExplodePartChance";
    public const string MessDismemberSetting = "iMessIntactLimbDismemberChance";
    public const string MessTorsoExplodeSetting = "iMessTorsoExplodeChance";
    public const string MessTargetedExplodeSetting = "iMessTargetedLimbExplodeBonus";
    public const string MessCrippledExplodeSetting = "iMessCrippledLimbExplodeBonus";
    public const string MessIntactExplodeSetting = "iMessIntactLimbExplodeBonus";

    public static readonly DismemberSettings None = new(0, 0, 0, 0, 0, 0, 0);

    public static DismemberSettings Read(Func<string, int?> setting) => new(
        setting(DismemberPartSetting) ?? 0,
        setting(ExplodePartSetting) ?? 0,
        setting(MessDismemberSetting) ?? 0,
        setting(MessTorsoExplodeSetting) ?? 0,
        setting(MessTargetedExplodeSetting) ?? 0,
        setting(MessCrippledExplodeSetting) ?? 0,
        setting(MessIntactExplodeSetting) ?? 0);
}

public sealed record DismemberEvent(
    byte? HitPartType,
    float Damage,
    bool Explosion,
    bool BloodyMess,
    bool KilledByThisHit,
    bool FromWeapon,
    int WeaponOnHit,
    bool SubsegmentedDamage);

public static class DismemberRules
{
    public const int OnHitDismemberOnly = 1;
    public const int OnHitExplodeOnly = 2;
    public const int OnHitNeither = 3;

    public static IReadOnlyList<DismemberHit> Evaluate(
        IReadOnlyList<BodyPartData>? parts,
        DismemberEvent hit,
        DismemberSettings settings,
        Func<BodyPartData, bool> crippled,
        Func<byte, bool> gone,
        Func<double> roll)
    {
        var results = new List<DismemberHit>();
        if (parts is null || parts.Count == 0 || hit.WeaponOnHit == OnHitNeither) return results;
        var byType = new SortedDictionary<byte, BodyPartData>();
        foreach (var part in parts) byType[part.PartType] = part;
        BodyPartData? struck = null;
        if (hit.HitPartType is { } struckType) byType.TryGetValue(struckType, out struck);
        byType.TryGetValue(BodyPartData.TorsoPartType, out var torso);

        bool Forced(BodyPartData part) => part.PartType == BodyPartData.TorsoPartType && part.PartType == hit.HitPartType
            && part.Explodable && part.ExplodableAbsoluteChance;

        void Add(BodyPartData part, DismemberKind kind)
        {
            if (kind != DismemberKind.None)
                results.Add(new DismemberHit(kind, part.PartType, part.GeometrySegmentIndex, RagdollRules.EffectiveDamage(hit.Damage, part), part.Gore));
        }

        bool RollNonLethal(BodyPartData part)
        {
            if (part.PartType == BodyPartData.TorsoPartType || !part.Severable || gone(part.PartType)) return false;
            if (part.NonLethalDismembermentChance == 0) return false;
            if (part.ActorValue is not null && !crippled(part)) return false;
            var weaponRule = part.PartType == hit.HitPartType && hit.FromWeapon ? hit.WeaponOnHit : 0;
            if (weaponRule == OnHitExplodeOnly) return false;
            var value = roll();
            return value >= 0 && (int)(value * 100) < part.NonLethalDismembermentChance;
        }

        if (!hit.KilledByThisHit)
        {
            if (!hit.Explosion)
            {
                if (struck is not null && RollNonLethal(struck)) Add(struck, DismemberKind.Severed);
                return results;
            }
            foreach (var part in byType.Values)
            {
                if (hit.SubsegmentedDamage && !part.CutMeatCapSever) continue;
                if (RollNonLethal(part)) Add(part, DismemberKind.Severed);
            }
            return results;
        }

        DismemberKind Roll(BodyPartData part) =>
            RollPart(part, hit, settings, Forced(part) || crippled(part), roll);

        if (!hit.Explosion)
        {
            if (struck is null || gone(struck.PartType)) return results;
            if (struck.PartType == BodyPartData.TorsoPartType && !struck.ExplodableAbsoluteChance) return results;
            if (struck.ActorValue is not null && !Forced(struck) && !crippled(struck)) return results;
            Add(struck, Roll(struck));
            return results;
        }

        if (hit.BloodyMess && torso is not null && !gone(torso.PartType) && Roll(torso) == DismemberKind.Exploded)
        {
            foreach (var part in byType.Values)
                if (part.Explodable && !gone(part.PartType)) Add(part, DismemberKind.Exploded);
            return results;
        }
        foreach (var part in byType.Values)
        {
            if (part.PartType == BodyPartData.TorsoPartType || gone(part.PartType)) continue;
            if (hit.SubsegmentedDamage && !part.CutMeatCapSever) continue;
            Add(part, Roll(part));
        }
        return results;
    }

    private static DismemberKind RollPart(BodyPartData part, DismemberEvent hit, DismemberSettings settings, bool crippled, Func<double> roll)
    {
        bool Chance(int percent) => percent > 0 && roll() is var value && value >= 0 && (int)(value * 100) < percent;

        var struck = part.PartType == hit.HitPartType;
        var torso = part.PartType == BodyPartData.TorsoPartType;
        var alwaysExplode = part.ExplodableAbsoluteChance && part.ExplodableChance >= 100;
        var weaponRule = struck && hit.FromWeapon ? hit.WeaponOnHit : 0;
        var dismember = false;
        var explode = false;
        if (crippled)
        {
            if (part.Severable) dismember = Chance(part.DismemberChance);
            if (part.Explodable && !torso && !alwaysExplode) explode = Chance(part.ExplodableChance);
        }
        if (dismember || explode)
        {
            if (weaponRule == OnHitDismemberOnly) (dismember, explode) = (true, false);
            else if (weaponRule == OnHitExplodeOnly) (dismember, explode) = (false, true);
        }
        if (!explode && part.Explodable && weaponRule != OnHitDismemberOnly)
        {
            if (!hit.BloodyMess) explode = !torso && crippled && Chance(settings.ExplodePartChance);
            else if (torso) explode = struck && crippled && Chance(settings.MessTorsoExplodeChance);
            else explode = Chance(!crippled ? settings.MessIntactExplodeChance
                : struck ? settings.MessTargetedExplodeChance : settings.MessCrippledExplodeChance);
        }
        if (!explode && !dismember && part.Severable && weaponRule != OnHitExplodeOnly)
            dismember = Chance(hit.BloodyMess ? settings.MessDismemberChance : settings.DismemberPartChance);
        if (explode && part.Explodable) return DismemberKind.Exploded;
        return dismember && part.Severable ? DismemberKind.Severed : DismemberKind.None;
    }
}

public enum DismemberKind
{
    None,
    Severed,
    Exploded,
}

public sealed record DismemberHit(DismemberKind Kind, byte PartType, byte? GeometrySegmentIndex, float EffectiveDamage, BodyPartGoreData? Gore = null)
{
    public bool IsDismember => Kind != DismemberKind.None;
    public bool IsTorso => PartType == BodyPartData.TorsoPartType;
    public bool IsHead => BodyPartData.IsHeadPart(PartType);
    public static readonly DismemberHit None = new(DismemberKind.None, 0, null, 0);
}

public static class RagdollRules
{
    public static float EffectiveDamage(float amount, BodyPartData? part)
    {
        if (!float.IsFinite(amount) || amount <= 0f) return 0f;
        return amount * (part?.DamageMultValue ?? 1f);
    }

    public static BodyPartData? PartForNode(IReadOnlyList<BodyPartData>? parts, string? node)
    {
        if (parts is null || string.IsNullOrWhiteSpace(node)) return null;
        foreach (var row in parts)
            if (string.Equals(row.Node, node, StringComparison.OrdinalIgnoreCase)) return row;
        return null;
    }

    public static BodyPartData? HitPart(IReadOnlyList<BodyPartData>? parts, byte? hitPartType)
    {
        if (parts is null || parts.Count == 0 || hitPartType is not { } hitType) return null;
        BodyPartData? hit = null;
        foreach (var part in parts)
            if (part.PartType == hitType) hit = part;
        return hit is { Aimable: true } ? hit : null;
    }
}

public interface IRagdollDismemberService
{
    IReadOnlyList<BodyPartData>? PartsFor(string actorBaseKey);
    BodyPartData? PartFor(string actorBaseKey, byte partType);
    BodyPartData? PartForNode(string actorBaseKey, string? node);
    float EffectiveDamage(string actorBaseKey, byte partType, float amount);
}

public sealed class RagdollDismemberService : IRagdollDismemberService
{
    private readonly Func<string, IReadOnlyList<BodyPartData>?> _parts;

    public RagdollDismemberService(Func<string, IReadOnlyList<BodyPartData>?> parts)
    {
        _parts = parts ?? throw new ArgumentNullException(nameof(parts));
    }

    public IReadOnlyList<BodyPartData>? PartsFor(string actorBaseKey) => _parts(actorBaseKey);

    public BodyPartData? PartFor(string actorBaseKey, byte partType)
    {
        if (_parts(actorBaseKey) is not { } rows) return null;
        BodyPartData? found = null;
        foreach (var row in rows)
            if (row.PartType == partType) found = row;
        return found;
    }

    public BodyPartData? PartForNode(string actorBaseKey, string? node) =>
        RagdollRules.PartForNode(_parts(actorBaseKey), node);

    public float EffectiveDamage(string actorBaseKey, byte partType, float amount) =>
        RagdollRules.EffectiveDamage(amount, PartFor(actorBaseKey, partType));

    public static IRagdollDismemberService Unavailable { get; } = new RagdollDismemberService(_ => null);
}
}
