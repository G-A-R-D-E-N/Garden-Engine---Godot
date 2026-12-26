namespace OpenCommonwealth
{
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;
using System;
using System.Collections.Generic;
using System.Linq;
using Vector3 = Godot.Vector3;

internal sealed record CellAudioStartRequest
{
    public required int Generation { get; init; }
    public required string CellKey { get; init; }
    public string? WorldHint { get; init; }
    public Vector3? PlayerPos { get; init; }
    public required bool WasStarted { get; init; }
    public string? CurrentMusicKey { get; init; }
    public required bool NeedFootsteps { get; init; }
    public required bool NeedCombatTracks { get; init; }
}

internal sealed record PreparedCellMusic
{
    public string? MusicKey { get; init; }
    public required List<string> MusicTracks { get; init; }
    public MusicTypeFacts? DynamicAmbient { get; init; }
    public MusicTypeFacts? DynamicCombat { get; init; }
    public required float ExploreFadeSeconds { get; init; }
    public float? CombatFadeSeconds { get; init; }
    public List<string>? CombatTracks { get; init; }
}

internal sealed record PreparedCellFootsteps(
    List<SoundShotFacts> Steps,
    Dictionary<string, List<SoundShotFacts>> ByTag);

internal sealed class PreparedCellAudio
{
    public required string CellKey { get; init; }
    public string? ResolvedWorld { get; init; }
    public string? SurfaceWorld { get; init; }
    public required int RegionCount { get; init; }
    public AcousticSpaceFacts? Space { get; init; }
    public required IReadOnlyList<AmbientSound> Ambient { get; init; }
    public required PreparedCellMusic Music { get; init; }
    public PreparedCellFootsteps? Footsteps { get; init; }
}

internal sealed record CellAudioStartOutcome(
    PreparedCellAudio? Prepared,
    bool NoLoadOrder,
    Exception? Error);

internal static class CellAudioPreparation
{
    internal const float DefaultFadeSeconds = 3f;

    private static readonly object FootstepCacheGate = new();
    private static RecordSource? _cachedFootstepRecords;
    private static readonly List<SoundShotFacts> CachedSteps = new();
    private static readonly Dictionary<string, List<SoundShotFacts>> CachedByTag = new(StringComparer.OrdinalIgnoreCase);

    public static CellAudioStartOutcome Prepare(CellAudioStartRequest request, Func<int, bool> isStale)
    {
        Exception? error = null;
        bool readOk = PlayRecordAccess.TryReadRecords(
            records => PrepareWithRecords(records, request, isStale),
            out var prepared,
            ex => error = ex);
        if (error is not null) return new CellAudioStartOutcome(null, false, error);
        if (!readOk) return new CellAudioStartOutcome(null, true, null);
        return new CellAudioStartOutcome(prepared, false, null);
    }

    private static PreparedCellAudio? PrepareWithRecords(
        RecordSource records, CellAudioStartRequest request, Func<int, bool> isStale)
    {
        if (CellAudioDoorway.Cell(records, request.CellKey) is not { } cell) return null;
        var resolvedWorld = cell.Worldspace ?? request.WorldHint;
        var regions = CollectCellRegions(records, cell.Key, resolvedWorld, request.PlayerPos);
        var space = CellAudioDoorway.AcousticSpace(records, cell.AcousticSpace);
        var ambient = AmbientSounds(records, space, regions);
        var music = PrepareMusic(records, cell, resolvedWorld, regions, request);
        var surfaceWorld = cell.HasGrid ? resolvedWorld : null;
        if (surfaceWorld is { } sw) SurfaceMaterials.WarmKey(sw);
        var footsteps = request.NeedFootsteps ? LoadFootstepsSnapshot(records) : null;
        if (isStale(request.Generation)) return null;
        return new PreparedCellAudio
        {
            CellKey = request.CellKey,
            ResolvedWorld = resolvedWorld,
            SurfaceWorld = surfaceWorld,
            RegionCount = regions.Count,
            Space = space,
            Ambient = ambient,
            Music = music,
            Footsteps = footsteps,
        };
    }

    private static PreparedCellMusic PrepareMusic(
        RecordSource records,
        AudioCellFacts cell,
        string? resolvedWorld,
        List<string> regions,
        CellAudioStartRequest request)
    {
        var musicKey = ResolveCellMusicKey(records, cell, regions, resolvedWorld);
        var (dynamicAmbient, dynamicCombat) = PrepareDynamicMusic(records, cell.Key, resolvedWorld, musicKey, regions);
        bool willUseDynamic = dynamicAmbient is not null || dynamicCombat is not null;
        bool musicChanged = !willUseDynamic && CellAudioTransition.ShouldSwitchMusicKey(request.WasStarted, request.CurrentMusicKey, musicKey);
        var musicTracks = musicChanged ? CellAudioDoorway.MusicTracks(records, musicKey).ToList() : new List<string>();
        var (exploreFade, combatFade, combatTracks) = willUseDynamic
            ? (DefaultFadeSeconds, (float?)null, (List<string>?)null)
            : PrepareCombatMusic(records, request.NeedCombatTracks, musicKey);
        return new PreparedCellMusic
        {
            MusicKey = musicKey,
            MusicTracks = musicTracks,
            DynamicAmbient = dynamicAmbient,
            DynamicCombat = dynamicCombat,
            ExploreFadeSeconds = exploreFade,
            CombatFadeSeconds = combatFade,
            CombatTracks = combatTracks,
        };
    }

    private static (float ExploreFade, float? CombatFade, List<string>? CombatTracks) PrepareCombatMusic(
        RecordSource records, bool needCombatTracks, string? musicKey)
    {
        float exploreFade = FadeOf(records, musicKey) ?? DefaultFadeSeconds;
        if (!needCombatTracks) return (exploreFade, null, null);
        if (CellAudioDoorway.DefaultCombatMusic(records) is not { } combatKey) return (exploreFade, null, null);
        var tracks = CellAudioDoorway.MusicTracks(records, combatKey).ToList();
        if (tracks.Count == 0) return (exploreFade, null, null);
        float combatFade = FadeOf(records, combatKey) ?? DefaultFadeSeconds;
        return (exploreFade, combatFade, tracks);
    }

    private static (MusicTypeFacts? Ambient, MusicTypeFacts? Combat) PrepareDynamicMusic(
        RecordSource records, string cellKey, string? worldspaceKey, string? musicKey, IReadOnlyList<string> regions)
    {
        var reader = new RadicleRecordReader(records);
        var ambientFacts = musicKey is not null ? MusicRecordReader.ReadMusicType(reader, musicKey) : null;
        if (ambientFacts is null && MusicRecordReader.LocationMusic(reader, cellKey, worldspaceKey) is { } locationKey)
            ambientFacts = MusicRecordReader.ReadMusicType(reader, locationKey);
        if (ambientFacts is null && MusicRecordReader.RegionMusic(reader, regions) is { } regionKey)
            ambientFacts = MusicRecordReader.ReadMusicType(reader, regionKey);
        var combatFacts = CellAudioDoorway.DefaultCombatMusic(records) is { } combatKey
            ? MusicRecordReader.ReadMusicType(reader, combatKey)
            : null;
        return (ambientFacts, combatFacts);
    }

    private static List<string> CollectCellRegions(RecordSource records, string cellKey, string? resolvedWorld, Vector3? playerPos)
    {
        var regions = new List<string>();
        foreach (var reg in CellAudioDoorway.CellRegions(records, cellKey))
            if (!regions.Contains(reg)) regions.Add(reg);
        if (resolvedWorld is not { } wrldPosKey || playerPos is not { } pos) return regions;
        float fo4X = (float)(pos.X / WorldScale.Fo4ToGodot);
        float fo4Y = (float)(-pos.Z / WorldScale.Fo4ToGodot);
        foreach (var reg in CellAudioDoorway.RegionsAt(records, wrldPosKey, fo4X, fo4Y))
            if (!regions.Contains(reg)) regions.Add(reg);
        return regions;
    }

    private static List<AmbientSound> AmbientSounds(RecordSource records, AcousticSpaceFacts? space, List<string> regions)
    {
        var sounds = new List<AmbientSound>();
        if (CellAudioDoorway.DescriptorFacts(records, space?.LoopingSound) is { } loop) sounds.Add(new AmbientSound(loop, Loop: true));
        foreach (var region in regions.Append(space?.RegionSound).Distinct())
            sounds.AddRange(CellAudioDoorway.RegionSounds(records, region));
        return sounds;
    }

    private static string? ResolveCellMusicKey(RecordSource records, AudioCellFacts info, List<string> regions, string? resolvedWorld)
    {
        var musicKey = info.MusicType ?? LocationMusic(records, info.Location) ?? RegionMusic(records, regions);
        if (musicKey is null && resolvedWorld is { } wrldKey)
            musicKey = CellAudioDoorway.Link(records, wrldKey, "WRLD\\Music");
        return musicKey;
    }

    private static float? FadeOf(RecordSource records, string? music) =>
        CellAudioDoorway.MusicFade(records, music);

    private static string? RegionMusic(RecordSource records, List<string> regions) =>
        MusicRecordReader.RegionMusic(new RadicleRecordReader(records), regions);

    private static string? LocationMusic(RecordSource records, string? location)
    {
        for (int i = 0; i < 6 && location is { } key; i++)
        {
            if (CellAudioDoorway.Link(records, key, "LCTN\\Music") is { } music) return music;
            location = CellAudioDoorway.Link(records, key, "LCTN\\ParentLocation");
        }
        return null;
    }

    private static PreparedCellFootsteps LoadFootstepsSnapshot(RecordSource records)
    {
        lock (FootstepCacheGate)
        {
            if (!ReferenceEquals(_cachedFootstepRecords, records))
                RebuildFootstepCacheLocked(records);
            return new PreparedCellFootsteps(
                new List<SoundShotFacts>(CachedSteps),
                new Dictionary<string, List<SoundShotFacts>>(CachedByTag, StringComparer.OrdinalIgnoreCase));
        }
    }

    private static void RebuildFootstepCacheLocked(RecordSource records)
    {
        CachedSteps.Clear();
        CachedByTag.Clear();
        if (CellAudioDoorway.Footsteps(records) is { } set)
        {
            var reader = new RadicleRecordReader(records);
            var sounds = new SurfaceImpactSounds(reader);
            var categories = GaitSteps(sounds, CellAudioDoorway.DefaultFootstepSet(records), set);
            for (int i = 0; i < categories.Count; i++)
                IndexFootstepCategoryLocked(records, categories[i], includeDefaultSteps: i == 0);
        }
        _cachedFootstepRecords = records;
    }

    private static void IndexFootstepCategoryLocked(RecordSource records, IReadOnlyList<string?> steps, bool includeDefaultSteps)
    {
        var perTag = new Dictionary<string, List<SoundShotFacts>>(StringComparer.OrdinalIgnoreCase);
        foreach (var step in steps)
        {
            if (LoadStep(records, step) is not { } loaded) continue;
            if (includeDefaultSteps && FootstepRules.TagFits(FootstepCategory.Walking, loaded.Tag)) CachedSteps.Add(loaded.Facts);
            if (loaded.Tag is not { Length: > 0 } tag) continue;
            if (!perTag.TryGetValue(tag, out var list)) perTag[tag] = list = new List<SoundShotFacts>();
            list.Add(loaded.Facts);
        }
        foreach (var (tag, list) in perTag) CachedByTag.TryAdd(tag, list);
    }

    private static IReadOnlyList<IReadOnlyList<string?>> GaitSteps(SurfaceImpactSounds sounds, string? defaultSet, AudioFootstepSet set)
    {
        var rows = new List<IReadOnlyList<string?>>
        {
            set.Walking, set.Running, set.Sprinting, set.Sneaking,
        };
        foreach (var category in new[] { FootstepCategory.Jumping, FootstepCategory.Landing })
        {
            var extra = sounds.StepsFor(defaultSet, null, category).Select(row => CellAudioDoorway.Normalize(row.Step)).ToList();
            rows.Add(extra);
        }
        return rows;
    }

    private static (SoundShotFacts Facts, string? Tag)? LoadStep(RecordSource records, string? step) =>
        CellAudioDoorway.Step(records, step) is { } found ? (found.Facts, found.Tag) : null;
}
}
