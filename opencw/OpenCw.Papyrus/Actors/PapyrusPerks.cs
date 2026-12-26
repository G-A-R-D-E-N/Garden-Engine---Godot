namespace OpenCommonwealth.Services.Papyrus.Actors
{
using System;
using System.Collections.Generic;
using System.Linq;
using Radicle.Interop;

public sealed record PerkRank(string Perk, int Rank);

public enum PerkEntryFunction : byte
{
    SetValue = 1,
    AddValue = 2,
    MultiplyValue = 3,
    AddRangeToValue = 4,
    AddActorValueMult = 5,
    AbsoluteValue = 6,
    NegativeAbsoluteValue = 7,
    AddLeveledList = 8,
    AddActivateChoice = 9,
    SelectSpell = 10,
    SelectText = 11,
    SetToActorValueMult = 12,
    MultiplyActorValueMult = 13,
    MultiplyOnePlusActorValueMult = 14,
    SetText = 15,
}

public enum PerkSubjectKind
{
    Owner,
    Weapon,
    Other,
    Spell,
    Item,
    Unread,
}

public static class PerkEntrySubjectTable
{
    private const byte CriticalChance = 1;
    private const byte CriticalDamage = 2;
    private const byte IncomingLimbDamage = 4;
    private const byte AddictionChance = 11;
    private const byte Activate = 14;
    private const byte SneakAttackMult = 18;
    private const byte BashDamage = 26;
    private const byte PowerAttackActionPoints = 27;
    private const byte SpellMagnitude = 29;
    private const byte SpellDuration = 30;
    private const byte ArmorWeight = 32;
    private const byte IncomingStagger = 33;
    private const byte WeaponAttackDamage = 35;
    private const byte IncomingDamage = 36;
    private const byte TargetDamageResistance = 37;
    private const byte PercentBlocked = 39;
    private const byte IncomingSpellMagnitude = 41;
    private const byte IncomingSpellDuration = 42;
    private const byte RicochetChance = 44;
    private const byte RicochetDamage = 45;
    private const byte SweepAttack = 50;
    private const byte CombatHitSpell = 51;
    private const byte PickpocketChance = 56;
    private const byte FallingDamage = 58;
    private const byte CanPickpocketEquippedItem = 61;
    private const byte VatsAttackActionPoints = 79;
    private const byte ReflectDamagePercent = 80;
    private const byte TypedAttackDamage = 93;
    private const byte ExplosionDamage = 99;
    private const byte VatsPenetration = 105;
    private const byte VatsActionPointRestoreChance = 107;
    private const byte VatsCriticalFillChance = 108;
    private const byte VatsConcentratedFireHitChance = 109;
    private const byte VatsTargetDamageMult = 111;
    private const byte TypedIncomingDamage = 112;
    private const byte IncomingRadiation = 113;
    private const byte OutgoingLimbDamage = 115;
    private const byte VatsHeadHitChance = 122;
    private const byte VatsHitChance = 123;
    private const byte IncomingExplosionDamage = 124;
    private const byte FusionCoreDuration = 125;
    private const byte Stagger = 130;
    private const byte WeaponAttackCone = 134;
    private const byte VatsConcentratedFireDamageMult = 135;
    private const byte WeaponRange = 141;
    private const byte WeaponAndTarget143 = 143;
    private const byte VatsMeleeMaxDistance = 151;
    private const byte ApplyVatsCriticalHitSpell = 155;

    private static readonly Dictionary<byte, PerkSubjectKind> TabOne = new()
    {
        [CriticalChance] = PerkSubjectKind.Weapon,
        [CriticalDamage] = PerkSubjectKind.Weapon,
        [IncomingLimbDamage] = PerkSubjectKind.Other,
        [AddictionChance] = PerkSubjectKind.Weapon,
        [Activate] = PerkSubjectKind.Other,
        [SneakAttackMult] = PerkSubjectKind.Weapon,
        [BashDamage] = PerkSubjectKind.Other,
        [PowerAttackActionPoints] = PerkSubjectKind.Weapon,
        [SpellMagnitude] = PerkSubjectKind.Spell,
        [SpellDuration] = PerkSubjectKind.Spell,
        [ArmorWeight] = PerkSubjectKind.Item,
        [IncomingStagger] = PerkSubjectKind.Other,
        [WeaponAttackDamage] = PerkSubjectKind.Weapon,
        [IncomingDamage] = PerkSubjectKind.Other,
        [TargetDamageResistance] = PerkSubjectKind.Weapon,
        [PercentBlocked] = PerkSubjectKind.Other,
        [IncomingSpellMagnitude] = PerkSubjectKind.Spell,
        [IncomingSpellDuration] = PerkSubjectKind.Spell,
        [RicochetChance] = PerkSubjectKind.Weapon,
        [RicochetDamage] = PerkSubjectKind.Weapon,
        [SweepAttack] = PerkSubjectKind.Weapon,
        [CombatHitSpell] = PerkSubjectKind.Weapon,
        [PickpocketChance] = PerkSubjectKind.Other,
        [FallingDamage] = PerkSubjectKind.Other,
        [CanPickpocketEquippedItem] = PerkSubjectKind.Other,
        [VatsAttackActionPoints] = PerkSubjectKind.Weapon,
        [ReflectDamagePercent] = PerkSubjectKind.Weapon,
        [TypedAttackDamage] = PerkSubjectKind.Weapon,
        [ExplosionDamage] = PerkSubjectKind.Weapon,
        [VatsPenetration] = PerkSubjectKind.Weapon,
        [VatsActionPointRestoreChance] = PerkSubjectKind.Weapon,
        [VatsCriticalFillChance] = PerkSubjectKind.Weapon,
        [VatsConcentratedFireHitChance] = PerkSubjectKind.Weapon,
        [VatsTargetDamageMult] = PerkSubjectKind.Other,
        [TypedIncomingDamage] = PerkSubjectKind.Other,
        [IncomingRadiation] = PerkSubjectKind.Other,
        [OutgoingLimbDamage] = PerkSubjectKind.Other,
        [VatsHeadHitChance] = PerkSubjectKind.Weapon,
        [VatsHitChance] = PerkSubjectKind.Weapon,
        [IncomingExplosionDamage] = PerkSubjectKind.Other,
        [FusionCoreDuration] = PerkSubjectKind.Item,
        [Stagger] = PerkSubjectKind.Weapon,
        [WeaponAttackCone] = PerkSubjectKind.Weapon,
        [VatsConcentratedFireDamageMult] = PerkSubjectKind.Weapon,
        [WeaponRange] = PerkSubjectKind.Weapon,
        [WeaponAndTarget143] = PerkSubjectKind.Weapon,
        [VatsMeleeMaxDistance] = PerkSubjectKind.Weapon,
        [ApplyVatsCriticalHitSpell] = PerkSubjectKind.Weapon,
    };

    private static readonly Dictionary<byte, PerkSubjectKind> TabTwo = new()
    {
        [CriticalDamage] = PerkSubjectKind.Other,
        [Activate] = PerkSubjectKind.Other,
        [SneakAttackMult] = PerkSubjectKind.Other,
        [SpellMagnitude] = PerkSubjectKind.Other,
        [SpellDuration] = PerkSubjectKind.Other,
        [WeaponAttackDamage] = PerkSubjectKind.Other,
        [TargetDamageResistance] = PerkSubjectKind.Other,
        [IncomingSpellMagnitude] = PerkSubjectKind.Other,
        [IncomingSpellDuration] = PerkSubjectKind.Other,
        [RicochetChance] = PerkSubjectKind.Other,
        [RicochetDamage] = PerkSubjectKind.Other,
        [CombatHitSpell] = PerkSubjectKind.Other,
        [PickpocketChance] = PerkSubjectKind.Weapon,
        [CanPickpocketEquippedItem] = PerkSubjectKind.Weapon,
        [ReflectDamagePercent] = PerkSubjectKind.Other,
        [TypedAttackDamage] = PerkSubjectKind.Other,
        [VatsAttackActionPoints] = PerkSubjectKind.Other,
        [VatsConcentratedFireHitChance] = PerkSubjectKind.Other,
        [VatsConcentratedFireDamageMult] = PerkSubjectKind.Other,
        [VatsHitChance] = PerkSubjectKind.Other,
        [VatsHeadHitChance] = PerkSubjectKind.Other,
        [VatsMeleeMaxDistance] = PerkSubjectKind.Other,
        [OutgoingLimbDamage] = PerkSubjectKind.Weapon,
        [Stagger] = PerkSubjectKind.Other,
        [WeaponRange] = PerkSubjectKind.Other,
        [WeaponAndTarget143] = PerkSubjectKind.Other,
        [ApplyVatsCriticalHitSpell] = PerkSubjectKind.Other,
        [TypedIncomingDamage] = PerkSubjectKind.Other,
    };

    public static PerkSubjectKind Of(byte entryPoint, sbyte tab)
    {
        if (tab == 0) return PerkSubjectKind.Owner;
        if (tab == 1) return TabOne.TryGetValue(entryPoint, out var kind) ? kind : PerkSubjectKind.Other;
        if (tab == 2) return TabTwo.TryGetValue(entryPoint, out var kind) ? kind : PerkSubjectKind.Unread;
        if (tab == 3 && (entryPoint == TypedAttackDamage || entryPoint == TypedIncomingDamage || entryPoint == RicochetChance))
            return PerkSubjectKind.Other;
        return PerkSubjectKind.Unread;
    }
}

public delegate bool? PerkConditionEvaluator(string subject, IReadOnlyList<RecipeCondition> conditions);

public sealed record PerkEntryResult(double Value, int Applied, int Undecided, int Unsupported);

public sealed record PerkEntryPayload(byte Function, byte Priority, FormKey? Form, string? Text);

public sealed class PerkEntryPoints(
    Func<string, IReadOnlyList<PerkRank>> held, Func<string, PerkEntryPointsRecord?> entries, PerkConditionEvaluator conditions,
    Func<string, string, double?>? actorValue = null, Func<double>? nextUnit = null)
{
    public const sbyte RunOnOwner = 0;
    public const sbyte RunOnTarget = 1;

    public Func<string, IReadOnlyList<RecipeCondition>, bool?>? WeaponConditions { get; set; }
    public Func<string, IReadOnlyList<RecipeCondition>, bool?>? SpellConditions { get; set; }
    public Func<string, IReadOnlyList<RecipeCondition>, bool?>? ItemConditions { get; set; }

    public PerkEntryResult Apply(byte entryPoint, string owner, double value, string? target = null)
    {
        var matched = Collect(entryPoint, owner, target, out var undecided);
        int applied = 0, unsupported = 0;
        foreach (var effect in Ordered(matched))
        {
            if (Function(effect, owner, value) is { } next && double.IsFinite(next))
            {
                value = next;
                applied++;
            }
            else unsupported++;
        }
        return new PerkEntryResult(value, applied, undecided, unsupported);
    }

    public IReadOnlyList<PerkEntryPayload> EvaluatePayloads(byte entryPoint, string owner, string? target = null)
    {
        var matched = Collect(entryPoint, owner, target, out _);
        var payloads = new List<PerkEntryPayload>();
        foreach (var effect in Ordered(matched))
        {
            if (IsNonNumeric(effect.Function))
                payloads.Add(new PerkEntryPayload(effect.Function, effect.Priority, effect.Form, effect.Text));
        }
        return payloads;
    }

    public static bool IsNonNumeric(byte function) =>
        function is (byte)PerkEntryFunction.AddLeveledList
            or (byte)PerkEntryFunction.AddActivateChoice
            or (byte)PerkEntryFunction.SelectSpell
            or (byte)PerkEntryFunction.SelectText
            or (byte)PerkEntryFunction.SetText;

    private List<PerkEntryPointEffect> Collect(byte entryPoint, string owner, string? target, out int undecided)
    {
        var matched = new List<PerkEntryPointEffect>();
        undecided = 0;
        foreach (var perk in held(owner))
        {
            if (perk.Rank <= 0 || entries(perk.Perk) is not { } record) continue;
            foreach (var effect in record.Effects)
            {
                if (effect.EntryPoint != entryPoint || effect.Rank != perk.Rank - 1) continue;
                var verdict = TabsAllow(effect, owner, target);
                if (verdict is null) undecided++;
                else if (verdict == true) matched.Add(effect);
            }
        }
        return matched;
    }

    private static IEnumerable<PerkEntryPointEffect> Ordered(List<PerkEntryPointEffect> matched) =>
        matched.Select((effect, order) => (effect, order))
            .OrderBy(pair => pair.effect.Priority)
            .ThenBy(pair => pair.order)
            .Select(pair => pair.effect);

    private bool? TabsAllow(PerkEntryPointEffect effect, string owner, string? target)
    {
        var unknown = false;
        foreach (var tab in effect.Tabs)
        {
            if (tab.Conditions.Count == 0) continue;
            var subjectKind = PerkEntrySubjectTable.Of(effect.EntryPoint, tab.RunOn);
            bool? verdict;
            if (subjectKind == PerkSubjectKind.Owner) verdict = conditions(owner, tab.Conditions);
            else if (subjectKind == PerkSubjectKind.Weapon) verdict = WeaponConditions?.Invoke(owner, tab.Conditions);
            else if (subjectKind == PerkSubjectKind.Spell) verdict = SpellConditions?.Invoke(owner, tab.Conditions);
            else if (subjectKind == PerkSubjectKind.Item) verdict = ItemConditions?.Invoke(owner, tab.Conditions);
            else if (subjectKind == PerkSubjectKind.Other && target is not null) verdict = conditions(target, tab.Conditions);
            else verdict = null;
            if (verdict == false) return false;
            if (verdict is null) unknown = true;
        }
        return unknown ? null : true;
    }

    private double? Function(PerkEntryPointEffect effect, string owner, double value)
    {
        var fn = (PerkEntryFunction)effect.Function;
        if (fn == PerkEntryFunction.SetValue) return effect.Value;
        if (fn == PerkEntryFunction.AddValue) return value + effect.Value;
        if (fn == PerkEntryFunction.MultiplyValue) return value * effect.Value;
        if (fn == PerkEntryFunction.AddRangeToValue) return RangeDelta(effect) is { } delta ? value + delta : null;
        if (fn == PerkEntryFunction.AbsoluteValue) return Math.Abs(value);
        if (fn == PerkEntryFunction.NegativeAbsoluteValue) return -Math.Abs(value);
        if (fn == PerkEntryFunction.AddActorValueMult) return value + Scaled(effect, owner);
        if (fn == PerkEntryFunction.SetToActorValueMult) return Scaled(effect, owner);
        if (fn == PerkEntryFunction.MultiplyActorValueMult) return value * Scaled(effect, owner);
        if (fn == PerkEntryFunction.MultiplyOnePlusActorValueMult) return value * (1 + Scaled(effect, owner));
        return null;
    }

    private double? RangeDelta(PerkEntryPointEffect effect)
    {
        if (effect.ValuePair is not { } pair || !float.IsFinite(pair.First) || !float.IsFinite(pair.Second)) return null;
        var low = Math.Min(pair.First, pair.Second);
        var high = Math.Max(pair.First, pair.Second);
        var sample = (nextUnit ?? Random.Shared.NextDouble)();
        var t = double.IsFinite(sample) ? Math.Clamp(sample, 0.0, 1.0) : 0.0;
        return low + (high - low) * t;
    }

    private double? Scaled(PerkEntryPointEffect effect, string owner) =>
        effect.ActorValue is { ActorValue: { } form } pair && actorValue?.Invoke(owner, form.ToString()) is { } current
            ? current * pair.Amount
            : null;
}


public sealed class DefaultObjectRoles(Func<DefaultObjectManagerRecord?> read)
{
    public FormKey? Find(string use)
    {
        ArgumentNullException.ThrowIfNull(use);
        return read()?.Find(use);
    }
}

public sealed class IdleMarkerRecords(IdleMarkerRuntime runtime, Func<string, IdleMarkerRecord?> read)
{
    public bool Register(string reference, bool enabled = true)
    {
        if (string.IsNullOrWhiteSpace(reference)) return false;
        if (runtime.Contains(reference)) return true;
        if (read(reference) is not { } marker) return false;
        return runtime.Register(reference, marker, enabled);
    }
}
}
