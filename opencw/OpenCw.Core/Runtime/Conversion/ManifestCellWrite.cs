using Newtonsoft.Json.Linq;

namespace OpenCommonwealth.Services;

public static class ManifestCellWrite
{
    public readonly record struct CellInput(
        int GridX,
        int GridY,
        string FormKey,
        string? EditorId,
        string? Scene,
        bool HasLand,
        int RefCount,
        int? MissingMeshes,
        bool PreservePrevious,
        bool SourceReadFailed);

    public static JObject BuildEntry(JObject? previous, CellInput cell, JObject? previousAtGrid)
    {
        var published = ManifestCellPolicy.Resolve(previous, cell.FormKey, cell.Scene, cell.PreservePrevious, cell.SourceReadFailed, cell.HasLand, cell.RefCount);
        var entry = new JObject
        {
            ["grid"] = new JArray(cell.GridX, cell.GridY),
            ["formKey"] = cell.FormKey,
            ["editorId"] = cell.EditorId,
            ["scene"] = published.Scene == null ? JValue.CreateNull() : published.Scene,
            ["hasLand"] = published.Counts.HasLand,
            ["refCount"] = published.Counts.RefCount,
        };
        if (ManifestCellPolicy.MissingMeshes(cell.MissingMeshes, cell.Scene, previousAtGrid, published.SameCell) is { } missing)
            entry["missingMeshes"] = missing;
        return entry;
    }

    public static JObject Publish(JObject? previous, CellInput cell, JObject? previousAtGrid, JObject? freshStamp, bool invalidateStamp)
    {
        var entry = BuildEntry(previous, cell, previousAtGrid);
        var published = ManifestCellPolicy.Resolve(previous, cell.FormKey, cell.Scene, cell.PreservePrevious, cell.SourceReadFailed, cell.HasLand, cell.RefCount);
        var publishedScene = entry["scene"]?.Type == JTokenType.Null ? null : (string?)entry["scene"];
        ManifestCellStamp.Apply(entry, publishedScene != null, freshStamp, published.SameCell ? previous : null);
        if (invalidateStamp) entry.Remove(ManifestCellStamp.Field);
        return entry;
    }
}