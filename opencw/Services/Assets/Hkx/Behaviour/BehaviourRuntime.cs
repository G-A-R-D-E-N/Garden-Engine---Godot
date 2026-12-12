using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Godot;

namespace OpenCommonwealth.Services.Hkx;

public sealed class BehaviourRuntimeData
{
    public int Version { get; set; } = 1;
    public List<string> Variables { get; set; } = new();
    public Dictionary<string, double> InitialValues { get; set; } = new();
    public List<string> Events { get; set; } = new();
    public List<RuntimeMachine> Machines { get; set; } = new();
    public List<RuntimeBlend> Blends { get; set; } = new();
    public List<string> Gaps { get; set; } = new();
}

public sealed record RuntimeMachine(string Path, Dictionary<int, string> States, List<RuntimeEdge> Edges);
public sealed record RuntimeEdge(int From, int To, int Index, string Parameter, string Event, string Condition, float Duration);
public sealed record RuntimeBlend(string Path, float[] Weights, string[] Variables, bool Parametric, string ParameterVariable, float Parameter);

public sealed partial class BehaviourRuntime : Node
{
    internal const string Metadata = "behavior_runtime";
    private static readonly Regex Condition = new(@"^\s*(!?)([A-Za-z_]\w*)\s*(?:(==|!=|<=|>=|<|>)\s*(-?\d+(?:\.\d+)?))?\s*$");
    private BehaviourRuntimeData _data = null!;
    private Dictionary<string, double> _variables = null!;
    private readonly HashSet<string> _events = new(StringComparer.Ordinal);
    public AnimationTree Tree { get; private set; } = null!;
    public Vector3 RootMotionPosition { get; private set; }
    public Quaternion RootMotionRotation { get; private set; } = Quaternion.Identity;
    public string Failure { get; private set; } = "";
    public event Action<string>? AnimationEvent;

    private void Initialise(AnimationTree tree, BehaviourRuntimeData data)
    {
        Tree = tree;
        _data = data;
        _variables = data.Variables.Distinct().ToDictionary(name => name, name => data.InitialValues.GetValueOrDefault(name), StringComparer.Ordinal);
        ValidateGraphMetadata(tree, data);
        tree.CallbackModeProcess = AnimationMixer.AnimationCallbackModeProcess.Manual;
        tree.RootMotionTrack = new NodePath("Skeleton3D:Root");
        tree.CallbackModeMethod = AnimationMixer.AnimationCallbackModeMethod.Immediate;
        var root = tree.GetNode(tree.RootNode);
        BindBehaviorEvents(tree, root);
    }

    private void ValidateGraphMetadata(AnimationTree tree, BehaviourRuntimeData data)
    {
        foreach (var machine in data.Machines)
        {
            if (Playback(machine) == null) throw new InvalidOperationException("Saved machine playback is missing");
            var graph = FindMachine(machine.Path);
            if (machine.States.Values.Any(name => !graph.HasNode(name)))
                throw new InvalidOperationException("Saved machine states do not match runtime metadata");
            foreach (var edge in machine.Edges)
            {
                using var paramValue = tree.Get(edge.Parameter);
                if (edge.Index >= graph.GetTransitionCount() || graph.GetTransitionFrom(edge.Index) != machine.States[edge.From] ||
                    graph.GetTransitionTo(edge.Index) != machine.States[edge.To] || paramValue.VariantType != Variant.Type.Bool)
                    throw new InvalidOperationException("Saved transition does not match runtime metadata");
            }
        }
        foreach (var blend in data.Blends)
            for (int i = 1; i < blend.Weights.Length; i++)
            {
                using var mixValue = tree.Get(blend.Path + "Mix_" + i + "/blend_amount");
                if (mixValue.VariantType != Variant.Type.Float)
                    throw new InvalidOperationException("Saved blend does not match runtime metadata");
            }
    }

