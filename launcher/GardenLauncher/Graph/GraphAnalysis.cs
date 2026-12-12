using LibGit2Sharp;

namespace OpenCommonwealth.Launcher;

internal static class GraphAnalysis
{
    public sealed record PathResult(IReadOnlyList<string> NodeIds, IReadOnlyList<GraphEdge> Edges, bool Directed);

    static readonly HashSet<string> LifecycleNames = new(StringComparer.Ordinal)
    {
        "_ready", "_process", "_physics_process", "_input", "_unhandled_input",
        "_unhandled_key_input", "_enter_tree", "_exit_tree", "_init", "_notification",
        "_draw", "_gui_input", "_get_configuration_warnings", "Main", "_Ready", "_Process", "_PhysicsProcess"
    };

    public static PathResult? FindShortestPath(GraphSnapshot graph, string fromId, string toId)
    {
        if (fromId == toId)
            return new PathResult(new[] { fromId }, Array.Empty<GraphEdge>(), true);

        var edges = graph.Edges.Where(e => e.Kind != "contains").ToArray();
        var directed = Bfs(edges, fromId, toId, undirected: false);
        if (directed is not null) return new PathResult(directed.Value.Nodes, directed.Value.Edges, true);

        var undirected = Bfs(edges, fromId, toId, undirected: true);
        if (undirected is not null) return new PathResult(undirected.Value.Nodes, undirected.Value.Edges, false);

        return null;
    }

    static (IReadOnlyList<string> Nodes, IReadOnlyList<GraphEdge> Edges)? Bfs(GraphEdge[] edges, string start, string goal, bool undirected)
    {
        var adj = new Dictionary<string, List<(string Next, GraphEdge Edge)>>(StringComparer.Ordinal);
        foreach (var e in edges)
        {
            if (!adj.TryGetValue(e.Source, out var list)) adj[e.Source] = list = new();
            list.Add((e.Target, e));
            if (undirected)
            {
                if (!adj.TryGetValue(e.Target, out var rev)) adj[e.Target] = rev = new();
                rev.Add((e.Source, e));
            }
        }

        var parent = new Dictionary<string, (string Prev, GraphEdge Edge)>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal) { start };
        var queue = new Queue<string>();
        queue.Enqueue(start);

