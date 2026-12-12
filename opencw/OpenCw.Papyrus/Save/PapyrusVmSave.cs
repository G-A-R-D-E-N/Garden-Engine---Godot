using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Save;

public sealed record SavedAnimationRegistration(string Owner, string Script, string SourceKey, string EventName, string SenderIdentity);

public sealed record SavedSingleUpdate(string Owner, string Script, bool GameTime, double Interval = 0);

public sealed record PapyrusVmSnapshot(
    IReadOnlyList<SavedAnimationRegistration> Animations,
    IReadOnlyList<SavedSingleUpdate> Updates)
{
    public static PapyrusVmSnapshot Empty { get; } =
        new(Array.Empty<SavedAnimationRegistration>(), Array.Empty<SavedSingleUpdate>());

    public bool IsEmpty => Animations.Count == 0 && Updates.Count == 0;
}

public static class PapyrusVmSave
{
    public const string SectionName = "papyrus.vm.json";
    public const int CurrentVersion = 1;

    public static IReadOnlyDictionary<string, byte[]> Sections(ReferenceAnimations animations, ScriptUpdateQueue updates) =>
        new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(Serialize(Capture(animations, updates))) };

    public static PapyrusVmSnapshot? Read(IReadOnlyDictionary<string, byte[]> sections) =>
        sections.TryGetValue(SectionName, out var payload) ? Deserialize(Encoding.UTF8.GetString(payload)) : null;

    public static PapyrusVmSnapshot Capture(ReferenceAnimations animations, ScriptUpdateQueue updates)
    {
        var savedAnimations = animations.AnimationRegistrations
            .Where(entry => entry.Instance.Owner is not null)
            .Select(entry => new SavedAnimationRegistration(
                entry.Instance.Owner!.Value.Key, entry.Instance.ScriptName, entry.SourceKey, entry.EventName, entry.SenderIdentity))
            .GroupBy(entry => (entry.Owner, entry.Script, entry.SourceKey, entry.EventName))
            .Select(group => group.First())
            .ToArray();
        var savedUpdates = updates.Scheduled
            .Where(entry => entry.Instance.Owner is not null)
            .Select(entry => new SavedSingleUpdate(entry.Instance.Owner!.Value.Key, entry.Instance.ScriptName, false, entry.Remaining))
            .Concat(updates.ScheduledGameTime
                .Where(entry => entry.Instance.Owner is not null)
                .Select(entry => new SavedSingleUpdate(entry.Instance.Owner!.Value.Key, entry.Instance.ScriptName, true, entry.Remaining)))
            .GroupBy(entry => (entry.Owner, entry.Script, entry.GameTime))
            .Select(group => group.First())
            .ToArray();
        return new PapyrusVmSnapshot(savedAnimations, savedUpdates);
    }

    public static int Restore(PapyrusVmSnapshot snapshot, IReadOnlyList<ScriptInstance> live, ReferenceAnimations animations, ScriptUpdateQueue updates)
    {
        animations.ClearRegistrations();
        updates.Clear();
        var dropped = 0;
        foreach (var entry in snapshot.Animations)
        {
            var instance = Find(live, entry.Owner, entry.Script);
            if (instance is null || !animations.RegisterRestored(instance, entry.SourceKey, entry.EventName, SenderFor(entry)))
            {
                dropped++;
            }
        }
        foreach (var entry in snapshot.Updates)
        {
            var instance = Find(live, entry.Owner, entry.Script);
            var registered = instance is not null && (entry.GameTime ? updates.RegisterGameTime(instance, entry.Interval) : updates.Register(instance, entry.Interval));
            if (!registered) dropped++;
        }
        return dropped;
    }

    public static string Serialize(PapyrusVmSnapshot snapshot) => new JsonObject
    {
        ["version"] = CurrentVersion,
        ["animations"] = new JsonArray(snapshot.Animations.Select(entry => (JsonNode)new JsonObject
        {
            ["owner"] = entry.Owner,
            ["script"] = entry.Script,
            ["source"] = entry.SourceKey,
            ["event"] = entry.EventName,
            ["sender"] = entry.SenderIdentity,
        }).ToArray()),
        ["updates"] = new JsonArray(snapshot.Updates.Select(entry => (JsonNode)new JsonObject
        {
            ["owner"] = entry.Owner,
            ["script"] = entry.Script,
            ["gameTime"] = entry.GameTime,
            ["interval"] = entry.Interval,
        }).ToArray()),
    }.ToJsonString(new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" });

    public static PapyrusVmSnapshot Deserialize(string json)
    {
        var root = ParseRoot(json);
        var version = PapyrusSaveJson.Int(root, "version");
        if (version != CurrentVersion) throw new FormatException($"unsupported papyrus vm state version {version}");
        var animations = PapyrusSaveJson.Items(root, "animations")
            .Select(node => new SavedAnimationRegistration(
                PapyrusSaveJson.RequiredText(node, "owner"),
                PapyrusSaveJson.RequiredText(node, "script"),
                PapyrusSaveJson.RequiredText(node, "source"),
                RequiredEvent(node),
                SenderIdentity(node)))
            .ToArray();
        if (animations.Length > ReferenceAnimations.RegistrationCapacity)
            throw new FormatException($"the papyrus vm state lists {animations.Length} animation registrations, more than the {ReferenceAnimations.RegistrationCapacity} the table holds");
        if (animations.GroupBy(entry => (entry.Owner, entry.Script, entry.SourceKey, entry.EventName)).Any(group => group.Count() > 1))
            throw new FormatException("an animation registration appears twice");
        var updates = PapyrusSaveJson.Items(root, "updates")
            .Select(node => new SavedSingleUpdate(
                PapyrusSaveJson.RequiredText(node, "owner"),
                PapyrusSaveJson.RequiredText(node, "script"),
                GameTime(node),
                Interval(node)))
            .ToArray();
        if (updates.Length > ScriptUpdateQueue.Capacity * 2)
            throw new FormatException($"the papyrus vm state lists {updates.Length} single updates, more than the {ScriptUpdateQueue.Capacity * 2} the tables hold");
        if (updates.GroupBy(entry => (entry.Owner, entry.Script, entry.GameTime)).Any(group => group.Count() > 1))
            throw new FormatException("a single update appears twice");
        return new PapyrusVmSnapshot(animations, updates);
    }

    private static ScriptInstance? Find(IReadOnlyList<ScriptInstance> live, string owner, string script) =>
        live.FirstOrDefault(instance => !instance.Detached && instance.ScriptName == script && instance.Owner?.Key == owner);

    private static PapyrusValue SenderFor(SavedAnimationRegistration entry)
    {
        if (entry.SenderIdentity.Length == 0) return PapyrusValue.FromObject(new EngineObjectReference(entry.SourceKey));
        if (ParseOwner(entry.SenderIdentity) is { } owner) return PapyrusValue.FromObject(new EngineObjectReference(owner));
        return PapyrusValue.FromObject(new EngineObjectReference(entry.SenderIdentity));
    }

    private static PapyrusOwnerId? ParseOwner(string key)
    {
        var colon = key.IndexOf(':');
        var hash = key.LastIndexOf('#');
        if (colon <= 0 || hash <= colon + 1) return null;
        var prefix = key[..colon];
        PapyrusOwnerKind? kind = null;
        if (prefix == "form") kind = PapyrusOwnerKind.Form;
        if (prefix == "placed") kind = PapyrusOwnerKind.PlacedReference;
        if (prefix == "dynamic") kind = PapyrusOwnerKind.DynamicReference;
        if (prefix == "alias") kind = PapyrusOwnerKind.QuestAlias;
        if (prefix == "instance") kind = PapyrusOwnerKind.RuntimeInstance;
        if (kind is null) return null;
        try
        {
            var owner = PapyrusOwnerId.From(kind.Value, key[(colon + 1)..hash], key[(hash + 1)..]);
            return owner.Key == key ? owner : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static JsonObject ParseRoot(string json)
    {
        try
        {
            return JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject
                ?? throw new FormatException("the papyrus vm state must be a JSON object");
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            throw new FormatException("the papyrus vm state is not valid JSON", error);
        }
    }

    private static string RequiredEvent(JsonObject node) =>
        node["event"] is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0
            ? text
            : throw new FormatException("an animation registration needs a non-empty text 'event'");

    private static string SenderIdentity(JsonObject node) =>
        node["sender"] is JsonValue value && value.TryGetValue<string>(out var text)
            ? text
            : throw new FormatException("an animation registration needs a text 'sender'");

    private static double Interval(JsonObject node)
    {
        if (!node.TryGetPropertyValue("interval", out var raw)) return 0;
        return raw is JsonValue value && value.TryGetValue<double>(out var seconds) && double.IsFinite(seconds) && seconds >= 0
            ? seconds
            : throw new FormatException("a single update needs a finite non-negative 'interval'");
    }

    private static bool GameTime(JsonObject node) =>
        node["gameTime"] is JsonValue value && value.TryGetValue<bool>(out var settings)
            ? settings
            : throw new FormatException("a single update needs a boolean 'gameTime'");
}
