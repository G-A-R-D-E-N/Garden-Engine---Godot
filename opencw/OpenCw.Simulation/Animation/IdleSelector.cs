using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.LiveState;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth.Services.Idles;

public sealed record IdleNode(string Key, string? Parent, string? Previous, string? Graph, string? Event, bool Sequence, bool Blocking);

public sealed record IdleQuery(
    IReadOnlyCollection<string> Graphs,
    Func<IdleNode, bool> Passes,
    Func<IdleNode, bool> InReplayDelay);

public enum IdleRefusal { None, PairedAnimation, FurnitureTransition, UnusableGraph, ConditionsFailed }

public sealed class IdleSelector
{
    private readonly ILookup<string, IdleNode> _children;

    public IdleSelector(IEnumerable<IdleNode> idles) =>
        _children = idles.Where(idle => idle.Parent is not null).ToLookup(idle => idle.Parent!, StringComparer.OrdinalIgnoreCase);

    public IdleNode? FromAction(string actionKey, IdleQuery query)
    {
        var visited = Visited();
        foreach (var root in Ordered(_children[actionKey]))
        {
            if (!Usable(root.Graph, query.Graphs) || Resolve(root, query, visited) is not { } found) continue;
            if (found.Sequence || found.Event is { Length: > 0 }) return found;
        }
        return null;
    }

    public IReadOnlyList<IdleNode> Steps(IdleNode sequence) => Ordered(_children[sequence.Key]).ToList();

    public IdleNode? StepResult(IdleNode step, IdleQuery query)
    {
        var visited = Visited();
        visited.Add(step.Key);
        return Ordered(_children[step.Key]).Select(child => Resolve(child, query, visited)).FirstOrDefault(found => found is not null)
            ?? (Fits(step, query) ? step : null);
    }

    public static bool Usable(string? graph, IReadOnlyCollection<string> graphs)
    {
        if (graph is not { Length: > 0 }) return false;
        var name = GraphName(graph);
        return graphs.Any(candidate => string.Equals(GraphName(candidate), name, StringComparison.Ordinal));
    }

    public static string GraphName(string path)
    {
        var name = path.Replace('\\', '/').Trim('/').ToLowerInvariant();
        return name.StartsWith("meshes/", StringComparison.Ordinal) ? name["meshes/".Length..] : name;
    }

    public static IdleRefusal Named(IdleNode idle, bool paired, bool furnitureTransition, IReadOnlyCollection<string> graphs, Func<IdleNode, bool?> verdict)
    {
        if (paired) return IdleRefusal.PairedAnimation;
        if (furnitureTransition) return IdleRefusal.FurnitureTransition;
        if (graphs.Count > 0 && idle.Graph is { Length: > 0 } && !Usable(idle.Graph, graphs)) return IdleRefusal.UnusableGraph;
        return verdict(idle) == false ? IdleRefusal.ConditionsFailed : IdleRefusal.None;
    }

    public static bool Send(string? animationEvent, Action? playClip, Func<string, bool>? sendToGraph, Action<string> sent)
    {
        playClip?.Invoke();
        if (animationEvent is not { Length: > 0 }) return playClip is not null;
        if (sendToGraph is not null && !sendToGraph(animationEvent) && playClip is null) return false;
        sent(animationEvent);
        return true;
    }

    public static void Place(LiveStateStore store, string key, FormKey cell) =>
        store.PutActor(key, store.Actor(key) is { } facts ? facts with { Cell = cell } : new ActorFacts(null, null, null, null, null, null, Cell: cell));

    private static HashSet<string> Visited() => new(StringComparer.OrdinalIgnoreCase);

    private IdleNode? Resolve(IdleNode node, IdleQuery query, HashSet<string> visited)
    {
        if (!visited.Add(node.Key) || !query.Passes(node)) return null;
        var candidate = (node.Event is { Length: > 0 } || node.Sequence || node.Blocking) && !query.InReplayDelay(node) && Fits(node, query);
        if (!(node.Sequence && candidate))
            foreach (var child in Ordered(_children[node.Key]))
                if (Resolve(child, query, visited) is { } found) return found;
        return candidate ? node : null;
    }

    private static bool Fits(IdleNode node, IdleQuery query) => node.Graph is not { Length: > 0 } || Usable(node.Graph, query.Graphs);

    private static IEnumerable<IdleNode> Ordered(IEnumerable<IdleNode> siblings)
    {
        var list = siblings.ToList();
        var keys = list.Select(idle => idle.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var next = list.Where(idle => idle.Previous is not null).ToLookup(idle => idle.Previous!, StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<IdleNode>(list.Where(idle => idle.Previous is null || !keys.Contains(idle.Previous)).Reverse());
        var seen = new HashSet<IdleNode>(ReferenceEqualityComparer.Instance);
        while (pending.TryPop(out var idle))
        {
            if (!seen.Add(idle)) continue;
            yield return idle;
            foreach (var follower in next[idle.Key].Reverse()) pending.Push(follower);
        }
        foreach (var idle in list.Where(idle => !seen.Contains(idle))) yield return idle;
    }
}
