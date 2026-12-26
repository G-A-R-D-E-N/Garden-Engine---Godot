using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace OpenCommonwealth.Services.Interaction;

public static class WorldspaceCatalog
{
    public static string? KeyOfManifest(string manifestPath) => KeyOf(Index(), manifestPath);

    public static string? ManifestFor(string worldKey)
    {
        if (ManifestOf(Index(), worldKey) is not { } relative) return null;
        var path = AssetCachePaths.Resolve($"worldspaces/{relative}");
        return Godot.FileAccess.FileExists(path) ? path : null;
    }

    public static string? KeyOf(string indexJson, string manifestPath) =>
        manifestPath.Split('/', '\\') is [.., var dir, _]
            ? Entries(indexJson).FirstOrDefault(entry => string.Equals(entry.Dir, dir, StringComparison.OrdinalIgnoreCase)).Key
            : null;

    public static string? ManifestOf(string indexJson, string worldKey) =>
        Entries(indexJson).FirstOrDefault(entry => PlayTravelRouter.KeysEqual(entry.Key, worldKey)).Dir is { } dir
            ? $"{dir}/{WorldspaceIndexMaintenance.ManifestFile}"
            : null;

    private static IEnumerable<(string? Dir, string? Key)> Entries(string indexJson)
    {
        if (string.IsNullOrWhiteSpace(indexJson)) return [];
        try
        {
            return JObject.Parse(indexJson)["worldspaces"] is JArray list
                ? list.OfType<JObject>().Select(entry => ((string?)entry["dir"], (string?)entry["formKey"])).ToArray()
                : [];
        }
        catch (Exception ex) when (ex is Newtonsoft.Json.JsonException or ArgumentException)
        {
            Godot.GD.PushWarning($"[Travel] the worldspace index is unreadable: {ex.Message}");
            return [];
        }
    }

    private static string Index()
    {
        var path = AssetCachePaths.Resolve($"worldspaces/{WorldspaceIndexMaintenance.IndexFile}");
        return Godot.FileAccess.FileExists(path) ? Godot.FileAccess.GetFileAsString(path) : "";
    }
}
