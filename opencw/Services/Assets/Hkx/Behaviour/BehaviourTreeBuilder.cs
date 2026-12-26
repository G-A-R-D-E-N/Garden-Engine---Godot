using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;
using OpenCommonwealth.Core.Hkx;

namespace OpenCommonwealth.Services.Hkx;

public sealed class BehaviourConverterDegradedException : Exception
{
    public BehaviourConverterDegradedException(string message) : base(message) { }
}

public static class BehaviourTreeBuilder
{
    public static BehaviourPlan PlanFromHkx(string hkxPath)
    {
        try
        {
            var file = Radicle.Interop.HkxFile.FromBytes(LooseAssetBytes.ReadFile(hkxPath, (ulong)InputFilePolicy.MaximumHkxBytes));
            var plan = BehaviourPlan.Build(file.Behavior
                ?? throw new InvalidDataException(file.BehaviorError ?? "The file holds no behavior graph."));
            if (plan.Root == null)
                throw new InvalidDataException("No supported root state machine was found.");
            return plan;
        }
        catch (Exception ex)
        {
            throw new BehaviourConverterDegradedException(
                $"Could not read behavior '{Path.GetFileName(hkxPath)}': {ex.Message.Split('\n')[0]}");
        }
    }

    public static AnimationTree? Build(BehaviourPlan plan, AnimationPlayer animPlayer)
    {
        if (plan.Root == null) return null;

        var tree = new AnimationTree
        {
            Name = "AnimationTree",
            AnimPlayer = new NodePath("../" + animPlayer.Name),
            Active = true,
        };

        var names = animPlayer.GetAnimationList();
        var built = new HashSet<PlanMachine>();
        var parameters = new Dictionary<string, float>();
        var runtime = new BehaviourRuntimeData
        {
            Variables = plan.VariableNames.ToList(), Events = plan.EventNames.ToList(),
            InitialValues = new Dictionary<string, double>(plan.InitialValues),
            VectorInitialValues = plan.VectorInitialValues.ToDictionary(
                pair => pair.Key,
                pair => new[] { pair.Value.X, pair.Value.Y, pair.Value.Z, pair.Value.W },
                StringComparer.Ordinal),
            VariableKinds = KindsByName(plan),
        };
        runtime.MachineClips = BuildMachineClips(plan);
        tree.TreeRoot = BuildMachine(plan, plan.Root, names, built, "parameters/", parameters, runtime);
        foreach (var (path, value) in parameters) tree.Set(path, value);
        runtime.Gaps.AddRange(plan.Gaps.Keys);
        tree.SetMeta(BehaviourRuntime.Metadata, JsonSerializer.Serialize(runtime));

        Report(plan);
        return tree;
    }

    private static List<string> KindsByName(BehaviourPlan plan)
    {
        var kinds = new List<string>(plan.VariableNames.Count);
        foreach (string name in plan.VariableNames)
        {
            if (plan.VariableKinds.TryGetValue(name, out var kind))
            {
                kinds.Add(kind);
                continue;
            }
            plan.NoteGap("variable-kind-unknown", "a behaviour variable has no declared kind, so it is read as Real");
            kinds.Add("Real");
        }
        return kinds;
    }

    private static List<string> BuildMachineClips(BehaviourPlan plan)
    {
        var clipsByIndex = new Dictionary<int, string>();
        for (int m = 0; m < plan.Machines.Count; m++)
            foreach (var state in plan.Machines[m].States)
                if (state.StateId >= 0 && state.StateId < 100000)
                    clipsByIndex[m * 100000 + state.StateId] = ClipName(state);
        if (clipsByIndex.Count == 0) return new List<string>();
        var clips = new List<string>();
        for (int i = 0; i <= clipsByIndex.Keys.Max(); i++)
            clips.Add(clipsByIndex.GetValueOrDefault(i, ""));
        return clips;
    }

    private static string ClipName(PlanState state)
    {
        var node = state.Generator;
        while (node != null && node.Kind != PlanNodeKind.Clip && node.Kind != PlanNodeKind.Sequence)
            node = node.Children.FirstOrDefault();
        return node?.AnimationName ?? "";
    }

