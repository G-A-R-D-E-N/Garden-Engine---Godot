using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Core.Ba2;

public static class ActorBehaviorEntry
{
    public static string? Find(IEnumerable<string> relativePaths, string actor)
    {
        var token = $"/actors/{actor}/";
        foreach (var p in relativePaths)
        {
            if (!p.EndsWith("behavior.hkx", StringComparison.OrdinalIgnoreCase)) continue;
            var normalized = p.Contains('\\') ? p.Replace('\\', '/') : p;
            if (normalized.Contains(token, StringComparison.OrdinalIgnoreCase)) return p;
        }
        return null;
    }
}
