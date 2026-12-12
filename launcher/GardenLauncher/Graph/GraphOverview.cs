namespace OpenCommonwealth.Launcher;

internal sealed record OverviewLink(string Source, string Target, int Count);
internal sealed record OverviewData(GraphNode[] Nodes, OverviewLink[] Links);

internal static class GraphOverview
{
    public static OverviewData Create(GraphSnapshot graph, string folderId)
    {
        var folder = graph.Nodes.First(n => n.Id == folderId && n.Kind == "folder");
        var children = graph.Edges.Where(e => e.Kind == "contains" && e.Source == folderId).Select(e => e.Target).ToHashSet();
        var nodes = graph.Nodes.Where(n => children.Contains(n.Id)).OrderBy(n => n.Kind).ThenBy(n => n.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        var files = graph.Nodes.Where(n => n.Kind == "file").ToDictionary(n => n.Id, n => n.Path);
        string prefix = folder.Path.Length == 0 ? "" : folder.Path + "/";
        string? Child(string fileId)
        {
            if (!files.TryGetValue(fileId, out string? path) || !path.StartsWith(prefix, StringComparison.Ordinal)) return null;
            string rest = path[prefix.Length..];
            int slash = rest.IndexOf('/');
            string id = slash < 0 ? "f:" + path : "d:" + prefix + rest[..slash];
            return children.Contains(id) ? id : null;
        }
        var links = graph.Edges.Where(e => e.Kind is "calls between files" or "possible call between files" or "loads resource")
            .Select(e => (Source: Child(e.Source), Target: Child(e.Target)))
            .Where(e => e.Source is not null && e.Target is not null && e.Source != e.Target)
            .GroupBy(e => (e.Source!, e.Target!))
            .Select(g => new OverviewLink(g.Key.Item1, g.Key.Item2, g.Count())).ToArray();
        return new(nodes, links);
    }
}
