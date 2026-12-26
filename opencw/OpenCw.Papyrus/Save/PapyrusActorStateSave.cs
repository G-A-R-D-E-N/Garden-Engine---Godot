using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Services.Papyrus.Natives;

namespace OpenCommonwealth.Services.Papyrus.Save;

public static class ActorValuesSave
{
    public const string SectionName = "actor.values.json";

    public static void RegisterRollback(LoadTransaction transaction, ActorValueOverlay overlay)
    {
        var before = overlay.Capture();
        transaction.RegisterRollback(_ => overlay.RestoreSnapshot(before));
    }

    public static IReadOnlyDictionary<string, byte[]> Sections(ActorValueOverlay overlay)
    {
        var entries = overlay.Capture();
        return entries.Count == 0 ? new Dictionary<string, byte[]>() : new Dictionary<string, byte[]> {
            [SectionName] = Encoding.UTF8.GetBytes(Serialize(entries)) };
    }

    public static string Serialize(IReadOnlyList<SavedActorValue> entries) => new JsonObject {
        ["version"] = 1,
        ["values"] = new JsonArray(entries.Select(e =>
        {
            var item = new JsonObject {
                ["reference"] = e.Reference, ["value"] = e.Value, ["base"] = e.State.Base,
                ["permanent"] = e.State.Permanent, ["temporary"] = e.State.Temporary, ["damage"] = e.State.Damage, ["revision"] = e.Revision
            };
            if (e.ExplicitBase) item["explicitBase"] = true;
            return (JsonNode)item;
        }).ToArray())
    }.ToJsonString();

    public static IReadOnlyList<SavedActorValue> Read(IReadOnlyDictionary<string, byte[]> sections)
    {
        if (!sections.TryGetValue(SectionName, out var payload)) return Array.Empty<SavedActorValue>();
        JsonObject root;
        try { root = JsonNode.Parse(payload, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject ?? throw new FormatException("actor values must be an object"); }
        catch (Exception error) when (error is JsonException or ArgumentException) { throw new FormatException("invalid actor values JSON", error); }
        if (PapyrusSaveJson.Int(root, "version") != 1) throw new FormatException("unsupported actor values version");
        var entries = PapyrusSaveJson.Items(root, "values").Select(n => new SavedActorValue(
            PapyrusSaveJson.RequiredText(n, "reference"), PapyrusSaveJson.RequiredText(n, "value"),
            new ActorValueState(Number(n, "base"), Number(n, "permanent"), Number(n, "temporary"), Number(n, "damage")))
        {
            Revision = Revision(n),
            ExplicitBase = ExplicitBase(n),
        }).ToArray();
        new ActorValueOverlay().RestoreSnapshot(entries);
        return entries;
    }

    private static double Number(JsonObject node, string key) => node[key] is JsonValue value && value.TryGetValue<double>(out var number) && double.IsFinite(number)
        ? number : throw new FormatException($"actor value needs finite {key}");

    private static long Revision(JsonObject node) => node["revision"] is null ? 0
        : node["revision"] is JsonValue value && value.TryGetValue<long>(out var revision) && revision >= 0 ? revision : throw new FormatException("actor value revision must be a non-negative integer");

    private static bool ExplicitBase(JsonObject node) => node["explicitBase"] is null ? false
        : node["explicitBase"] is JsonValue value && value.TryGetValue<bool>(out var explicitBase) ? explicitBase : throw new FormatException("actor value explicitBase must be a boolean");
}

public static class ActiveMagicEffectsSave
{
    public const string SectionName = "actor.magic-effects.json";

    public static void RegisterRollback(LoadTransaction transaction, ActiveMagicEffects effects)
    {
        var before = effects.CaptureAll();
        transaction.RegisterRollback(_ => effects.Restore(before));
    }

    public static IReadOnlyDictionary<string, byte[]> Sections(ActiveMagicEffects effects)
    {
        var entries = effects.CaptureAll();
        return entries.Count == 0 ? new Dictionary<string, byte[]>() : new Dictionary<string, byte[]> {
            [SectionName] = Encoding.UTF8.GetBytes(new JsonObject {
                ["version"] = 1,
                ["effects"] = new JsonArray(entries.Select(e =>
                {
                    var row = new JsonObject {
                        ["target"] = e.Target, ["source"] = e.Source, ["effect"] = e.Effect,
                        ["value"] = e.ActorValue, ["magnitude"] = e.Magnitude, ["remaining"] = e.RemainingSeconds, ["caster"] = e.Caster,
                        ["index"] = e.Index, ["inactive"] = e.Inactive };
                    if (e.IsDisease) row["isDisease"] = true;
                    if (!string.IsNullOrWhiteSpace(e.AddictionChemId)) row["addictionChemId"] = e.AddictionChemId;
                    if (!string.IsNullOrWhiteSpace(e.AddictionGroup)) row["addictionGroup"] = e.AddictionGroup;
                    if (!string.IsNullOrWhiteSpace(e.AddictionPhase)) row["addictionPhase"] = e.AddictionPhase;
                    return (JsonNode)row;
                }).ToArray())
            }.ToJsonString()) };
    }

