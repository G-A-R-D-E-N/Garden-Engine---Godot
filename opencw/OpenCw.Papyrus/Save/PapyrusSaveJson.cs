using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace OpenCommonwealth.Services.Papyrus.Save;

internal static class PapyrusSaveJson
{
    internal static IEnumerable<JsonObject> Items(JsonObject root, string key)
    {
        if (root[key] is not JsonArray array) throw new FormatException($"the scene state needs a {key} array");
        return array.Select(node => node as JsonObject ?? throw new FormatException($"a {key} entry must be an object")).ToArray();
    }

    internal static string RequiredText(JsonObject node, string key) =>
        node[key] is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0
            ? text
            : throw new FormatException($"a scene state entry needs a non-empty text '{key}'");

    internal static string? OptionalText(JsonObject node, string key) =>
        node[key] is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0 ? text : null;

    internal static int Int(JsonObject node, string key) =>
        node[key] is JsonValue value && value.TryGetValue<int>(out var number)
            ? number
            : throw new FormatException($"a scene state entry needs an integer '{key}'");
}