    private static void Report(BehaviourPlan plan)
    {
        foreach (var w in plan.Warnings.Take(20))
            GD.PushWarning("behaviour detail: " + w);

        foreach (var kv in plan.UnmappedGenerators)
            GD.PushWarning($"behaviour detail: {kv.Value} object(s) of unmapped class {kv.Key}");

        foreach (var gap in plan.Gaps.OrderByDescending(g => g.Value.Count))
            GD.PushWarning($"behaviour gap [{gap.Key}] x{gap.Value.Count}: {gap.Value.Explanation}");
    }

    private static AnimationNodeStateMachine BuildMachine(BehaviourPlan plan, PlanMachine machine,
                                                          string[] names, HashSet<PlanMachine> built,
                                                          string path, Dictionary<string, float> parameters, BehaviourRuntimeData runtime)
    {
        var sm = new AnimationNodeStateMachine();
        if (!built.Add(machine))
        { runtime.Gaps.Add("Repeated state machine instance"); return sm; }

        var nameOfState = new Dictionary<int, string>();

        foreach (var state in machine.States)
        {
            string label = Unique(sm, string.IsNullOrEmpty(state.Name) ? $"State_{state.StateId}" : state.Name);
            var node = BuildNode(plan, state.Generator, names, built, path + label + "/", parameters, runtime) ?? new AnimationNodeAnimation();
            sm.AddNode(label, node);
            nameOfState[state.StateId] = label;
        }

        var edges = new List<RuntimeEdge>();
        foreach (var t in machine.Transitions)
        {
            if (t.Unsupported.Length > 0 || t.ConditionClass is not ("" or "hkbExpressionCondition"))
            { runtime.Gaps.Add(t.Unsupported.Length > 0 ? t.Unsupported : "Unsupported condition class " + t.ConditionClass); continue; }
            if (!nameOfState.TryGetValue(t.ToStateId, out var to))
            {
                plan.NoteGap("transition-target-unresolved",
                             "transition points at a state id that is not in this state machine");
                continue;
            }

            var sources = t.Wildcard ? nameOfState.Keys.ToArray() : new[] { t.FromStateId };
            foreach (int source in sources)
            {
                if (!nameOfState.TryGetValue(source, out var from))
                { plan.NoteGap("transition-source-unresolved", "transition source state is missing"); continue; }
                if (from == to)
                {
                    if (!t.Wildcard)
                    {
                        if (machine.SelfTransitionMode != 0)
                        {
                            edges.Add(new RuntimeEdge(source, t.ToStateId, 0, path + "conditions/self_" + edges.Count,
                                t.EventName, t.ConditionText, t.Duration, t.Priority, t.StartFraction, t.BlendCurve,
                                SelfTransition: true,
                                TriggerEnter: t.TriggerInterval?.EnterTime ?? 0f,
                                TriggerExit: t.TriggerInterval?.ExitTime ?? 0f,
                                InitiateEnter: t.InitiateInterval?.EnterTime ?? 0f,
                                InitiateExit: t.InitiateInterval?.ExitTime ?? 0f));
                        }
                        runtime.Gaps.Add("Self transition requires explicit replay support");
                    }
                    continue;
                }
                if (!sm.HasTransition(from, to))
                    sm.AddTransition(from, to, new AnimationNodeStateMachineTransition
                    {
                        XfadeTime = t.Duration,
                        Priority = t.Priority,
                        SwitchMode = AnimationNodeStateMachineTransition.SwitchModeEnum.Immediate,
                        AdvanceMode = AnimationNodeStateMachineTransition.AdvanceModeEnum.Auto,
                        AdvanceCondition = "edge_" + sm.GetTransitionCount(),
                    });
                int index = Enumerable.Range(0, sm.GetTransitionCount()).First(i => sm.GetTransitionFrom(i) == from && sm.GetTransitionTo(i) == to);
                var link = sm.GetTransition(index);
                edges.Add(new RuntimeEdge(source, t.ToStateId, index, path + "conditions/" + link.AdvanceCondition,
                    t.EventName, t.ConditionText, t.Duration, t.Priority, t.StartFraction, t.BlendCurve,
                    SelfTransition: false,
                    TriggerEnter: t.TriggerInterval?.EnterTime ?? 0f,
                    TriggerExit: t.TriggerInterval?.ExitTime ?? 0f,
                    InitiateEnter: t.InitiateInterval?.EnterTime ?? 0f,
                    InitiateExit: t.InitiateInterval?.ExitTime ?? 0f));
            }
        }
        runtime.Machines.Add(new RuntimeMachine(path, nameOfState, edges));

        if (nameOfState.TryGetValue(machine.StartStateId, out var start) && !sm.HasTransition("Start", start))
            sm.AddTransition("Start", start, new AnimationNodeStateMachineTransition
            { AdvanceMode = AnimationNodeStateMachineTransition.AdvanceModeEnum.Auto });
        else runtime.Gaps.Add("Missing initial state");

        built.Remove(machine);

        return sm;
    }

