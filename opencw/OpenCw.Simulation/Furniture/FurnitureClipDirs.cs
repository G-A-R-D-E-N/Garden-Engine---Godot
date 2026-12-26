using Radicle.Interop;

namespace OpenCommonwealth.Services;

public static class FurnitureClipDirs
{
    private const ushort FurnitureRole = 2;
    private const ushort ThirdPerson = 0;
    private const int MaxDepth = 4;

    // Invariant: a row with no actor keyword matches every actor; null keys never match. The seat's own keyword counts as the actor's.
    public static IReadOnlyList<string> Directories(IReadOnlyList<RaceSubgraphRow> rows, IReadOnlyCollection<FormKey?> furnitureKeywords, IReadOnlyCollection<FormKey?> actorKeywords) =>
        Directories(rows, furnitureKeywords, actorKeywords, null);

    public static IReadOnlyList<string> Directories(
        IReadOnlyList<RaceSubgraphRow> rows,
        IReadOnlyCollection<FormKey?> furnitureKeywords,
        IReadOnlyCollection<FormKey?> actorKeywords,
        FormKey? preferredActorKeyword)
    {
        var dirs = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        bool prioritizeSlot = preferredActorKeyword is not null;

        void Collect(bool wantSlotMatch)
        {
            foreach (var row in rows)
            {
                if (row.Role != FurnitureRole || row.Perspective != ThirdPerson) continue;
                if (!MatchesTargetKeywords(row.TargetKeywords, furnitureKeywords)) continue;
                if (!MatchesActorKeywords(row.ActorKeywords, actorKeywords, preferredActorKeyword)) continue;
                if (prioritizeSlot && HasActorKeyword(row.ActorKeywords, preferredActorKeyword) != wantSlotMatch) continue;
                foreach (var prefix in row.PathPrefixes)
                {
                    var dir = "meshes/" + prefix.Replace('\\', '/').ToLowerInvariant();
                    if (seen.Add(dir)) dirs.Add(dir);
                }
            }
        }

        if (prioritizeSlot) Collect(true);
        Collect(false);
        return dirs;
    }

    private static bool MatchesTargetKeywords(IReadOnlyList<FormKey?> targetKeywords, IReadOnlyCollection<FormKey?> furnitureKeywords)
    {
        bool anyNonNull = false;
        for (int i = 0; i < targetKeywords.Count; i++)
        {
            var k = targetKeywords[i];
            if (k is null) continue;
            anyNonNull = true;
            if (!furnitureKeywords.Contains(k)) return false;
        }
        return anyNonNull;
    }

    private static bool MatchesActorKeywords(IReadOnlyList<FormKey?> rowActorKeywords, IReadOnlyCollection<FormKey?> actorKeywords, FormKey? preferredActorKeyword)
    {
        for (int i = 0; i < rowActorKeywords.Count; i++)
        {
            var k = rowActorKeywords[i];
            if (k is null || k == preferredActorKeyword) continue;
            if (!actorKeywords.Contains(k)) return false;
        }
        return true;
    }

    private static bool HasActorKeyword(IReadOnlyList<FormKey?> rowActorKeywords, FormKey? target)
    {
        for (int i = 0; i < rowActorKeywords.Count; i++)
            if (rowActorKeywords[i] == target) return true;
        return false;
    }

    // Invariant: each race is read once and links stop at MaxDepth, so a cyclic or self link cannot loop.
    public static IReadOnlyList<RaceSubgraphRow> RaceChain(Func<FormKey, (IReadOnlyList<RaceSubgraphRow> Rows, FormKey? Template, IReadOnlyList<FormKey> Additive)> read, FormKey race)
    {
        var rows = new List<RaceSubgraphRow>();
        var visited = new HashSet<FormKey>();
        Visit(race, 1);
        return rows;

        void Visit(FormKey current, int depth)
        {
            if (depth > MaxDepth || !visited.Add(current)) return;
            var (raceRows, template, additive) = read(current);
            rows.AddRange(raceRows);
            foreach (var added in additive) Visit(added, depth + 1);
            if (template is { } parent) Visit(parent, depth + 1);
        }
    }
}
