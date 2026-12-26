using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RaceSubgraphRow = Radicle.Interop.RaceSubgraphRow;

namespace OpenCommonwealth.Services;

public static class CreatureClipRoles
{
    private const ushort MovementRole = 0;
    private const ushort CoreRole = 1;
    private const ushort ThirdPerson = 0;

    private static readonly Dictionary<string, string> RoleByName = new(StringComparer.Ordinal)
    {
        ["idle"] = "idle",
        ["walkforward"] = "walk",
        ["runforward"] = "run",
        ["turnleft90"] = "turn_left_90",
        ["turnright90"] = "turn_right_90",
        ["turninplaceleft90"] = "turn_left_90",
        ["turninplaceright90"] = "turn_right_90",
        ["turnleft"] = "turn_left_90",
        ["turnright"] = "turn_right_90",
        ["staggersmall"] = "stagger",
        ["stagger_small"] = "stagger",
        ["staggerbacksmall"] = "stagger",
        ["staggerlight1"] = "stagger",
    };

    // Invariant: the behaviour graph names the clip and the race row's path prefixes, in order, choose the file.
    public static IReadOnlyList<(string Role, string Entry)> Resolve(
        IReadOnlyList<RaceSubgraphRow> rows, Func<string, IReadOnlyList<string>> clipNames, Func<string, bool> exists)
    {
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in rows.Where(IsBase).OrderBy(r => r.Role))
        {
            var dirs = row.PathPrefixes.Select(Folder).Where(d => d.Length > 0).ToList();
            if (dirs.Count == 0) continue;
            var actorPrefix = ActorName(dirs[0]) + "_";
            foreach (var animation in clipNames("meshes/" + row.BehaviorGraph!.Replace('\\', '/').ToLowerInvariant()))
            {
                var name = FileStem(animation);
                var bare = name.StartsWith(actorPrefix, StringComparison.Ordinal) ? name[actorPrefix.Length..] : name;
                if (!RoleByName.TryGetValue(bare, out var role) || found.ContainsKey(role)) continue;
                var entry = dirs.Select(d => $"meshes/{d}/{name}.hkx").FirstOrDefault(exists);
                if (entry != null) found[role] = entry;
            }
        }
        return found.Select(p => (p.Key, p.Value)).ToList();
    }

    private static bool IsBase(RaceSubgraphRow row) =>
        row.Perspective == ThirdPerson && row.Role is MovementRole or CoreRole && !string.IsNullOrEmpty(row.BehaviorGraph)
        && row.ActorKeywords.All(k => k is null) && row.TargetKeywords.All(k => k is null);

    private static string Folder(string prefix) => prefix.Replace('\\', '/').Trim('/').ToLowerInvariant();

    private static string ActorName(string dir)
    {
        var parts = dir.Split('/');
        return parts.Length > 1 && parts[0] == "actors" ? parts[1] : parts[0];
    }

    private static string FileStem(string animation) =>
        Path.GetFileNameWithoutExtension(animation.Replace('\\', '/')).ToLowerInvariant();
}
