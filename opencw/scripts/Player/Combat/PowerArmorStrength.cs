using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Conditions;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using RecordSource = OpenCommonwealth.Services.RecordSource;

namespace OpenCommonwealth;

internal sealed class PowerArmorStrength
{
    private const string Source = "PowerArmor";
    private const string Tag = "powerarmor:";
    private const ulong RetryMilliseconds = 1000;

    private static int _perkChanges;

    private (PlayerVitals? Vitals, PowerArmorFrame? Frame, int Pieces, int Restores, int Level, int Perks) _synced;
    private ulong _retryAt;

    static PowerArmorStrength() => PlayerPerks.Current.Changed += () => _perkChanges++;

    public void Sync(PlayerVitals? vitals, PowerArmorSession session)
    {
        var next = (Vitals: vitals, Frame: session.Occupied, Pieces: StandingPieces(session.Occupied), Restores: session.RestoreCount, Level: (int)PlayerLevelSource.Current, Perks: _perkChanges);
        if (vitals is null || next == _synced || Time.GetTicksMsec() < _retryAt) return;
        IReadOnlyDictionary<string, double>? bonuses = new Dictionary<string, double>();
        if (next.Frame is { } frame && (!PlayRecordAccess.TryReadRecords(records => Read(records, frame), out bonuses,
                ex => { if (_retryAt == 0) GD.PushWarning($"[PowerArmor] piece effects unavailable: {ex.Message}"); })
            || bonuses is null))
        {
            _retryAt = Time.GetTicksMsec() + RetryMilliseconds;
            return;
        }
        (_synced, _retryAt) = (next, 0);
        Apply(vitals, bonuses);
    }

    private static int StandingPieces(PowerArmorFrame? frame)
    {
        if (frame is null) return 0;
        var hash = new HashCode();
        for (var i = 0; i < PowerArmorParts.Count; i++)
        {
            hash.Add(frame.ConditionOf((PowerArmorPartId)i) is > 0);
            hash.Add(frame.PieceOf((PowerArmorPartId)i));
        }
        return hash.ToHashCode();
    }