    private void BindBehaviorEvents(AnimationTree tree, Node root)
    {
        foreach (var name in tree.GetAnimationLibraryList())
        {
            var source = tree.GetAnimationLibrary(name);
            var library = new AnimationLibrary();
            foreach (var animationName in source.GetAnimationList())
            {
                var clip = (Animation)source.GetAnimation(animationName).Duplicate();
                if (clip.HasMeta("behavior_events"))
                {
                    int track = clip.AddTrack(Animation.TrackType.Method);
                    clip.TrackSetPath(track, root.GetPathTo(this));
                    using var eventsVar = clip.GetMeta("behavior_events");
                    using var eventsArray = eventsVar.AsGodotArray();
                    for (int i = 0; i < eventsArray.Count; i++)
                    {
                        using var item = eventsArray[i];
                        using var annotation = item.AsGodotDictionary();
                        using var timeVar = annotation["time"];
                        using var nameVar = annotation["name"];
                        string eventName = nameVar.AsString();
                        using var argsArray = new Godot.Collections.Array { eventName };
                        using var keyDict = new Godot.Collections.Dictionary
                        {
                            ["method"] = nameof(DispatchAnimationEvent),
                            ["args"] = argsArray,
                        };
                        clip.TrackInsertKey(track, timeVar.AsDouble(), keyDict);
                    }
                }
                library.AddAnimation(animationName, clip);
            }
            tree.RemoveAnimationLibrary(name);
            tree.AddAnimationLibrary(name, library);
        }
    }

    public static BehaviourRuntime? Attach(AnimationTree tree, out string reason)
    {
        reason = "Missing runtime metadata; reimport the graph";
        if (!tree.HasMeta(Metadata)) return null;
        BehaviourRuntimeData? data;
        try
        {
            using var metaVar = tree.GetMeta(Metadata);
            data = JsonSerializer.Deserialize<BehaviourRuntimeData>(metaVar.AsString());
        }
        catch (JsonException) { reason = "Invalid behavior metadata"; return null; }
        if (data == null || data.Version != 1) { reason = "Unsupported behavior metadata version"; return null; }
        if (!ValidData(data)) { reason = "Invalid behavior metadata structure"; return null; }
        if (data.Gaps.Count > 0) { reason = string.Join("; ", data.Gaps); return null; }
        foreach (var edge in data.Machines.SelectMany(machine => machine.Edges))
        {
            var match = Condition.Match(edge.Condition);
            if (edge.Condition.Length > 0 && (!match.Success || !data.Variables.Contains(match.Groups[2].Value)))
            { reason = "Unsupported condition: " + edge.Condition; return null; }
        }
        var parent = tree.GetParent();
        if (parent == null) { reason = "Animation tree has no parent"; return null; }
        reason = "";
        var runtime = new BehaviourRuntime { Name = "BehaviourRuntime" };
        try
        {
            parent.AddChild(runtime);
            runtime.Initialise(tree, data);
        }
        catch (Exception error)
        {
            reason = "Cannot initialise behavior runtime: " + error.Message;
            tree.Active = false;
            runtime.Free();
            return null;
        }
        return runtime;
    }

    private static bool ValidData(BehaviourRuntimeData data)
    {
        if (data.Variables == null || data.Events == null || data.Machines == null || data.Blends == null || data.Gaps == null ||
            data.Machines.Count == 0 || data.Variables.Any(string.IsNullOrWhiteSpace) || data.Events.Any(string.IsNullOrWhiteSpace)) return false;
        if (data.InitialValues == null || data.InitialValues.Any(pair => !data.Variables.Contains(pair.Key) || !double.IsFinite(pair.Value))) return false;
        foreach (var machine in data.Machines)
        {
            if (machine == null || machine.Path == null || !machine.Path.StartsWith("parameters/", StringComparison.Ordinal) ||
                machine.States == null || machine.States.Count == 0 || machine.States.Values.Any(string.IsNullOrWhiteSpace) || machine.Edges == null) return false;
            foreach (var edge in machine.Edges)
                if (edge == null || !machine.States.ContainsKey(edge.From) || !machine.States.ContainsKey(edge.To) || edge.Index < 0 ||
                    edge.Parameter == null || !edge.Parameter.StartsWith(machine.Path + "conditions/", StringComparison.Ordinal) ||
                    edge.Condition == null || edge.Event == null || (edge.Event.Length > 0 && !data.Events.Contains(edge.Event)) ||
                    !float.IsFinite(edge.Duration) || edge.Duration < 0) return false;
        }
        foreach (var blend in data.Blends)
            if (blend == null || blend.Path == null || !blend.Path.StartsWith("parameters/", StringComparison.Ordinal) ||
                blend.Weights == null || blend.Variables == null || blend.Weights.Length == 0 || blend.Weights.Length != blend.Variables.Length ||
                blend.Weights.Any(weight => !float.IsFinite(weight)) || !float.IsFinite(blend.Parameter) ||
                blend.Variables.Append(blend.ParameterVariable).Any(name => name == null || (name.Length > 0 && !data.Variables.Contains(name)))) return false;
        return true;
    }

    public void DispatchAnimationEvent(string name) => AnimationEvent?.Invoke(name);

