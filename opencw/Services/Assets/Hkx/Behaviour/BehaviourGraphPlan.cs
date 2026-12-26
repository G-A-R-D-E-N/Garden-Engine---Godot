using System;
using System.Collections.Generic;
using System.Linq;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Hkx;

public enum PlanNodeKind { Clip, Blend, Select, Machine, ReferencePose, ExternalBehaviour, Sequence, Shared, Unmapped }

public sealed record PlanClipTrigger(
    float LocalTime,
    int EventId,
    string EventName,
    bool RelativeToEnd,
    bool Acyclic,
    bool IsAnnotation);

public sealed record PlanTimeInterval(int EnterEventId, int ExitEventId, float EnterTime, float ExitTime);

public sealed record PlanLayer(
    int Slot,
    float Weight,
    float FadeInDuration,
    float FadeOutDuration,
    string OnEvent,
    string OffEvent,
    bool HasBoneWeights,
    bool SyncMaster,
    PlanNode Generator);

public sealed record PlanBoneSwitchChild(int Slot, float Weight, bool HasBoneWeights, PlanNode Generator);

public sealed record PlanPoseMatchingRef(int Slot, float Weight, PlanNode Generator);

public sealed class PlanNode
{
    public PlanNodeKind Kind;
    public string Name = "";
    public string Class = "";
    public string AnimationName = "";
    public float Speed = 1f;
    public float StartTime;
    public float CropStart;
    public float CropEnd;
    public float EnforcedDuration;
    public readonly List<PlanClipTrigger> Triggers = new();
    public readonly List<PlanNode> Children = new();
    public PlanMachine? Machine;
    public float Weight = 1f;
    public bool BlendWeightsResolved;
    public bool DynamicBlend;
    public bool Parametric;
    public bool HasBoneWeights;
    public int SyncMasterIndex = -1;
    public float BlendParameter;
    public string ParameterVariable = "";
    public float RawWeight = 1f;
    public string WeightVariable = "";
    public string SelectedIndexVariable = "";
    public string ExternalBehaviourName = "";
    public readonly List<PlanLayer> Layers = new();
    public readonly List<PlanBoneSwitchChild> BoneSwitchChildren = new();
    public readonly List<PlanPoseMatchingRef> PoseMatchingEntries = new();
}

public sealed class PlanState
{
    public int StateId;
    public string Name = "";
    public PlanNode? Generator;
}

public sealed class PlanTransition
{
    public int FromStateId = -1;
    public int ToStateId = -1;
    public bool Wildcard;
    public bool SelfTransition;
    public int Priority;
    public int EventId = -1;
    public string EventName = "";
    public string ConditionClass = "";
    public string ConditionText = "";
    public float Duration;
    public float StartFraction;
    public int BlendCurve;
    public PlanTimeInterval? TriggerInterval;
    public PlanTimeInterval? InitiateInterval;
    public string Unsupported = "";
}

public sealed class PlanMachine
{
    public string Name = "";
    public int StartStateId;
    public int SelfTransitionMode;
    public readonly List<PlanState> States = new();
    public readonly List<PlanTransition> Transitions = new();
}

public sealed class PlanGap
{
    public int Count;
    public string Explanation = "";
}

public sealed class BehaviourPlan
{
    public const string MissingClipGap = "animation-not-in-player";

    public PlanMachine? Root;
    public readonly List<PlanMachine> Machines = new();
    public readonly List<string> EventNames = new();
    public readonly List<string> VariableNames = new();
    public readonly Dictionary<string, string> VariableKinds = new();
    public readonly Dictionary<string, double> InitialValues = new();
    public readonly Dictionary<string, System.Numerics.Vector4> VectorInitialValues = new(StringComparer.Ordinal);
    public readonly Dictionary<string, int> UnmappedGenerators = new();
    public readonly List<string> Warnings = new();
    public int MissingGenerators;
    public int BlendNodes;
    public readonly Dictionary<string, PlanGap> Gaps = new();

    public void NoteGap(string key, string explanation, int n = 1)
    {
        if (!Gaps.TryGetValue(key, out var gap))
        {
            gap = new PlanGap { Explanation = explanation };
            Gaps[key] = gap;
        }
        gap.Count += n;
    }

    public int StateCount => Machines.Sum(m => m.States.Count);
    public int TransitionCount => Machines.Sum(m => m.Transitions.Count);

