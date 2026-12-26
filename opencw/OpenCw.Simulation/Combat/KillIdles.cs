namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;
using global::OpenCommonwealth.Services.Conditions;
using global::OpenCommonwealth.Services.Ui.Records;
using global::Radicle.Interop;

public sealed record KillIdle(string Key, string? Parent, string? Previous, string? Graph, string? Event, IReadOnlyList<RecordCondition>? Conditions);

public static class KillIdles
{
    public const string RootActionEditorId = "ActionRightSyncAttack";

    public const ushort ShouldAttackKill = 678;

    public static string? RootAction(IRecordReader reader) =>
        reader.Winners("AACT").FirstOrDefault(id => string.Equals(reader.EditorId(id), RootActionEditorId, StringComparison.OrdinalIgnoreCase));

    public static string FolderOf(string graph)
    {
        var path = graph.Replace('\\', '/').Trim('/').ToLowerInvariant();
        if (!path.StartsWith("meshes/", StringComparison.Ordinal)) path = "meshes/" + path;
        return path[..path.LastIndexOf('/')];
    }

    public static KillIdle? Select(
        IReadOnlyList<KillIdle> idles,
        string rootAction,
        string behaviorsFolder,
        Func<RecordCondition, double?> valueOf,
        Func<FormKey, double?> globalOf,
        Func<KillIdle, bool> playable) =>
        SelectCore(idles, rootAction, behaviorsFolder, targetBehaviorsFolder: null, requireKillGate: true, valueOf, globalOf, playable);

    public static KillIdle? SelectCrossSpecies(
        IReadOnlyList<KillIdle> idles,
        string rootAction,
        string attackerBehaviorsFolder,
        string? targetBehaviorsFolder,
        bool requireKillGate,
        Func<RecordCondition, double?> valueOf,
        Func<FormKey, double?> globalOf,
        Func<KillIdle, bool> playable) =>
        SelectCore(idles, rootAction, attackerBehaviorsFolder, targetBehaviorsFolder, requireKillGate, valueOf, globalOf, playable);