    public bool SetVariable(string name, double value)
    {
        if (!double.IsFinite(value) || !_variables.ContainsKey(name)) return false;
        _variables[name] = value;
        return true;
    }

    public bool SendEvent(string name)
    {
        if (!_data.Events.Contains(name)) return false;
        _events.Add(name);
        return true;
    }

    public void Reset()
    {
        _events.Clear();
        RootMotionPosition = Vector3.Zero;
        RootMotionRotation = Quaternion.Identity;
        foreach (var edge in _data.Machines.SelectMany(machine => machine.Edges)) Tree.Set(edge.Parameter, false);
    }

    public bool Advance(double delta)
    {
        ResetMotion();
        if (Failure.Length > 0 || !double.IsFinite(delta) || delta <= 0) return false;
        foreach (var blend in _data.Blends)
        {
            var weights = blend.Weights.Select((value, i) => blend.Variables[i].Length > 0
                ? (float)_variables[blend.Variables[i]] : value).ToArray();
            float parameter = blend.ParameterVariable.Length > 0 ? (float)_variables[blend.ParameterVariable] : blend.Parameter;
            var contributions = BlendWeights.Contributions(weights, blend.Parametric, parameter);
            float total = contributions[0];
            for (int i = 1; i < contributions.Length; i++)
            {
                total += contributions[i];
                Tree.Set(blend.Path + "Mix_" + i + "/blend_amount", total > 0 ? contributions[i] / total : 0);
            }
        }
        bool ready = false;
        foreach (var machine in _data.Machines)
        {
            foreach (var edge in machine.Edges) Tree.Set(edge.Parameter, false);
            if (!IsActive(machine)) continue;
            var playback = Playback(machine);
            string current = playback.GetCurrentNode();
            if (machine.Path == "parameters/" && machine.States.ContainsValue(current)) ready = true;
            var eligible = machine.Edges.Where(edge => machine.States[edge.From] == current &&
                (edge.Event.Length == 0 || _events.Contains(edge.Event)) && Evaluate(edge.Condition)).ToArray();
            if (eligible.Select(edge => (edge.To, edge.Duration)).Distinct().Count() > 1)
            {
                Failure = "Ambiguous transitions in " + machine.Path;
                Reset();
                return false;
            }
            if (eligible.Length > 0)
            {
                var edge = eligible[0];
                var stateMachine = FindMachine(machine.Path);
                stateMachine.GetTransition(edge.Index).XfadeTime = edge.Duration;
                Tree.Set(edge.Parameter, true);
            }
        }
        if (ready) _events.Clear();
        Tree.Advance(delta);
        RootMotionPosition = Tree.GetRootMotionPosition();
        RootMotionRotation = Tree.GetRootMotionRotation();
        return true;
    }

    private void ResetMotion()
    {
        RootMotionPosition = Vector3.Zero;
        RootMotionRotation = Quaternion.Identity;
    }

    private bool IsActive(RuntimeMachine machine)
    {
        foreach (var parent in _data.Machines)
            if (machine.Path != parent.Path && machine.Path.StartsWith(parent.Path, StringComparison.Ordinal) &&
                !machine.Path.StartsWith(parent.Path + Playback(parent).GetCurrentNode() + "/", StringComparison.Ordinal)) return false;
        return Playback(machine).IsPlaying();
    }

    private AnimationNodeStateMachinePlayback Playback(RuntimeMachine machine)
    {
        using var playback = Tree.Get(machine.Path + "playback");
        return playback.As<AnimationNodeStateMachinePlayback>();
    }

    private AnimationNodeStateMachine FindMachine(string path)
    {
        AnimationNode node = Tree.TreeRoot;
        foreach (string part in path["parameters/".Length..].Split('/', StringSplitOptions.RemoveEmptyEntries))
            node = node is AnimationNodeStateMachine machine ? machine.GetNode(part) : ((AnimationNodeBlendTree)node).GetNode(part);
        return (AnimationNodeStateMachine)node;
    }

    private bool Evaluate(string expression)
    {
        if (expression.Length == 0) return true;
        var match = Condition.Match(expression);
        double value = _variables[match.Groups[2].Value];
        if (match.Groups[1].Value == "!") value = value == 0 ? 1 : 0;
        if (!match.Groups[3].Success) return value != 0;
        double right = double.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture);
        return match.Groups[3].Value switch
        {
            "==" => value == right, "!=" => value != right,
            "<" => value < right, ">" => value > right,
            "<=" => value <= right, ">=" => value >= right,
            _ => false
        };
    }
}
