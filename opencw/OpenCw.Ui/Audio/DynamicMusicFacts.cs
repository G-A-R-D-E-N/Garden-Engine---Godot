using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Audio;

public sealed record MusicTrackFacts(
    string Key,
    string FilePath,
    int TrackType,
    float DurationSeconds,
    float FadeOutSeconds,
    IReadOnlyList<float> CuePoints,
    string? PaletteKey = null,
    string FinaleFile = "");

public sealed record MusicTypeFacts(
    string Key,
    float Priority,
    float FadeDurationSeconds,
    float Ducking,
    uint Flags,
    IReadOnlyList<MusicTrackFacts> Tracks)
{
    public const uint PlaysOneSelectionFlag = 0x01;
    public const uint AbruptTransitionFlag = 0x02;
    public const uint MaintainTrackOrderFlag = 0x08;
    public const uint DoesNotQueueFlag = 0x40;

    public bool PlaysOnce => (Flags & PlaysOneSelectionFlag) != 0;

    public bool CutsIn => (Flags & AbruptTransitionFlag) != 0;

    public bool Queues => (Flags & DoesNotQueueFlag) == 0;

    public bool KeepsTrackOrder => (Flags & MaintainTrackOrderFlag) != 0;

    public int NextTrack(int previous, Func<MusicTrackFacts, bool> allowed, Func<int, int> pick)
    {
        var open = new List<int>();
        for (int step = 1; step <= Tracks.Count; step++)
        {
            int at = (Math.Max(previous, -1) + step) % Tracks.Count;
            if (allowed(Tracks[at])) open.Add(at);
        }
        if (open.Count == 0) return -1;
        if (KeepsTrackOrder) return open[0];
        if (open.Count > 1) open.Remove(previous);
        return open[Math.Clamp(pick(open.Count), 0, open.Count - 1)];
    }

    public IReadOnlyList<MusicTrackFacts> PlayableTracks()
    {
        var tracks = new List<MusicTrackFacts>();
        foreach (var track in Tracks)
            if (track.FilePath.Length > 0 || track.DurationSeconds > 0f) tracks.Add(track);
        return tracks;
    }
}

public static class MusicRecordReader
{
    public const int MaxTracks = 512;
    public const int MaxCuePoints = 256;

    private const string PriorityPath = "MUSC\\Priority";
    private const string FadeDurationPath = "MUSC\\FadeDuration";
    private const string DuckingPath = "MUSC\\Ducking";
    private const string FlagsPath = "MUSC\\Flags";
    private const string TracksPath = "MUSC\\Tracks";
    private const string TracksLink = "TRCK";
    private const string SubtracksPath = "MUST\\Tracks";
    private const string TrackFilePath = "MUST\\TrackFileName";
    private const string TrackTypePath = "MUST\\TrackType";
    private const string TrackDurationPath = "MUST\\Duration";
    private const string FadeOutPath = "MUST\\FadeOut";
    private const string CuePointsPath = "MUST\\CuePoints";
    private const string CuePointPath = "MUST\\CuePoint";
    private const string FinaleFilePath = "MUST\\FinaleFileName";
    private const string RegionDataTypePath = "REGN\\RegionDataType";
    private const string RegionDataPriorityPath = "REGN\\RegionDataPriority";
    private const string RegionSoundDataType = "7";
    public const string CellLocationPath = "CELL\\Location";
    public const string LocationMusicPath = "LCTN\\Music";
    public const string ParentLocationPath = "LCTN\\ParentLocation";
    public const string WorldspaceMusicPath = "WRLD\\Music";
    public const string RegionMusicPath = "REGN\\Music";

