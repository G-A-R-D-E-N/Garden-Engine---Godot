using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Services.Papyrus.LiveState;

namespace OpenCommonwealth.Services.Papyrus.Save;

public static class TalkedToPcSave
{
    public const string SectionName = "dialogue.talkedtopc.json";

    public static IReadOnlyDictionary<string, byte[]> Sections(LiveStateStore store)
    {
        var refs = store.CaptureTalkedToPC();
        return refs.Length == 0
            ? new Dictionary<string, byte[]>()
            : new Dictionary<string, byte[]>
            {
                [SectionName] = Encoding.UTF8.GetBytes(new JsonObject
                {
                    ["version"] = 1,
                    ["refs"] = new JsonArray(refs.Select(key => (JsonNode)JsonValue.Create(key)).ToArray()),
                }.ToJsonString()),
            };
    }

    public static IReadOnlyList<string> Read(IReadOnlyDictionary<string, byte[]> sections)
    {
        if (!sections.TryGetValue(SectionName, out var payload)) return Array.Empty<string>();
        JsonObject root;
        try { root = JsonNode.Parse(payload, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject ?? throw new FormatException("talked-to-PC state must be an object"); }
        catch (Exception error) when (error is JsonException or ArgumentException) { throw new FormatException("invalid talked-to-PC JSON", error); }
        if (PapyrusSaveJson.Int(root, "version") != 1) throw new FormatException("unsupported talked-to-PC version");
        if (root["refs"] is not JsonArray array) throw new FormatException("talked-to-PC state needs a refs array");
        var refs = new List<string>(array.Count);
        foreach (var node in array)
        {
            if (node is not JsonValue value || !value.TryGetValue<string>(out var key) || string.IsNullOrWhiteSpace(key))
                throw new FormatException("talked-to-PC ref must be a non-empty string");
            refs.Add(key);
        }
        return refs;
    }
}
