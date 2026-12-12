using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Audio;

public static class FootstepSets
{
    private static readonly SessionRecordCache<(FormKey Material, FootstepCategory Category), IReadOnlyList<(SoundShotFacts Facts, string? Tag, double? SoundLevel)>> Cache = new("footstep set");

    public static IReadOnlyList<(SoundShotFacts Facts, string? Tag)>? For(FormKey material, FootstepCategory category) =>
        WithLevel(material, category)?.Select(row => (row.Facts, row.Tag)).ToList();

    public static IReadOnlyList<(SoundShotFacts Facts, string? Tag, double? SoundLevel)>? WithLevel(FormKey material, FootstepCategory category) =>
        Cache.Get((material, category), records => Read(records, material, category));

    public static IReadOnlyList<(SoundShotFacts Facts, string? Tag)>? For(string? materialKey, FootstepCategory category)
    {
        if (materialKey is null) return null;
        var rows = WithLevelOf(materialKey, category);
        return rows?.Select(row => (row.Facts, row.Tag)).ToList();
    }

    public static IReadOnlyList<(SoundShotFacts Facts, string? Tag, double? SoundLevel)>? WithLevelOf(string materialKey, FootstepCategory category) =>
        PlayRecordAccess.TryReadActiveRecords(records => Read(new RadicleRecordReader(records), records, materialKey, category), out var rows, e => GD.PushWarning($"[Audio] footstep set {materialKey}: {e.Message}")) ? rows : null;

    private static IReadOnlyList<(SoundShotFacts Facts, string? Tag, double? SoundLevel)> Read(RecordSource records, FormKey material, FootstepCategory category) =>
        Read(new RadicleRecordReader(records), records, material.ToString(), category);

    private static IReadOnlyList<(SoundShotFacts Facts, string? Tag, double? SoundLevel)> Read(IRecordReader reader, RecordSource records, string materialKey, FootstepCategory category)
    {
        var sounds = new SurfaceImpactSounds(reader);
        var material = sounds.MaterialOf(materialKey) ?? materialKey;
        var steps = sounds.StepsFor(material, category);
        if (steps.Count == 0 && category is FootstepCategory.Jumping or FootstepCategory.Landing)
            steps = sounds.StepsFor(material, FootstepRules.FallbackCategory(category));
        var rows = new List<(SoundShotFacts Facts, string? Tag, double? SoundLevel)>();
        foreach (var step in steps)
        {
            if (GameLoader.TryParseKey(step.Sound, out var soundKey) && records.Winner(soundKey) is { } sound
                && SoundDescriptors.ReadSound(records, sound) is { } facts)
                rows.Add((facts, step.Tag, step.SoundLevel));
        }
        return rows;
    }
}
