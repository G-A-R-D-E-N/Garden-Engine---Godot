using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Workbench;

namespace OpenCommonwealth.Services.Ui.Records;

public sealed record WaterContactEffect(double Magnitude, bool Radiation, IReadOnlyList<RecordCondition> SpellConditions, IReadOnlyList<RecordCondition> EffectConditions);

public sealed record WaterContactSpell(uint Flags, IReadOnlyList<WaterContactEffect> Effects)
{
    public const string ContactSpellPath = "WATR\\ContactSpell";
    public const string FlagsPath = "WATR\\Flags";

    public static WaterContactSpell None { get; } = new(0, []);

    public static WaterContactSpell Read(IRecordReader reader, string? waterTypeKey)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (string.IsNullOrWhiteSpace(waterTypeKey)) return None;
        if (reader.Signature(waterTypeKey) != "WATR") waterTypeKey = reader.FindEditorId(waterTypeKey, "WATR");
        if (string.IsNullOrWhiteSpace(waterTypeKey)) return None;
        var flags = uint.TryParse(reader.Scalar(waterTypeKey, FlagsPath), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
        if (RecordRows.Link(reader, waterTypeKey, ContactSpellPath) is not { } spell
            || reader.Signature(spell) is not ("SPEL" or "ENCH")
            || reader.MagicEffectRows(spell) is not { } rows) return new WaterContactSpell(flags, []);
        var magic = new RecordMagicEffects(reader);
        var effects = new List<WaterContactEffect>(rows.Count);
        for (var i = 0; i < rows.Count; i++)
            if (WaterContactEffectReader.EffectOf(reader, magic, spell, rows[i], i) is { } effect) effects.Add(effect);
        return new WaterContactSpell(flags, effects);
    }

    public WaterTypeInfo Rates(IRecipeFacts facts)
    {
        double damage = 0, radiation = 0;
        foreach (var effect in Effects)
        {
            if (!RecipeConditionGate.Passes(effect.SpellConditions, facts) || !RecipeConditionGate.Passes(effect.EffectConditions, facts)) continue;
            if (effect.Radiation) radiation += effect.Magnitude;
            else damage += effect.Magnitude;
        }
        return new WaterTypeInfo(damage, radiation, Flags);
    }
}

internal static class WaterContactEffectReader
{
    public static WaterContactEffect? EffectOf(IRecordReader reader, IMagicEffectRecords magic, string spell, MagicEffectRow row, int index)
    {
        if (row.EffectId.Length == 0 || !float.IsFinite(row.Magnitude) || !(row.Magnitude > 0)
            || magic.Of(row.EffectId) is not { Archetype: MagicEffectKind.ValueModifier } info) return null;
        if ((info.Flags & (VitalsEffects.HostileFlag | VitalsEffects.DetrimentalFlag)) == 0) return null;
        if (info.ActorValue is not (TrackedActorValue.Rads or TrackedActorValue.Health)) return null;
        var own = row.Conditional ? reader.EffectConditions(spell, index) : [];
        var shared = info.Conditions == 0 ? [] : reader.Conditions(row.EffectId);
        return own is null || shared is null || (row.Conditional && own.Count == 0)
            ? null
            : new WaterContactEffect(row.Magnitude, info.ActorValue == TrackedActorValue.Rads, own, shared);
    }
}
