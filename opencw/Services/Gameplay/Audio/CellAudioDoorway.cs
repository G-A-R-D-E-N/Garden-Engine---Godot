using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services.Lighting.Weather;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Audio;

public sealed record AudioCellFacts(string Key, string? Worldspace, string? AcousticSpace, string? MusicType, string? Location, bool HasGrid);

public sealed record AudioMusicTypeFacts(int? Priority, uint Flags, IReadOnlyList<string> Tracks);

public sealed record AudioFootstepSet(IReadOnlyList<string?> Walking, IReadOnlyList<string?> Running,
    IReadOnlyList<string?> Sprinting, IReadOnlyList<string?> Sneaking);

public sealed record AudioStepFacts(SoundShotFacts Facts, string? Tag);

public static class CellAudioDoorway
{
    private const string FootstepSetEditorId = "DefaultFootstepSet";
    private const string FootstepSetSignature = "FSTS";
    private const string CombatMusicSetting = "BTMS";

    public static string? Normalize(string? key) => KeyOf(key)?.ToString();

    public static AudioCellFacts? Cell(RecordSource records, string? cellKey)
    {
        if (KeyOf(cellKey) is not { } key || records.Winner(key) is not { } cell) return null;
        var info = records.Environment.Cell(cell);
        return new AudioCellFacts(key.ToString(), info.Worldspace?.ToString(), info.AcousticSpace?.ToString(),
            info.MusicType?.ToString(), info.Location?.ToString(), info.Grid is not null);
    }

    public static IReadOnlyList<string> CellRegions(RecordSource records, string? cellKey)
    {
        if (KeyOf(cellKey) is not { } key || records.Winner(key) is not { } cell) return Array.Empty<string>();
        return records.Environment.CellRegions(cell).Where(region => region is not null).Select(region => region!.Value.ToString()).ToArray();
    }

    public static IReadOnlyList<string> RegionsAt(RecordSource records, string? worldKey, float x, float y)
    {
        if (KeyOf(worldKey) is not { } world) return Array.Empty<string>();
        return ClimateCompiler.RegionsAt(new RadicleRecordReader(records), world.ToString(), x, y);
    }

    public static string? Link(RecordSource records, string? key, string path)
    {
        if (KeyOf(key) is not { } form || records.Winner(form) is not { } record) return null;
        return records.LinkKey(record, path)?.ToString();
    }

    public static SoundShotFacts? DescriptorFacts(RecordSource records, string? soundKey)
    {
        if (KeyOf(soundKey) is not { } key || records.Winner(key) is not { } descriptor) return null;
        return SoundDescriptors.Read(records, descriptor);
    }

    public static SoundShotFacts? SoundFacts(RecordSource records, string? soundKey)
    {
        if (KeyOf(soundKey) is not { } key || records.Winner(key) is not { } sound) return null;
        return SoundDescriptors.ReadSound(records, sound);
    }

    public static IReadOnlyList<string> MusicTracks(RecordSource records, string? musicKey)
    {
        if (KeyOf(musicKey) is not { } key || records.Winner(key) is not { } record) return Array.Empty<string>();
        return records.Environment.MusicType(record).Tracks
            .Where(track => track is not null)
            .Select(track => records.Winner(track!.Value))
            .Where(track => track is not null)
            .Select(track => records.GetField(track!.Value, "MUST\\TrackFileName"))
            .Where(file => file is { Length: > 0 })
            .Select(file => file!)
            .ToArray();
    }

    public static float? MusicFade(RecordSource records, string? musicKey) =>
        KeyOf(musicKey) is { } key && records.Winner(key) is { } record
            ? records.Environment.MusicType(record).FadeDuration
            : null;

    public static AudioMusicTypeFacts? MusicType(RecordSource records, string? musicKey)
    {
        if (KeyOf(musicKey) is not { } key || records.Winner(key) is not { } record) return null;
        var facts = records.Environment.MusicType(record);
        return new AudioMusicTypeFacts(facts.Priority, facts.Flags ?? 0, MusicTracks(records, key.ToString()));
    }

    public static string? DefaultCombatMusic(RecordSource records)
    {
        var managers = records.WinnersOf("DOBJ");
        if (managers.Count == 0) return null;
        return records.Environment.DefaultObjectManager(managers[0])?.Find(CombatMusicSetting)?.ToString();
    }

    public static AudioFootstepSet? Footsteps(RecordSource records)
    {
        Record? set = records.FindEditorId(FootstepSetEditorId, FootstepSetSignature);
        if (set is null)
        {
            var sets = records.WinnersOf(FootstepSetSignature);
            if (sets.Count == 0) return null;
            set = sets[0];
        }
        if (set is not { } found) return null;
        var typed = records.Environment.FootstepSet(found);
        return new AudioFootstepSet(Keys(typed.Walking), Keys(typed.Running), Keys(typed.Sprinting), Keys(typed.Sneaking));
    }

    public static AudioStepFacts? Step(RecordSource records, string? stepKey)
    {
        if (KeyOf(stepKey) is not { } key || records.Winner(key) is not { } footstep) return null;
        var info = records.Environment.Footstep(footstep);
        if (info.ImpactSet is not { } impactKey || records.Winner(impactKey) is not { } impactSet) return null;
        Record? impact = records.Link(impactSet, "IPDS\\Impact");
        Record? sound = impact is { } impactRecord ? records.Link(impactRecord, "IPCT\\Sound1") : null;
        return SoundDescriptors.ReadSound(records, sound) is { } facts ? new AudioStepFacts(facts, info.Tag) : null;
    }

    public static AcousticSpaceFacts? AcousticSpace(RecordSource records, string? spaceKey)
    {
        if (KeyOf(spaceKey) is not { } key || records.Winner(key) is null) return null;
        try { return AcousticRecords.Of(new RadicleRecordReader(records), key.ToString()); }
        catch (RadicleException e)
        {
            GD.PushWarning($"[Audio] acoustic space {key}: {e.Message}");
            return null;
        }
    }

    public static string? EditorIdOf(RecordSource records, string? key)
    {
        if (KeyOf(key) is not { } form || records.Winner(form) is not { } record) return null;
        return records.Info(record).EditorId;
    }

    private static IReadOnlyList<string?> Keys(IReadOnlyList<FormKey?> keys) =>
        keys.Select(key => key?.ToString()).ToArray();

    private static FormKey? KeyOf(string? key) =>
        key is not null && GameLoader.TryParseKey(key, out var parsed) ? parsed : null;
}
