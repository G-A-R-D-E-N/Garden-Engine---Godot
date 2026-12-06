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
        ["values"] = new JsonArray(entries.Select(e => (JsonNode)new JsonObject {
            ["reference"] = e.Reference, ["value"] = e.Value, ["base"] = e.State.Base,
            ["permanent"] = e.State.Permanent, ["temporary"] = e.State.Temporary, ["damage"] = e.State.Damage }).ToArray())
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
            new ActorValueState(Number(n, "base"), Number(n, "permanent"), Number(n, "temporary"), Number(n, "damage")))).ToArray();
        new ActorValueOverlay().RestoreSnapshot(entries);
        return entries;
    }

    private static double Number(JsonObject node, string key) => node[key] is JsonValue value && value.TryGetValue<double>(out var number) && double.IsFinite(number)
        ? number : throw new FormatException($"actor value needs finite {key}");
}

public static class ActiveMagicEffectsSave
{
    public const string SectionName = "actor.magic-effects.json";

    public static void RegisterRollback(LoadTransaction transaction, ActiveMagicEffects effects)
    {
        var before = effects.Capture();
        transaction.RegisterRollback(_ => effects.Restore(before));
    }

    public static IReadOnlyDictionary<string, byte[]> Sections(ActiveMagicEffects effects)
    {
        var entries = effects.Capture();
        return entries.Count == 0 ? new Dictionary<string, byte[]>() : new Dictionary<string, byte[]> {
            [SectionName] = Encoding.UTF8.GetBytes(new JsonObject {
                ["version"] = 1,
                ["effects"] = new JsonArray(entries.Select(e => (JsonNode)new JsonObject {
                    ["target"] = e.Target, ["source"] = e.Source, ["effect"] = e.Effect,
                    ["value"] = e.ActorValue, ["magnitude"] = e.Magnitude, ["remaining"] = e.RemainingSeconds }).ToArray())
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
            PapyrusSaveJson.RequiredText(n, "value"), Number(n, "magnitude"), Number(n, "remaining"))).ToArray();
        try { new ActiveMagicEffects().Restore(entries); }
        catch (ArgumentException error) { throw new FormatException("invalid magic effects", error); }
        return entries;
    }

    private static double Number(JsonObject node, string key) => node[key] is JsonValue value && value.TryGetValue<double>(out var number) && double.IsFinite(number)
        ? number : throw new FormatException($"magic effect needs finite {key}");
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
        return snapshot.Worn.Count == 0 && snapshot.Blocked.Count == 0 ? new Dictionary<string, byte[]>() : new Dictionary<string, byte[]> {
            [SectionName] = Encoding.UTF8.GetBytes(new JsonObject {
                ["version"] = 1,
                ["worn"] = new JsonArray(snapshot.Worn.Select(e => (JsonNode)new JsonObject {
                    ["actor"] = e.Actor, ["item"] = e.Item, ["mask"] = e.Slot.BipedMask,
                    ["weapon"] = e.Slot.Weapon, ["preventRemoval"] = e.PreventRemoval }).ToArray()),
                ["blocked"] = new JsonArray(snapshot.Blocked.Select(e => (JsonNode)new JsonObject {
                    ["actor"] = e.Actor, ["item"] = e.Item }).ToArray())
            }.ToJsonString()) };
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
            new EquipSlot(Mask(n), Flag(n, "weapon")), Flag(n, "preventRemoval"))).ToArray();
        var blocked = PapyrusSaveJson.Items(root, "blocked").Select(n => new SavedBlockedEquipment(
            PapyrusSaveJson.RequiredText(n, "actor"), PapyrusSaveJson.RequiredText(n, "item"))).ToArray();
        var snapshot = new ActorEquipmentSnapshot(worn, blocked);
        new ActorEquipment().RestoreSnapshot(snapshot);
        return snapshot;
    }

    private static uint Mask(JsonObject node) => node["mask"] is JsonValue value && value.TryGetValue<uint>(out var mask)
        ? mask : throw new FormatException("equipment needs an unsigned mask");

    private static bool Flag(JsonObject node, string key) => node[key] is JsonValue value && value.TryGetValue<bool>(out var flag)
        ? flag : throw new FormatException($"equipment needs a boolean {key}");
}
