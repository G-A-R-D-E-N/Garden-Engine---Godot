namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using OpenCommonwealth.Services.Ui.Records;

/// <summary>
/// Supplies live FormList members (base plugin LNAM entries plus any runtime Papyrus FormList.AddForm injections).
/// </summary>
public interface IWorkshopFormListSource
{
    IReadOnlyList<string>? Members(string listKey);
}

/// <summary>
/// Runtime registry allowing engine mods or scripts to dynamically map workshop recipe keywords
/// to custom category paths without modifying vanilla FormLists.
/// </summary>
public static class WorkshopDynamicCategories
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, IReadOnlyList<string>> Entries = new(StringComparer.OrdinalIgnoreCase);

    public static void Register(string keywordKeyOrEditorId, IReadOnlyList<string> categoryPath)
    {
        if (string.IsNullOrWhiteSpace(keywordKeyOrEditorId) || categoryPath is null || categoryPath.Count == 0)
            return;
        var clean = categoryPath.Where(part => !string.IsNullOrWhiteSpace(part)).Select(part => part.Trim()).ToArray();
        if (clean.Length == 0) return;
        lock (Gate)
            Entries[keywordKeyOrEditorId.Trim()] = clean;
    }

    public static void Unregister(string keywordKeyOrEditorId)
    {
        if (string.IsNullOrWhiteSpace(keywordKeyOrEditorId)) return;
        lock (Gate)
            Entries.Remove(keywordKeyOrEditorId.Trim());
    }

    public static void Clear()
    {
        lock (Gate)
            Entries.Clear();
    }

    public static bool TryResolve(string keywordKey, string? editorId, out IReadOnlyList<string> path)
    {
        lock (Gate)
        {
            if (!string.IsNullOrWhiteSpace(keywordKey) && Entries.TryGetValue(keywordKey, out path!))
                return true;
            if (!string.IsNullOrWhiteSpace(editorId) && Entries.TryGetValue(editorId, out path!))
                return true;
        }
        path = Array.Empty<string>();
        return false;
    }
}

/// <summary>
/// Resolves Fallout 4 workshop menu categories from the live <c>WorkshopMenuMain</c> FormList tree
/// (including mod plugin edits and Papyrus <c>FormList.AddForm</c> injections such as Settlement Menu Manager)
/// and dynamically creates categories for standalone mod keywords.
/// </summary>
public sealed partial class WorkshopMenuTree
{
    public const string MainMenuFormListEditorId = "WorkshopMenuMain";
    public const int MaxDepth = 16;

    private readonly Dictionary<string, (IReadOnlyList<string> Path, int Order)> _byKeyword;

    private WorkshopMenuTree(Dictionary<string, (IReadOnlyList<string> Path, int Order)> byKeyword)
    {
        _byKeyword = byKeyword;
    }

    public int KeywordCount => _byKeyword.Count;

    public static WorkshopMenuTree Build(IRecordReader reader, IWorkshopFormListSource? formLists = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var map = new Dictionary<string, (IReadOnlyList<string> Path, int Order)>(StringComparer.OrdinalIgnoreCase);
        var mainKey = reader.FindEditorId(MainMenuFormListEditorId, "FLST");
        if (mainKey is null)
            return new WorkshopMenuTree(map);

        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var nextOrder = 0;
        WalkFormList(reader, formLists, mainKey, Array.Empty<string>(), isRoot: true, depth: 0, visited, map, ref nextOrder);
        return new WorkshopMenuTree(map);
    }

    public bool TryResolve(string keywordKey, string? editorId, out IReadOnlyList<string> path, out int order)
    {
        if (_byKeyword.TryGetValue(keywordKey, out var found))
        {
            path = found.Path;
            order = found.Order;
            return true;
        }
        if (WorkshopDynamicCategories.TryResolve(keywordKey, editorId, out var dynamicPath))
        {
            path = dynamicPath;
            order = int.MaxValue - 1;
            return true;
        }
        path = Array.Empty<string>();
        order = int.MaxValue;
        return false;
    }

    public static IReadOnlyList<string> ResolveStandaloneCategory(IRecordReader reader, string keywordKey)
    {
        var editorId = reader.EditorId(keywordKey);
        if (!string.IsNullOrWhiteSpace(editorId)
            && editorId.StartsWith(RecordWorkshopCatalog.CategoryPrefix, StringComparison.Ordinal))
            return RecordWorkshopCatalog.CategoryPath(editorId);

        var fullName = reader.Name(keywordKey);
        if (!string.IsNullOrWhiteSpace(fullName))
        {
            var segments = SplitDisplayPath(fullName);
            if (segments.Length > 0) return segments;
        }

        if (!string.IsNullOrWhiteSpace(editorId))
        {
            var cleaned = FormatCustomEditorId(editorId);
            if (cleaned.Length > 0) return cleaned;
        }

        return [RecordWorkshopCatalog.OtherCategory];
    }

