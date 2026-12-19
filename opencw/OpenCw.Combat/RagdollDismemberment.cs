namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;

public sealed record BodyPartData(byte PartType, string? Node, string? Name, float DamageMult, byte Flags, byte HealthPercent, byte? GeometrySegmentIndex)
{
    public const byte SeverableFlag = 1 << 0;
    public const byte ExplodableFlag = 1 << 3;
    public const byte ExplodableAbsoluteChanceFlag = 1 << 6;
    public bool Severable => (Flags & SeverableFlag) != 0;
    public bool IsSeverable => Severable;
    public bool Explodable => (Flags & ExplodableFlag) != 0;
    public bool ExplodableAbsoluteChance => (Flags & ExplodableAbsoluteChanceFlag) != 0;
    public float DamageMultValue => float.IsFinite(DamageMult) && DamageMult > 0f ? DamageMult : 1f;
}

public sealed record RagdollGmsts(double DeathImpulse, double ExplosionImpulse, double SeverChance, double ExplodeChance)
{
    public const string DeathImpulseSetting = "fRagdollDeathImpulse";
    public const string ExplosionImpulseSetting = "fRagdollExplosionImpulse";
    public const string SeverChanceSetting = "fDismemberChance";
    public const string ExplodeChanceSetting = "fExplodeLimbChance";
    public static readonly RagdollGmsts None = new(0, 0, -1, -1);
    public double DeathImpulseValue => double.IsFinite(DeathImpulse) && DeathImpulse > 0 ? DeathImpulse : 0;
    public double ExplosionImpulseValue => double.IsFinite(ExplosionImpulse) && ExplosionImpulse > 0 ? ExplosionImpulse : 0;
    public double SeverChanceValue => double.IsFinite(SeverChance) && SeverChance >= 0 ? Math.Min(SeverChance, 1) : -1;
    public double ExplodeChanceValue => double.IsFinite(ExplodeChance) && ExplodeChance >= 0 ? Math.Min(ExplodeChance, 1) : -1;
    public static RagdollGmsts Read(Func<string, string?> gmstFloat)
    {
        if (gmstFloat is null) return None;
        return new RagdollGmsts(Number(gmstFloat(DeathImpulseSetting)), Number(gmstFloat(ExplosionImpulseSetting)), Chance(gmstFloat(SeverChanceSetting)), Chance(gmstFloat(ExplodeChanceSetting)));
    }
    private static double Number(string? text) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : -1;
    private static double Chance(string? text) => Number(text);
}

public enum DismemberKind
{
    None,
    Severed,
    Exploded,
}

public sealed record DismemberHit(DismemberKind Kind, byte PartType, byte? GeometrySegmentIndex, float EffectiveDamage)
{
    public bool IsDismember => Kind != DismemberKind.None;
    public static readonly DismemberHit None = new(DismemberKind.None, 0, null, 0);
}

public sealed record RagdollImpulse(double Magnitude, bool Explosive)
{
    public static readonly RagdollImpulse None = new(0, false);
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
        return hit;
    }

    public static DismemberHit Evaluate(float amount, BodyPartData? part, bool lethal, bool explosive, RagdollGmsts gmsts, double roll)
    {
        if (part is null || gmsts is null || !float.IsFinite(amount) || amount <= 0f) return DismemberHit.None;
        var effective = EffectiveDamage(amount, part);
        if (explosive && part.Explodable && Explodes(part, gmsts, roll)) return new DismemberHit(DismemberKind.Exploded, part.PartType, part.GeometrySegmentIndex, effective);
        if (lethal && part.Severable && Severs(gmsts, roll)) return new DismemberHit(DismemberKind.Severed, part.PartType, part.GeometrySegmentIndex, effective);
        return DismemberHit.None;
    }

    public static RagdollImpulse ImpulseFor(bool lethal, bool explosive, RagdollGmsts gmsts, double explosionForce)
    {
        if (gmsts is null) return RagdollImpulse.None;
        if (explosive) return new RagdollImpulse(gmsts.ExplosionImpulseValue + Positive(explosionForce), true);
        if (lethal) return new RagdollImpulse(gmsts.DeathImpulseValue, false);
        return RagdollImpulse.None;
    }

    private static bool Severs(RagdollGmsts gmsts, double roll)
    {
        var chance = gmsts.SeverChanceValue;
        return chance >= 0 && RollOk(roll) && roll < chance;
    }

    private static bool Explodes(BodyPartData part, RagdollGmsts gmsts, double roll)
    {
        if (part.ExplodableAbsoluteChance) return true;
        var chance = gmsts.ExplodeChanceValue;
        return chance >= 0 && RollOk(roll) && roll < chance;
    }

    private static bool RollOk(double roll) => double.IsFinite(roll) && roll >= 0 && roll < 1;
    private static double Positive(double value) => double.IsFinite(value) && value > 0 ? value : 0;
}

public interface IRagdollDismemberService
{
    IReadOnlyList<BodyPartData>? PartsFor(string actorBaseKey);
    BodyPartData? PartFor(string actorBaseKey, byte partType);
    BodyPartData? PartForNode(string actorBaseKey, string? node);
    float EffectiveDamage(string actorBaseKey, byte partType, float amount);
    DismemberHit EvaluateHit(string actorBaseKey, byte partType, float amount, bool lethal, bool explosive, double roll);
    RagdollImpulse Impulse(bool lethal, bool explosive, double explosionForce);
    RagdollGmsts Gmsts { get; }
}

public sealed class RagdollDismemberService : IRagdollDismemberService
{
    private readonly Func<string, IReadOnlyList<BodyPartData>?> _parts;
    private readonly RagdollGmsts _gmsts;

    public RagdollDismemberService(Func<string, IReadOnlyList<BodyPartData>?> parts, RagdollGmsts gmsts)
    {
        _parts = parts ?? throw new ArgumentNullException(nameof(parts));
        _gmsts = gmsts ?? RagdollGmsts.None;
    }

    public RagdollGmsts Gmsts => _gmsts;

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

    public DismemberHit EvaluateHit(string actorBaseKey, byte partType, float amount, bool lethal, bool explosive, double roll) =>
        RagdollRules.Evaluate(amount, PartFor(actorBaseKey, partType), lethal, explosive, _gmsts, roll);

    public RagdollImpulse Impulse(bool lethal, bool explosive, double explosionForce) =>
        ReferenceEquals(this, Unavailable) ? RagdollImpulse.None : RagdollRules.ImpulseFor(lethal, explosive, _gmsts, explosionForce);

    public static IRagdollDismemberService Unavailable { get; } = new RagdollDismemberService(_ => null, RagdollGmsts.None);
}
}
