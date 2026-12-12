namespace OpenCommonwealth.Services.Worldspace;

public enum ClimateLinkSource
{
    None,
    Relative,
    UserData,
    Project,
    ByName,
    DataSet,
}

public readonly record struct ClimateLinkResult(string? Path, ClimateLinkSource Source, string? Warning);

public static class ClimateLink
{
    public static string Written(string worldspaceDirName) => $"../../{Lighting.Weather.WorldspaceClimate.CacheFolder}/{worldspaceDirName}.tres";

    public static string? ReaderGap(string writtenAbs, string cacheClimateAbs)
    {
        string written = Collapse(writtenAbs.Replace('\\', '/'));
        string read = Collapse(cacheClimateAbs.Replace('\\', '/'));
        return written.Equals(read, StringComparison.OrdinalIgnoreCase)
            ? null
            : $"WARNING: the climate is in {written}, but cells, ForWorldspace and the probes read {read}: run the game with garden/assets/cache_root at this data set, and keep --out at its worldspaces folder";
    }

    public static ClimateLinkResult Resolve(string? link, string manifestDir, string worldspaceDirName, string userDataDir,
        string projectDir, string cacheRoot, Func<string, bool> exists)
    {
        string text = (link ?? "").Replace('\\', '/');
        string own = Collapse($"{manifestDir}/{Written(worldspaceDirName)}");
        if (exists(own)) return new(own, ClimateLinkSource.DataSet, null);
        var (linked, source) = Linked(text, manifestDir, userDataDir, projectDir);
        if (linked != null && exists(linked)) return new(linked, source, null);
        string byName = Collapse($"{cacheRoot}/{Lighting.Weather.WorldspaceClimate.CacheFolder}/{worldspaceDirName}.tres");
        if (exists(byName)) return new(byName, ClimateLinkSource.ByName, null);
        string from = text.Length == 0 ? "no climate link" : $"the climate link '{link}' ({linked ?? "outside the user data and project folders"})";
        string paths = own == byName ? byName : $"{own} or {byName}";
        return new(null, ClimateLinkSource.None, $"no climate for the world in {manifestDir}: {from} does not load, and {paths} does not exist; the world shows clear weather");
    }

    private static (string? Path, ClimateLinkSource Source) Linked(string text, string manifestDir, string userDataDir, string projectDir)
    {
        if (text.Length == 0) return (null, ClimateLinkSource.None);
        if (text.StartsWith("user://", StringComparison.Ordinal)) return (Collapse(text), ClimateLinkSource.UserData);
        if (text.StartsWith("res://", StringComparison.Ordinal)) return (Collapse(text), ClimateLinkSource.Project);
        if (!IsAbsolute(text)) return (Collapse($"{manifestDir}/{text}"), ClimateLinkSource.Relative);
        if (Under(text, userDataDir) is { } user) return (Collapse("user://" + user), ClimateLinkSource.UserData);
        if (Under(text, projectDir) is { } project) return (Collapse("res://" + project), ClimateLinkSource.Project);
        return (null, ClimateLinkSource.None);
    }

    private static bool IsAbsolute(string path) =>
        path.StartsWith('/') || (path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '/');

    private static string? Under(string path, string folder)
    {
        string root = folder.Replace('\\', '/').TrimEnd('/');
        return root.Length > 0 && path.Length > root.Length + 1 && path[root.Length] == '/'
            && path.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                ? path[(root.Length + 1)..]
                : null;
    }

    public static string Collapse(string path)
    {
        int scheme = path.IndexOf("://", StringComparison.Ordinal);
        string head = scheme >= 0 ? path[..(scheme + 3)] : path.StartsWith('/') ? "/" : IsAbsolute(path) ? path[..3] : "";
        var parts = new List<string>();
        foreach (string part in path[head.Length..].Split('/'))
        {
            if (part.Length == 0 || part == ".") continue;
            if (part == ".." && parts.Count > 0 && parts[^1] != "..") parts.RemoveAt(parts.Count - 1);
            else if (part != ".." || head.Length == 0) parts.Add(part);
        }
        return head + string.Join('/', parts);
    }
}
