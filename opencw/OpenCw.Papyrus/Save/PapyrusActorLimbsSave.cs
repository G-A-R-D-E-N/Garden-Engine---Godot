using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Papyrus.Owners;

namespace OpenCommonwealth.Services.Papyrus.Save;

public static class ActorLimbsSave
{
    public const string SectionName = "actor.limbs.json";

    public static void RegisterRollback(LoadTransaction transaction, ActorLimbs limbs)
    {
        var before = limbs.Capture();
        transaction.RegisterRollback(_ =>
        {
            limbs.Clear();
            limbs.Restore(before);
        });
    }

    public static IReadOnlyDictionary<string, byte[]> Sections(ActorLimbs limbs)
    {
        var rows = limbs.Capture();
        return rows.Count == 0 ? new Dictionary<string, byte[]>() : new Dictionary<string, byte[]> {
            [SectionName] = Encoding.UTF8.GetBytes(new JsonObject {
                ["version"] = 1,
                ["parts"] = new JsonArray(rows.Select(row => (JsonNode)new JsonObject {
                    ["owner"] = row.OwnerKey, ["part"] = row.Part.ToString(),
                    ["fraction"] = row.Fraction, ["crippled"] = row.Crippled }).ToArray())
            }.ToJsonString()) };
    }

    public static IReadOnlyList<(string OwnerKey, ActorBodyPart Part, float Fraction, bool Crippled)> Read(IReadOnlyDictionary<string, byte[]> sections)
    {
        if (!sections.TryGetValue(SectionName, out var payload)) return Array.Empty<(string, ActorBodyPart, float, bool)>();
        JsonObject root;
        try { root = JsonNode.Parse(payload, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject ?? throw new FormatException("actor limbs must be an object"); }
        catch (Exception error) when (error is JsonException or ArgumentException) { throw new FormatException("invalid actor limbs JSON", error); }
        if (PapyrusSaveJson.Int(root, "version") != 1) throw new FormatException("unsupported actor limbs version");
        var rows = PapyrusSaveJson.Items(root, "parts").Select(node =>
        {
            var owner = PapyrusSaveJson.RequiredText(node, "owner");
            if (PapyrusOwnerId.FromKey(owner) is null) throw new FormatException($"unknown actor owner '{owner}'");
            var partText = PapyrusSaveJson.RequiredText(node, "part");
            if (!Enum.TryParse<ActorBodyPart>(partText, out var part) || !Enum.IsDefined(part))
                throw new FormatException($"unknown actor body part '{partText}'");
            return (owner, part, (float)Number(node, "fraction"),
                node["crippled"] is JsonValue value && value.TryGetValue<bool>(out var crippled) ? crippled : throw new FormatException("a limb part needs crippled"));
        }).ToArray();
        new ActorLimbs().Restore(rows);
        return rows;
    }

    private static double Number(JsonObject node, string key) => node[key] is JsonValue value && value.TryGetValue<double>(out var number) && double.IsFinite(number)
        ? number : throw new FormatException($"actor limb needs finite {key}");
}