    public static BehaviourPlan Build(HkbGraph graph)
    {
        var plan = new BehaviourPlan();
        plan.EventNames.AddRange(graph.Events.Select(e => e.Name));
        plan.VariableNames.AddRange(graph.Variables.Select(v => v.Name));
        plan.ReadInitialValues(graph);
        var node = plan.Resolve(graph, graph.RootNode, new HashSet<int>());
        plan.Root = node?.Machine ?? plan.Machines.FirstOrDefault();
        return plan;
    }

    private void ReadInitialValues(HkbGraph graph)
    {
        if (VariableNames.Count == 0) return;
        if (VariableNames.Distinct().Count() != VariableNames.Count)
        { NoteGap("variable-initial-values-unsupported", "source variable tables do not match"); return; }
        foreach (var variable in graph.Variables)
        {
            string kind = variable.Kind switch
            {
                HkbVariableType.Bool => "Bool",
                HkbVariableType.Int32 => "Int32",
                HkbVariableType.Real => "Real",
                HkbVariableType.Vector3 => "Vector3",
                HkbVariableType.Vector4 => "Vector4",
                HkbVariableType.Quaternion => "Quaternion",
                _ => "Unsupported",
            };
            VariableKinds[variable.Name] = kind;
            if (variable.Kind is HkbVariableType.Vector3 or HkbVariableType.Vector4 or HkbVariableType.Quaternion)
            {
                if (variable.Vector is { } vec &&
                    float.IsFinite(vec.X) && float.IsFinite(vec.Y) && float.IsFinite(vec.Z) && float.IsFinite(vec.W))
                {
                    VectorInitialValues[variable.Name] = vec;
                    continue;
                }
                NoteGap("variable-initial-values-unsupported", "source variable type or value needs additional support");
                continue;
            }
            double value = variable.Kind switch
            {
                HkbVariableType.Bool => variable.Word == 0 ? 0.0 : 1.0,
                HkbVariableType.Int32 => variable.IntValue,
                HkbVariableType.Real => variable.RealValue,
                _ => double.NaN,
            };
            if (!double.IsFinite(value))
                NoteGap("variable-initial-values-unsupported", "source variable type or value needs additional support");
            else InitialValues[variable.Name] = value;
        }
    }

    private PlanNode? Resolve(HkbGraph graph, int index, HashSet<int> visited)
    {
        var info = graph.NodeAt(index);
        if (info == null) return null;
        if (!visited.Add(index))
        {
            NoteGap("generator-cycle", "generator references an ancestor in its active branch");
            return new PlanNode { Kind = PlanNodeKind.Shared, Class = info.ClassName, Name = info.Name };
        }
        try { return ResolveBranch(graph, index, info, visited); }
        finally { visited.Remove(index); }
    }