        while (queue.Count > 0)
        {
            string cur = queue.Dequeue();
            if (cur == goal)
            {
                var pathNodes = new List<string> { goal };
                var pathEdges = new List<GraphEdge>();
                string step = goal;
                while (parent.TryGetValue(step, out var info))
                {
                    pathEdges.Add(info.Edge);
                    pathNodes.Add(info.Prev);
                    step = info.Prev;
                }
                pathNodes.Reverse();
                pathEdges.Reverse();
                return (pathNodes, pathEdges);
            }
            if (!adj.TryGetValue(cur, out var neighbors)) continue;
            foreach (var (next, edge) in neighbors)
            {
                if (visited.Add(next))
                {
                    parent[next] = (cur, edge);
                    queue.Enqueue(next);
                }
            }
        }
        return null;
    }

    public static IReadOnlyList<IReadOnlyList<GraphNode>> FindCycles(GraphSnapshot graph, string kind = "file")
    {
        var nodeMap = graph.Nodes.Where(n => n.Kind == kind).ToDictionary(n => n.Id, StringComparer.Ordinal);
        var adj = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var e in graph.Edges)
        {
            if (e.Kind == "contains") continue;
            if (!nodeMap.ContainsKey(e.Source) || !nodeMap.ContainsKey(e.Target)) continue;
            if (e.Source == e.Target) continue;
            if (!adj.TryGetValue(e.Source, out var list)) adj[e.Source] = list = new();
            list.Add(e.Target);
        }

        int index = 0;
        var indices = new Dictionary<string, int>(StringComparer.Ordinal);
        var lowlink = new Dictionary<string, int>(StringComparer.Ordinal);
        var onStack = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        var sccs = new List<IReadOnlyList<GraphNode>>();

        void StrongConnect(string start)
        {
            var work = new Stack<(string Node, int Next)>();
            void Enter(string v)
            {
                indices[v] = index;
                lowlink[v] = index;
                index++;
                stack.Push(v);
                onStack.Add(v);
                work.Push((v, 0));
            }
            Enter(start);
            while (work.Count > 0)
            {
                var (v, next) = work.Pop();
                var neighbors = adj.TryGetValue(v, out var list) ? list : null;
                if (neighbors is not null && next < neighbors.Count)
                {
                    string w = neighbors[next];
                    work.Push((v, next + 1));
                    if (!indices.ContainsKey(w)) Enter(w);
                    else if (onStack.Contains(w)) lowlink[v] = Math.Min(lowlink[v], indices[w]);
                    continue;
                }

                if (lowlink[v] == indices[v])
                {
                    var component = new List<GraphNode>();
                    while (true)
                    {
                        string w = stack.Pop();
                        onStack.Remove(w);
                        component.Add(nodeMap[w]);
                        if (w == v) break;
                    }
                    if (component.Count >= 2)
                        sccs.Add(component.OrderBy(n => n.Path, StringComparer.OrdinalIgnoreCase).ToArray());
                }
                if (work.Count > 0)
                {
                    string parent = work.Peek().Node;
                    lowlink[parent] = Math.Min(lowlink[parent], lowlink[v]);
                }
            }
        }

        foreach (string id in nodeMap.Keys)
        {
            if (!indices.ContainsKey(id)) StrongConnect(id);
        }

        return sccs.OrderByDescending(c => c.Count).ToArray();
    }

    public static IReadOnlyList<GraphNode> FindOrphans(GraphSnapshot graph, string kind = "method")
    {
        var hasInbound = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in graph.Edges)
        {
            if (e.Kind == "contains") continue;
            if (e.Source == e.Target) continue;
            hasInbound.Add(e.Target);
        }

        return graph.Nodes
            .Where(n => n.Kind == kind && !hasInbound.Contains(n.Id) && !LifecycleNames.Contains(n.Name))
            .OrderBy(n => n.Path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(n => n.Line)
            .ToArray();
    }

    public static HashSet<string> GetGitChangedFiles(string? root) => GetGitChangedFiles(root, out _);

    public static HashSet<string> GetGitChangedFiles(string? root, out string? error)
    {
        error = null;
        var changed = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(root)) return changed;
        try
        {
            string? repoPath = Repository.Discover(root);
            if (repoPath is null) return changed;
            using var repo = new Repository(repoPath);
            string workdir = repo.Info.WorkingDirectory;
            string relPrefix = Path.GetRelativePath(workdir, Path.GetFullPath(root)).Replace('\\', '/');
            if (relPrefix == ".") relPrefix = "";

            string? ToGraphPath(string repoRel)
            {
                string norm = repoRel.Replace('\\', '/');
                if (!string.IsNullOrEmpty(relPrefix))
                {
                    if (!norm.StartsWith(relPrefix + "/", StringComparison.OrdinalIgnoreCase)) return null;
                    norm = norm[(relPrefix.Length + 1)..];
                }
                return "f:" + norm;
            }

            foreach (var item in repo.RetrieveStatus(new StatusOptions { IncludeUntracked = true }))
            {
                if (item.State == FileStatus.Ignored || item.State == FileStatus.Unaltered) continue;
                if (ToGraphPath(item.FilePath) is string id) changed.Add(id);
            }

            var mainBranch = repo.Branches["main"] ?? repo.Branches["origin/main"];
            if (mainBranch?.Tip is not null && repo.Head.Tip is not null && mainBranch.Tip.Sha != repo.Head.Tip.Sha)
            {
                var mergeBase = repo.ObjectDatabase.FindMergeBase(mainBranch.Tip, repo.Head.Tip);
                if (mergeBase is null) return changed;
                var diff = repo.Diff.Compare<TreeChanges>(mergeBase.Tree, repo.Head.Tip.Tree);
                foreach (var change in diff)
                {
                    if (ToGraphPath(change.Path) is string id) changed.Add(id);
                }
            }
        }
        catch (Exception ex) when (ex is LibGit2SharpException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException or TypeInitializationException or DllNotFoundException) { error = ex.Message; }
        return changed;
    }
}
