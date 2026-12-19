using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Core.Ba2;

public static class ActorEntryRouting
{
    public static string? ActorOf(string entryPath)
    {
        var parts = entryPath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3) return null;
        if (!parts[0].Equals("meshes", StringComparison.OrdinalIgnoreCase)) return null;
        if (!parts[1].Equals("actors", StringComparison.OrdinalIgnoreCase)) return null;
        return parts[2];
    }

    public static bool IsSharedAssetsFolder(string entryPath, string actor)
    {
        var parts = entryPath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 4) return false;
        if (!parts[0].Equals("meshes", StringComparison.OrdinalIgnoreCase)) return false;
        if (!parts[1].Equals("actors", StringComparison.OrdinalIgnoreCase)) return false;
        if (!parts[2].Equals(actor, StringComparison.OrdinalIgnoreCase)) return false;
        return parts[3].Equals("characterassets", StringComparison.OrdinalIgnoreCase);
    }

    public static string? DefaultActor(IEnumerable<string> actors, string? preferredActor = null)
    {
        string? first = null;
        foreach (var actor in actors)
        {
            first ??= actor;
            if (!string.IsNullOrEmpty(preferredActor) && actor.Equals(preferredActor, StringComparison.OrdinalIgnoreCase))
                return actor;
        }
        return first;
    }

    public static bool IsPlayerActor(string actor, IEnumerable<string> entries)
    {
        foreach (var entry in entries)
        {
            if (!IsSharedAssetsFolder(entry, actor)) continue;
            var norm = entry.Replace('\\', '/');
            if (norm.EndsWith("/malebody.nif", StringComparison.OrdinalIgnoreCase)
                || norm.EndsWith("/femalebody.nif", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