    internal static void Apply(PlayerVitals vitals, IReadOnlyDictionary<string, double> bonuses)
    {
        var held = vitals.Buffs.Where(buff => buff.Source == Source).Select(buff => buff.Effect).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (actorValue, amount) in bonuses)
        {
            var tag = Tag + actorValue + "=" + amount.ToString("R", CultureInfo.InvariantCulture);
            if (!held.Remove(tag)) vitals.AddBuffFromEffect(actorValue, amount, int.MaxValue, Source, tag);
        }
        foreach (var stale in held) vitals.DispelFrom(Source, stale);
    }

    private static IReadOnlyDictionary<string, double>? Read(RecordSource records, PowerArmorFrame frame)
    {
        Exception? failure = null;
        var reader = new RadicleRecordReader(records) { OnFailure = ex => failure = ex };
        var pieces = PlayerDamageResistanceService.ActivePieceKeys(reader, records, frame, ex => failure = ex).ToList();
        if (FrameArmor(records, frame) is { } frameArmor) pieces.Add(frameArmor);
        var mods = new DefaultItemMods();
        var worn = pieces.Distinct(StringComparer.OrdinalIgnoreCase).Select(id => new EquippedArmor(id, mods.For(reader, id), 0)).ToList();
        var magic = new RecordMagicEffects(reader);
        var bonuses = new Dictionary<string, double>(WornEnchantments.Read(reader, magic, worn), StringComparer.OrdinalIgnoreCase);
        AddConditional(reader, magic, worn, bonuses);
        return failure is null ? bonuses : throw new InvalidOperationException(failure.Message, failure);
    }

    internal static string? FrameArmor(RecordSource records, PowerArmorFrame frame)
    {
        if (NpcPowerArmor.DefaultObject(records, "PowerArmorFrameKeyword_DO") is { } keyword
            && PlayRecordAccess.TryParseFormKey(frame.BaseKey, out var furniture)
            && new PowerArmorFrameArmors(records).Of(furniture) is { } armors)
        {
            foreach (var armor in armors)
                if (records.Keywords(armor).Contains(keyword))
                    return RecordKey.Format(records.Info(armor).FormKey);
        }
        return NpcPowerArmor.DefaultObject(records, "PowerArmorDefaultFrameArmor_DO") is { } fallback ? RecordKey.Format(fallback) : null;
    }

    // WornEnchantments.Read skips every conditioned effect, so only those are added here.
    private static void AddConditional(RadicleRecordReader reader, RecordMagicEffects magic, IReadOnlyList<EquippedArmor> worn, Dictionary<string, double> bonuses)
    {
        var spells = new RecordAlchEffects(reader);
        var facts = new PlayerRecipeFacts(PlayerItems.Current, () => PlayerLevelSource.Current, PlayerPerks.Current,
            records: () => reader, keywords: () => EngineLiveState.Store.Keywords);
        foreach (var enchantment in worn.SelectMany(piece => Enchantments(reader, piece)))
        {
            if (spells.ReadSpell(enchantment) is not { } effects) continue;
            for (var i = 0; i < effects.Count; i++)
            {
                var effect = effects[i];
                if (magic.Of(effect.EffectId) is not { } info || !(effect.Conditional || info.Conditions != 0) || !(effect.Magnitude > 0)
                    || info.Archetype is not (MagicEffectKind.ValueModifier or MagicEffectKind.PeakValueModifier or MagicEffectKind.Fortify or MagicEffectKind.DualValueModifier)
                    || info.ActorValueName is not { Length: > 0 } name
                    || string.Equals(name, nameof(TrackedActorValue.Rads), StringComparison.OrdinalIgnoreCase)
                    || (info.Flags & VitalsEffects.HostileFlag) != 0
                    || !Passes(reader, reader.SpellEffectConditions(enchantment, i), facts)
                    || !Passes(reader, reader.Conditions(effect.EffectId), facts)) continue;
                var sign = (info.Flags & VitalsEffects.DetrimentalFlag) != 0 ? -1.0 : 1.0;
                bonuses[name] = bonuses.GetValueOrDefault(name) + sign * effect.Magnitude;
                if (info.Archetype == MagicEffectKind.DualValueModifier && info.SecondActorValueEditorId is { Length: > 0 } second
                    && !string.Equals(second, nameof(TrackedActorValue.Rads), StringComparison.OrdinalIgnoreCase))
                {
                    var weight = double.IsFinite(info.SecondActorValueWeight) ? info.SecondActorValueWeight : 1.0;
                    bonuses[second] = bonuses.GetValueOrDefault(second) + sign * effect.Magnitude * weight;
                }
            }
        }
    }

    private static List<string> Enchantments(IRecordReader reader, EquippedArmor piece)
    {
        var found = new List<string>();
        if (RecordKey.TryParse(reader.Scalar(piece.Id, WornEnchantments.EnchantmentPath), out var plugin, out var local) && local != 0)
            found.Add(RecordKey.Format(plugin, local));
        foreach (var row in piece.State.Mods.SelectMany(mod => reader.OmodProperties(mod) ?? []))
        {
            if (row.Property != WornEnchantments.EnchantmentsProperty || row.Form is not { } form) continue;
            var key = form.ToString();
            if (row.FunctionType == 0)
            {
                found.Clear();
                found.Add(key);
            }
            else if (row.FunctionType == 1) found.RemoveAll(held => string.Equals(held, key, StringComparison.OrdinalIgnoreCase));
            else found.Add(key);
        }
        return found;
    }

    private static bool Passes(IRecordReader reader, IReadOnlyList<RecordCondition>? conditions, IRecipeFacts facts) =>
        conditions is not null && RecipeConditionGate.Verdict(conditions, facts, RecipeConditionGate.RunOnSubject,
            condition => BaseValue(reader, condition)) == CtdaVerdict.True;

    private static double? BaseValue(IRecordReader reader, RecordCondition condition) =>
        condition.Row.RunOn == RecipeConditionGate.RunOnSubject && condition.Param1 is { } actorValue
        && (condition.Row.Function == Radicle.Interop.ConditionFunctions.Id("GetBaseValue")
            || condition.Row.Function == Radicle.Interop.ConditionFunctions.Id("GetPermanentValue"))
        && reader.EditorId(RecordKey.Format(actorValue)) is { } name
            ? PlayerWeaponRecords.PlayerBaseStatValue(name)
            : null;
}
