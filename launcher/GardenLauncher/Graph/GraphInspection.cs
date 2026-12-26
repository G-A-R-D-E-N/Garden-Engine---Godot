using System.Diagnostics;
using System.Text;

namespace OpenCommonwealth.Launcher;

internal static class GraphInspection
{
    internal sealed record ConnectionItem(GraphNode Node, string Arrow, string Relation, string Location);
    internal sealed record HotspotItem(GraphNode Node, int Degree, string Summary);
    internal sealed record SearchHit(GraphNode Node, string Badge, int Degree)
    {
        public override string ToString() => $"[{Badge}] {Node.Name}  ·  {Node.Path}  ({Degree})";
    }
    internal sealed record ModuleItem(string Name, int Count, int EdgeCount);
    internal sealed record AnalysisView(HashSet<string> Nodes, HashSet<(string, string)>? Edges, string Color, string Status, string Title, string Meta, HotspotItem[] Items, bool Empty, string EmptyHint);

    internal static string[] SourceChoices(int repoScope, bool hasLocal) => repoScope == 1
        ? new[] { "GitHub main", "Open folder…" }
        : hasLocal
            ? new[] { "Local", "GitHub main", "Open folder…" }
            : new[] { "GitHub main", "Open folder…" };

    internal static GraphSnapshot LoadGraph(int scope, string? localRoot, Action<string> progress, CancellationToken cancellation, bool bypassCache)
    {
        if (scope == 1 && localRoot is null) return GraphSource.LoadToolsMain(progress, cancellation, bypassCache).Graph;
        if (scope == 2) return GraphSource.LoadEcosystem(localRoot, progress, cancellation, bypassCache).Graph;
        if (localRoot is not null) return CodeGraph.Build(localRoot, cancellation);
        return GraphSource.LoadMain(progress, cancellation, bypassCache).Graph;
    }

    internal static (List<string> Edges, List<string> Languages) HiddenFilters(bool calls, bool possible, bool resources, bool otherEdges, bool cs, bool gd, bool otherLang)
    {
        var hiddenEdges = new List<string>();
        if (!calls) { hiddenEdges.Add("calls"); hiddenEdges.Add("calls between files"); }
        if (!possible) { hiddenEdges.Add("possible call"); hiddenEdges.Add("possible call between files"); }
        if (!resources) hiddenEdges.Add("loads resource");
        if (!otherEdges) { hiddenEdges.Add("inherits"); hiddenEdges.Add("implements"); hiddenEdges.Add("connects signal"); hiddenEdges.Add("references"); }

        var hiddenLangs = new List<string>();
        if (!cs) hiddenLangs.Add("C#");
        if (!gd) hiddenLangs.Add("GDScript");
        if (!otherLang) { hiddenLangs.Add("Godot"); hiddenLangs.Add("Other"); }
        return (hiddenEdges, hiddenLangs);
    }

    internal static ModuleItem[] Modules(IReadOnlyList<GraphCanvas.Group> groups) =>
        groups.Select(g => new ModuleItem(g.Name, g.Count, g.EdgeCount)).ToArray();

    internal static HotspotItem[] Hotspots(IReadOnlyList<GraphCanvas.PlacedNode> placed) => placed
        .Where(n => n.InDegree + n.OutDegree > 0)
        .OrderByDescending(n => n.InDegree + n.OutDegree)
        .Take(20)
        .Select(n => new HotspotItem(n.Node, n.InDegree + n.OutDegree, $"{n.Language} · ← {n.InDegree}  → {n.OutDegree} · {n.Node.Path}"))
        .ToArray();

    internal static (ConnectionItem[] Inbound, ConnectionItem[] Outbound) Connections(GraphSnapshot graph, GraphNode node)
    {
        var lookup = graph.Nodes.ToDictionary(n => n.Id);
        var inbound = graph.Edges.Where(e => e.Target == node.Id && e.Kind != "contains" && lookup.ContainsKey(e.Source))
            .Select(e => new ConnectionItem(lookup[e.Source], "←", e.Kind, FormatLocation(lookup[e.Source])))
            .ToArray();
        var outbound = graph.Edges.Where(e => e.Source == node.Id && e.Kind != "contains" && lookup.ContainsKey(e.Target))
            .Select(e => new ConnectionItem(lookup[e.Target], "→", e.Kind, FormatLocation(lookup[e.Target])))
            .ToArray();
        return (inbound, outbound);
    }

    static string FormatLocation(GraphNode n) => n.Line > 0 ? $"{n.Path}:{n.Line}" : n.Path;

    internal static SearchHit[] SearchHits(GraphSnapshot graph, string q)
    {
        var deg = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var e in graph.Edges)
        {
            if (e.Kind == "contains") continue;
            deg[e.Source] = deg.GetValueOrDefault(e.Source) + 1;
            deg[e.Target] = deg.GetValueOrDefault(e.Target) + 1;
        }