    private static void WalkFormList(
        IRecordReader reader,
        IWorkshopFormListSource? formLists,
        string listKey,
        IReadOnlyList<string> parentPath,
        bool isRoot,
        int depth,
        HashSet<string> visited,
        Dictionary<string, (IReadOnlyList<string> Path, int Order)> map,
        ref int nextOrder)
    {
        if (depth > MaxDepth || !visited.Add(listKey))
            return;

        var members = ReadMembers(reader, formLists, listKey);
        if (members.Count == 0)
            return;

        string? headerKeyword = null;
        var childLists = new List<string>();
        var extraKeywords = new List<string>();

        for (var i = 0; i < members.Count; i++)
        {
            var member = members[i];
            if (string.IsNullOrWhiteSpace(member)) continue;
            var sig = reader.Signature(member);
            if (string.Equals(sig, "FLST", StringComparison.OrdinalIgnoreCase))
            {
                childLists.Add(member);
            }
            else if (string.Equals(sig, "KYWD", StringComparison.OrdinalIgnoreCase))
            {
                if (!isRoot && headerKeyword is null && i == 0)
                    headerKeyword = member;
                else
                    extraKeywords.Add(member);
            }
        }

        IReadOnlyList<string> currentPath = parentPath;
        if (!isRoot)
        {
            var label = headerKeyword is not null
                ? DisplayLabel(reader, headerKeyword)
                : DisplayLabel(reader, listKey);
            if (!string.IsNullOrWhiteSpace(label))
                currentPath = Append(parentPath, label);

            if (headerKeyword is not null && currentPath.Count > 0)
                map.TryAdd(headerKeyword, (currentPath, nextOrder++));
        }

        foreach (var childList in childLists)
            WalkFormList(reader, formLists, childList, currentPath, isRoot: false, depth + 1, visited, map, ref nextOrder);

        foreach (var kw in extraKeywords)
        {
            var kwLabel = DisplayLabel(reader, kw);
            var kwPath = !string.IsNullOrWhiteSpace(kwLabel) ? Append(currentPath, kwLabel) : currentPath;
            if (kwPath.Count > 0)
                map.TryAdd(kw, (kwPath, nextOrder++));
        }
    }

    private static IReadOnlyList<string> ReadMembers(IRecordReader reader, IWorkshopFormListSource? formLists, string listKey)
    {
        if (formLists?.Members(listKey) is { } live)
            return live;
        return reader.FormLinks(listKey, "LNAM");
    }

    private static string DisplayLabel(IRecordReader reader, string formKey)
    {
        var fullName = reader.Name(formKey);
        if (!string.IsNullOrWhiteSpace(fullName))
            return fullName.Trim();
        var editorId = reader.EditorId(formKey);
        if (string.IsNullOrWhiteSpace(editorId))
            return string.Empty;
        if (editorId.StartsWith(RecordWorkshopCatalog.CategoryPrefix, StringComparison.Ordinal))
        {
            var parts = RecordWorkshopCatalog.CategoryPath(editorId);
            return parts.Count > 0 ? parts[^1] : string.Empty;
        }
        var cleaned = FormatCustomEditorId(editorId);
        return cleaned.Length > 0 ? cleaned[^1] : editorId;
    }

    private static string[] SplitDisplayPath(string fullName) =>
        fullName.Split(['/', '>', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(segment => segment.Length > 0)
            .ToArray();

    private static string[] FormatCustomEditorId(string editorId)
    {
        var raw = editorId.Replace('_', ' ');
        var parts = LevelOrSpaceBreak().Split(raw)
            .Where(part => !string.IsNullOrWhiteSpace(part))
            .Select(part => CamelBreak().Replace(part.Trim(), " "))
            .Where(part => !string.IsNullOrWhiteSpace(part))
            .ToArray();
        return parts.Length == 0 ? Array.Empty<string>() : [string.Join(" ", parts)];
    }

    private static string[] Append(IReadOnlyList<string> prefix, string segment)
    {
        var result = new string[prefix.Count + 1];
        for (var i = 0; i < prefix.Count; i++) result[i] = prefix[i];
        result[prefix.Count] = segment;
        return result;
    }

    [GeneratedRegex(@"(?:\d{2}|\s+)")]
    private static partial Regex LevelOrSpaceBreak();

    [GeneratedRegex(@"(?<=[a-z])(?=[A-Z])")]
    private static partial Regex CamelBreak();
}
}
