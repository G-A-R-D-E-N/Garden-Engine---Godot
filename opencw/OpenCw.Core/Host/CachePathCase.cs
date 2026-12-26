using System;

namespace OpenCommonwealth;

public static class CachePathCase
{
    public const string UserRoot = "user://garden/cache";

    public const string ProjectRoot = "res://Converted";

    public static string Spell(string relative)
    {
        var normalized = relative.Replace('\\', '/');
        var slash = normalized.IndexOf('/');
        var first = slash < 0 ? normalized : normalized[..slash];
        return first.Equals("meshes", StringComparison.OrdinalIgnoreCase)
            ? normalized.ToLowerInvariant()
            : normalized;
    }
}
