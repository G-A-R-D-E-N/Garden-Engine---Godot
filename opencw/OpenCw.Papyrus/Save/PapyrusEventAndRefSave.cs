using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Save;

public sealed record SavedTimer(string Owner, string Script, int Id, double Remaining);

public sealed record SavedRegistration(string Owner, string Script, string Kind, string Filter);

public sealed record SavedReceiver(string Owner, string Script, string Sender, string Event);

public sealed record ScriptEventsSnapshot(IReadOnlyList<SavedTimer> Timers, IReadOnlyList<SavedRegistration> Registrations, IReadOnlyList<SavedReceiver> Receivers)
{
    public static ScriptEventsSnapshot Empty { get; } = new(Array.Empty<SavedTimer>(), Array.Empty<SavedRegistration>(), Array.Empty<SavedReceiver>());
}

public static class ScriptEventsSave
{
    public const string SectionName = "script.events.json";
    public const int CurrentVersion = 1;

    public static IReadOnlyDictionary<string, byte[]> Sections(ScriptTimers timers, EventRegistrations registrations, CustomEventRegistry custom) =>
        new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(Serialize(Capture(timers, registrations, custom))) };

    public static ScriptEventsSnapshot? Read(IReadOnlyDictionary<string, byte[]> sections) =>
        sections.TryGetValue(SectionName, out var payload) ? Deserialize(Encoding.UTF8.GetString(payload)) : null;

    public static ScriptEventsSnapshot Capture(ScriptTimers timers, EventRegistrations registrations, CustomEventRegistry custom) => new(
        timers.Scheduled.Where(t => t.Instance.Owner is not null).Select(t => new SavedTimer(t.Instance.Owner!.Value.Key, t.Instance.ScriptName, t.Id, t.Remaining)).ToArray(),
        registrations.All.Where(r => r.Receiver.Owner is not null).Select(r => new SavedRegistration(r.Receiver.Owner!.Value.Key, r.Receiver.ScriptName, r.Kind, r.Filter)).ToArray(),
        custom.Receivers.Where(r => r.Receiver.Owner is not null).Select(r => new SavedReceiver(r.Receiver.Owner!.Value.Key, r.Receiver.ScriptName, r.Sender, r.Event)).ToArray());

    public static int Restore(ScriptEventsSnapshot snapshot, IReadOnlyList<ScriptInstance> live, ScriptTimers timers, EventRegistrations registrations, CustomEventRegistry custom)
    {
        timers.Clear();
        registrations.Clear();
        custom.ForgetAll();
        var dropped = 0;
        ScriptInstance? Find(string owner, string script) => live.FirstOrDefault(i => !i.Detached && i.ScriptName == script && i.Owner?.Key == owner);
        foreach (var t in snapshot.Timers)
            if (Find(t.Owner, t.Script) is { } instance && timers.Restore(instance, t.Remaining, t.Id)) continue; else dropped++;
        foreach (var r in snapshot.Registrations)
            if (Find(r.Owner, r.Script) is { } instance) registrations.Add(instance, r.Kind, r.Filter); else dropped++;
        foreach (var r in snapshot.Receivers)
            if (Find(r.Owner, r.Script) is { } instance) custom.Register(instance, r.Sender, r.Event); else dropped++;
        return dropped;
    }

    public static string Serialize(ScriptEventsSnapshot snapshot) => new JsonObject
    {
        ["version"] = CurrentVersion,
        ["timers"] = new JsonArray(snapshot.Timers.Select(t => (JsonNode)new JsonObject { ["owner"] = t.Owner, ["script"] = t.Script, ["id"] = t.Id, ["remaining"] = t.Remaining }).ToArray()),
        ["registrations"] = new JsonArray(snapshot.Registrations.Select(r => (JsonNode)new JsonObject { ["owner"] = r.Owner, ["script"] = r.Script, ["kind"] = r.Kind, ["filter"] = r.Filter }).ToArray()),
        ["receivers"] = new JsonArray(snapshot.Receivers.Select(r => (JsonNode)new JsonObject { ["owner"] = r.Owner, ["script"] = r.Script, ["sender"] = r.Sender, ["event"] = r.Event }).ToArray()),
    }.ToJsonString(new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" });

    public static ScriptEventsSnapshot Deserialize(string json)
    {
        JsonObject root;
        try { root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject ?? throw new FormatException("the script events must be a JSON object"); }
        catch (Exception error) when (error is JsonException or ArgumentException) { throw new FormatException("the script events are not valid JSON", error); }
        var version = root["version"] is JsonValue v && v.TryGetValue<int>(out var number) ? number : throw new FormatException("the script events need an integer version");
        if (version != CurrentVersion) throw new FormatException($"unsupported script events version {version}");
        var timers = PapyrusSaveJson.Items(root, "timers").Select(n => new SavedTimer(PapyrusSaveJson.RequiredText(n, "owner"), PapyrusSaveJson.RequiredText(n, "script"), PapyrusSaveJson.Int(n, "id"), Remaining(n))).ToArray();
        if (timers.Length > ScriptTimers.Capacity) throw new FormatException($"the script events list {timers.Length} timers, more than the {ScriptTimers.Capacity} the table holds");
        if (timers.GroupBy(t => (t.Owner, t.Script, t.Id)).Any(group => group.Count() > 1)) throw new FormatException("a script timer appears twice");
        return new ScriptEventsSnapshot(
            timers,
            PapyrusSaveJson.Items(root, "registrations").Select(n => new SavedRegistration(PapyrusSaveJson.RequiredText(n, "owner"), PapyrusSaveJson.RequiredText(n, "script"), PapyrusSaveJson.RequiredText(n, "kind"), Filter(n))).ToArray(),
            PapyrusSaveJson.Items(root, "receivers").Select(n => new SavedReceiver(PapyrusSaveJson.RequiredText(n, "owner"), PapyrusSaveJson.RequiredText(n, "script"), PapyrusSaveJson.RequiredText(n, "sender"), PapyrusSaveJson.RequiredText(n, "event"))).ToArray());
    }

    internal static double Remaining(JsonObject node) =>
        node["remaining"] is JsonValue value && value.TryGetValue<double>(out var seconds) && double.IsFinite(seconds) && seconds >= 0 ? seconds : throw new FormatException("a timer needs a finite non-negative 'remaining'");

    private static string Filter(JsonObject node) =>
        node["filter"] is JsonValue value && value.TryGetValue<string>(out var text) ? text : throw new FormatException("a registration needs a text 'filter'");
}