    private static IEnumerable<HkbEdge> EdgesWith(HkbGraph graph, int index, HkbEdgeRole role) =>
        graph.EdgesOf(index).Where(edge => edge.Role == role).OrderBy(edge => edge.Slot);
    private PlanNode ResolveBranch(HkbGraph graph, int index, HkbNode info, HashSet<int> visited)
    {
        var node = new PlanNode { Class = info.ClassName, Name = info.Name };
        switch (info.Kind)
        {
            case HkbNodeKind.Clip:
                var clip = graph.Clips[info.KindIndex];
                node.Kind = PlanNodeKind.Clip;
                node.AnimationName = clip.Animation;
                node.Speed = clip.PlaybackSpeed;
                node.StartTime = clip.StartTime;
                node.CropStart = clip.CropStart;
                node.CropEnd = clip.CropEnd;
                node.EnforcedDuration = clip.EnforcedDuration;
                foreach (var trigger in clip.Triggers)
                {
                    string triggerEvent = trigger.EventId >= 0 && trigger.EventId < EventNames.Count
                        ? EventNames[trigger.EventId]
                        : "";
                    node.Triggers.Add(new PlanClipTrigger(
                        trigger.LocalTime, trigger.EventId, triggerEvent,
                        trigger.RelativeToEndOfClip, trigger.Acyclic, trigger.IsAnnotation));
                }
                if (graph.Bindings.Any(row => row.OwnerKind == HkbOwnerKind.Clip && row.OwnerIndex == info.KindIndex) ||
                    clip.Triggers.Length > 0 || clip.Flags != 0 || clip.CropStart != 0 || clip.CropEnd != 0 ||
                    clip.StartTime != 0 || clip.EnforcedDuration != 0)
                    NoteGap("clip-runtime-unsupported", "clip bindings, triggers, cropping or flags need runtime support");
                return node;
            case HkbNodeKind.ReferencePose:
                node.Kind = PlanNodeKind.ReferencePose;
                return node;
            case HkbNodeKind.BehaviorReference:
                NoteGap("external-behaviour-unsupported", "external behaviour generators require runtime support");
                node.Kind = PlanNodeKind.ExternalBehaviour;
                node.ExternalBehaviourName = info.Name;
                return node;
            case HkbNodeKind.GamebryoSequence:
                NoteGap("sequence-unsupported", "Gamebryo sequence generators require runtime support");
                node.Kind = PlanNodeKind.Sequence;
                return node;
            case HkbNodeKind.StateMachine:
                node.Kind = PlanNodeKind.Machine;
                node.Machine = BuildMachine(graph, graph.StateMachines[info.KindIndex], info.Name, visited);
                return node;
            case HkbNodeKind.Blender:
                node.Kind = PlanNodeKind.Blend;
                var weights = BlendWeights.Of(graph, info.KindIndex);
                if ((uint)info.KindIndex >= (uint)graph.Blenders.Length)
                {
                    NoteGap("blend-runtime-unresolved", "blend references a missing blender");
                    return node;
                }
                var blender = graph.Blenders[info.KindIndex];
                node.BlendWeightsResolved = weights.Resolved;
                node.Parametric = (blender.Flags & BlendWeights.Parametric) != 0;
                node.BlendParameter = blender.BlendParameter;
                node.SyncMasterIndex = blender.IndexOfSyncMasterChild;
                node.ParameterVariable = BoundVariable(graph, HkbOwnerKind.Blender, info.KindIndex, "blendParameter");
                node.DynamicBlend = weights.Supported && !weights.Resolved;
                for (int slot = 0; slot < weights.Children.Count; slot++)
                {
                    int childIndex = blender.FirstChild + slot;
                    var inner = Resolve(graph, weights.Children[slot].GeneratorNode, visited);
                    if (inner == null)
                    { NoteGap("blend-child-missing", "blend child cannot be resolved"); continue; }
                    inner.Weight = weights.Children[slot].Contribution;
                    inner.HasBoneWeights = weights.Children[slot].HasBoneWeights;
                    inner.RawWeight = graph.BlendChildren[childIndex].Weight;
                    inner.WeightVariable = BoundVariable(graph, HkbOwnerKind.BlendChild, childIndex, "weight");
                    node.Children.Add(inner);
                }
                if (node.BlendWeightsResolved || node.DynamicBlend) BlendNodes++;
                else
                {
                    NoteGap("blend-runtime-unresolved", "blend requires runtime bindings, bone masks, or specialized blending flags");
                    NoteBlend(node);
                }
                return node;
            case HkbNodeKind.PoseMatching:
                NoteGap("pose-matching-unsupported", "pose matching requires additional runtime support");
                node.Kind = PlanNodeKind.Blend;
                foreach (var edge in EdgesWith(graph, index, HkbEdgeRole.BlendChild))
                {
                    var inner = Resolve(graph, edge.Child, visited);
                    if (inner == null) continue;
                    inner.Weight = edge.Weight;
                    inner.HasBoneWeights = edge.HasBoneWeights;
                    NoteGap("blend-weight-ignored", "blend weight read from the graph but not applied to the Godot blend tree");
                    node.Children.Add(inner);
                    node.PoseMatchingEntries.Add(new PlanPoseMatchingRef(edge.Slot, edge.Weight, inner));
                }
                NoteBlend(node);
                return node;
            case HkbNodeKind.Selector:
                NoteGap("selector-unsupported", "manual selection requires additional runtime support");
                node.Kind = PlanNodeKind.Select;
                foreach (var edge in EdgesWith(graph, index, HkbEdgeRole.Selected))
                {
                    var inner = Resolve(graph, edge.Child, visited);
                    if (inner != null) node.Children.Add(inner);
                }
                NoteBlend(node);
                return node;
            case HkbNodeKind.Layer:
                NoteGap("layer-unsupported", "layer activation, bone weights and motion selection require runtime support");
                node.Kind = PlanNodeKind.Blend;
                foreach (var edge in EdgesWith(graph, index, HkbEdgeRole.Layer))
                {
                    var inner = Resolve(graph, edge.Child, visited);
                    if (inner == null) continue;
                    inner.Weight = edge.Weight;
                    inner.HasBoneWeights = edge.HasBoneWeights;
                    NoteGap("blend-weight-ignored", "blend weight read from the graph but not applied to the Godot blend tree");
                    node.Children.Add(inner);
                    node.Layers.Add(new PlanLayer(
                        edge.Slot, edge.Weight, 0f, 0f, "", "",
                        edge.HasBoneWeights, edge.Slot == 0, inner));
                }
                NoteBlend(node);
                return node;
            case HkbNodeKind.BoneSwitch:
                NoteGap("generator-wrapper-unsupported", "wrapper behavior is not yet implemented: " + info.ClassName);
                var switchOverrides = new List<PlanBoneSwitchChild>();
                foreach (var edge in EdgesWith(graph, index, HkbEdgeRole.BoneSwitchChild))
                {
                    var overrideNode = Resolve(graph, edge.Child, visited);
                    if (overrideNode == null) continue;
                    overrideNode.Weight = edge.Weight;
                    overrideNode.HasBoneWeights = edge.HasBoneWeights;
                    switchOverrides.Add(new PlanBoneSwitchChild(edge.Slot, edge.Weight, edge.HasBoneWeights, overrideNode));
                }
                var wrappedSwitch = EdgesWith(graph, index, HkbEdgeRole.Wrapped).FirstOrDefault();
                var passedSwitch = wrappedSwitch == null ? null : Resolve(graph, wrappedSwitch.Child, visited);
                if (passedSwitch != null)
                {
                    passedSwitch.BoneSwitchChildren.AddRange(switchOverrides);
                    return passedSwitch;
                }
                node.Kind = PlanNodeKind.Unmapped;
                node.BoneSwitchChildren.AddRange(switchOverrides);
                Count(info.ClassName);
                return node;
            case HkbNodeKind.ModifierGenerator:
            case HkbNodeKind.StateTagging:
            case HkbNodeKind.CyclicBlendTransition:
            case HkbNodeKind.DynamicAnimationTagging:
            case HkbNodeKind.OffsetAnimation:
            case HkbNodeKind.BehaviorGraphSwap:
                NoteGap("generator-wrapper-unsupported", "wrapper behavior is not yet implemented: " + info.ClassName);
                var wrapped = EdgesWith(graph, index, HkbEdgeRole.Wrapped).FirstOrDefault();
                var passed = wrapped == null ? null : Resolve(graph, wrapped.Child, visited);
                if (passed != null) return passed;
                node.Kind = PlanNodeKind.Unmapped;
                Count(info.ClassName);
                return node;
        }
        node.Kind = PlanNodeKind.Unmapped;
        Count(info.ClassName);
        return node;
    }

