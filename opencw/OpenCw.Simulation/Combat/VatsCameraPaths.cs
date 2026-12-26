using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Combat;

public static class VatsCameraPaths
{
    public static CameraPath? Select(IReadOnlyList<CameraPath> paths, Func<IReadOnlyList<RecordCondition>, bool> passes, Func<int, int> random)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(passes);
        ArgumentNullException.ThrowIfNull(random);
        var keys = paths.Select(path => path.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var children = paths.Where(path => path.Parent is not null && keys.Contains(path.Parent))
            .ToLookup(path => path.Parent!, StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in Ordered(paths.Where(path => path.Parent is null || !keys.Contains(path.Parent))))
            if (Visit(root) is { } found) return found;
        return null;

        CameraPath? Visit(CameraPath path)
        {
            if (!visited.Add(path.Key) || !passes(path.Conditions)) return null;
            var next = Ordered(children[path.Key]);
            if (path.RandomChildren) Shuffle(next, random);
            foreach (var child in next)
                if (Visit(child) is { } found) return found;
            return path.Shots.Count == 0 ? path.ValidWithoutShots ? path : null
                : path.Shots.Any(shot => passes(shot.Conditions)) ? path : null;
        }
    }

    private static List<CameraPath> Ordered(IEnumerable<CameraPath> siblings)
    {
        var list = siblings.ToList();
        var keys = list.Select(path => path.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var next = list.Where(path => path.Previous is not null).ToLookup(path => path.Previous!, StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<CameraPath>(list.Where(path => path.Previous is null || !keys.Contains(path.Previous)).Reverse());
        var ordered = new List<CameraPath>(list.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (pending.TryPop(out var path))
        {
            if (!seen.Add(path.Key)) continue;
            ordered.Add(path);
            foreach (var follower in next[path.Key].Reverse()) pending.Push(follower);
        }
        ordered.AddRange(list.Where(path => !seen.Contains(path.Key)));
        return ordered;
    }

    private static void Shuffle(List<CameraPath> paths, Func<int, int> random)
    {
        for (var i = paths.Count - 1; i > 0; i--)
        {
            var other = random(i + 1);
            (paths[i], paths[other]) = (paths[other], paths[i]);
        }
    }
}
