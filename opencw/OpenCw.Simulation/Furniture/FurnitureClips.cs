using FormKey = Radicle.Interop.FormKey;
using FurnitureMarkerSides = Radicle.Interop.FurnitureMarkerSides;

namespace OpenCommonwealth.Services;

public sealed record FurnitureClips
{
    private static readonly string[] EmptyPrefix = [string.Empty];
    private static readonly char[] PathSeparators = ['/', '\\'];
    private static readonly FurnitureMarkerSides[] AllSides =
        [FurnitureMarkerSides.Left, FurnitureMarkerSides.Right, FurnitureMarkerSides.Front, FurnitureMarkerSides.Rear];

    public FurnitureClips(string? Enter, string? Pose, string? Exit, string? QuickExit, string? Sync = null)
    {
        this.Enter = Enter;
        this.Pose = Pose;
        this.Exit = Exit;
        this.QuickExit = QuickExit;
        this.Sync = Sync;
    }

    public string? Enter { get; init; }

    public string? Pose { get; init; }

    public string? Exit { get; init; }

    public string? QuickExit { get; init; }

    public string? Sync { get; init; }

    public void Deconstruct(out string? Enter, out string? Pose, out string? Exit, out string? QuickExit, out string? Sync)
    {
        Enter = this.Enter;
        Pose = this.Pose;
        Exit = this.Exit;
        QuickExit = this.QuickExit;
        Sync = this.Sync;
    }

    public static FurnitureClips Pick(IReadOnlyList<string> dirs, Func<string, IReadOnlyCollection<string>> list, IReadOnlyList<FurnitureMarkerSides> sides)
    {
        var prefixes = new List<string>(sides.Count + 1);
        for (int i = 0; i < sides.Count; i++)
        {
            if (SidePrefix(sides[i]) is { } p) prefixes.Add(p);
        }
        prefixes.Add(string.Empty);

        var enter = Find(dirs, list, prefixes, "EnterFromStand");
        var pose = Find(dirs, list, EmptyPrefix, "PoseA_Idle1");
        var exit = Find(dirs, list, prefixes, "ExitToStand");
        var quickExit = Find(dirs, list, prefixes, "QuickExitToStand");
        if (enter is not null || pose is not null || exit is not null || quickExit is not null)
            return new FurnitureClips(enter, pose, exit, quickExit, Find(dirs, list, EmptyPrefix, "SyncIdle"));

        return PickRelaxed(dirs, list);
    }

    public IEnumerable<(string Entry, bool Loop)> Entries()
    {
        if (Enter is not null) yield return (Enter, false);
        if (Pose is not null) yield return (Pose, true);
        if (Exit is not null) yield return (Exit, false);
        if (QuickExit is not null) yield return (QuickExit, false);
    }

    public static IReadOnlyCollection<string> DirectFiles(string dir, IEnumerable<string> paths)
    {
        var normalized = dir.Contains('\\') ? dir.Replace('\\', '/') : dir;
        var prefix = normalized.TrimEnd('/') + "/";
        var result = new List<string>();
        foreach (string raw in paths)
        {
            string p = raw.Contains('\\') ? raw.Replace('\\', '/') : raw;
            if (p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && p.Length > prefix.Length && p.IndexOf('/', prefix.Length) < 0)
                result.Add(p[prefix.Length..]);
        }
        return result;
    }

    public static IReadOnlyList<FurnitureMarkerSides> SidesOf(FurnitureMarkerSides sides)
    {
        var result = new List<FurnitureMarkerSides>(AllSides.Length);
        for (int i = 0; i < AllSides.Length; i++)
        {
            if (sides.HasFlag(AllSides[i])) result.Add(AllSides[i]);
        }
        return result;
    }

