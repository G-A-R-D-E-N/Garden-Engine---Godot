using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Workbench;

namespace OpenCommonwealth.Services.Ui.Records;

public sealed record WaterContactEffect(double Magnitude, bool Radiation, IReadOnlyList<RecordCondition> SpellConditions, IReadOnlyList<RecordCondition> EffectConditions);

public sealed record WaterSpellEffect(
    string EffectId,
    MagicEffectKind Archetype,
    TrackedActorValue ActorValue,
    double Magnitude,
    double Duration,
    uint Flags,
    bool IsRadiation,
    bool IsScriptEffect,
    IReadOnlyList<RecordCondition> SpellConditions,
    IReadOnlyList<RecordCondition> EffectConditions);

public sealed record WaterContactSpell(uint Flags, IReadOnlyList<WaterContactEffect> Effects, IReadOnlyList<WaterSpellEffect>? AllEffects = null)
{
    public const string ContactSpellPath = "WATR\\ContactSpell";
    public const string ConsumeSpellPath = "WATR\\ConsumeSpell";
    public const string ImageSpacePath = "WATR\\ImageSpace";
    public const string OpenSoundPath = "WATR\\OpenSound";
    public const string FlagsPath = "WATR\\Flags";

    public static WaterContactSpell None { get; } = new(0, [], []);

    public IReadOnlyList<WaterSpellEffect> FullEffects => AllEffects ?? [];

    public static WaterContactSpell Read(IRecordReader reader, string? waterTypeKey)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (string.IsNullOrWhiteSpace(waterTypeKey)) return None;
        if (reader.Signature(waterTypeKey) != "WATR") waterTypeKey = reader.FindEditorId(waterTypeKey, "WATR");
        if (string.IsNullOrWhiteSpace(waterTypeKey)) return None;
        var flags = uint.TryParse(reader.Scalar(waterTypeKey, FlagsPath), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
        var (effects, allEffects) = ReadSpell(reader, waterTypeKey, ContactSpellPath);
        return new WaterContactSpell(flags, effects, allEffects);
    }

