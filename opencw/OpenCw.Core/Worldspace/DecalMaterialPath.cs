namespace OpenCommonwealth.Services.Worldspace;

/// <summary>
/// Parses shared compiled decal material resource paths back to their relative
/// diffuse texture key (for example <c>decals/grossstain04</c>).
/// </summary>
public static class DecalMaterialPath
{
    public const string FolderSegment = "/decal_materials/";

    public static string? ExtractTextureKey(string? materialResourcePath)
    {
        if (string.IsNullOrWhiteSpace(materialResourcePath))
            return null;

        string normalized = materialResourcePath.Replace('\\', '/');
        int idx = normalized.IndexOf(FolderSegment, StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
            return null;

        string rel = normalized[(idx + FolderSegment.Length)..].TrimStart('/');
        if (rel.Length == 0 || rel.Contains("..", StringComparison.Ordinal))
            return null;

        int dot = rel.LastIndexOf('.');
        int slash = rel.LastIndexOf('/');
        if (dot > slash)
            rel = rel[..dot];

        return rel.Length == 0 ? null : rel.ToLowerInvariant();
    }

    public static IReadOnlyList<string> CandidateTextureKeys(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return Array.Empty<string>();
        return key.EndsWith("_d", StringComparison.OrdinalIgnoreCase)
            ? [key]
            : [key, key + "_d"];
    }
}
