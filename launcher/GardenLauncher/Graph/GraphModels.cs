namespace OpenCommonwealth.Launcher;

internal sealed record GraphNode(string Id, string Name, string Kind, string Path, int Line);
internal sealed record GraphEdge(string Source, string Target, string Kind);
internal sealed record GraphSnapshot(string Root, IReadOnlyList<GraphNode> Nodes, IReadOnlyList<GraphEdge> Edges, IReadOnlyList<string> Errors);