    private static AnimationNode? BuildNode(BehaviourPlan plan, PlanNode? node,
                                            string[] names, HashSet<PlanMachine> built,
                                            string path, Dictionary<string, float> parameters, BehaviourRuntimeData runtime)
    {
        if (node == null) { runtime.Gaps.Add("Missing generator"); return null; }

        if (node.BoneSwitchChildren.Count > 0)
        {
            runtime.BoneSwitches.Add(new RuntimeBoneSwitch(
                path,
                node.BoneSwitchChildren.Select(c => new RuntimeBoneSwitchOverride(c.Slot, c.Weight, c.HasBoneWeights)).ToArray()));
        }

        if (node.Kind == PlanNodeKind.Clip)
        {
            var anim = new AnimationNodeAnimation();
            anim.Animation = ResolveAnimation(plan, node.AnimationName, names);
            bool hasMetadata = node.Speed != 1f || node.CropStart != 0f || node.CropEnd != 0f ||
                               node.StartTime != 0f || node.EnforcedDuration != 0f || node.Triggers.Count > 0;
            if (hasMetadata)
            {
                runtime.Clips.Add(new RuntimeClip(
                    path, anim.Animation, node.Speed, node.StartTime, node.CropStart, node.CropEnd,
                    node.EnforcedDuration,
                    node.Triggers.Select(t => new RuntimeClipTrigger(
                        t.LocalTime, t.EventName, t.RelativeToEnd, t.Acyclic, t.IsAnnotation)).ToArray()));
            }
            if (node.Speed != 1f)
            {
                runtime.Gaps.Add("Clip playback speed is unsupported");
                var speedTree = new AnimationNodeBlendTree();
                speedTree.AddNode("clip", anim);
                speedTree.AddNode("scale", new AnimationNodeTimeScale());
                speedTree.ConnectNode("scale", 0, "clip");
                speedTree.ConnectNode("output", 0, "scale");
                parameters[path + "scale/scale"] = node.Speed;
                return speedTree;
            }
            return anim;
        }
        if (node.Kind == PlanNodeKind.Machine)
            return node.Machine != null
                ? BuildMachine(plan, node.Machine, names, built, path, parameters, runtime)
                : new AnimationNodeAnimation();
        if (node.Kind == PlanNodeKind.Blend || node.Kind == PlanNodeKind.Select)
        {
                var blend = new AnimationNodeBlendTree();
                if (node.Kind == PlanNodeKind.Select && node.Children.Count > 0)
                {
                    runtime.Selectors.Add(new RuntimeSelector(path, node.SelectedIndexVariable, 0, 0f, node.Children.Count));
                    string output = "";
                    int childIndex = 0;
                    foreach (var child in node.Children)
                    {
                        string label = "Child_" + childIndex;
                        var inner = BuildNode(plan, child, names, built, path + label + "/", parameters, runtime);
                        if (inner == null) continue;
                        blend.AddNode(label, inner);
                        if (output.Length == 0) output = label;
                        else
                        {
                            string mixer = "Mix_" + childIndex;
                            blend.AddNode(mixer, new AnimationNodeBlend2());
                            blend.ConnectNode(mixer, 0, output);
                            blend.ConnectNode(mixer, 1, label);
                            parameters[path + mixer + "/blend_amount"] = 0f;
                            output = mixer;
                        }
                        childIndex++;
                    }
                    if (output.Length > 0) blend.ConnectNode("output", 0, output);
                    return blend;
                }
                if (node.Layers.Count > 0)
                {
                    runtime.Layers.AddRange(node.Layers.Select(layer => new RuntimeLayer(
                        path, layer.Slot, layer.Weight, layer.FadeInDuration, layer.FadeOutDuration,
                        layer.OnEvent, layer.OffEvent, layer.HasBoneWeights, layer.SyncMaster)));
                }
                if (node.BlendWeightsResolved || node.DynamicBlend)
                {
                    if (node.DynamicBlend)
                        runtime.Blends.Add(new RuntimeBlend(path, node.Children.Select(child => child.RawWeight).ToArray(),
                            node.Children.Select(child => child.WeightVariable).ToArray(), node.Parametric,
                            node.ParameterVariable, node.BlendParameter,
                            node.Children.Select(child => child.HasBoneWeights).ToArray()));
                    string output = "";
                    float total = 0;
                    int childIndex = 0;
                    foreach (var child in node.Children)
                    {
                        string label = "Child_" + childIndex;
                        var inner = BuildNode(plan, child, names, built, path + label + "/", parameters, runtime);
                        if (inner == null) continue;
                        blend.AddNode(label, inner);
                        total += child.Weight;
                        if (output.Length == 0) output = label;
                        else
                        {
                            string mixer = "Mix_" + childIndex;
                            blend.AddNode(mixer, new AnimationNodeBlend2());
                            blend.ConnectNode(mixer, 0, output);
                            blend.ConnectNode(mixer, 1, label);
                            parameters[path + mixer + "/blend_amount"] = total > 0 ? child.Weight / total : 0;
                            output = mixer;
                        }
                        childIndex++;
                    }
                    if (output.Length > 0) blend.ConnectNode("output", 0, output);
                    else plan.NoteGap("blend-zero-weight", "blend has no positive static contribution");
                    return blend;
                }
                runtime.Gaps.Add("Unresolved blend or selector");
                int i = 0;
                foreach (var child in node.Children)
                {
                    string label = Unique(blend, string.IsNullOrEmpty(child.Name) ? $"Child_{i}" : child.Name);
                    var inner = BuildNode(plan, child, names, built, path + label + "/", parameters, runtime);
                    if (inner == null) continue;
                    blend.AddNode(label, inner);
                    if (i == 0) blend.ConnectNode("output", 0, label);
                    i++;
                }
            return blend;
        }
        runtime.Gaps.Add("Unsupported generator: " + node.Kind);
        return new AnimationNodeAnimation();
    }

    internal static string ResolveAnimation(BehaviourPlan plan, string animationName, string[] names)
    {
        if (string.IsNullOrEmpty(animationName))
        { plan.NoteGap("animation-name-empty", "clip has no animation name"); return ""; }
        string stem = Path.GetFileNameWithoutExtension(animationName.Replace('\\', '/'));
        if (AnimLibraryNames.Resolve(animationName, names) is { } found) return found;
        plan.NoteGap(BehaviourPlan.MissingClipGap,
                     "clip names an animation that is not loaded on the AnimationPlayer");
        return stem;
    }

    private static string Unique(AnimationNodeStateMachine sm, string wanted)
    {
        string name = wanted;
        int n = 1;
        while (sm.HasNode(name)) name = $"{wanted}_{n++}";
        return name;
    }

    private static string Unique(AnimationNodeBlendTree tree, string wanted)
    {
        string name = wanted;
        int n = 1;
        while (tree.HasNode(name)) name = $"{wanted}_{n++}";
        return name;
    }
}
