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
    SetToActorValueMult = 12,
    MultiplyActorValueMult = 13,
    MultiplyOnePlusActorValueMult = 14,
}

public delegate bool? PerkConditionEvaluator(string subject, IReadOnlyList<RecipeCondition> conditions);

public sealed record PerkEntryResult(double Value, int Applied, int Undecided, int Unsupported);

public sealed class PerkEntryPoints(
    Func<string, IReadOnlyList<PerkRank>> held, Func<string, PerkEntryPointsRecord?> entries, PerkConditionEvaluator conditions,
    Func<string, string, double?>? actorValue = null)
{
    public const sbyte RunOnOwner = 0;
    public const sbyte RunOnTarget = 1;

    public PerkEntryResult Apply(byte entryPoint, string owner, double value, string? target = null)
    {
        var matched = new List<PerkEntryPointEffect>();
        var undecided = 0;
        foreach (var perk in held(owner))
        {
            if (perk.Rank <= 0 || entries(perk.Perk) is not { } record) continue;
            foreach (var effect in record.Effects)
            {
                if (effect.EntryPoint != entryPoint || effect.Rank != perk.Rank - 1) continue;
                switch (TabsAllow(effect, owner, target))
                {
                    case null: undecided++; break;
                    case true: matched.Add(effect); break;
                }
            }
        }
        int applied = 0, unsupported = 0;
        foreach (var effect in matched.Select((effect, order) => (effect, order)).OrderBy(pair => pair.effect.Priority).ThenBy(pair => pair.order).Select(pair => pair.effect))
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

    private bool? TabsAllow(PerkEntryPointEffect effect, string owner, string? target)
    {
        var unknown = false;
        foreach (var tab in effect.Tabs)
        {
            if (tab.Conditions.Count == 0) continue;
            var subject = tab.RunOn switch { RunOnOwner => owner, RunOnTarget => target, _ => null };
            var verdict = subject is null ? null : conditions(subject, tab.Conditions);
            if (verdict == false) return false;
            if (verdict is null) unknown = true;
        }
        return unknown ? null : true;
    }

    private double? Function(PerkEntryPointEffect effect, string owner, double value) => (PerkEntryFunction)effect.Function switch
    {
        PerkEntryFunction.SetValue => effect.Value,
        PerkEntryFunction.AddValue => value + effect.Value,
        PerkEntryFunction.MultiplyValue => value * effect.Value,
        PerkEntryFunction.AbsoluteValue => Math.Abs(value),
        PerkEntryFunction.NegativeAbsoluteValue => -Math.Abs(value),
        PerkEntryFunction.AddActorValueMult => value + Scaled(effect, owner),
        PerkEntryFunction.SetToActorValueMult => Scaled(effect, owner),
        PerkEntryFunction.MultiplyActorValueMult => value * Scaled(effect, owner),
        PerkEntryFunction.MultiplyOnePlusActorValueMult => value * (1 + Scaled(effect, owner)),
        _ => null,
    };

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