public static class GameTimersSave
{
    public const string SectionName = "script.gametimers.json";
    public const int CurrentVersion = 1;

    public static IReadOnlyDictionary<string, byte[]> Sections(ScriptTimers gameTimers) =>
        new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(Serialize(Capture(gameTimers))) };

    public static IReadOnlyList<SavedTimer>? Read(IReadOnlyDictionary<string, byte[]> sections) =>
        sections.TryGetValue(SectionName, out var payload) ? Deserialize(Encoding.UTF8.GetString(payload)) : null;

    public static IReadOnlyList<SavedTimer> Capture(ScriptTimers gameTimers) =>
        gameTimers.Scheduled.Where(t => t.Instance.Owner is not null).Select(t => new SavedTimer(t.Instance.Owner!.Value.Key, t.Instance.ScriptName, t.Id, t.Remaining)).GroupBy(t => (t.Owner, t.Script, t.Id)).Select(group => group.Last()).ToArray();

    public static int Restore(IReadOnlyList<SavedTimer> saved, IReadOnlyList<ScriptInstance> live, ScriptTimers gameTimers)
    {
        gameTimers.Clear();
        var dropped = 0;
        foreach (var timer in saved)
            if (live.FirstOrDefault(i => !i.Detached && i.ScriptName == timer.Script && i.Owner?.Key == timer.Owner) is { } instance && gameTimers.Restore(instance, timer.Remaining, timer.Id)) continue; else dropped++;
        return dropped;
    }

    public static string Serialize(IReadOnlyList<SavedTimer> timers) => new JsonObject
    {
        ["version"] = CurrentVersion,
        ["timers"] = new JsonArray(timers.Select(t => (JsonNode)new JsonObject { ["owner"] = t.Owner, ["script"] = t.Script, ["id"] = t.Id, ["remaining"] = t.Remaining }).ToArray()),
    }.ToJsonString(new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" });

    public static IReadOnlyList<SavedTimer> Deserialize(string json)
    {
        JsonObject root;
        try { root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject ?? throw new FormatException("the game timers must be a JSON object"); }
        catch (Exception error) when (error is JsonException or ArgumentException) { throw new FormatException("the game timers are not valid JSON", error); }
        var version = root["version"] is JsonValue v && v.TryGetValue<int>(out var number) ? number : throw new FormatException("the game timers need an integer version");
        if (version != CurrentVersion) throw new FormatException($"unsupported game timers version {version}");
        var timers = PapyrusSaveJson.Items(root, "timers").Select(n => new SavedTimer(PapyrusSaveJson.RequiredText(n, "owner"), PapyrusSaveJson.RequiredText(n, "script"), PapyrusSaveJson.Int(n, "id"), ScriptEventsSave.Remaining(n))).ToArray();
        if (timers.Length > ScriptTimers.Capacity) throw new FormatException($"the game timers list {timers.Length} timers, more than the {ScriptTimers.Capacity} the table holds");
        if (timers.GroupBy(t => (t.Owner, t.Script, t.Id)).Any(group => group.Count() > 1)) throw new FormatException("a game timer appears twice");
        return timers;
    }
}