    private static KillIdle? SelectCore(
        IReadOnlyList<KillIdle> idles,
        string rootAction,
        string behaviorsFolder,
        string? targetBehaviorsFolder,
        bool requireKillGate,
        Func<RecordCondition, double?> valueOf,
        Func<FormKey, double?> globalOf,
        Func<KillIdle, bool> playable)
    {
        var children = idles.Where(idle => idle.Parent is not null).ToLookup(idle => idle.Parent!, StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return Walk(rootAction, !requireKillGate);

        KillIdle? Walk(string parent, bool kill)
        {
            foreach (var idle in Ordered(children[parent]))
            {
                if (!visited.Add(idle.Key)) continue;
                if (idle.Graph is not { Length: > 0 } graph) continue;
                var idleFolder = FolderOf(graph);
                bool matchesAttacker = idleFolder.Equals(behaviorsFolder, StringComparison.OrdinalIgnoreCase);
                bool matchesTarget = targetBehaviorsFolder is not null && idleFolder.Equals(targetBehaviorsFolder, StringComparison.OrdinalIgnoreCase);
                if (!matchesAttacker && !matchesTarget) continue;
                if (!Passes(idle, valueOf, globalOf)) continue;
                var hasKillGate = idle.Conditions!.Any(condition => condition.Row.Function == ShouldAttackKill);
                var gated = kill || hasKillGate;
                if (children.Contains(idle.Key))
                {
                    if (Walk(idle.Key, gated) is { } found) return found;
                }
                else if (gated && !string.IsNullOrWhiteSpace(idle.Event) && playable(idle)) return idle;
            }
            return null;
        }
    }

    private static IEnumerable<KillIdle> Ordered(IEnumerable<KillIdle> siblings)
    {
        var list = siblings.ToList();
        var keys = list.Select(idle => idle.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var next = list.Where(idle => idle.Previous is not null).ToLookup(idle => idle.Previous!, StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<KillIdle>(list.Where(idle => idle.Previous is null || !keys.Contains(idle.Previous)).Reverse());
        var seen = new HashSet<KillIdle>(ReferenceEqualityComparer.Instance);
        while (pending.TryPop(out var idle))
        {
            if (!seen.Add(idle)) continue;
            yield return idle;
            foreach (var follower in next[idle.Key].Reverse()) pending.Push(follower);
        }
        foreach (var idle in list.Where(idle => !seen.Contains(idle))) yield return idle;
    }

    private static bool Passes(KillIdle idle, Func<RecordCondition, double?> valueOf, Func<FormKey, double?> globalOf)
    {
        if (idle.Conditions is not { } conditions) return false;
        if (conditions.Count == 0) return true;
        var rules = new CtdaRule[conditions.Count];
        var inputs = new CtdaInput[rules.Length];
        for (var i = 0; i < rules.Length; i++)
        {
            var condition = conditions[i];
            var row = condition.Row;
            rules[i] = new CtdaRule(row.FlagsByte, row.ComparisonRaw, row.Function, row.RunOn, row.Reference);
            inputs[i] = CtdaEvaluator.Input(rules[i], valueOf(condition), () => condition.Global is { } global ? globalOf(global) : null);
        }
        return CtdaEvaluator.Evaluate(rules, inputs).Verdict == CtdaVerdict.True;
    }
}

public static class GetUpClips
{
    public static IEnumerable<string> In(HkbGraph graph)
    {
        for (var index = 0; index < graph.Nodes.Length; index++)
        {
            if (graph.Nodes[index].Kind != HkbNodeKind.PoseMatching) continue;
            foreach (var edge in graph.EdgesOf(index))
                if (edge.Role == HkbEdgeRole.BlendChild && ClipUnder(graph, edge.Child) is { } clip)
                    yield return clip;
        }
    }

    private static string? ClipUnder(HkbGraph graph, int index)
    {
        for (var hops = 0; hops < graph.Nodes.Length && graph.NodeAt(index) is { } node; hops++)
        {
            if (node.Kind == HkbNodeKind.Clip) return graph.Clips[node.KindIndex].Animation is { Length: > 0 } animation ? animation : null;
            index = graph.EdgesOf(index).FirstOrDefault(edge => edge.Role == HkbEdgeRole.Wrapped)?.Child ?? -1;
        }
        return null;
    }
}

public static class KillClipResolver
{
    private static readonly string[] AttackerSuffixes = ["_AttackerLead", "_Lead", "_Attacker", "_Killer"];

    public static (string Attacker, string Victim)? Resolve(HkbGraph graph, string animationEvent)
    {
        var id = Array.FindIndex(graph.Events, e => string.Equals(e.Name, animationEvent, StringComparison.OrdinalIgnoreCase));
        if (id < 0) return null;
        foreach (var machine in graph.StateMachines)
        {
            var states = graph.States.Skip(machine.FirstState).Take(machine.StateCount).ToList();
            foreach (var transition in graph.Transitions.Skip(machine.FirstWildcard).Take(machine.WildcardCount))
            {
                if (transition.EventId != id || states.Find(s => s.StateId == transition.ToStateId) is not { } attacker) continue;
                var suffix = AttackerSuffixes.FirstOrDefault(s => attacker.Name.EndsWith(s, StringComparison.OrdinalIgnoreCase));
                if (suffix is null) continue;
                var victimName = attacker.Name[..^suffix.Length] + "_Victim";
                var victim = states.Find(s => s.Name.Equals(victimName, StringComparison.OrdinalIgnoreCase));
                if (victim is null || ClipOf(graph, attacker) is not { } attackerClip || ClipOf(graph, victim) is not { } victimClip) continue;
                return (attackerClip, victimClip);
            }
        }
        return null;
    }

    public static string EntryOf(string behaviorsFolder, string clip)
    {
        var root = behaviorsFolder[..behaviorsFolder.LastIndexOf('/')];
        var path = clip.Replace('\\', '/').ToLowerInvariant();
        return root + "/" + (path.EndsWith(".hkt", StringComparison.Ordinal) ? path[..^4] + ".hkx" : path);
    }

    private static string? ClipOf(HkbGraph graph, HkbState state)
    {
        if (state.GeneratorNode < 0 || state.GeneratorNode >= graph.Nodes.Length) return null;
        var node = graph.Nodes[state.GeneratorNode];
        return node.Kind == HkbNodeKind.Clip && graph.Clips[node.KindIndex].Animation is { Length: > 0 } animation ? animation : null;
    }
}
}