    private void NoteBlend(PlanNode node)
    {
        BlendNodes++;
        if (node.Children.Count > 1)
        {
            int unwired = node.Children.Count - 1;
            NoteGap("blend-branch-not-wired",
                    "branch built but not connected to the blend tree output, so it never plays", unwired);
            if (Warnings.Count < 40)
                Warnings.Add($"blend '{node.Name}' ({node.Class}) has {node.Children.Count} branches; " +
                             $"{unwired} will not be connected to the output");
        }
    }

    private void Count(string cls)
    {
        UnmappedGenerators.TryGetValue(cls, out int n);
        UnmappedGenerators[cls] = n + 1;
        NoteGap("generator-unmapped", "generator class with no mapping, replaced by a placeholder node");
        if (n == 0) Warnings.Add($"unmapped generator class: {cls}");
    }

    private string BoundVariable(HkbGraph graph, HkbOwnerKind kind, int owner, string member)
    {
        foreach (var row in graph.Bindings.Where(row => row.OwnerKind == kind && row.OwnerIndex == owner && row.MemberPath == member))
        {
            string? name = graph.VariableName(row.VariableIndex);
            if (row.BindingType != 0 || row.BitIndex != -1 || name == null)
            { NoteGap("variable-binding-unsupported", "binding requires an unavailable variable or character property"); return ""; }
            return name;
        }
        return "";
    }

