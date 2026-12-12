using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace OpenCommonwealth.Launcher;

internal static class GraphMcp
{
    internal static Task<GraphSnapshot> Graph { get; private set; } = null!;

    public static async Task RunAsync(string root)
    {
        Graph = Task.Run(() => CodeGraph.Build(root));
        await ServeAsync();
    }

    static async Task ServeAsync()
    {
        var builder = Host.CreateApplicationBuilder(Array.Empty<string>());
        builder.Logging.ClearProviders();
        builder.Services.AddMcpServer().WithStdioServerTransport().WithToolsFromAssembly();
        await builder.Build().RunAsync();
    }
}

[McpServerToolType]
public static class GraphTools
{
    [McpServerTool(ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), Description("Show the indexed project, coverage, node and connection counts, and indexing errors.")]
    public static async Task<string> GraphStatus() => GraphMcp.Graph.IsCompleted ? GraphQueries.Status(await GraphMcp.Graph) : "{\"state\":\"indexing\"}";

    [McpServerTool(ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), Description("Search graph node names and project-relative paths. Results are paginated; an empty query returns all nodes.")]
    public static async Task<string> GraphSearch(string query = "", int offset = 0, int limit = 100) => GraphQueries.Search(await GraphMcp.Graph, query, offset, limit);

    [McpServerTool(ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), Description("Get a node and its incoming and outgoing graph connections. Pass an ID from graph_search.")]
    public static async Task<string> GraphNeighbors(string id, int offset = 0, int limit = 100) => GraphQueries.Neighbors(await GraphMcp.Graph, id, offset, limit);

    [McpServerTool(ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), Description("Get a folder's grouped project overview and its connections. Links include endpoints outside the requested page, returned in externalNodes.")]
    public static async Task<string> GraphOverview(string folderId = "/", int offset = 0, int limit = 100) => GraphQueries.Overview(await GraphMcp.Graph, folderId, offset, limit);

    [McpServerTool(ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), Description("Find the shortest call or resource path between two node IDs.")]
    public static async Task<string> GraphPath(string fromId, string toId) => GraphQueries.ShortestPath(await GraphMcp.Graph, fromId, toId);

    [McpServerTool(ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), Description("Detect circular dependency cycles among files or methods.")]
    public static async Task<string> GraphCycles(string kind = "file", int limit = 50) => GraphQueries.Cycles(await GraphMcp.Graph, kind, limit);

    [McpServerTool(ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), Description("Find unreferenced files or methods (excluding standard Godot lifecycle hooks).")]
    public static async Task<string> GraphOrphans(string kind = "method", int offset = 0, int limit = 100) => GraphQueries.Orphans(await GraphMcp.Graph, kind, offset, limit);
}
