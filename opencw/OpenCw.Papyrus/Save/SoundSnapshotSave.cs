using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Services.Audio;

namespace OpenCommonwealth.Services.Papyrus.Save;

public static class SoundSnapshotSave
{
    public const string SectionName = "sound.snapshots.json";
    public const int CurrentVersion = 1;

    public static IReadOnlyDictionary<string, byte[]> Sections(SoundSnapshotStack stack)
    {
        ArgumentNullException.ThrowIfNull(stack);
        if (stack.Active.Count == 0) return new Dictionary<string, byte[]>();
        var pushed = new JsonArray(stack.Active.Select(key => (JsonNode)JsonValue.Create(key)!).ToArray());
        var root = new JsonObject { ["version"] = CurrentVersion, ["pushed"] = pushed };
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public static IReadOnlyList<string> Read(IReadOnlyDictionary<string, byte[]> sections)
    {
        if (!sections.TryGetValue(SectionName, out var payload)) return Array.Empty<string>();
        JsonObject root;
        try { root = JsonNode.Parse(Encoding.UTF8.GetString(payload), documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject ?? throw new FormatException("the sound snapshot state must be a JSON object"); }
        catch (Exception error) when (error is JsonException or ArgumentException) { throw new FormatException("the sound snapshot state is not valid JSON", error); }
        if (root["version"] is not JsonValue version || !version.TryGetValue<int>(out var number) || number != CurrentVersion)
            throw new FormatException("unsupported sound snapshot state version");
        if (root["pushed"] is not JsonArray pushed) throw new FormatException("the sound snapshot state needs a 'pushed' array");
        return pushed.Select(item => item is JsonValue value && value.TryGetValue<string>(out var key) && key.Length > 0
            ? key : throw new FormatException("the sound snapshot state has an entry that is not a snapshot key")).ToArray();
    }
}
