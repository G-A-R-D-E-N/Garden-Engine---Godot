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
    private static readonly SessionRecordCache<(string? Set, string? Material, FootstepCategory Category), IReadOnlyList<(SoundShotFacts Facts, string? Tag)>> Cache = new("footstep set");

    private static readonly SessionRecordCache<(string Set, FootstepCategory Category), HashSet<string>> Tags = new("actor footstep tags");

    public static bool HasTag(string set, string tag, FootstepCategory category) =>
        Tags.Get((set, category), records => StepKeys(records, set, category)?
            .Select(step => CellAudioDoorway.StepTag(records, step)).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase))?.Contains(tag) == true;

    public static IReadOnlyList<(SoundShotFacts Facts, string? Tag)>? For(string? set, string? material, FootstepCategory category) =>
        Cache.Get((set, material, category), records => Read(records, set, material, category));

    private static IEnumerable<string>? StepKeys(RecordSource records, string? set, FootstepCategory category)
    {
        if (CellAudioDoorway.Footsteps(records, set) is not { } lists) return null;
        var steps = FootstepRules.FallbackCategory(category) switch
        {
            FootstepCategory.Running => lists.Running,
            FootstepCategory.Sprinting => lists.Sprinting,
            FootstepCategory.Sneaking => lists.Sneaking,
            FootstepCategory.Swimming => lists.Swimming,
            _ => lists.Walking,
        };
        if (steps.Count == 0 && category != FootstepCategory.Swimming) steps = lists.Walking;
        return steps.OfType<string>();
    }

    private static IReadOnlyList<(SoundShotFacts Facts, string? Tag)> Read(RecordSource records, string? set, string? materialKey, FootstepCategory category)
    {
        var reader = new RadicleRecordReader(records);
        var failuresBefore = reader.FailureCount;
        var rows = Read(reader, records, set, materialKey, category);
        if (reader.FailureCount != failuresBefore) throw new InvalidOperationException("footstep set reads failed");
        return rows;
    }

    private static IReadOnlyList<(SoundShotFacts Facts, string? Tag)> Read(IRecordReader reader, RecordSource records, string? set, string? materialKey, FootstepCategory category)
    {
        var sounds = new SurfaceImpactSounds(reader);
        var material = sounds.MaterialOf(materialKey) ?? materialKey;
        var from = set ?? CellAudioDoorway.DefaultFootstepSet(records);
        var steps = sounds.StepsFor(from, material, category);
        if (steps.Count == 0 && category is FootstepCategory.Jumping or FootstepCategory.Landing)
            steps = sounds.StepsFor(from, material, FootstepRules.FallbackCategory(category));
        var rows = new List<(SoundShotFacts Facts, string? Tag)>();
        foreach (var step in steps)
        {
            if (GameLoader.TryParseKey(step.Sound, out var soundKey) && records.Winner(soundKey) is { } sound
                && SoundDescriptors.ReadSound(records, sound) is { } facts)
                rows.Add((facts, step.Tag));
        }
        if (rows.Count == 0 && set is not null)
            foreach (var step in StepKeys(records, set, category) ?? [])
                if (CellAudioDoorway.Step(records, step) is { } plain)
                    rows.Add((plain.Facts, plain.Tag));
        return rows;
    }
}
