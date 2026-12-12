using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth;

public static class CreatureBehaviorDiscovery
{
    public const string HumanRoot = "meshes/actors/character";
    public const string TurnLeftRole = "turn_left_90";
    public const string TurnRightRole = "turn_right_90";

    public static string? ActorRootOf(string skeletonEntry)
    {
        string path = (skeletonEntry ?? "").Replace('\\', '/').Trim('/');
        int assets = path.LastIndexOf("/characterassets/", StringComparison.OrdinalIgnoreCase);
        if (assets > 0) return path[..assets].ToLowerInvariant();
        int root = path.LastIndexOf("/actors/", StringComparison.OrdinalIgnoreCase);
        if (root < 0) return null;
        string tail = path[(root + "/actors/".Length)..];
        int slash = tail.IndexOf('/');
        return slash > 0 ? path[..(root + "/actors/".Length + slash)].ToLowerInvariant() : null;
    }

    public static string? BehaviorsFolderOf(string skeletonEntry)
    {
        string? root = ActorRootOf(skeletonEntry);
        return root is null ? null : root + "/behaviors";
    }

    public static IReadOnlyList<string> BehaviorEntriesOf(string skeletonEntry, IEnumerable<string> archivePaths)
    {
        string? folder = BehaviorsFolderOf(skeletonEntry);
        if (folder is null || archivePaths is null) return [];
        var entries = archivePaths
            .Where(p => p is not null)
            .Select(p => p.Replace('\\', '/').ToLowerInvariant())
            .Where(p => p.StartsWith(folder + "/", StringComparison.Ordinal) && p.EndsWith(".hkx", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();
        return IsBehaviorEntry(folder, entries) ? entries : [];
    }

    public static IReadOnlyList<NpcBehaviorSource> SourcesFor(string skeletonEntry, IEnumerable<string> archivePaths)
    {
        string? root = ActorRootOf(skeletonEntry);
        if (root is null || IsHumanFolder(root)) return [];
        var entries = BehaviorEntriesOf(skeletonEntry, archivePaths);
        var sources = new List<NpcBehaviorSource>();
        foreach (string entry in entries) sources.Add(new NpcBehaviorSource(entry, root, "", false, true, DefaultRoles));
        return sources;
    }

    public static bool IsBehaviorEntry(string folder, string entry)
    {
        string path = (entry ?? "").Replace('\\', '/').ToLowerInvariant();
        string dir = (folder ?? "").Replace('\\', '/').Trim('/').ToLowerInvariant();
        return dir.Length > 0 && path.StartsWith(dir + "/", StringComparison.Ordinal) && path.EndsWith(".hkx", StringComparison.Ordinal);
    }

    private static bool IsBehaviorEntry(string folder, IReadOnlyList<string> entries)
    {
        foreach (string entry in entries)
            if (IsBehaviorEntry(folder, entry)) return true;
        return false;
    }

    public static string[] DefaultRoles => ["idle", "walk", "run", TurnLeftRole, TurnRightRole];

    public static bool IsHumanFolder(string root) =>
        string.Equals((root ?? "").Replace('\\', '/').Trim('/'), HumanRoot, StringComparison.OrdinalIgnoreCase);
}