    private static FurnitureClips PickRelaxed(IReadOnlyList<string> dirs, Func<string, IReadOnlyCollection<string>> list)
    {
        string? enter = null;
        string? pose = null;
        string? exit = null;
        string? quickExit = null;

        for (int d = 0; d < dirs.Count; d++)
        {
            string dir = dirs[d];
            foreach (var file in list(dir))
            {
                if (string.IsNullOrWhiteSpace(file) || file.IndexOfAny(PathSeparators) >= 0
                    || !file.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase)) continue;
                var stem = Path.GetFileNameWithoutExtension(file);
                if (string.IsNullOrEmpty(stem)) continue;

                var path = $"{dir}/{file}";
                if (quickExit is null && stem.Contains("quickexit", StringComparison.OrdinalIgnoreCase))
                    quickExit = path;
                else if (exit is null && stem.Contains("exit", StringComparison.OrdinalIgnoreCase) && !stem.Contains("quickexit", StringComparison.OrdinalIgnoreCase))
                    exit = path;
                else if (enter is null && stem.Contains("enter", StringComparison.OrdinalIgnoreCase))
                    enter = path;
                else if (pose is null && IsPoseStem(stem))
                    pose = path;
            }
        }

        return new FurnitureClips(enter, pose, exit, quickExit);
    }

    private static bool IsPoseStem(string stem) =>
        stem.Contains("pose", StringComparison.OrdinalIgnoreCase)
        || stem.Contains("idle", StringComparison.OrdinalIgnoreCase)
        || stem.Contains("loop", StringComparison.OrdinalIgnoreCase);

    private static string? SidePrefix(FurnitureMarkerSides side) => side switch
    {
        FurnitureMarkerSides.Front => "Front",
        FurnitureMarkerSides.Rear => "Rear",
        FurnitureMarkerSides.Right => "Right",
        FurnitureMarkerSides.Left => "Left",
        _ => null,
    };

    private static string? Find(IReadOnlyList<string> dirs, Func<string, IReadOnlyCollection<string>> list, IReadOnlyList<string> prefixes, string role)
    {
        for (int d = 0; d < dirs.Count; d++)
        {
            string dir = dirs[d];
            var files = list(dir);
            for (int p = 0; p < prefixes.Count; p++)
            {
                string wanted = prefixes[p] + role + ".hkx";
                foreach (string f in files)
                {
                    if (string.Equals(f, wanted, StringComparison.OrdinalIgnoreCase)) return $"{dir}/{f}";
                }
            }
        }
        return null;
    }
}

// Requires: a null entry from Needs is a condition we cannot evaluate, so its idle never matches.
public sealed record SyncIdleNode(FormKey? Parent, string? Event, Func<IReadOnlyList<FormKey?>> Needs);

public static class FurnitureSyncIdle
{
    private const string StartEvent = "syncIdleStart";
    private const int MaxDepth = 16;

    // Invariant: each rule is the furniture keywords one start idle under root needs, its parents' included.
    public static IReadOnlyList<IReadOnlyList<FormKey>> Rules(FormKey root, IReadOnlyDictionary<FormKey, SyncIdleNode> idles)
    {
        var rules = new List<IReadOnlyList<FormKey>>();
        foreach (var start in idles.Values)
        {
            if (!string.Equals(start.Event, StartEvent, StringComparison.OrdinalIgnoreCase)) continue;
            if (TryBuildRule(root, start, idles) is { } rule) rules.Add(rule);
        }
        return rules;
    }

    private static List<FormKey>? TryBuildRule(FormKey root, SyncIdleNode start, IReadOnlyDictionary<FormKey, SyncIdleNode> idles)
    {
        var needs = new List<FormKey>();
        SyncIdleNode? node = start;
        for (var depth = 0; node is not null && depth < MaxDepth; depth++)
        {
            var nodeNeeds = node.Needs();
            for (int i = 0; i < nodeNeeds.Count; i++)
            {
                if (nodeNeeds[i] is not { } key) return null;
                needs.Add(key);
            }
            if (node.Parent == root) return needs;
            node = node.Parent is { } parent ? idles.GetValueOrDefault(parent) : null;
        }
        return null;
    }

    public static bool Matches(IReadOnlyList<IReadOnlyList<FormKey>> rules, IReadOnlyCollection<FormKey?> furnitureKeywords)
    {
        for (int r = 0; r < rules.Count; r++)
        {
            var rule = rules[r];
            bool allMatch = true;
            for (int k = 0; k < rule.Count; k++)
            {
                if (!furnitureKeywords.Contains(rule[k])) { allMatch = false; break; }
            }
            if (allMatch) return true;
        }
        return false;
    }
}
