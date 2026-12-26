using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Services.Audio;

namespace OpenCommonwealth.Services.Papyrus.Save;

public sealed record RadioStateSnapshot(string? TunedTransmitter, bool Muted, IReadOnlyList<RadioStationFacts> Stations, string? LastTuned = null)
{
    public static RadioStateSnapshot Empty { get; } = new(null, false, Array.Empty<RadioStationFacts>());

    public bool IsEmpty => TunedTransmitter is null && !Muted && Stations.Count == 0 && LastTuned is null;
}

public static class RadioStateSave
{
    public const string SectionName = "radio.state.json";
    public const int CurrentVersion = 1;

    public static IReadOnlyDictionary<string, byte[]> Sections(RadioBroadcaster? broadcaster)
    {
        var snapshot = Capture(broadcaster);
        return snapshot.IsEmpty
            ? new Dictionary<string, byte[]>()
            : new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(Serialize(snapshot)) };
    }

    public static RadioStateSnapshot Capture(RadioBroadcaster? broadcaster) => broadcaster is null
        ? RadioStateSnapshot.Empty
        : new RadioStateSnapshot(broadcaster.Tuned, broadcaster.Muted, broadcaster.Stations.ToArray(), broadcaster.LastTuned);

    public static RadioStateSnapshot Read(IReadOnlyDictionary<string, byte[]> sections) =>
        sections.TryGetValue(SectionName, out var payload) ? Deserialize(Encoding.UTF8.GetString(payload)) : RadioStateSnapshot.Empty;

    public static void Restore(RadioStateSnapshot snapshot, RadioBroadcaster broadcaster)
    {
        ArgumentNullException.ThrowIfNull(broadcaster);
        broadcaster.ReplaceStations(snapshot.Stations);
        broadcaster.SetMuted(snapshot.Muted);
        if (snapshot.TunedTransmitter is { } tuned && broadcaster.StationOf(tuned) is not null)
            broadcaster.Tune(tuned);
        else
            broadcaster.Off();
        broadcaster.Remember(snapshot.LastTuned ?? snapshot.TunedTransmitter);
    }

    public static void Apply(RadioStateSnapshot snapshot, RadioBroadcaster broadcaster) => Restore(snapshot, broadcaster);

    public static string Serialize(RadioStateSnapshot snapshot)
    {
        var root = new JsonObject { ["version"] = CurrentVersion, ["muted"] = snapshot.Muted };
        if (snapshot.TunedTransmitter is { } tuned) root["tuned"] = tuned;
        if (snapshot.LastTuned is { } last) root["lastTuned"] = last;
        var stations = new JsonArray();
        foreach (var station in snapshot.Stations.OrderBy(s => s.Transmitter, StringComparer.Ordinal).ThenBy(s => s.Quest, StringComparer.Ordinal))
            stations.Add(SerializeStation(station));
        root["stations"] = stations;
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" });
    }

    private static (double? Min, double? Max) SanitizeWeakDistances(double? minWeak, double? maxWeak)
    {
        double? min = minWeak is { } lo && double.IsFinite(lo) && lo >= 0 ? lo : null;
        double? max = maxWeak is { } hi && double.IsFinite(hi) && hi >= 0 ? hi : null;
        return min is not null && max is not null && max < min ? (null, null) : (min, max);
    }

    private static JsonObject SerializeStation(RadioStationFacts station)
    {
        var node = new JsonObject { ["transmitter"] = station.Transmitter, ["quest"] = station.Quest, ["frequency"] = station.Frequency };
        var (min, max) = SanitizeWeakDistances(station.MinWeakDistance, station.MaxWeakDistance);
        if (min is not null) node["minWeak"] = min.Value;
        if (max is not null) node["maxWeak"] = max.Value;
        if (station.IgnoresDistance) node["ignoresDistance"] = true;
        if (station.Tracks is { Count: > 0 } tracks) node["tracks"] = SerializeTracks(tracks);
        return node;
    }

    private static JsonArray SerializeTracks(IReadOnlyList<RadioBroadcastTrack> tracks)
    {
        var array = new JsonArray();
        foreach (var track in tracks)
        {
            var entry = new JsonObject { ["topic"] = track.TopicId };
            if (track.InfoId is { } info) entry["info"] = info;
            if (track.SoundId is { } sound) entry["sound"] = sound;
            if (track.Text is { Length: > 0 } text) entry["text"] = text;
            if (track.IsMusicTrack) entry["music"] = true;
            if (track.IsDjCommentary) entry["dj"] = true;
            array.Add(entry);
        }
        return array;
    }

    public static RadioStateSnapshot Deserialize(string json)
    {
        JsonObject root;
        try { root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject ?? throw new FormatException("the radio state must be a JSON object"); }
        catch (Exception error) when (error is JsonException or ArgumentException) { throw new FormatException("the radio state is not valid JSON", error); }
        if (root["version"] is not JsonValue versionValue || !versionValue.TryGetValue<int>(out var version))
            throw new FormatException("the radio state needs an integer version");
        if (version != CurrentVersion) throw new FormatException($"unsupported radio state version {version}");
        var muted = root["muted"] is JsonValue mutedValue && mutedValue.TryGetValue<bool>(out var flag)
            ? flag : throw new FormatException("the radio state needs a boolean 'muted'");
        var tuned = root.ContainsKey("tuned") ? Text(root, "tuned") : null;
        var lastTuned = root.ContainsKey("lastTuned") ? Text(root, "lastTuned") : null;
        var stations = new List<RadioStationFacts>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in PapyrusSaveJson.Items(root, "stations"))
        {
            var transmitter = PapyrusSaveJson.RequiredText(node, "transmitter");
            var quest = PapyrusSaveJson.RequiredText(node, "quest");
            if (!seen.Add(transmitter + "\0" + quest)) throw new FormatException($"radio station {transmitter} for quest {quest} appears twice");
            var frequency = node["frequency"] is JsonValue f && f.TryGetValue<double>(out var value) && double.IsFinite(value)
                ? value : throw new FormatException($"radio station {transmitter} needs a finite frequency");
            var min = OptionalNumber(node, "minWeak", transmitter);
            var max = OptionalNumber(node, "maxWeak", transmitter);
            if (min is { } lo && max is { } hi && hi < lo) throw new FormatException($"radio station {transmitter} has maxWeak below minWeak");
            var ignores = node.ContainsKey("ignoresDistance") && Flag(node, "ignoresDistance", transmitter);
            var tracks = Tracks(node, transmitter);
            stations.Add(new RadioStationFacts(transmitter, quest, frequency, min, max, ignores, tracks.Count > 0 ? tracks : null));
        }
        return new RadioStateSnapshot(tuned, muted, stations, lastTuned);
    }

    private static IReadOnlyList<RadioBroadcastTrack> Tracks(JsonObject node, string transmitter)
    {
        if (!node.ContainsKey("tracks")) return Array.Empty<RadioBroadcastTrack>();
        if (node["tracks"] is not JsonArray array) throw new FormatException($"radio station {transmitter} needs a tracks array");
        var tracks = new List<RadioBroadcastTrack>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in array)
        {
            var entry = item as JsonObject ?? throw new FormatException($"radio station {transmitter} has a non-object track");
            var topic = PapyrusSaveJson.RequiredText(entry, "topic");
            if (!seen.Add(topic)) throw new FormatException($"radio station {transmitter} lists topic {topic} twice");
            tracks.Add(new RadioBroadcastTrack(topic,
                PapyrusSaveJson.OptionalText(entry, "info"), PapyrusSaveJson.OptionalText(entry, "sound"),
                PapyrusSaveJson.OptionalText(entry, "text"),
                entry.ContainsKey("music") && Flag(entry, "music", transmitter),
                entry.ContainsKey("dj") && Flag(entry, "dj", transmitter)));
        }
        return tracks;
    }

    private static double? OptionalNumber(JsonObject node, string key, string transmitter)
    {
        if (!node.ContainsKey(key)) return null;
        if (node[key] is JsonValue value && value.TryGetValue<double>(out var number) && double.IsFinite(number))
            return number >= 0 ? number : null;
        throw new FormatException($"radio station {transmitter} needs a non-negative finite '{key}'");
    }

    private static bool Flag(JsonObject node, string key, string transmitter) =>
        node[key] is JsonValue value && value.TryGetValue<bool>(out var flag)
            ? flag : throw new FormatException($"radio station {transmitter} needs a boolean '{key}'");

    private static string Text(JsonObject node, string key) => PapyrusSaveJson.RequiredText(node, key);
}