    public static IReadOnlyList<WaterSpellEffect> ReadConsumeSpell(IRecordReader reader, string? waterTypeKey)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (string.IsNullOrWhiteSpace(waterTypeKey)) return [];
        if (reader.Signature(waterTypeKey) != "WATR") waterTypeKey = reader.FindEditorId(waterTypeKey, "WATR");
        if (string.IsNullOrWhiteSpace(waterTypeKey)) return [];
        var (_, allEffects) = ReadSpell(reader, waterTypeKey, ConsumeSpellPath);
        return allEffects;
    }

    public static string? ReadImageSpace(IRecordReader reader, string? waterTypeKey)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (string.IsNullOrWhiteSpace(waterTypeKey)) return null;
        if (reader.Signature(waterTypeKey) != "WATR") waterTypeKey = reader.FindEditorId(waterTypeKey, "WATR");
        if (string.IsNullOrWhiteSpace(waterTypeKey)) return null;
        return RecordRows.Link(reader, waterTypeKey, ImageSpacePath)
            ?? (reader.FormLinks(waterTypeKey, ImageSpacePath) is [var first, ..] ? first : null);
    }

    public static string? ReadOpenSound(IRecordReader reader, string? waterTypeKey)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (string.IsNullOrWhiteSpace(waterTypeKey)) return null;
        if (reader.Signature(waterTypeKey) != "WATR") waterTypeKey = reader.FindEditorId(waterTypeKey, "WATR");
        if (string.IsNullOrWhiteSpace(waterTypeKey)) return null;
        return RecordRows.Link(reader, waterTypeKey, OpenSoundPath)
            ?? (reader.FormLinks(waterTypeKey, OpenSoundPath) is [var first, ..] ? first : null);
    }

    private static (List<WaterContactEffect> ValueEffects, List<WaterSpellEffect> AllEffects) ReadSpell(IRecordReader reader, string waterTypeKey, string spellPath)
    {
        var effects = new List<WaterContactEffect>();
        var allEffects = new List<WaterSpellEffect>();
        if (RecordRows.Link(reader, waterTypeKey, spellPath) is not { } spell
            || reader.Signature(spell) is not ("SPEL" or "ENCH")
            || reader.MagicEffectRows(spell) is not { } rows) return (effects, allEffects);
        var magic = new RecordMagicEffects(reader);
        for (var i = 0; i < rows.Count; i++)
        {
            if (WaterContactEffectReader.FullEffectOf(reader, magic, spell, rows[i], i) is { } full)
                allEffects.Add(full);
            if (WaterContactEffectReader.EffectOf(reader, magic, spell, rows[i], i) is { } effect)
                effects.Add(effect);
        }
        return (effects, allEffects);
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

public static class WaterDrinkRules
{
    public const string DrinkPromptLabel = "Drink";
    public const string FillPromptLabel = "Fill";

    public static bool CanDrinkFromWater(bool surfaceInReach, bool wadingInWater, bool lookingDown) =>
        surfaceInReach || (wadingInWater && lookingDown);

    public static string PromptLabel(bool hasEmptyBottleInSurvival) =>
        hasEmptyBottleInSurvival ? FillPromptLabel : DrinkPromptLabel;

    public static (double HealthDelta, double RadsDelta, IReadOnlyList<string> ScriptEffects) SummarizeConsume(
        IReadOnlyList<WaterSpellEffect> effects, IRecipeFacts facts)
    {
        double health = 0, rads = 0;
        var scripts = new List<string>();
        for (int i = 0; i < effects.Count; i++)
        {
            var e = effects[i];
            if (!RecipeConditionGate.Passes(e.SpellConditions, facts) || !RecipeConditionGate.Passes(e.EffectConditions, facts)) continue;
            if (e.IsScriptEffect)
            {
                scripts.Add(e.EffectId);
                continue;
            }
            bool detrimental = (e.Flags & (VitalsEffects.HostileFlag | VitalsEffects.DetrimentalFlag)) != 0;
            if (e.IsRadiation) rads += detrimental ? e.Magnitude : -e.Magnitude;
            else if (e.ActorValue == TrackedActorValue.Health) health += detrimental ? -e.Magnitude : e.Magnitude;
        }
        return (health, rads, scripts);
    }

    public static (IReadOnlyList<ConsumableEffect> ValueEffects, IReadOnlyList<WaterSpellEffect> ScriptEffects) ConsumeEffects(
        IReadOnlyList<WaterSpellEffect> effects, IRecipeFacts facts)
    {
        var values = new List<ConsumableEffect>();
        var scripts = new List<WaterSpellEffect>();
        for (int i = 0; i < effects.Count; i++)
        {
            var e = effects[i];
            if (!RecipeConditionGate.Passes(e.SpellConditions, facts) || !RecipeConditionGate.Passes(e.EffectConditions, facts)) continue;
            if (e.IsScriptEffect) scripts.Add(e);
            int duration = double.IsFinite(e.Duration) && e.Duration > 0.0 ? (int)Math.Ceiling(e.Duration) : 0;
            values.Add(new ConsumableEffect(e.EffectId, e.Magnitude, duration, Conditional: false, ConditionsMet: true) { Index = i });
        }
        return (values, scripts);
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

    public static WaterSpellEffect? FullEffectOf(IRecordReader reader, IMagicEffectRecords magic, string spell, MagicEffectRow row, int index)
    {
        if (row.EffectId.Length == 0 || magic.Of(row.EffectId) is not { } info) return null;
        double magnitude = float.IsFinite(row.Magnitude) ? row.Magnitude : 0.0;
        double duration = float.IsFinite(row.Duration) ? row.Duration : 0.0;
        bool isScript = info.Archetype == MagicEffectKind.Script;
        if (!isScript && magnitude <= 0.0 && info.Archetype == MagicEffectKind.ValueModifier) return null;
        var own = row.Conditional ? reader.EffectConditions(spell, index) : [];
        var shared = info.Conditions == 0 ? [] : reader.Conditions(row.EffectId);
        if (own is null || shared is null || (row.Conditional && own.Count == 0)) return null;
        return new WaterSpellEffect(
            row.EffectId,
            info.Archetype,
            info.ActorValue,
            magnitude,
            duration,
            info.Flags,
            info.ActorValue == TrackedActorValue.Rads,
            isScript,
            own,
            shared);
    }
}
