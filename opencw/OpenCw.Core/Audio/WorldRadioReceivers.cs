using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenCommonwealth.Services.Audio;

public static class WorldRadioReceivers
{
    public const string SectionName = "audio.worldradios.json";
    public const string ChoiceSectionName = "audio.radiochoices.json";

    private static readonly Dictionary<string, WorldRadioReceiver> Receivers = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, RadioPlayback?> Plans = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, bool> Choices = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, bool> PlacedDefaults = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Restored = new(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyDictionary<string, bool> ScriptChoices => Choices;

    public static int ChoiceRevision { get; private set; }

    public static void Choose(string refKey, bool on)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return;
        Choices[refKey] = on;
        Set(refKey, on);
    }

    public static bool? ChoiceOf(string refKey) =>
        !string.IsNullOrWhiteSpace(refKey) && Choices.TryGetValue(refKey, out var on) ? on : null;

    public static WorldRadioReceiver GetOrAdd(string refKey, IEnumerable<RadioStationFacts>? stations = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(refKey);
        if (Receivers.TryGetValue(refKey, out var existing))
        {
            if (stations is not null)
                foreach (var station in stations) existing.AddStation(station);
            return existing;
        }
        var created = new WorldRadioReceiver(refKey, stations);
        if (Choices.TryGetValue(refKey, out var choice)) created.SetOn(choice);
        Receivers[refKey] = created;
        return created;
    }

    public static WorldRadioReceiver Placed(string refKey, bool startsActive)
    {
        var fresh = !Receivers.ContainsKey(refKey);
        var receiver = GetOrAdd(refKey);
        PlacedDefaults[refKey] = startsActive;
        if (fresh && startsActive && !Choices.ContainsKey(refKey)) receiver.SetOn(true);
        return receiver;
    }

    public static bool Set(string refKey, bool on) =>
        !string.IsNullOrWhiteSpace(refKey) && Receivers.TryGetValue(refKey, out var receiver) && receiver.SetOn(on);

    public static bool Toggle(string refKey) =>
        !string.IsNullOrWhiteSpace(refKey) && Receivers.TryGetValue(refKey, out var receiver) && receiver.Toggle();

    public static bool IsOn(string refKey) =>
        !string.IsNullOrWhiteSpace(refKey) && Receivers.TryGetValue(refKey, out var receiver) && receiver.IsOn;

    public static bool HasActiveReceiverForQuest(string? quest, Func<string, bool>? isAudible = null)
    {
        if (string.IsNullOrWhiteSpace(quest)) return false;
        foreach (var receiver in Receivers.Values)
        {
            if (!receiver.IsOn || receiver.TunedStation is not { } station) continue;
            if (!string.Equals(station.Quest, quest, StringComparison.OrdinalIgnoreCase)) continue;
            if (Plans.TryGetValue(receiver.RefKey, out var plan) && plan is { IsAudible: false }) continue;
            if (isAudible is not null && !isAudible(receiver.RefKey)) continue;
            return true;
        }
        return false;
    }

    public static WorldRadioReceiver? Of(string refKey) =>
        !string.IsNullOrWhiteSpace(refKey) && Receivers.TryGetValue(refKey, out var receiver) ? receiver : null;

    public static void RememberPlan(string refKey, RadioPlayback? plan)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return;
        if (plan is null) Plans.Remove(refKey);
        else Plans[refKey] = plan;
    }

    public static RadioPlayback? PlanOf(string refKey) =>
        !string.IsNullOrWhiteSpace(refKey) && Plans.TryGetValue(refKey, out var plan) ? plan : null;

    public static void Clear()
    {
        if (Choices.Count > 0) ChoiceRevision++;
        Receivers.Clear();
        Plans.Clear();
        Choices.Clear();
        PlacedDefaults.Clear();
        Restored.Clear();
    }

    public static bool IsEmpty => Choices.Count == 0 && !Receivers.Values.Any(Changed);

    public static IReadOnlyDictionary<string, byte[]> Sections()
    {
        var sections = new Dictionary<string, byte[]>();
        var changed = Receivers.Values.Where(Changed).OrderBy(receiver => receiver.RefKey, StringComparer.OrdinalIgnoreCase).ToArray();
        if (changed.Length > 0)
        {
            var rows = new JsonArray(changed.Select(receiver => (JsonNode)new JsonObject
            {
                ["ref"] = receiver.RefKey, ["on"] = receiver.IsOn, ["tuned"] = receiver.TunedTransmitter,
            }).ToArray());
            sections[SectionName] = Encoding.UTF8.GetBytes(rows.ToJsonString());
        }
        if (Choices.Count > 0)
        {
            var map = new JsonObject(Choices.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .Select(pair => KeyValuePair.Create(pair.Key, (JsonNode?)JsonValue.Create(pair.Value))));
            sections[ChoiceSectionName] = Encoding.UTF8.GetBytes(map.ToJsonString());
        }
        return sections;
    }

    public static IReadOnlyList<(string RefKey, bool On, string? Tuned)> Parse(IReadOnlyDictionary<string, byte[]> sections)
    {
        var rows = new List<(string, bool, string?)>();
        if (!sections.TryGetValue(SectionName, out var payload)) return rows;
        try
        {
            if (JsonNode.Parse(Encoding.UTF8.GetString(payload)) is not JsonArray array) return rows;
            foreach (var node in array)
                if (node?["ref"]?.GetValue<string>() is { } refKey && !string.IsNullOrWhiteSpace(refKey))
                    rows.Add((refKey, node["on"]?.GetValue<bool>() == true, node["tuned"]?.GetValue<string>()));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            rows.Clear();
        }
        return rows;
    }

    // Invariant: a restored receiver is tuned before it has a station list, so the driver's default tune does not replace it.
    public static void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var rows = Parse(sections);
        Clear();
        ReadChoices(sections);
        foreach (var (refKey, on, tuned) in rows)
        {
            var receiver = GetOrAdd(refKey);
            receiver.Tune(tuned);
            receiver.SetOn(on);
            Restored.Add(refKey);
        }
        if (Choices.Count > 0) ChoiceRevision++;
    }

    private static void ReadChoices(IReadOnlyDictionary<string, byte[]> sections)
    {
        if (!sections.TryGetValue(ChoiceSectionName, out var payload)) return;
        try
        {
            if (JsonNode.Parse(Encoding.UTF8.GetString(payload)) is not JsonObject map) return;
            foreach (var (refKey, node) in map)
                if (!string.IsNullOrWhiteSpace(refKey) && node is JsonValue value && value.TryGetValue(out bool on))
                    Choices[refKey] = on;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            Choices.Clear();
        }
    }

    // Invariant: a placed receiver is saved only when its switch differs from its record; a restored row is kept until its record is seen.
    private static bool Changed(WorldRadioReceiver receiver) =>
        PlacedDefaults.TryGetValue(receiver.RefKey, out var startsOn) ? receiver.IsOn != startsOn
            : Restored.Contains(receiver.RefKey) || receiver.IsOn
                || receiver.TunedTransmitter is { } tuned && !string.Equals(tuned, receiver.RefKey, StringComparison.OrdinalIgnoreCase);

    public static int Count => Receivers.Count;
}
