using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services;

public static class MissingMeshReport
{
    public const int ListMax = 20;

    public static IEnumerable<string> Lines(int references, IReadOnlyCollection<string> models)
    {
        if (models.Count == 0) yield break;
        yield return $"  WARNING: {models.Count} mesh(es) are not converted yet, so {references} " +
                     "reference(s) render as RED placeholder spheres. Run the asset converter, then recompile.";
        var listed = 0;
        foreach (var m in models)
        {
            if (listed++ >= ListMax) break;
            yield return $"    missing: {m}";
        }
        if (models.Count > ListMax) yield return $"    ... and {models.Count - ListMax} more.";
    }
}