    public static IReadOnlyList<ActiveMagicEffect> Read(IReadOnlyDictionary<string, byte[]> sections)
    {
        if (!sections.TryGetValue(SectionName, out var payload)) return Array.Empty<ActiveMagicEffect>();
        JsonObject root;
        try { root = JsonNode.Parse(payload, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject ?? throw new FormatException("magic effects must be an object"); }
        catch (Exception error) when (error is JsonException or ArgumentException) { throw new FormatException("invalid magic effects JSON", error); }
        if (PapyrusSaveJson.Int(root, "version") != 1) throw new FormatException("unsupported magic effects version");
        var entries = PapyrusSaveJson.Items(root, "effects").Select(n => new ActiveMagicEffect(
            PapyrusSaveJson.RequiredText(n, "target"), PapyrusSaveJson.RequiredText(n, "source"), PapyrusSaveJson.RequiredText(n, "effect"),
            PapyrusSaveJson.OptionalText(n, "value") ?? "", Number(n, "magnitude"), Number(n, "remaining"), PapyrusSaveJson.OptionalText(n, "caster") ?? "")
        {
            Index = Optional(n, "index", -1),
            Inactive = Optional(n, "inactive", false),
            IsDisease = Optional(n, "isDisease", false),
            AddictionChemId = PapyrusSaveJson.OptionalText(n, "addictionChemId"),
            AddictionGroup = PapyrusSaveJson.OptionalText(n, "addictionGroup"),
            AddictionPhase = PapyrusSaveJson.OptionalText(n, "addictionPhase"),
        }).ToArray();
        try { new ActiveMagicEffects().Restore(entries); }
        catch (ArgumentException error) { throw new FormatException("invalid magic effects", error); }
        return entries;
    }

    private static double Number(JsonObject node, string key) => node[key] is JsonValue value && value.TryGetValue<double>(out var number) && double.IsFinite(number)
        ? number : throw new FormatException($"magic effect needs finite {key}");

    private static T Optional<T>(JsonObject node, string key, T absent) => node[key] is null ? absent
        : node[key] is JsonValue value && value.TryGetValue<T>(out var found) ? found : throw new FormatException($"magic effect has a mistyped {key}");
}

public static class ActorRuntimeSave
{
    public const string SectionName = "actor.runtime.json";

    public static void RegisterRollback(LoadTransaction transaction, ActorRuntimeOverlay overlay)
    {
        var aiOff = overlay.CaptureAiDisabled();
        var outfits = overlay.CaptureOutfits();
        var styles = overlay.CaptureAnimStyles();
        var ghosts = overlay.CaptureGhosts();
        transaction.RegisterRollback(_ =>
        {
            overlay.RestoreAiDisabled(aiOff);
            overlay.RestoreOutfits(outfits);
            overlay.RestoreAnimStyles(styles);
            overlay.RestoreGhosts(ghosts);
        });
    }