        return graph.Nodes
            .Where(n => n.Kind is "file" or "method" && (n.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || n.Path.Contains(q, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(n => n.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(n => deg.GetValueOrDefault(n.Id))
            .ThenBy(n => n.Name.Length)
            .Take(25)
            .Select(n => new SearchHit(n, n.Kind == "method" ? "FN" : "FILE", deg.GetValueOrDefault(n.Id)))
            .ToArray();
    }

    internal static string? CodePreview(string root, GraphNode node)
    {
        try
        {
            string full = Path.GetFullPath(Path.Combine(root, node.Path.Replace('/', Path.DirectorySeparatorChar)));
            if (!File.Exists(full)) return null;
            var lines = File.ReadAllLines(full);
            int target = Math.Clamp(node.Line > 0 ? node.Line : 1, 1, Math.Max(1, lines.Length));
            int start = Math.Max(1, target - 6);
            int end = Math.Min(lines.Length, target + 10);
            var sb = new StringBuilder();
            for (int i = start; i <= end; i++)
            {
                string marker = i == node.Line ? ">" : " ";
                sb.AppendLine($"{marker} {i,4} | {lines[i - 1]}");
            }
            return sb.ToString().TrimEnd();
        }
        catch { return null; }
    }

    internal static string? OpenInEditor(string root, GraphNode node)
    {
        try
        {
            string full = Path.GetFullPath(Path.Combine(root, node.Path.Replace('/', Path.DirectorySeparatorChar)));
            if (!File.Exists(full)) return "File not found: " + full;
            string editor = LauncherSettings.GetOrDefault("ExternalEditor", "System Default");
            int line = Math.Max(1, node.Line);
            if (editor.Contains("VS Code", StringComparison.OrdinalIgnoreCase))
                Process.Start(new ProcessStartInfo("code", $"-g \"{full}:{line}\"") { UseShellExecute = true });
            else if (editor.Contains("Cursor", StringComparison.OrdinalIgnoreCase))
                Process.Start(new ProcessStartInfo("cursor", $"-g \"{full}:{line}\"") { UseShellExecute = true });
            else
                Process.Start(new ProcessStartInfo(full) { UseShellExecute = true });
            return null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return "Couldn't open " + node.Path + ": " + ex.Message; }
    }

    internal static FileSystemWatcher? Watch(string? localRoot, Action changed, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(localRoot) || !Directory.Exists(localRoot)) return null;
        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new FileSystemWatcher(localRoot)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.CreationTime
            };
            void OnFs(object s, FileSystemEventArgs e)
            {
                string ext = Path.GetExtension(e.FullPath);
                if (!ext.Equals(".cs", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".gd", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".tscn", StringComparison.OrdinalIgnoreCase)) return;
                changed();
            }
            watcher.Changed += OnFs;
            watcher.Created += OnFs;
            watcher.Deleted += OnFs;
            watcher.Renamed += OnFs;
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            watcher?.Dispose();
            error = ex.Message;
            return null;
        }
    }

    internal static AnalysisView Cycles(GraphSnapshot graph, bool symbols)
    {
        string kind = symbols ? "method" : "file";
        var cycles = GraphAnalysis.FindCycles(graph, kind);
        var nodes = cycles.SelectMany(c => c).Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        var edges = graph.Edges.Where(e => e.Kind != "contains" && nodes.Contains(e.Source) && nodes.Contains(e.Target))
            .Select(e => (e.Source, e.Target)).ToHashSet();
        return new AnalysisView(nodes, edges, "#F85149",
            $"Cycles · {cycles.Count} cluster{(cycles.Count == 1 ? "" : "s")} ({nodes.Count} nodes)",
            "Circular Dependencies",
            $"{cycles.Count} strongly-connected cycle cluster{(cycles.Count == 1 ? "" : "s")}.",
            cycles.SelectMany(c => c).Select(n => new HotspotItem(n, 0, n.Path)).ToArray(),
            cycles.Count == 0,
            "No circular dependencies detected in this view.");
    }

    internal static AnalysisView Orphans(GraphSnapshot graph, bool symbols)
    {
        string kind = symbols ? "method" : "file";
        var orphans = GraphAnalysis.FindOrphans(graph, kind);
        var nodes = orphans.Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        return new AnalysisView(nodes, null, "#D29922",
            $"Orphans · {orphans.Count:N0} unreferenced {(kind == "method" ? "methods" : "files")}",
            "Unreferenced Nodes",
            $"{orphans.Count:N0} {kind}s with 0 inbound callers.",
            orphans.Take(150).Select(n => new HotspotItem(n, 0, n.Path)).ToArray(),
            orphans.Count == 0,
            "No unreferenced nodes found.");
    }

    internal static AnalysisView GitDiff(GraphSnapshot graph, string root)
    {
        var changed = GraphAnalysis.GetGitChangedFiles(root, out string? error);
        var lookup = graph.Nodes.ToDictionary(n => n.Id);
        var edges = graph.Edges.Where(e => e.Kind != "contains" && (changed.Contains(e.Source) || changed.Contains(e.Target)))
            .Select(e => (e.Source, e.Target)).ToHashSet();
        return new AnalysisView(changed, edges, "#3FB950",
            error is null ? $"Git Diff · {changed.Count} changed file{(changed.Count == 1 ? "" : "s")}" : "Git Diff failed: " + error,
            "Git Branch & Working Diff",
            $"{changed.Count} modified/untracked files vs main & HEAD.",
            changed.Where(lookup.ContainsKey).Select(id => new HotspotItem(lookup[id], 0, lookup[id].Path)).ToArray(),
            changed.Count == 0,
            error is null ? "Working tree and branch match main." : "Couldn't read the git state: " + error);
    }
}
