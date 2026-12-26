using System;
using System.Collections.Generic;
using System.Linq;
using FormKey = Radicle.Interop.FormKey;
using RaceSubgraphRow = Radicle.Interop.RaceSubgraphRow;

namespace OpenCommonwealth.Services;

public static class WeaponClipDirs
{
    private const ushort WeaponRole = 1;
    private const ushort ThirdPerson = 0;
    public const ushort FirstPerson = 1;
    private const string FirstPersonAnimPrefix = "meshes/actors/character/_1stperson/animations/";

    // Invariant: the row naming the most weapon keywords is searched first; a row naming none never matches.
    public static IReadOnlyList<string> Directories(IReadOnlyList<RaceSubgraphRow> rows, IReadOnlyCollection<FormKey?> weaponKeywords, IReadOnlyCollection<FormKey?> actorKeywords, ushort perspective = ThirdPerson) =>
        rows.Where(row => row.Role == WeaponRole && row.Perspective == perspective
                && row.TargetKeywords.Any(k => k is not null)
                && row.TargetKeywords.All(k => k is null || weaponKeywords.Contains(k))
                && row.ActorKeywords.All(k => k is null || actorKeywords.Contains(k)))
            .OrderByDescending(row => row.TargetKeywords.Count(k => k is not null))
            .ThenByDescending(row => row.ActorKeywords.Count(k => k is not null))
            .SelectMany(row => row.PathPrefixes)
            .Select(prefix => "meshes/" + prefix.Replace('\\', '/').Trim('/').ToLowerInvariant())
            .Distinct()
            .ToList();

    public static IReadOnlyList<string> FirstPersonFolderNames(IReadOnlyList<RaceSubgraphRow> rows, IReadOnlyCollection<FormKey?> weaponKeywords, IReadOnlyCollection<FormKey?> actorKeywords)
    {
        var folders = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string dir in Directories(rows, weaponKeywords, actorKeywords, FirstPerson))
        {
            if (!dir.StartsWith(FirstPersonAnimPrefix, StringComparison.OrdinalIgnoreCase)) continue;
            string folder = dir[FirstPersonAnimPrefix.Length..].Trim('/');
            if (folder.Length > 0 && seen.Add(folder)) folders.Add(folder);
        }
        return folders;
    }

    // Invariant: an earlier stem beats a later one, then an earlier folder; results are full archive paths.
    public static IReadOnlyList<string> Pick(IReadOnlyList<string> dirs, IReadOnlyList<string> paths, IReadOnlyList<string[]> slots)
    {
        var files = dirs.SelectMany(dir => FurnitureClips.DirectFiles(dir, paths).Select(file => $"{dir}/{file}")).ToList();
        return slots
            .Select(stems => stems.SelectMany(stem => files.Where(f => f.EndsWith($"/{stem}.hkx", StringComparison.OrdinalIgnoreCase))).FirstOrDefault())
            .OfType<string>()
            .ToList();
    }
}
