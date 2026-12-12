using System;
using System.Linq;

namespace OpenCommonwealth;

public static class ActorIdleClip
{
    public static string? Entry(string? animationFile)
    {
        if (string.IsNullOrWhiteSpace(animationFile)) return null;
        var path = animationFile.Trim().Replace('\\', '/').TrimStart('/').ToLowerInvariant();
        if (path.StartsWith("data/", StringComparison.Ordinal)) path = path[5..];
        if (!path.EndsWith(".hkx", StringComparison.Ordinal) || path.Contains(':') || path.Split('/').Contains("..")) return null;
        return path.StartsWith("meshes/", StringComparison.Ordinal) ? path : "meshes/" + path;
    }
}
