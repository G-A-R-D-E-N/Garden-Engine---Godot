using System.Text.Json;

namespace OpenCommonwealth.Launcher;

internal static class GraphCommand
{
    public const int UsageExitCode = 2;
    public const int FailureExitCode = 1;
    public const string Usage = "usage: dev --graph-mcp <project folder>";

    public static string? ResolveRoot(string[] args, TextWriter error)
    {
        if (args.Length < 2 || string.IsNullOrWhiteSpace(args[1]))
        {
            error.WriteLine("--graph-mcp needs a project folder; " + Usage);
            return null;
        }
        if (args.Length > 2)
        {
            error.WriteLine($"--graph-mcp takes one project folder and no other arguments, got '{args[2]}'; {Usage}");
            return null;
        }
        string root;
        try { root = Path.GetFullPath(args[1]); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error.WriteLine($"--graph-mcp cannot use '{args[1]}': {ex.Message}; {Usage}");
            return null;
        }
        if (!Directory.Exists(root))
        {
            error.WriteLine($"--graph-mcp: {root} is not an existing folder; {Usage}");
            return null;
        }
        return root;
    }
}

internal static class GraphQueries
{
    public static string Status(GraphSnapshot graph) => JsonSerializer.Serialize(new
    {
        graph.Root,
        nodes = graph.Nodes.Count,
        edges = graph.Edges.Count,
        graph.Errors,
        coverage = "Project files; C# semantic calls (excluding lambdas and local functions) and GDScript static calls through constant preloads; literal GDScript res:// and uid:// resource references. Possible calls are unresolved name matches.",
    });

    public static string Search(GraphSnapshot graph, string? query = "", int offset = 0, int limit = 100)
    {
        string text = query ?? "";
        var matches = graph.Nodes.Where(n => n.Name.Contains(text, StringComparison.OrdinalIgnoreCase) || n.Path.Contains(text, StringComparison.OrdinalIgnoreCase)).ToArray();
        int skip = Math.Max(0, offset);
        return JsonSerializer.Serialize(new { total = matches.Length, offset = skip, nodes = matches.Skip(skip).Take(Math.Clamp(limit, 1, 500)) });
    }

    public static string Neighbors(GraphSnapshot graph, string id, int offset = 0, int limit = 100)
    {
        var edges = graph.Edges.Where(e => e.Source == id || e.Target == id).ToArray();
        int skip = Math.Max(0, offset);
        var page = edges.Skip(skip).Take(Math.Clamp(limit, 1, 500)).ToArray();
        var ids = page.SelectMany(e => new[] { e.Source, e.Target }).Append(id).ToHashSet();
        return JsonSerializer.Serialize(new { total = edges.Length, offset = skip, nodes = graph.Nodes.Where(n => ids.Contains(n.Id)).ToArray(), edges = page });
    }

    public static string Overview(GraphSnapshot graph, string folderId = "/", int offset = 0, int limit = 100)
    {
        if (!graph.Nodes.Any(n => n.Id == folderId && n.Kind == "folder"))
            return JsonSerializer.Serialize(new { error = "Folder not found", folderId });
        var overview = GraphOverview.Create(graph, folderId);
        int skip = Math.Max(0, offset);
        var nodes = overview.Nodes.Skip(skip).Take(Math.Clamp(limit, 1, 500)).ToArray();
        var ids = nodes.Select(n => n.Id).ToHashSet();
        var links = overview.Links.Where(link => ids.Contains(link.Source) || ids.Contains(link.Target)).ToArray();
        var externalIds = links.SelectMany(link => new[] { link.Source, link.Target }).Where(id => !ids.Contains(id)).ToHashSet();
        return JsonSerializer.Serialize(new { folderId, total = overview.Nodes.Length, offset = skip, nodes, totalLinks = overview.Links.Length, links, externalNodes = overview.Nodes.Where(n => externalIds.Contains(n.Id)).ToArray() });
    }

    public static string ShortestPath(GraphSnapshot graph, string fromId, string toId)
    {
        var result = GraphAnalysis.FindShortestPath(graph, fromId, toId);
        if (result is null) return JsonSerializer.Serialize(new { found = false, fromId, toId });
        var lookup = graph.Nodes.ToDictionary(n => n.Id);
        return JsonSerializer.Serialize(new
        {
            found = true,
            directed = result.Directed,
            hops = result.Edges.Count,
            nodes = result.NodeIds.Where(lookup.ContainsKey).Select(id => lookup[id]).ToArray(),
            edges = result.Edges
        });
    }

    public static string Cycles(GraphSnapshot graph, string kind = "file", int limit = 50)
    {
        var cycles = GraphAnalysis.FindCycles(graph, kind == "method" ? "method" : "file");
        return JsonSerializer.Serialize(new
        {
            totalCycles = cycles.Count,
            cycles = cycles.Take(Math.Clamp(limit, 1, 200)).Select(c => new { size = c.Count, nodes = c }).ToArray()
        });
    }

    public static string Orphans(GraphSnapshot graph, string kind = "method", int offset = 0, int limit = 100)
    {
        var orphans = GraphAnalysis.FindOrphans(graph, kind == "file" ? "file" : "method");
        int skip = Math.Max(0, offset);
        return JsonSerializer.Serialize(new
        {
            total = orphans.Count,
            offset = skip,
            nodes = orphans.Skip(skip).Take(Math.Clamp(limit, 1, 500)).ToArray()
        });
    }
}
