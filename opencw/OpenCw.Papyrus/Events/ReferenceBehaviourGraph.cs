namespace OpenCommonwealth.Services.Papyrus.Events
{
using System;
using System.Collections.Generic;
using System.Linq;
using Radicle.Interop;

public sealed record BehaviourEdge(int From, string Event, int To);

public readonly record struct BehaviourMove(int State, string Sequence);

public sealed record ReferenceBehaviourGraph(int Start, IReadOnlyDictionary<int, string> Sequences, IReadOnlyList<BehaviourEdge> Edges,
    string? Skeleton = null, IReadOnlySet<string>? Looping = null,
    ReferenceBehaviourGraphVariables? VariablesState = null)
{
    public const int AnyState = -1;
    public const string ClipExtension = ".hkx";

    public static bool IsClipFile(string name) => name.EndsWith(ClipExtension, StringComparison.OrdinalIgnoreCase);

    public bool HasVariable(string name) => (VariablesState ?? ReferenceBehaviourGraphVariables.Empty).HasVariable(name);

    public bool HasEvent(string name) => (VariablesState ?? ReferenceBehaviourGraphVariables.Empty).HasEvent(name);

    public BehaviourMove? Next(int state, string name)
    {
        var edge = Find(state, name) ?? Find(AnyState, name);
        return edge is not null && Sequences.TryGetValue(edge.To, out var sequence) ? new BehaviourMove(edge.To, sequence) : null;
    }

    private BehaviourEdge? Find(int state, string name) =>
        Edges.FirstOrDefault(edge => edge.From == state && string.Equals(edge.Event, name, StringComparison.OrdinalIgnoreCase));

    public static ReferenceBehaviourGraph? From(HkbGraph graph, string folder = "", string? rig = null) =>
        ReferenceBehaviourGraphBuilder.From(graph, folder, rig);
}

internal static class ReferenceBehaviourGraphBuilder
{
    private const int LoopingMode = 1;
    private const int WrapperDepth = 8;

    public static ReferenceBehaviourGraph? From(HkbGraph graph, string folder, string? rig)
    {
        if (graph.NodeAt(graph.RootNode) is not { Kind: HkbNodeKind.StateMachine } root
            || root.KindIndex < 0 || root.KindIndex >= graph.StateMachines.Length) return null;
        var machine = graph.StateMachines[root.KindIndex];
        var sequences = new Dictionary<int, string>();
        var looping = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var edges = new List<BehaviourEdge>();
        foreach (var state in graph.StatesOf(machine))
        {
            AddState(graph, folder, state, sequences, looping);
            AddEdges(graph, state.StateId, graph.TransitionsOf(state), edges);
        }
        AddEdges(graph, ReferenceBehaviourGraph.AnyState, graph.WildcardsOf(machine), edges);
        if (sequences.Count == 0) return null;
        var graphVariables = ReferenceBehaviourGraphVariables.From(ReadVariables(graph), graph.Events.Select(e => e.Name), ReadTransitions(graph, machine));
        return new ReferenceBehaviourGraph(machine.StartStateId, sequences, edges,
            rig is { Length: > 0 } ? FilePath(folder, rig) : null, looping, graphVariables);
    }

    private static void AddState(HkbGraph graph, string folder, HkbState state, Dictionary<int, string> sequences, HashSet<string> looping)
    {
        if (graph.SequenceOf(state.GeneratorNode) is { Sequence.Length: > 0 } sequence)
        {
            sequences[state.StateId] = sequence.Sequence;
            return;
        }
        if (ClipOf(graph, state.GeneratorNode) is not { Animation.Length: > 0 } clip) return;
        var file = FilePath(folder, clip.Animation);
        sequences[state.StateId] = file;
        if (clip.Mode == LoopingMode) looping.Add(file);
    }

    private static void AddEdges(HkbGraph graph, int from, IEnumerable<HkbTransition> rows, List<BehaviourEdge> edges)
    {
        foreach (var row in rows)
            if (row.ConditionKind == HkbConditionKind.None && graph.EventName(row.EventId) is { Length: > 0 } name)
                edges.Add(new BehaviourEdge(from, name, row.ToStateId));
    }

    private static List<BehaviourVariableInfo> ReadVariables(HkbGraph graph)
    {
        var variables = new List<BehaviourVariableInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var variable in graph.Variables ?? Array.Empty<HkbVariable>())
        {
            if (variable is null || string.IsNullOrWhiteSpace(variable.Name)) continue;
            if (!seen.Add(variable.Name)) continue;
            var (kind, initial) = variable.Kind switch
            {
                HkbVariableType.Bool => ("Bool", variable.Word == 0 ? 0.0 : 1.0),
                HkbVariableType.Int32 => ("Int32", (double)variable.IntValue),
                HkbVariableType.Real => ("Real", variable.RealValue),
                _ => ("Unsupported", 0.0),
            };
            if (!double.IsFinite(initial)) initial = 0;
            variables.Add(new BehaviourVariableInfo(variable.Name, kind, initial));
        }
        return variables;
    }

    private static List<BehaviourTransitionInfo> ReadTransitions(HkbGraph graph, HkbStateMachine machine)
    {
        var transitions = new List<BehaviourTransitionInfo>();
        foreach (var state in graph.StatesOf(machine))
            AddInfo(graph, state.StateId, graph.TransitionsOf(state), transitions);
        AddInfo(graph, ReferenceBehaviourGraph.AnyState, graph.WildcardsOf(machine), transitions);
        return transitions;
    }

    private static void AddInfo(HkbGraph graph, int from, IEnumerable<HkbTransition> rows, List<BehaviourTransitionInfo> transitions)
    {
        foreach (var row in rows)
        {
            string eventName = row.EventId >= 0 && row.EventId < graph.Events.Length ? graph.Events[row.EventId].Name : "";
            string condition = row.ConditionKind == HkbConditionKind.None
                ? ""
                : (row.Condition.Length > 0 ? row.Condition : row.ConditionClass);
            transitions.Add(new BehaviourTransitionInfo(from, row.ToStateId, eventName, condition, DurationOf(graph, row)));
        }
    }

    private static float DurationOf(HkbGraph graph, HkbTransition row)
    {
        if (row.EffectNode < 0) return 0f;
        var effect = graph.EffectOf(row.EffectNode);
        return effect is { Duration: var duration } && float.IsFinite(duration) && duration >= 0 ? duration : 0f;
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
        return path.EndsWith(".hkt", StringComparison.OrdinalIgnoreCase) ? path[..^4] + ReferenceBehaviourGraph.ClipExtension : path;
    }
}
}
