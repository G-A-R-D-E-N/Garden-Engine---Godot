using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Conditions;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;
using RecordSource = OpenCommonwealth.Services.RecordSource;

namespace OpenCommonwealth;

internal sealed class PowerArmorStrength
{
    private const string Source = "PowerArmor";
    private const double WornSeconds = 1e12;
    private const ulong RetryMilliseconds = 1000;

    private (PlayerVitals? Vitals, bool Worn, int Restores) _synced;
    private ulong _retryAt;

    public void Sync(PlayerVitals? vitals, PowerArmorSession session)
    {
        var next = (Vitals: vitals, Worn: session.InArmor, Restores: session.RestoreCount);
        if (vitals is null || next == _synced || Time.GetTicksMsec() < _retryAt) return;
        var read = PlayRecordAccess.TryReadRecords(Rows, out var rows,
            ex => { if (_retryAt == 0) GD.PushWarning($"[PowerArmor] frame enchantment unavailable: {ex.Message}"); });
        if (!read)
        {
            _retryAt = Time.GetTicksMsec() + RetryMilliseconds;
            return;
        }
        (_synced, _retryAt) = (next, 0);
        if (rows is null) return;
        foreach (var row in rows) vitals.DispelFrom(Source, row.Effect);
        if (!next.Worn) return;
        foreach (var row in rows)
            if (row.Applies) vitals.AddBuffFromEffect(TrackedActorValue.Strength.ToString(), row.Magnitude, WornSeconds, Source, row.Effect);
    }

    private static List<(string Effect, double Magnitude, bool Applies)>? Rows(RecordSource records)
    {
        Exception? failure = null;
        var reader = new RadicleRecordReader(records) { OnFailure = ex => failure = ex };
        var rows = ReadRows(records, reader);
        return failure is null ? rows : throw new InvalidOperationException(failure.Message, failure);
    }

    private static List<(string Effect, double Magnitude, bool Applies)>? ReadRows(RecordSource records, RadicleRecordReader reader)
    {
        if (NpcPowerArmor.DefaultObject(records, "PowerArmorDefaultFrameArmor_DO") is not { } armorKey
            || records.Winner(armorKey) is not { } armor
            || records.LinkKey(armor, "ARMO\\Enchantment") is not { } key
            || records.Winner(key) is not { } enchantment) return null;
        if (new RecordAlchEffects(reader).ReadSpell(RecordKey.Format(key)) is not { } effects) return null;
        var magic = new RecordMagicEffects(reader);
        var rows = new List<(string, double, bool)>();
        for (var i = 0; i < effects.Count; i++)
            if (magic.Of(effects[i].EffectId)?.ActorValue == TrackedActorValue.Strength)
                rows.Add((effects[i].EffectId, effects[i].Magnitude, Passes(records, reader, enchantment, i)));
        return rows;
    }

    private static bool Passes(RecordSource records, RadicleRecordReader reader, Radicle.Interop.Record enchantment, int effect)
    {
        var conditions = records.Conditions(enchantment, $"Effects[{effect}].Conditions");
        if (conditions.Count == 0) return true;
        var typed = records.ConditionParameters(enchantment, conditions);
        var rules = new CtdaRule[conditions.Count];
        var values = new CtdaInput[conditions.Count];
        for (var i = 0; i < conditions.Count; i++)
        {
            var row = conditions[i];
            rules[i] = new CtdaRule(row.FlagsByte, row.ComparisonRaw, row.Function, row.RunOn, row.Reference);
            var baseValue = row.RunOn == 0
                && (row.Function == Radicle.Interop.ConditionFunctions.Id("GetBaseValue") || row.Function == Radicle.Interop.ConditionFunctions.Id("GetPermanentValue"))
                && typed[i].Param1.Form is { } actorValue && reader.EditorId(RecordKey.Format(actorValue)) is { } name
                    ? PlayerWeaponRecords.PlayerBaseStatValue(name)
                    : null;
            values[i] = baseValue is null ? CtdaEvaluator.Unknown : CtdaEvaluator.Input(rules[i], baseValue, () => null);
        }
        return CtdaEvaluator.Evaluate(rules, values).Verdict == CtdaVerdict.True;
    }
}
