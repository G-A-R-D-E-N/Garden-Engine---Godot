using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Core.Hkx;

public sealed class AnimLibraryNames
{
    private const string HumanPrefix = "meshes/actors/character/animations/";
    private const string ActorsPrefix = "meshes/actors/";
    private const string AnimationsFolder = "animations/";
    private const string DefaultName = "default";
    private const string CollisionMark = "~";

    private readonly Dictionary<string, string> _byDirectory = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _used = new(StringComparer.OrdinalIgnoreCase);

    public string For(string entryPath)
    {
        string directory = DirectoryOf(entryPath);
        if (_byDirectory.TryGetValue(directory, out string? existing)) return existing;
        string baseName = Encode(directory);
        string name = baseName;
        if (!_used.Add(name))
        {
            baseName = CollidingName(directory);
            name = baseName;
            for (int n = 2; !_used.Add(name); n++) name = $"{baseName}_{n}";
        }
        _byDirectory[directory] = name;
        return name;
    }
    private static string CollidingName(string directory) =>
        $"{Encode(directory)}{CollisionMark}{HkxHashes.OfText(directory.Replace('\\', '/').ToLowerInvariant(), 4)}";
    public static string? Resolve(string animationName, IEnumerable<string> playerNames)
    {
        string norm = animationName.Replace('\\', '/');
        string stem = System.IO.Path.GetFileNameWithoutExtension(norm);
        string folder = FolderOf(norm);
        string wanted = Encode(folder);
        string collided = CollidingName(folder);
        string? first = null;
        string? plain = null;
        foreach (string name in playerNames)
        {
            int slash = name.LastIndexOf('/');
            if (!(slash < 0 ? name : name.Substring(slash + 1)).Equals(stem, StringComparison.OrdinalIgnoreCase)) continue;
            if (slash >= 0)
            {
                string library = name.Substring(0, slash);
                if (library.Equals(collided, StringComparison.OrdinalIgnoreCase)) return name;
                if (library.Equals(wanted, StringComparison.OrdinalIgnoreCase)) plain ??= name;
            }
            first ??= name;
        }
        return plain ?? first;
    }
    private static string FolderOf(string norm) =>
        norm.StartsWith(ActorsPrefix, StringComparison.OrdinalIgnoreCase) ? DirectoryOf(norm) : FolderBelowAnimations(norm);
    private static string FolderBelowAnimations(string norm)
    {
        int at = norm.IndexOf(AnimationsFolder, StringComparison.OrdinalIgnoreCase);
        while (at > 0 && norm[at - 1] != '/') at = norm.IndexOf(AnimationsFolder, at + 1, StringComparison.OrdinalIgnoreCase);
        string relative = at < 0 ? norm : norm.Substring(at + AnimationsFolder.Length);
        int last = relative.LastIndexOf('/');
        return last < 0 ? "" : relative.Substring(0, last);
    }
    public static bool IsActorClip(string entryPath, string actor)
    {
        string norm = entryPath.Replace('\\', '/');
        return norm.Contains($"/actors/{actor}/", StringComparison.OrdinalIgnoreCase)
            && norm.Contains("/animations/", StringComparison.OrdinalIgnoreCase);
    }
    public static string DirectoryOf(string entryPath)
    {
        string norm = entryPath.Replace('\\', '/');
        string relative;
        if (norm.StartsWith(HumanPrefix, StringComparison.OrdinalIgnoreCase))
        {
            relative = norm.Substring(HumanPrefix.Length);
        }
        else if (norm.StartsWith(ActorsPrefix, StringComparison.OrdinalIgnoreCase))
        {
            int actorEnd = norm.IndexOf('/', ActorsPrefix.Length);
            relative = actorEnd < 0 ? "" : norm.Substring(actorEnd + 1);
            if (relative.StartsWith(AnimationsFolder, StringComparison.OrdinalIgnoreCase)) relative = relative.Substring(AnimationsFolder.Length);
        }
        else
        {
            return "";
        }
        int slash = relative.LastIndexOf('/');
        return slash < 0 ? "" : relative.Substring(0, slash);
    }
    public static string Encode(string directory)
    {
        if (directory.Length == 0) return DefaultName;
        var chars = directory.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (chars[i] is '/' or '\\' or ':' or ',' or '[') chars[i] = '_';
        }
        return new string(chars);
    }
}