    public static MusicTypeFacts? ReadMusicType(IRecordReader reader, string id)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (reader.Signature(id) != "MUSC") return null;
        float priority = FloatAny(reader, id, float.MaxValue, PriorityPath);
        float fade = FloatAny(reader, id, 0f, FadeDurationPath);
        float ducking = 1f - MathF.Pow(10f, -MathF.Max(0f, FloatAny(reader, id, 0f, DuckingPath)) / 2000f);
        uint flags = UnsignedAny(reader, id, 0u, FlagsPath);
        return new MusicTypeFacts(id, priority, fade, ducking, flags, ReadTracks(reader, id));
    }

    public static MusicTrackFacts? ReadMusicTrack(IRecordReader reader, string id)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (reader.Signature(id) != "MUST") return null;
        string file = TextAny(reader, id, TrackFilePath) ?? string.Empty;
        int type = IntAny(reader, id, 0, TrackTypePath);
        float duration = FloatAny(reader, id, 0f, TrackDurationPath);
        float fadeOut = FloatAny(reader, id, 0f, FadeOutPath);
        if (file.Length == 0 && (duration <= 0f || reader.List(id, SubtracksPath) is { Count: > 0 })) return null;
        return new MusicTrackFacts(id, file, type, duration, fadeOut, ReadCuePoints(reader, id),
            FinaleFile: TextAny(reader, id, FinaleFilePath) ?? string.Empty);
    }

    public static string? LocationMusic(IRecordReader reader, string? cellId, string? worldspaceId)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? at = cellId is not null ? RecordRows.Link(reader, cellId, CellLocationPath) : null;
        while (at is not null && seen.Add(at))
        {
            if (RecordRows.Link(reader, at, LocationMusicPath) is { } music) return music;
            at = RecordRows.Link(reader, at, ParentLocationPath);
        }
        return worldspaceId is not null ? RecordRows.Link(reader, worldspaceId, WorldspaceMusicPath) : null;
    }

    public static string? RegionMusic(IRecordReader reader, IReadOnlyList<string> regionIds)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(regionIds);
        string? best = null;
        int bestPriority = -1;
        foreach (var regionId in regionIds)
        {
            if (RecordRows.Link(reader, regionId, RegionMusicPath) is not { } music || reader.Signature(music) != "MUSC") continue;
            int priority = RegionSoundPriority(reader, regionId);
            if (priority <= bestPriority) continue;
            best = music;
            bestPriority = priority;
        }
        return best;
    }

    private static int RegionSoundPriority(IRecordReader reader, string regionId)
    {
        var types = reader.List(regionId, RegionDataTypePath);
        var priorities = reader.List(regionId, RegionDataPriorityPath);
        for (int i = 0; i < types?.Count && i < priorities?.Count; i++)
            if (types[i] == RegionSoundDataType && int.TryParse(priorities[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var priority))
                return priority;
        return 0;
    }

    private static IReadOnlyList<MusicTrackFacts> ReadTracks(IRecordReader reader, string id)
    {
        var tracks = new List<MusicTrackFacts>();
        int visits = 0;
        AddTracks(reader, TrackIds(reader, id), null, tracks, new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            new HashSet<string>(StringComparer.OrdinalIgnoreCase), ref visits);
        return tracks;
    }

    private static bool AddTracks(IRecordReader reader, IReadOnlyList<string> ids, string? palette,
        List<MusicTrackFacts> tracks, HashSet<string> open, HashSet<string> barren, ref int visits)
    {
        bool cut = false;
        foreach (var raw in ids)
        {
            if (tracks.Count >= MaxTracks) break;
            if (RecordRows.Format(raw) is not { } trackId || barren.Contains(trackId)) continue;
            if (ReadMusicTrack(reader, trackId) is { } track) tracks.Add(track with { PaletteKey = palette });
            else if (reader.Signature(trackId) == "MUST")
            {
                if (visits >= MaxTracks || !open.Add(trackId))
                {
                    cut = true;
                    continue;
                }
                visits++;
                int before = tracks.Count;
                bool below = AddTracks(reader, reader.List(trackId, SubtracksPath) ?? [], palette ?? trackId, tracks, open, barren, ref visits);
                open.Remove(trackId);
                if (below) cut = true;
                else if (tracks.Count == before) barren.Add(trackId);
            }
        }
        return cut;
    }

    private static IReadOnlyList<string> TrackIds(IRecordReader reader, string id)
    {
        if (reader.List(id, TracksPath) is { Count: > 0 } listed) return listed;
        return reader.FormLinks(id, TracksLink);
    }

    private static IReadOnlyList<float> ReadCuePoints(IRecordReader reader, string id)
    {
        var rows = reader.List(id, CuePointsPath) ?? reader.List(id, CuePointPath);
        if (rows is null) return [];
        var cues = new List<float>();
        foreach (var row in rows)
        {
            if (cues.Count >= MaxCuePoints) break;
            if (float.TryParse(row, NumberStyles.Float, CultureInfo.InvariantCulture, out var cue)
                && float.IsFinite(cue) && cue >= 0) cues.Add(cue);
        }
        cues.Sort();
        return cues;
    }

    private static string? TextAny(IRecordReader reader, string id, params string[] paths)
    {
        foreach (var path in paths)
        {
            var raw = reader.Scalar(id, path);
            if (raw is null) continue;
            var trimmed = raw.Trim('\0').Trim();
            if (trimmed.Length > 0) return trimmed;
        }
        return null;
    }

    private static float FloatAny(IRecordReader reader, string id, float fallback, params string[] paths)
    {
        foreach (var path in paths)
            if (float.TryParse(reader.Scalar(id, path), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                && float.IsFinite(value)) return value;
        return fallback;
    }

    private static int IntAny(IRecordReader reader, string id, int fallback, params string[] paths)
    {
        foreach (var path in paths)
        {
            string? text = reader.Scalar(id, path);
            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)) return value;
            if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var real)
                && float.IsFinite(real)) return (int)real;
        }
        return fallback;
    }

    private static uint UnsignedAny(IRecordReader reader, string id, uint fallback, params string[] paths)
    {
        foreach (var path in paths)
            if (uint.TryParse(reader.Scalar(id, path), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)) return value;
        return fallback;
    }
}

public static class MusicCuePlanner
{
    public static float NextCueDelay(IReadOnlyList<float>? cuePoints, float currentPositionSeconds)
    {
        if (cuePoints is null || cuePoints.Count == 0 || !float.IsFinite(currentPositionSeconds)) return 0f;
        for (int i = 0; i < cuePoints.Count; i++)
        {
            float cue = cuePoints[i];
            if (float.IsFinite(cue) && cue > currentPositionSeconds + 0.02f)
                return cue - currentPositionSeconds;
        }
        return 0f;
    }

    public static IReadOnlyList<IReadOnlyList<MusicTrackFacts>> GroupPaletteStems(IReadOnlyList<MusicTrackFacts> tracks)
    {
        if (tracks.Count == 0) return [];
        var groups = new List<List<MusicTrackFacts>>();
        var byPalette = new Dictionary<string, List<MusicTrackFacts>>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < tracks.Count; i++)
        {
            var t = tracks[i];
            var key = t.PaletteKey ?? "";
            if (!byPalette.TryGetValue(key, out var list))
            {
                list = [];
                byPalette[key] = list;
                groups.Add(list);
            }
            list.Add(t);
        }
        return groups;
    }
}