    public static IReadOnlyDictionary<string, byte[]> Sections(ActorRuntimeOverlay overlay)
    {
        var aiOff = overlay.CaptureAiDisabled();
        var outfits = overlay.CaptureOutfits();
        var styles = overlay.CaptureAnimStyles();
        var ghosts = overlay.CaptureGhosts();
        if (aiOff.Count == 0 && outfits.Count == 0 && styles.Count == 0 && ghosts.Count == 0) return new Dictionary<string, byte[]>();
        var root = new JsonObject {
            ["version"] = 1,
            ["aiOff"] = new JsonArray(aiOff.Select(key => (JsonNode)new JsonObject { ["reference"] = key }).ToArray())
        };
        if (outfits.Count > 0)
            root["outfits"] = new JsonArray(outfits.Select(pair => (JsonNode)new JsonObject { ["reference"] = pair.Key, ["outfit"] = pair.Value }).ToArray());
        if (styles.Count > 0)
            root["animStyles"] = new JsonArray(styles.Select(pair => (JsonNode)new JsonObject {
                ["reference"] = pair.Key, ["archetype"] = pair.Value.Archetype, ["flavor"] = pair.Value.Flavor }).ToArray());
        if (ghosts.Count > 0)
            root["ghosts"] = new JsonArray(ghosts.Select(key => (JsonNode)new JsonObject { ["reference"] = key }).ToArray());
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public static IReadOnlyList<string> Read(IReadOnlyDictionary<string, byte[]> sections) =>
        Root(sections) is { } root
            ? PapyrusSaveJson.Items(root, "aiOff").Select(n => PapyrusSaveJson.RequiredText(n, "reference")).ToArray()
            : Array.Empty<string>();

    public static IReadOnlyDictionary<string, string> ReadOutfits(IReadOnlyDictionary<string, byte[]> sections)
    {
        var outfits = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (Root(sections) is { } root && root.ContainsKey("outfits"))
            foreach (var node in PapyrusSaveJson.Items(root, "outfits"))
                outfits[PapyrusSaveJson.RequiredText(node, "reference")] = PapyrusSaveJson.RequiredText(node, "outfit");
        return outfits;
    }

    public static IReadOnlyDictionary<string, ActorAnimStyle> ReadAnimStyles(IReadOnlyDictionary<string, byte[]> sections)
    {
        var styles = new Dictionary<string, ActorAnimStyle>(StringComparer.OrdinalIgnoreCase);
        if (Root(sections) is { } root && root.ContainsKey("animStyles"))
            foreach (var node in PapyrusSaveJson.Items(root, "animStyles"))
                styles[PapyrusSaveJson.RequiredText(node, "reference")] = new(PapyrusSaveJson.OptionalText(node, "archetype"), PapyrusSaveJson.OptionalText(node, "flavor"));
        return styles;
    }

    public static IReadOnlyList<string> ReadGhosts(IReadOnlyDictionary<string, byte[]> sections) =>
        Root(sections) is { } root && root.ContainsKey("ghosts")
            ? PapyrusSaveJson.Items(root, "ghosts").Select(n => PapyrusSaveJson.RequiredText(n, "reference")).ToArray()
            : Array.Empty<string>();

    private static JsonObject? Root(IReadOnlyDictionary<string, byte[]> sections)
    {
        if (!sections.TryGetValue(SectionName, out var payload)) return null;
        JsonObject root;
        try { root = JsonNode.Parse(payload, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject ?? throw new FormatException("actor runtime state must be an object"); }
        catch (Exception error) when (error is JsonException or ArgumentException) { throw new FormatException("invalid actor runtime state JSON", error); }
        if (PapyrusSaveJson.Int(root, "version") != 1) throw new FormatException("unsupported actor runtime state version");
        return root;
    }
}

public static class ScriptKeywordsSave
{
    public const string SectionName = "papyrus.keywords.json";

    public static void RegisterRollback(LoadTransaction transaction, KeywordOverlay overlay)
    {
        var before = overlay.Capture();
        transaction.RegisterRollback(_ => overlay.Restore(before));
    }

    public static IReadOnlyDictionary<string, byte[]> Sections(KeywordOverlay overlay)
    {
        var changes = overlay.Capture();
        return changes.Count == 0 ? new Dictionary<string, byte[]>() : new Dictionary<string, byte[]> {
            [SectionName] = Encoding.UTF8.GetBytes(new JsonObject {
                ["version"] = 1,
                ["changes"] = new JsonArray(changes.Select(change => (JsonNode)new JsonObject {
                    ["reference"] = change.Reference, ["keyword"] = change.Keyword, ["present"] = change.Present }).ToArray())
            }.ToJsonString()) };
    }

    public static IReadOnlyList<KeywordChange> Read(IReadOnlyDictionary<string, byte[]> sections)
    {
        if (!sections.TryGetValue(SectionName, out var payload)) return Array.Empty<KeywordChange>();
        JsonObject root;
        try { root = JsonNode.Parse(payload, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject ?? throw new FormatException("script keywords must be an object"); }
        catch (Exception error) when (error is JsonException or ArgumentException) { throw new FormatException("invalid script keywords JSON", error); }
        if (PapyrusSaveJson.Int(root, "version") != 1) throw new FormatException("unsupported script keywords version");
        return PapyrusSaveJson.Items(root, "changes").Select(node => new KeywordChange(
            PapyrusSaveJson.RequiredText(node, "reference"), PapyrusSaveJson.RequiredText(node, "keyword"),
            node["present"] is JsonValue value && value.TryGetValue<bool>(out var present) ? present : throw new FormatException("a script keyword needs present"))).ToArray();
    }
}

public static class ActorEquipmentSave
{
    public const string SectionName = "actor.equipment.json";

    public static void RegisterRollback(LoadTransaction transaction, ActorEquipment equipment)
    {
        var before = equipment.Capture();
        transaction.RegisterRollback(_ => equipment.RestoreSnapshot(before));
    }

    public static IReadOnlyDictionary<string, byte[]> Sections(ActorEquipment equipment)
    {
        var snapshot = equipment.Capture();
        if (snapshot.Worn.Count == 0 && snapshot.Blocked.Count == 0 && snapshot.Removed.Count == 0) return new Dictionary<string, byte[]>();
        var root = new JsonObject {
            ["version"] = 1,
            ["worn"] = new JsonArray(snapshot.Worn.Where(e => !e.Slot.Grenade).Select(e => (JsonNode)new JsonObject {
                ["actor"] = e.Actor, ["item"] = e.Item, ["mask"] = e.Slot.BipedMask,
                ["weapon"] = e.Slot.Weapon, ["preventRemoval"] = e.PreventRemoval }).ToArray()),
            ["blocked"] = new JsonArray(snapshot.Blocked.Select(e => (JsonNode)new JsonObject {
                ["actor"] = e.Actor, ["item"] = e.Item }).ToArray()) };
        var grenades = snapshot.Worn.Where(e => e.Slot.Grenade).Select(e => (JsonNode)new JsonObject {
            ["actor"] = e.Actor, ["item"] = e.Item, ["preventRemoval"] = e.PreventRemoval }).ToArray();
        if (grenades.Length > 0) root["grenades"] = new JsonArray(grenades);
        if (snapshot.Removed.Count > 0)
            root["removed"] = new JsonArray(snapshot.Removed.Select(e => (JsonNode)new JsonObject { ["actor"] = e.Actor, ["item"] = e.Item }).ToArray());
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public static ActorEquipmentSnapshot Read(IReadOnlyDictionary<string, byte[]> sections)
    {
        if (!sections.TryGetValue(SectionName, out var payload)) return new ActorEquipmentSnapshot(Array.Empty<SavedWornEquipment>(), Array.Empty<SavedBlockedEquipment>());
        JsonObject root;
        try { root = JsonNode.Parse(payload, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject ?? throw new FormatException("equipment must be an object"); }
        catch (Exception error) when (error is JsonException or ArgumentException) { throw new FormatException("invalid equipment JSON", error); }
        if (PapyrusSaveJson.Int(root, "version") != 1) throw new FormatException("unsupported equipment version");
        var worn = PapyrusSaveJson.Items(root, "worn").Select(n => new SavedWornEquipment(
            PapyrusSaveJson.RequiredText(n, "actor"), PapyrusSaveJson.RequiredText(n, "item"),
            new EquipSlot(Mask(n), Flag(n, "weapon")), Flag(n, "preventRemoval"))).ToList();
        if (root["grenades"] is not null)
            worn.AddRange(PapyrusSaveJson.Items(root, "grenades").Select(n => new SavedWornEquipment(
                PapyrusSaveJson.RequiredText(n, "actor"), PapyrusSaveJson.RequiredText(n, "item"),
                new EquipSlot(0, false) { Grenade = true }, Flag(n, "preventRemoval"))));
        var blocked = PapyrusSaveJson.Items(root, "blocked").Select(n => new SavedBlockedEquipment(
            PapyrusSaveJson.RequiredText(n, "actor"), PapyrusSaveJson.RequiredText(n, "item"))).ToArray();
        SavedBlockedEquipment[] removed = root["removed"] is null ? [] : PapyrusSaveJson.Items(root, "removed").Select(n => new SavedBlockedEquipment(
            PapyrusSaveJson.RequiredText(n, "actor"), PapyrusSaveJson.RequiredText(n, "item"))).ToArray();
        var snapshot = new ActorEquipmentSnapshot(worn, blocked) { Removed = removed };
        new ActorEquipment().RestoreSnapshot(snapshot);
        return snapshot;
    }

    private static uint Mask(JsonObject node) => node["mask"] is JsonValue value && value.TryGetValue<uint>(out var mask)
        ? mask : throw new FormatException("equipment needs an unsigned mask");

    private static bool Flag(JsonObject node, string key) => node[key] is JsonValue value && value.TryGetValue<bool>(out var flag)
        ? flag : throw new FormatException($"equipment needs a boolean {key}");
}