public sealed record PersistentRefPosition(string RefKey, double X, double Y, double Z, string? CellKey = null);

public sealed record PersistentReferencesSnapshot(IReadOnlyList<string> Refs, IReadOnlyList<PersistentRefPosition> Positions)
{
    public static readonly PersistentReferencesSnapshot Empty = new(Array.Empty<string>(), Array.Empty<PersistentRefPosition>());
}

public static class PersistentReferencesSave
{
    public const string SectionName = "papyrus.persistent-refs.json";
    public const int FormatVersion = 1;

    private sealed record Payload(int FormatVersion, IReadOnlyList<string> Refs, IReadOnlyList<PersistentRefPosition>? Positions = null);

    public static IReadOnlyDictionary<string, byte[]> Sections(IReadOnlyList<string> refs, IReadOnlyList<PersistentRefPosition>? positions = null)
    {
        if (refs.Count == 0) return new Dictionary<string, byte[]>();
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(Serialize(refs, positions)) };
    }

    public static string Serialize(IReadOnlyList<string> refs, IReadOnlyList<PersistentRefPosition>? positions = null) =>
        JsonSerializer.Serialize(new Payload(
            FormatVersion,
            refs.OrderBy(key => key, StringComparer.Ordinal).ToArray(),
            positions is { Count: > 0 } ? positions.OrderBy(pos => pos.RefKey, StringComparer.Ordinal).ToArray() : null));

    internal static string? NormalizeCellKey(string? cellKey) =>
        string.IsNullOrWhiteSpace(cellKey) ? null : cellKey.Trim();

    public static PersistentReferencesSnapshot Deserialize(string json)
    {
        Payload payload;
        try
        {
            payload = JsonSerializer.Deserialize<Payload>(json)
                ?? throw new FormatException("persistent references payload is empty");
        }
        catch (JsonException ex)
        {
            throw new FormatException($"persistent references payload is invalid JSON: {ex.Message}", ex);
        }
        if (payload.FormatVersion != FormatVersion)
            throw new FormatException($"unsupported persistent references format version {payload.FormatVersion}");
        if (payload.Refs is null || payload.Refs.Any(string.IsNullOrWhiteSpace))
            throw new FormatException("persistent references payload contains a blank reference key");
        var refs = payload.Refs.Select(key => key.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(key => key, StringComparer.Ordinal).ToArray();
        var positions = new List<PersistentRefPosition>();
        if (payload.Positions is not null)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pos in payload.Positions)
            {
                if (pos is null || string.IsNullOrWhiteSpace(pos.RefKey))
                    throw new FormatException("persistent references payload contains a blank position reference key");
                if (!double.IsFinite(pos.X) || !double.IsFinite(pos.Y) || !double.IsFinite(pos.Z))
                    throw new FormatException($"persistent reference position for {pos.RefKey} has non-finite coordinates");
                var key = pos.RefKey.Trim();
                var cellKey = NormalizeCellKey(pos.CellKey);
                if (seen.Add(key)) positions.Add(new PersistentRefPosition(key, pos.X, pos.Y, pos.Z, cellKey));
            }
            positions.Sort((a, b) => StringComparer.Ordinal.Compare(a.RefKey, b.RefKey));
        }
        return new PersistentReferencesSnapshot(refs, positions);
    }

    public static PersistentReferencesSnapshot? Read(IReadOnlyDictionary<string, byte[]> sections) =>
        sections.TryGetValue(SectionName, out var payload) ? Deserialize(Encoding.UTF8.GetString(payload)) : null;
}
