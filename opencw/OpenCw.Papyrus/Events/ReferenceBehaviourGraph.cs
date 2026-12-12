namespace OpenCommonwealth.Services.Papyrus.Events
{
using System;
using System.Collections.Generic;
using System.Linq;
using Radicle.Interop;

public sealed record BehaviourEdge(int From, string Event, int To);

public readonly record struct BehaviourMove(int State, string Sequence);

public sealed record ReferenceBehaviourGraph(int Start, IReadOnlyDictionary<int, string> Sequences, IReadOnlyList<BehaviourEdge> Edges,
    string? Skeleton = null, IReadOnlySet<string>? Looping = null)
{
    public const int AnyState = -1;
    public const string ClipExtension = ".hkx";
    private const int LoopingMode = 1;
    private const int WrapperDepth = 8;

    public static bool IsClipFile(string name) => name.EndsWith(ClipExtension, StringComparison.OrdinalIgnoreCase);

    public BehaviourMove? Next(int state, string name)
    {
        var edge = Find(state, name) ?? Find(AnyState, name);
        return edge is not null && Sequences.TryGetValue(edge.To, out var sequence) ? new BehaviourMove(edge.To, sequence) : null;
    }

    private BehaviourEdge? Find(int state, string name) =>
        Edges.FirstOrDefault(edge => edge.From == state && string.Equals(edge.Event, name, StringComparison.OrdinalIgnoreCase));

    public static ReferenceBehaviourGraph? From(HkbGraph graph, string folder = "", string? rig = null)
    {
        if (graph.NodeAt(graph.RootNode) is not { Kind: HkbNodeKind.StateMachine } root
            || root.KindIndex < 0 || root.KindIndex >= graph.StateMachines.Length) return null;
        var machine = graph.StateMachines[root.KindIndex];
        var sequences = new Dictionary<int, string>();
        var looping = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var edges = new List<BehaviourEdge>();
        foreach (var state in graph.StatesOf(machine))
        {
            if (graph.SequenceOf(state.GeneratorNode) is { Sequence.Length: > 0 } sequence) sequences[state.StateId] = sequence.Sequence;
            else if (ClipOf(graph, state.GeneratorNode) is { Animation.Length: > 0 } clip)
            {
                var file = FilePath(folder, clip.Animation);
                sequences[state.StateId] = file;
                if (clip.Mode == LoopingMode) looping.Add(file);
            }
            Add(state.StateId, graph.TransitionsOf(state));
        }
        Add(AnyState, graph.WildcardsOf(machine));
        return sequences.Count > 0
            ? new ReferenceBehaviourGraph(machine.StartStateId, sequences, edges, rig is { Length: > 0 } ? FilePath(folder, rig) : null, looping)
            : null;

        void Add(int from, IEnumerable<HkbTransition> rows)
        {
            foreach (var row in rows)
                if (row.ConditionKind == HkbConditionKind.None && graph.EventName(row.EventId) is { Length: > 0 } name)
                    edges.Add(new BehaviourEdge(from, name, row.ToStateId));
        }
    }

    private static HkbClip? ClipOf(HkbGraph graph, int node)
    {
        for (var depth = 0; depth < WrapperDepth && graph.NodeAt(node) is { } info; depth++)
        {
            if (info.Kind == HkbNodeKind.Clip) return info.KindIndex >= 0 && info.KindIndex < graph.Clips.Length ? graph.Clips[info.KindIndex] : null;
            if (graph.EdgesOf(node).FirstOrDefault(edge => edge.Role == HkbEdgeRole.Wrapped) is not { } wrapped) return null;
            node = wrapped.Child;
        }
        return null;
    }

    private static string FilePath(string folder, string name)
    {
        var path = (folder + name).Replace('/', '\\').TrimStart('\\');
        return path.EndsWith(".hkt", StringComparison.OrdinalIgnoreCase) ? path[..^4] + ClipExtension : path;
    }
}
}
