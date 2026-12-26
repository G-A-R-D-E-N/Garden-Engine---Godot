using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.Character;

public sealed record HitEffect(IEffectTarget Target, string Attacker, ConditionSubject Victim)
{
    public Func<DamageType, double, double>? Mitigate { get; init; }
    public Action<string, string, double>? DamageActorValue { get; init; }
    public Action<string, string, double>? RestoreActorValue { get; init; }
    public Action<MagicEffectActionEvent>? OnSpecialEffect { get; init; }
    public IMagicEffectPresentation? Presentation { get; init; }
}

public static class HitEffects
{
    public static void Apply(EffectApplier applier, IRecordReader reader, string enchantment,
        IReadOnlyList<IReadOnlyList<RecordCondition>>? conditions, HitEffect hit, bool allowDeadTarget = false)
    {
        if (hit.Target.IsDead && !allowDeadTarget) return;
        if (hit.Target is PlayerVitalsTarget player) hit = hit with { Target = player.Unresisted(), Mitigate = hit.Mitigate ?? player.Resisted };
        var passing = ActiveSpellEffects.Passing(reader, enchantment, conditions, hit.Victim)?.Where(effect => !effect.Conditional).ToArray();
        if (passing is not { Length: > 0 }) return;
        var victim = hit.Victim.Target;
        var active = hit.Victim.Active;
        var magic = new RecordMagicEffects(reader);
        var kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (active is not null)
        {
            ActiveSpellEffects.DispelByKeywords(reader, active, victim, passing.Select(effect => effect.EffectId));
            foreach (var effect in passing)
                if (ActiveSpellEffects.HasNoRefresh(reader, effect.EffectId) && active.HasEffect(victim, enchantment, effect.EffectId))
                    kept.Add(effect.EffectId);
            if (kept.Count == 0)
            {
                active.Dispel(victim, enchantment);
            }
            else
            {
                var toRemove = active.CaptureAll()
                    .Where(entry => string.Equals(entry.Target, victim, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(entry.Source, enchantment, StringComparison.OrdinalIgnoreCase)
                        && !kept.Contains(entry.Effect))
                    .Select(entry => entry.Effect)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                foreach (var effectId in toRemove) active.DispelEffect(victim, enchantment, effectId);
            }
        }
        foreach (var effect in passing)
        {
            if (kept.Contains(effect.EffectId)) continue;
            if (magic.Of(effect.EffectId) is not { } info) continue;
            var timed = effect.Duration > 0 && !VitalsEffects.HasNoDuration(info.Flags) && active is not null;
            var hostile = (info.Flags & (VitalsEffects.HostileFlag | VitalsEffects.DetrimentalFlag)) != 0;
            var vitalsDelivers = timed && hit.Target is PlayerVitalsTarget && info.ActorValue is TrackedActorValue.Health or TrackedActorValue.Rads or TrackedActorValue.ActionPoints;
            if (!vitalsDelivers && !hit.Target.IsDead)
            {
                if (MagicEffectArchetypes.IsStateArchetype(info.Archetype) || MagicEffectArchetypes.IsActionArchetype(info.Archetype))
                    hit.OnSpecialEffect?.Invoke(new MagicEffectActionEvent(enchantment, effect.EffectId, info.Archetype, effect.Magnitude, effect.Duration, hostile, VitalsEffects.IsPainless(info.Flags), info.AssociatedItemKey, info.ActorValueName));
                else
                    Harm(applier, reader, info, effect, hit);
            }
            if (timed)
            {
                var row = ActiveSpellEffects.Modifier(reader, new RecordSpellEffect(effect.EffectId, effect.Magnitude, effect.Duration), victim);
                active!.Apply(victim, enchantment, row.Effect, row.ActorValue, row.Magnitude, row.DurationSeconds, hit.Attacker);
            }
            else if (info.Archetype == MagicEffectKind.Script && active is not null)
            {
                active.DeliveredInstantScript(victim, enchantment, effect.EffectId, effect.Magnitude, hit.Attacker);
            }
            else if (allowDeadTarget && active is not null)
            {
                active.Delivered(victim, enchantment, effect.EffectId, hit.Attacker);
            }
            VitalsEffects.EmitPresentation(hit.Presentation, enchantment, effect.EffectId, info, "Start", effect.Duration, victim);
        }
    }

    private static void Harm(EffectApplier applier, IRecordReader reader, MagicEffectInfo info, ConsumableEffect effect, HitEffect hit)
    {
        if (info.Archetype is not (MagicEffectKind.ValueModifier or MagicEffectKind.DualValueModifier)
            || !double.IsFinite(effect.Magnitude) || effect.Magnitude <= 0) return;
        var hostile = (info.Flags & (VitalsEffects.HostileFlag | VitalsEffects.DetrimentalFlag)) != 0;
        var type = hostile && info.ResistActorValue is { } resist ? DamageResistanceCurve.TypeOfResist(resist) : null;
        if (hostile && info.ResistActorValue is not null && type is null) return;
        var magnitude = type is { } kind && hit.Mitigate is { } mitigate ? mitigate(kind, effect.Magnitude) : effect.Magnitude;
        var total = magnitude * Math.Max(1, effect.Duration);
        var kindOfEffect = hostile ? EffectKind.Damage : EffectKind.Restore;
        if (info.ActorValue is TrackedActorValue.Health or TrackedActorValue.Rads or TrackedActorValue.ActionPoints)
            applier.Apply(hit.Target, new EffectSpec(info.ActorValue, kindOfEffect, total, effect.Duration) { Resist = hit.Mitigate is null ? type : null });
        else if (info.ActorValueKey is { Length: > 0 } value && !ActiveSpellEffects.IsHeld(reader, info))
            InvokeActorValue(hit, value, hostile, total);
        if (info.Archetype == MagicEffectKind.DualValueModifier && info.SecondActorValueEditorId is { Length: > 0 } second)
        {
            var weight = double.IsFinite(info.SecondActorValueWeight) ? info.SecondActorValueWeight : 1.0;
            InvokeActorValue(hit, second, hostile, total * weight);
        }
    }

    private static void InvokeActorValue(HitEffect hit, string value, bool hostile, double amount)
    {
        if (hostile) hit.DamageActorValue?.Invoke(hit.Victim.Target, value, amount);
        else hit.RestoreActorValue?.Invoke(hit.Victim.Target, value, amount);
    }
}
