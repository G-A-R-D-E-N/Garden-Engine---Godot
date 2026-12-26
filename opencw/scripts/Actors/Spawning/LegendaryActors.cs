using System;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal static class LegendaryActors
{
    private static bool _warned;

    // Requires: main thread, before any template of the reference is read; one roll per reference until its cell resets.
    internal static void EnsureRolled(string refKey, string npcKey, ushort spawnLevel)
    {
        var choices = ActorTemplateChoices.Current;
        if (string.IsNullOrEmpty(refKey) || choices.Rolled(refKey) || !GameLoader.HasLoadOrder) return;
        PlayRecordAccess.TryReadRecords(records =>
        {
            var reader = new RadicleRecordReader(records) { OnFailure = ex => GD.PushWarning($"[Legendary] {npcKey} read failed: {ex.Message}") };
            if (PlacedStartsDead.Of(reader.Signature(refKey), reader.RecordFlags(refKey))
                || !LegendaryTemplates.Eligible(reader, npcKey)) return;
            if (LegendaryRules.Read(reader, GameDifficulty.ScriptValue) is not { } rules)
            {
                if (!_warned) GD.PushWarning($"[Legendary] no legendary actors: {LegendaryRules.RaritySetting} or a difficulty multiplier setting is unreadable.");
                _warned = true;
                return;
            }
            var failures = reader.FailureCount;
            var list = RecordRows.Link(reader, npcKey, LegendaryTemplates.TemplatePath);
            var chanceGlobal = list is null ? null : RecordRows.Link(reader, npcKey, LegendaryTemplates.ChancePath);
            double? chance = chanceGlobal is not null && GameLoader.TryParseKey(chanceGlobal, out var globalKey)
                ? RadicleNpcRecords.For(records).GlobalValue(globalKey)
                : null;
            var flags = NpcRecordRows.TemplateFlags(reader, npcKey) ?? 0;
            if (reader.FailureCount != failures || chanceGlobal is not null && chance is null) return;
            if (!choices.Drawn(refKey))
            {
                if (!LegendaryRoll.Current.Roll(rules, chance, () => Random.Shared.Next(100)))
                {
                    choices.SetRolled(refKey, npcKey, flags, null);
                    return;
                }
                choices.SetDrawn(refKey);
            }
            if (Pick() is not { } legendary) return;
            var slots = LegendaryTemplates.PicksPerTemplate(reader, npcKey)
                ? LegendaryTemplates.PerSlot(flags, _ => Pick())
                : null;
            if (reader.FailureCount != failures) return;
            choices.SetRolled(refKey, npcKey, flags, legendary, slots);
            GD.Print($"[Legendary] {refKey} ({npcKey}) is legendary as {legendary}.");

            string? Pick() =>
                NpcLeveledResolver.PickLeveledNpcForRef(list!, spawnLevel, (ulong)Random.Shared.NextInt64(), refKey) is { } picked
                && reader.Signature(picked) == NpcRecordRows.Signature ? picked : null;
        }, ex => GD.PushWarning($"[Legendary] {npcKey} roll failed: {ex.Message}"));
    }
}
