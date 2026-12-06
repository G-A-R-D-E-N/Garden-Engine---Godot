using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.AssetLibrary;

public sealed record AssetViewCriteria(string Query, IReadOnlySet<string> Categories, IReadOnlySet<string>? LibraryPaths);

public static class AssetViewFilter
{
    public static bool Matches(string path, string category, AssetViewCriteria criteria)
    {
        if (criteria.Query.Length > 0 && !FileName(path).Contains(criteria.Query, StringComparison.OrdinalIgnoreCase)) return false;
        if (criteria.Categories.Count > 0 && !criteria.Categories.Contains(category)) return false;
        if (criteria.LibraryPaths != null && !criteria.LibraryPaths.Contains(path)) return false;
        return true;
    }

    public static (List<string> Shown, int Matches) Select(IEnumerable<(string Path, string Category)> items, AssetViewCriteria criteria, int cap)
    {
        var shown = new List<string>();
        int matches = 0;
        foreach ((string path, string category) in items)
        {
            if (!Matches(path, category, criteria)) continue;
            matches++;
            if (shown.Count < cap) shown.Add(path);
        }
        return (shown, matches);
    }

    private static string FileName(string path) => path.Substring(Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\')) + 1);
}
