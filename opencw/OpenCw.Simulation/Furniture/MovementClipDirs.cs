using System;
using System.Collections.Generic;
using Radicle.Interop;

namespace OpenCommonwealth.Services;

public static class MovementClipDirs
{
    private const ushort MovementRole = 0;
    private const ushort ThirdPerson = 0;
    private const string NeutralFolder = "meshes/actors/character/animations/mt/neutral";

    public static IReadOnlyList<string> Directories(IReadOnlyList<RaceSubgraphRow> rows, IReadOnlyCollection<FormKey> actorKeywords, FormKey? femaleKeyword)
    {
        RaceSubgraphRow? best = null;
        int bestCount = -1;
        bool bestIsFemale = true;
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            if (!TryScoreRow(r, actorKeywords, femaleKeyword, out int kwCount, out bool hasFemale)) continue;
            if (best is null || kwCount > bestCount || (kwCount == bestCount && !hasFemale && bestIsFemale))
            {
                best = r;
                bestCount = kwCount;
                bestIsFemale = hasFemale;
            }
        }
        if (best is null) return [];
        var prefixes = best.PathPrefixes;
        var result = new string[prefixes.Count];
        for (int i = 0; i < prefixes.Count; i++)
            result[i] = "meshes/" + prefixes[i].Replace('\\', '/').Trim('/').ToLowerInvariant();
        return result;
    }

    private static bool TryScoreRow(
        RaceSubgraphRow r,
        IReadOnlyCollection<FormKey> actorKeywords,
        FormKey? femaleKeyword,
        out int kwCount,
        out bool hasFemale)
    {
        kwCount = 0;
        hasFemale = false;
        if (r.Role != MovementRole || r.Perspective != ThirdPerson) return false;
        for (int i = 0; i < r.TargetKeywords.Count; i++)
        {
            if (r.TargetKeywords[i] is not null) return false;
        }
        for (int i = 0; i < r.ActorKeywords.Count; i++)
        {
            if (r.ActorKeywords[i] is not { } key) continue;
            if (!actorKeywords.Contains(key)) return false;
            kwCount++;
            if (key == femaleKeyword) hasFemale = true;
        }
        return true;
    }

    public static bool IsNeutralClip(string? entry)
    {
        if (entry is null || entry.LastIndexOf('/') is not (> 0 and var slash)) return false;
        var folder = entry[..slash];
        return folder.Equals(NeutralFolder, StringComparison.OrdinalIgnoreCase)
            || folder.Equals(NeutralFolder + "/female", StringComparison.OrdinalIgnoreCase);
    }

    public static string? Styled(string? entry, IReadOnlyList<string> dirs, Func<string, bool> exists) =>
        IsNeutralClip(entry) ? Named(entry, dirs, exists) ?? entry : entry;

    // A file the injured row shares with the healthy selection is not an injured clip.
    public static string? Only(string? entry, IReadOnlyList<string> dirs, IReadOnlyList<string> sound, Func<string, bool> exists) =>
        Named(entry, dirs, exists) is { } found
        && !string.Equals(found, entry, StringComparison.OrdinalIgnoreCase)
        && !string.Equals(found, Named(entry, sound, exists), StringComparison.OrdinalIgnoreCase) ? found : null;

    public static string? Named(string? entry, IReadOnlyList<string> dirs, Func<string, bool> exists)
    {
        if (entry is null) return null;
        var file = entry[(entry.LastIndexOf('/') + 1)..];
        for (int i = 0; i < dirs.Count; i++)
        {
            string candidate = dirs[i] + "/" + file;
            if (exists(candidate)) return candidate;
        }
        return null;
    }
}