    private PlanMachine BuildMachine(HkbGraph graph, HkbStateMachine source, string name, HashSet<int> visited)
    {
        var machine = new PlanMachine
        {
            Name = name,
            StartStateId = source.StartStateId,
            SelfTransitionMode = source.SelfTransitionMode,
        };
        Machines.Add(machine);
        foreach (var info in graph.StatesOf(source))
        {
            if (info.GeneratorNode < 0)
            {
                MissingGenerators++;
                NoteGap("generator-reference-unresolved", "state's generator reference did not resolve to an object");
                if (MissingGenerators <= 5)
                    Warnings.Add($"state '{info.Name}' in '{machine.Name}' has no resolvable generator");
            }
            var state = new PlanState
            {
                StateId = info.StateId,
                Name = info.Name,
                Generator = Resolve(graph, info.GeneratorNode, visited),
            };
            machine.States.Add(state);
            AddTransitions(graph, machine, graph.TransitionsOf(info), state.StateId, false);
        }
        AddTransitions(graph, machine, graph.WildcardsOf(source), -1, true);
        return machine;
    }

    // Invariant: only TransitionInfo flag bits 1024 and 2048 (any-state wildcard markers) are tolerated, and only on wildcard-list rows; see CodeNotes:Garden Engine/history/docs/code-notes/opencw.md.
    private const uint WildcardFlags = 0x400 | 0x800;

    private void AddTransitions(HkbGraph graph, PlanMachine machine, IEnumerable<HkbTransition> rows, int fromStateId, bool wildcard)
    {
        foreach (var row in rows)
        {
            var t = new PlanTransition
            {
                FromStateId = fromStateId,
                Wildcard = wildcard,
                SelfTransition = !wildcard && row.ToStateId == fromStateId,
                Priority = row.Priority,
                ToStateId = row.ToStateId,
                EventId = row.EventId,
                TriggerInterval = HasInterval(row.TriggerInterval)
                    ? new PlanTimeInterval(row.TriggerInterval.EnterEventId, row.TriggerInterval.ExitEventId,
                        row.TriggerInterval.EnterTime, row.TriggerInterval.ExitTime)
                    : null,
                InitiateInterval = HasInterval(row.InitiateInterval)
                    ? new PlanTimeInterval(row.InitiateInterval.EnterEventId, row.InitiateInterval.ExitEventId,
                        row.InitiateInterval.EnterTime, row.InitiateInterval.ExitTime)
                    : null,
            };
            uint tolerated = wildcard ? WildcardFlags : 0;
            if ((row.Flags & ~tolerated) != 0 || row.FromNestedStateId != -1 || row.ToNestedStateId != -1)
                t.Unsupported = "Transition flags or nested state targets require additional support";
            if (t.EventId >= 0 && t.EventId < EventNames.Count) t.EventName = EventNames[t.EventId];
            else if (t.EventId != -1) t.Unsupported = "Unresolved transition event";
            if (row.ConditionKind != HkbConditionKind.None)
            {
                t.ConditionClass = row.ConditionClass;
                t.ConditionText = row.Condition.Length > 0 ? row.Condition : row.ConditionClass;
            }
            HkbEffect? effect = null;
            if (row.EffectNode >= 0)
            {
                effect = graph.EffectOf(row.EffectNode);
                if (effect == null || effect.Flags != 0 || effect.EndMode != 0 || !float.IsFinite(effect.Duration) || effect.Duration < 0)
                    t.Unsupported = "Source transition effect requires verified runtime support";
                else
                {
                    t.Duration = effect.Duration;
                    t.StartFraction = effect.StartFraction;
                    t.BlendCurve = effect.BlendCurve;
                }
            }
            if (t.Unsupported.Length == 0 && effect != null && (effect.StartFraction != 0 || effect.BlendCurve != 0))
                NoteGap("transition-effect-shape-ignored", "effect start fraction and blend curve are read but not replayed");
            machine.Transitions.Add(t);
        }
    }

    private static bool HasInterval(HkbTimeInterval interval) =>
        interval.EnterEventId != -1 || interval.ExitEventId != -1 ||
        interval.EnterTime != 0f || interval.ExitTime != 0f;
}
