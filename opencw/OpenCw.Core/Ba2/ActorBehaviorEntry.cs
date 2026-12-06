using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Core.Ba2;

public static class ActorBehaviorEntry
{
    public static string? Find(IEnumerable<string> relativePaths, string actor) =>
        relativePaths.FirstOrDefault(p =>
            p.Replace('\\', '/').Contains($"/actors/{actor}/", StringComparison.OrdinalIgnoreCase)
            && p.EndsWith("behavior.hkx", StringComparison.OrdinalIgnoreCase));
}
