using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Godot;
using OpenCommonwealth.Core.Hkx;

namespace OpenCommonwealth.Services.Hkx;

public sealed class BehaviourRuntimeData
{
    public int Version { get; set; } = 1;
    public List<string> Variables { get; set; } = new();
    public Dictionary<string, double> InitialValues { get; set; } = new();
    public Dictionary<string, float[]> VectorInitialValues { get; set; } = new();
    public List<string> Events { get; set; } = new();
    public List<RuntimeMachine> Machines { get; set; } = new();
    public List<RuntimeBlend> Blends { get; set; } = new();
    public List<RuntimeLayer> Layers { get; set; } = new();
    public List<RuntimeBoneSwitch> BoneSwitches { get; set; } = new();
    public List<RuntimeSelector> Selectors { get; set; } = new();
    public List<RuntimeClip> Clips { get; set; } = new();
    public List<string> Gaps { get; set; } = new();
    public List<string> VariableKinds { get; set; } = new();
    public List<string> MachineClips { get; set; } = new();

    public List<string> KindsFor(int count) =>
        VariableKinds.Count == count ? VariableKinds : Enumerable.Repeat("Real", Variables.Count).ToList();
}

public sealed record RuntimeMachine(string Path, Dictionary<int, string> States, List<RuntimeEdge> Edges);

public sealed record RuntimeEdge(
    int From,
    int To,
    int Index,
    string Parameter,
    string Event,
    string Condition,
    float Duration,
    int Priority = 0,
    float StartFraction = 0f,
    int BlendCurve = 0,
    bool SelfTransition = false,
    float TriggerEnter = 0f,
    float TriggerExit = 0f,
    float InitiateEnter = 0f,
    float InitiateExit = 0f);

public sealed record RuntimeBlend(
    string Path,
    float[] Weights,
    string[] Variables,
    bool Parametric,
    string ParameterVariable,
    float Parameter,
    bool[]? BoneMasked = null);

public sealed record RuntimeLayer(
    string Path,
    int Slot,
    float Weight,
    float FadeInDuration,
    float FadeOutDuration,
    string OnEvent,
    string OffEvent,
    bool HasBoneWeights,
    bool SyncMaster);

public sealed record RuntimeBoneSwitchOverride(int Slot, float Weight, bool HasBoneWeights);

public sealed record RuntimeBoneSwitch(string Path, RuntimeBoneSwitchOverride[] Overrides);

public sealed record RuntimeSelector(
    string Path,
    string IndexVariable,
    int DefaultIndex,
    float BlendDuration,
    int ChildCount);

public sealed record RuntimeClipTrigger(
    float LocalTime,
    string EventName,
    bool RelativeToEnd,
    bool Acyclic,
    bool IsAnnotation);

public sealed record RuntimeClip(
    string Path,
    string AnimationName,
    float Speed,
    float StartTime,
    float CropStart,
    float CropEnd,
    float EnforcedDuration,
    RuntimeClipTrigger[] Triggers);

public sealed class LayerRuntimeState
{
    public RuntimeLayer Layer { get; }
    public bool Active { get; private set; }
    public float CurrentWeight { get; private set; }
    public float TargetWeight { get; private set; }

    public LayerRuntimeState(RuntimeLayer layer, bool initiallyActive = true)
    {
        Layer = layer;
        Active = initiallyActive;
        TargetWeight = initiallyActive ? Math.Clamp(layer.Weight, 0f, 1f) : 0f;
        CurrentWeight = TargetWeight;
    }

    public void SetActive(bool active, bool immediate = false)
    {
        Active = active;
        TargetWeight = active ? Math.Clamp(Layer.Weight, 0f, 1f) : 0f;
        if (immediate) CurrentWeight = TargetWeight;
    }

    public void Reset(bool initiallyActive = true) => SetActive(initiallyActive, immediate: true);

    public bool HandleEvent(string eventName)
    {
        if (string.IsNullOrEmpty(eventName)) return false;
        if (!string.IsNullOrEmpty(Layer.OnEvent) && string.Equals(Layer.OnEvent, eventName, StringComparison.Ordinal))
        {
            SetActive(true);
            return true;
        }
        if (!string.IsNullOrEmpty(Layer.OffEvent) && string.Equals(Layer.OffEvent, eventName, StringComparison.Ordinal))
        {
            SetActive(false);
            return true;
        }
        return false;
    }

    public float Step(float delta)
    {
        if (!float.IsFinite(delta) || delta <= 0f) return CurrentWeight;
        float duration = TargetWeight > CurrentWeight ? Layer.FadeInDuration : Layer.FadeOutDuration;
        if (!float.IsFinite(duration) || duration <= 0f)
        {
            CurrentWeight = TargetWeight;
            return CurrentWeight;
        }
        float fullWeight = Math.Max(1e-6f, Math.Clamp(Layer.Weight, 0f, 1f));
        float maxStep = (fullWeight * delta) / duration;
        float diff = TargetWeight - CurrentWeight;
        if (Math.Abs(diff) <= maxStep) CurrentWeight = TargetWeight;
        else CurrentWeight += Math.Sign(diff) * maxStep;
        return CurrentWeight;
    }

    public float EffectiveWeightForBone(float boneMaskWeight = 1f) =>
        BlendWeights.PerBoneWeight(CurrentWeight, boneMaskWeight);
}

public sealed class BoneSwitchRuntimeState
{
    private readonly RuntimeBoneSwitch _definition;
    private readonly float[] _overrideWeights;

    public BoneSwitchRuntimeState(RuntimeBoneSwitch definition)
    {
        _definition = definition;
        _overrideWeights = definition.Overrides.Select(o => Math.Clamp(o.Weight, 0f, 1f)).ToArray();
    }

    public string Path => _definition.Path;

    public void SetOverrideWeight(int slot, float weight)
    {
        for (int i = 0; i < _definition.Overrides.Length; i++)
            if (_definition.Overrides[i].Slot == slot)
                _overrideWeights[i] = float.IsFinite(weight) ? Math.Clamp(weight, 0f, 1f) : 0f;
    }

    public float ComputeOverrideWeight(int index, float boneMaskWeight)
    {
        if ((uint)index >= (uint)_overrideWeights.Length) return 0f;
        return BlendWeights.PerBoneWeight(_overrideWeights[index], boneMaskWeight);
    }

    public float ComputeDefaultWeight(float maxOverrideWeightForBone) =>
        Math.Clamp(1f - Math.Clamp(maxOverrideWeightForBone, 0f, 1f), 0f, 1f);
}

public sealed class ManualSelectorRuntimeState
{
    public RuntimeSelector Selector { get; }
    public int ActiveIndex { get; private set; }
    public int PreviousIndex { get; private set; }
    public float BlendProgress { get; private set; } = 1f;

    public ManualSelectorRuntimeState(RuntimeSelector selector)
    {
        Selector = selector;
        ActiveIndex = selector.ChildCount > 0 ? Math.Clamp(selector.DefaultIndex, 0, selector.ChildCount - 1) : 0;
        PreviousIndex = ActiveIndex;
    }

    public bool Select(int index)
    {
        if (Selector.ChildCount <= 0) return false;
        int clamped = Math.Clamp(index, 0, Selector.ChildCount - 1);
        if (clamped == ActiveIndex) return false;
        PreviousIndex = ActiveIndex;
        ActiveIndex = clamped;
        BlendProgress = Selector.BlendDuration > 0f ? 0f : 1f;
        return true;
    }

    public void Step(float delta)
    {
        if (BlendProgress >= 1f || !float.IsFinite(delta) || delta <= 0f) return;
        if (Selector.BlendDuration <= 0f) { BlendProgress = 1f; return; }
        BlendProgress = Math.Clamp(BlendProgress + delta / Selector.BlendDuration, 0f, 1f);
    }

    public void Reset()
    {
        ActiveIndex = Selector.ChildCount > 0 ? Math.Clamp(Selector.DefaultIndex, 0, Selector.ChildCount - 1) : 0;
        PreviousIndex = ActiveIndex;
        BlendProgress = 1f;
    }

    public float[] Weights()
    {
        int count = Math.Max(0, Selector.ChildCount);
        var weights = new float[count];
        if (count == 0) return weights;
        if (BlendProgress >= 1f || PreviousIndex == ActiveIndex)
        {
            weights[ActiveIndex] = 1f;
            return weights;
        }
        weights[PreviousIndex] = 1f - BlendProgress;
        weights[ActiveIndex] = BlendProgress;
        return weights;
    }
}

public sealed class ClipPlaybackState
{
    private readonly RuntimeClip _clip;
    private readonly float _duration;
    private readonly HashSet<int> _firedAcyclic = new();
    private bool _includeCursor = true;

    public float Time { get; private set; }
    public float Speed { get; set; }
    public bool Loop { get; }

    public float EffectiveStart => Math.Clamp(_clip.CropStart, 0f, _duration);
    public float EffectiveEnd
    {
        get
        {
            float end = _clip.CropEnd > 0f ? Math.Min(_clip.CropEnd, _duration) : _duration;
            if (_clip.CropEnd < 0f) end = Math.Max(EffectiveStart, _duration + _clip.CropEnd);
            return Math.Max(EffectiveStart, end);
        }
    }

    public ClipPlaybackState(RuntimeClip clip, float clipDuration, bool loop = false)
    {
        _clip = clip;
        _duration = float.IsFinite(clipDuration) && clipDuration > 0f ? clipDuration : 0f;
        Speed = float.IsFinite(clip.Speed) ? clip.Speed : 1f;
        Loop = loop;
        Time = Math.Clamp(clip.StartTime > 0f ? clip.StartTime : EffectiveStart, EffectiveStart, EffectiveEnd);
    }

    public void Reset()
    {
        Time = Math.Clamp(_clip.StartTime > 0f ? _clip.StartTime : EffectiveStart, EffectiveStart, EffectiveEnd);
        _firedAcyclic.Clear();
        _includeCursor = true;
    }

    public IReadOnlyList<string> Step(float delta, bool? loop = null)
    {
        bool shouldLoop = loop ?? Loop;
        var fired = new List<string>();
        if (!float.IsFinite(delta) || delta <= 0f || _duration <= 0f) return fired;
        float start = EffectiveStart;
        float end = EffectiveEnd;
        float span = end - start;
        if (span <= 0f || !float.IsFinite(Speed) || Speed == 0f) return fired;

        float remaining = Math.Abs(delta * Speed);
        float cursor = Time;
        bool forward = Speed > 0f;
        var segmentHits = new List<(float Time, int Index, string Name)>();
        int iterations = 0;
        const int maxIterations = 10000;

        while (remaining > 0f && float.IsFinite(remaining) && iterations++ < maxIterations)
        {
            float distToEdge = forward ? (end - cursor) : (cursor - start);
            float step = Math.Min(remaining, Math.Max(0f, distToEdge));
            float segEnd = forward ? cursor + step : cursor - step;

            segmentHits.Clear();
            bool includeCursor = _includeCursor;
            _includeCursor = false;
            for (int i = 0; i < _clip.Triggers.Length; i++)
            {
                var trigger = _clip.Triggers[i];
                if (trigger.Acyclic && _firedAcyclic.Contains(i)) continue;
                if (string.IsNullOrEmpty(trigger.EventName)) continue;
                float triggerTime = trigger.RelativeToEnd ? _duration - trigger.LocalTime : trigger.LocalTime;
                bool crossed = forward
                    ? (includeCursor ? triggerTime >= cursor : triggerTime > cursor) && triggerTime <= segEnd
                    : (includeCursor ? triggerTime <= cursor : triggerTime < cursor) && triggerTime >= segEnd;
                if (crossed)
                    segmentHits.Add((triggerTime, i, trigger.EventName));
            }

            if (segmentHits.Count > 1)
                segmentHits.Sort((a, b) => forward ? a.Time.CompareTo(b.Time) : b.Time.CompareTo(a.Time));

            for (int h = 0; h < segmentHits.Count; h++)
            {
                var hit = segmentHits[h];
                if (_clip.Triggers[hit.Index].Acyclic && !_firedAcyclic.Add(hit.Index)) continue;
                fired.Add(hit.Name);
            }

            remaining -= step;
            cursor = segEnd;
            if (!shouldLoop) break;

            if (remaining > 0f)
            {
                if (forward && cursor >= end) { cursor = start; _includeCursor = true; }
                else if (!forward && cursor <= start) { cursor = end; _includeCursor = true; }
                else if (step <= 0f) break;
            }
        }

        Time = Math.Clamp(cursor, start, end);
        return fired;
    }
}

public static class TransitionScheduler
{
    public sealed record QueuedTransition(RuntimeEdge Edge, float RemainingDelay);

    public static bool IsWithinInterval(float currentTime, float enterTime, float exitTime)
    {
        if (enterTime == 0f && exitTime == 0f) return true;
        if (!float.IsFinite(currentTime)) return false;
        if (exitTime > enterTime) return currentTime >= enterTime && currentTime <= exitTime;
        return currentTime >= enterTime;
    }

    public static RuntimeEdge? SelectBest(
        IReadOnlyList<RuntimeEdge> edges,
        int currentState,
        IReadOnlySet<string> pendingEvents,
        Func<string, bool> evaluateCondition,
        float stateTime = 0f,
        bool allowSelfTransitions = true)
    {
        RuntimeEdge? best = null;
        for (int i = 0; i < edges.Count; i++)
        {
            var candidate = edges[i];
            if (candidate.From != currentState) continue;
            if (candidate.SelfTransition && !allowSelfTransitions) continue;
            if (candidate.Event.Length > 0 && !pendingEvents.Contains(candidate.Event)) continue;
            if (!IsWithinInterval(stateTime, candidate.TriggerEnter, candidate.TriggerExit)) continue;
            if (!IsWithinInterval(stateTime, candidate.InitiateEnter, candidate.InitiateExit)) continue;
            if (!evaluateCondition(candidate.Condition)) continue;
            if (best == null || candidate.Priority > best.Priority)
                best = candidate;
        }
        return best;
    }

    public static float EvaluateBlendCurve(float t, int curveMode, float startFraction = 0f)
    {
        float clampedStart = float.IsFinite(startFraction) ? Math.Clamp(startFraction, 0f, 0.9999f) : 0f;
        float norm = float.IsFinite(t) ? Math.Clamp(t, 0f, 1f) : 0f;
        float mapped = clampedStart + norm * (1f - clampedStart);
        return curveMode switch
        {
            1 => mapped * mapped * (3f - 2f * mapped), // smoothstep
            2 => mapped * mapped,                     // ease-in
            3 => 1f - (1f - mapped) * (1f - mapped),  // ease-out
            _ => mapped,                              // linear
        };
    }

    public static void AdvanceQueueTimers(List<QueuedTransition> queue, float delta)
    {
        if (queue.Count == 0 || !float.IsFinite(delta) || delta < 0f) return;
        for (int i = 0; i < queue.Count; i++)
        {
            float remaining = Math.Max(0f, queue[i].RemainingDelay - delta);
            queue[i] = queue[i] with { RemainingDelay = remaining };
        }
    }

    public static RuntimeEdge? TakeReadyForState(List<QueuedTransition> queue, string machineConditionPrefix, int currentState)
    {
        for (int i = 0; i < queue.Count; i++)
        {
            var item = queue[i];
            if (item.RemainingDelay > 0f) continue;
            if (!item.Edge.Parameter.StartsWith(machineConditionPrefix, StringComparison.Ordinal)) continue;
            if (item.Edge.From != currentState) continue;
            queue.RemoveAt(i);
            return item.Edge;
        }
        return null;
    }

    public static List<RuntimeEdge> TickQueue(List<QueuedTransition> queue, float delta)
    {
        var ready = new List<RuntimeEdge>();
        if (queue.Count == 0 || !float.IsFinite(delta) || delta < 0f) return ready;
        for (int i = queue.Count - 1; i >= 0; i--)
        {
            float remaining = queue[i].RemainingDelay - delta;
            if (remaining <= 0f)
            {
                ready.Add(queue[i].Edge);
                queue.RemoveAt(i);
            }
            else
            {
                queue[i] = queue[i] with { RemainingDelay = remaining };
            }
        }
        ready.Reverse();
        return ready;
    }
}

public sealed partial class BehaviourRuntime : Node
{
    internal const string Metadata = "behavior_runtime";
    private static readonly Regex Condition = new(@"^\s*(!?)([A-Za-z_]\w*)\s*(?:(==|!=|<=|>=|<|>)\s*(-?\d+(?:\.\d+)?))?\s*$");
    private BehaviourRuntimeData _data = null!;
    private Dictionary<string, double> _variables = null!;
    private Dictionary<string, System.Numerics.Vector4> _vectorVariables = new(StringComparer.Ordinal);
    private readonly List<LayerRuntimeState> _layers = new();
    private readonly List<ManualSelectorRuntimeState> _selectors = new();
    private readonly List<ClipPlaybackState> _clips = new();
    private readonly List<TransitionScheduler.QueuedTransition> _queuedTransitions = new();
    private float[] _machineStateTime = Array.Empty<float>();
    private int[] _machinePrevState = Array.Empty<int>();
    private BehaviourGraphEvaluator? _evaluator;
    private readonly HashSet<string> _events = new(StringComparer.Ordinal);
    private readonly List<string> _degradedGaps = new();
    public AnimationTree Tree { get; private set; } = null!;
    public Vector3 RootMotionPosition { get; private set; }
    public Quaternion RootMotionRotation { get; private set; } = Quaternion.Identity;
    public string Failure { get; private set; } = "";
    public IReadOnlyList<string> DegradedGaps => _degradedGaps;
    public event Action<string>? AnimationEvent;

    private void Initialise(AnimationTree tree, BehaviourRuntimeData data, List<string> degradedGaps, IReadOnlyCollection<string> loadedAnimations)
    {
        Tree = tree;
        _degradedGaps.Clear();
        _degradedGaps.AddRange(degradedGaps);
        _data = ValidateAndPruneGraphMetadata(tree, data, _degradedGaps, loadedAnimations);
        _variables = _data.Variables.Distinct().ToDictionary(name => name, name => _data.InitialValues.GetValueOrDefault(name), StringComparer.Ordinal);
        _vectorVariables = new Dictionary<string, System.Numerics.Vector4>(StringComparer.Ordinal);
        foreach (var pair in _data.VectorInitialValues)
            if (pair.Value is { Length: 4 } arr && arr.All(float.IsFinite))
                _vectorVariables[pair.Key] = new System.Numerics.Vector4(arr[0], arr[1], arr[2], arr[3]);
        _layers.Clear();
        foreach (var layer in _data.Layers) _layers.Add(new LayerRuntimeState(layer));
        _selectors.Clear();
        foreach (var selector in _data.Selectors) _selectors.Add(new ManualSelectorRuntimeState(selector));
        _clips.Clear();
        foreach (var clip in _data.Clips)
        {
            var (duration, loop) = ResolveClipMeta(tree, clip, loadedAnimations);
            _clips.Add(new ClipPlaybackState(clip, duration, loop));
        }
        _queuedTransitions.Clear();
        _machineStateTime = new float[_data.Machines.Count];
        _machinePrevState = new int[_data.Machines.Count];
        Array.Fill(_machinePrevState, -1);
        _evaluator = BuildEvaluator(_data);
        tree.CallbackModeProcess = AnimationMixer.AnimationCallbackModeProcess.Manual;
        tree.RootMotionTrack = new NodePath("Skeleton3D:Root");
        tree.CallbackModeMethod = AnimationMixer.AnimationCallbackModeMethod.Immediate;
        var root = tree.GetNode(tree.RootNode);
        BindBehaviorEvents(tree, root);
    }

    private BehaviourRuntimeData ValidateAndPruneGraphMetadata(AnimationTree tree, BehaviourRuntimeData data, List<string> degradedGaps, IReadOnlyCollection<string> loadedAnimations)
    {
        var keptMachines = new List<RuntimeMachine>(data.Machines.Count);
        foreach (var machine in data.Machines)
        {
            if (Playback(machine) == null) throw new InvalidOperationException("Saved machine playback is missing");
            var graph = FindMachine(machine.Path);
            if (machine.States.Values.Any(name => !graph.HasNode(name)))
                throw new InvalidOperationException("Saved machine states do not match runtime metadata");
            var keptEdges = new List<RuntimeEdge>(machine.Edges.Count);
            foreach (var edge in machine.Edges)
            {
                if (ShouldValidateGraphEdge(edge))
                {
                    using var paramValue = tree.Get(edge.Parameter);
                    if (edge.Index >= graph.GetTransitionCount() || graph.GetTransitionFrom(edge.Index) != machine.States[edge.From] ||
                        graph.GetTransitionTo(edge.Index) != machine.States[edge.To] || paramValue.VariantType != Variant.Type.Bool)
                    {
                        degradedGaps.Add($"Skipped mismatched transition {edge.From}->{edge.To} in {machine.Path}");
                        continue;
                    }
                }
                if (!IsNodePlayable(graph.GetNode(machine.States[edge.To]), loadedAnimations, new HashSet<AnimationNode>()))
                {
                    if (ShouldValidateGraphEdge(edge)) tree.Set(edge.Parameter, false);
                    degradedGaps.Add($"Skipped transition {edge.From}->{edge.To} into unsupported state in {machine.Path}");
                    continue;
                }
                var match = Condition.Match(edge.Condition);
                if (edge.Condition.Length > 0 && (!match.Success || !data.Variables.Contains(match.Groups[2].Value)))
                {
                    degradedGaps.Add("Skipped unsupported condition: " + edge.Condition);
                    continue;
                }
                keptEdges.Add(edge);
            }
            keptMachines.Add(new RuntimeMachine(machine.Path, machine.States, keptEdges));
        }

        var rootGraph = FindMachine(data.Machines[RootMachineIndex(data)].Path);
        if (!IsNodePlayable(rootGraph, loadedAnimations, new HashSet<AnimationNode>()))
            throw new InvalidOperationException("Initial behavior state has no loaded animation");

        var keptBlends = new List<RuntimeBlend>(data.Blends.Count);
        foreach (var blend in data.Blends)
        {
            bool blendValid = true;
            for (int i = 1; i < blend.Weights.Length; i++)
            {
                using var mixValue = tree.Get(blend.Path + "Mix_" + i + "/blend_amount");
                if (mixValue.VariantType != Variant.Type.Float)
                {
                    blendValid = false;
                    degradedGaps.Add("Skipped mismatched blend: " + blend.Path);
                    break;
                }
            }
            if (blendValid) keptBlends.Add(blend);
        }

        return new BehaviourRuntimeData
        {
            Version = data.Version,
            Variables = data.Variables,
            InitialValues = data.InitialValues,
            VectorInitialValues = data.VectorInitialValues ?? new(),
            Events = data.Events,
            Machines = keptMachines,
            Blends = keptBlends,
            Layers = data.Layers ?? new(),
            BoneSwitches = data.BoneSwitches ?? new(),
            Selectors = data.Selectors ?? new(),
            Clips = data.Clips ?? new(),
            Gaps = data.Gaps,
            VariableKinds = data.VariableKinds,
            MachineClips = data.MachineClips,
        };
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
        var animPlayer = string.IsNullOrEmpty(tree.AnimPlayer.ToString()) ? null : tree.GetNodeOrNull<AnimationPlayer>(tree.AnimPlayer);
        string[] loadedAnimations = animPlayer != null ? animPlayer.GetAnimationList() : [];
        if (loadedAnimations.Length == 0
            || HasMissingInitialStateGap(data)
            || (data.Machines.Count == 1 && HasOnlyUnsupportedContent(data, loadedAnimations, ReadStartStates(tree, data))))
        {
            reason = data.Gaps.Count > 0 ? string.Join("; ", data.Gaps) : "No loaded animations match this behavior graph";
            return null;
        }
        var degradedGaps = new List<string>(data.Gaps);
        var parent = tree.GetParent();
        if (parent == null) { reason = "Animation tree has no parent"; return null; }
        reason = "";
        var runtime = new BehaviourRuntime { Name = "BehaviourRuntime" };
        try
        {
            parent.AddChild(runtime);
            runtime.Initialise(tree, data, degradedGaps, loadedAnimations);
        }
        catch (Exception error)
        {
            reason = "Cannot initialise behavior runtime: " + error.Message;
            tree.Active = false;
            runtime.Free();
            return null;
        }
        if (runtime.DegradedGaps.Count > 0)
            GD.PushWarning($"[BehaviourRuntime] attached with {runtime.DegradedGaps.Count} degraded optional gap(s): {string.Join("; ", runtime.DegradedGaps.Take(5))}");
        return runtime;
    }

    internal static bool HasOnlyUnsupportedContent(
        BehaviourRuntimeData data,
        IReadOnlyCollection<string>? loadedAnimations = null,
        IReadOnlyDictionary<string, int>? startStatesByPath = null)
    {
        if (loadedAnimations is { Count: 0 }) return true;
        if (data.Gaps.Count == 0 && (loadedAnimations == null || data.MachineClips.Count == 0)) return false;
        if (HasMissingInitialStateGap(data))
            return true;
        if (data.Machines.Count == 0) return true;
        return !HasReachablePlayableClip(data, RootMachineIndex(data), loadedAnimations, startStatesByPath);
    }

    internal static bool IsStatePlayable(
        BehaviourRuntimeData data,
        int machineIndex,
        int stateId,
        IReadOnlyCollection<string>? loadedAnimations = null,
        IReadOnlyDictionary<string, int>? startStatesByPath = null,
        HashSet<int>? activeMachines = null)
    {
        if (machineIndex < 0 || machineIndex >= data.Machines.Count) return false;
        var machine = data.Machines[machineIndex];
        if (!machine.States.TryGetValue(stateId, out var stateName)) return false;
        string clip = ClipFor(data, machineIndex, stateId);
        if (!string.IsNullOrWhiteSpace(clip))
            return loadedAnimations == null || AnimLibraryNames.Resolve(clip, loadedAnimations) != null;
        string subPrefix = machine.Path + stateName + "/";
        for (int i = 0; i < data.Machines.Count; i++)
        {
            if (i != machineIndex && string.Equals(data.Machines[i].Path, subPrefix, StringComparison.Ordinal))
                return HasReachablePlayableClip(data, i, loadedAnimations, startStatesByPath, activeMachines);
        }
        return false;
    }

    internal static bool HasReachablePlayableClip(
        BehaviourRuntimeData data,
        int machineIndex,
        IReadOnlyCollection<string>? loadedAnimations = null,
        IReadOnlyDictionary<string, int>? startStatesByPath = null,
        HashSet<int>? activeMachines = null)
    {
        if (machineIndex < 0 || machineIndex >= data.Machines.Count) return false;
        activeMachines ??= new HashSet<int>();
        if (!activeMachines.Add(machineIndex)) return false;
        try
        {
            var machine = data.Machines[machineIndex];
            if (machine.States.Count == 0) return false;
            int startId = startStatesByPath != null
                && startStatesByPath.TryGetValue(machine.Path, out int mapped)
                && machine.States.ContainsKey(mapped)
                ? mapped
                : machine.States.Keys.First();
            return IsStatePlayable(data, machineIndex, startId, loadedAnimations, startStatesByPath, activeMachines);
        }
        finally
        {
            activeMachines.Remove(machineIndex);
        }
    }

    private static bool HasMissingInitialStateGap(BehaviourRuntimeData data) =>
        data.Gaps.Any(gap => gap.Contains("Missing initial state", StringComparison.OrdinalIgnoreCase));

    private static int RootMachineIndex(BehaviourRuntimeData data)
    {
        for (int i = 0; i < data.Machines.Count; i++)
            if (string.Equals(data.Machines[i].Path, "parameters/", StringComparison.Ordinal))
                return i;
        return 0;
    }

    private static bool IsNodePlayable(AnimationNode? node, IReadOnlyCollection<string> loadedAnimations, HashSet<AnimationNode> visiting)
    {
        if (node == null || !visiting.Add(node)) return false;
        try
        {
            return node switch
            {
                AnimationNodeAnimation anim => !string.IsNullOrWhiteSpace(anim.Animation)
                    && AnimLibraryNames.Resolve(anim.Animation, loadedAnimations) != null,
                AnimationNodeStateMachine sm => FindStartNode(sm) is { } start && sm.HasNode(start)
                    && IsNodePlayable(sm.GetNode(start), loadedAnimations, visiting),
                AnimationNodeBlendTree blend => IsBlendTreePlayable(blend, loadedAnimations, visiting),
                _ => false,
            };
        }
        finally
        {
            visiting.Remove(node);
        }
    }

    internal static HashSet<string> ReachableBlendNodes(IEnumerable<(string InputNode, string OutputNode)> connections)
    {
        var feeds = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (inputNode, outputNode) in connections)
        {
            if (string.IsNullOrEmpty(inputNode) || string.IsNullOrEmpty(outputNode)) continue;
            if (!feeds.TryGetValue(inputNode, out var sources))
                feeds[inputNode] = sources = new List<string>();
            sources.Add(outputNode);
        }
        var reachable = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        queue.Enqueue("output");
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!feeds.TryGetValue(current, out var sources)) continue;
            foreach (var src in sources)
            {
                if (src != "output" && reachable.Add(src))
                    queue.Enqueue(src);
            }
        }
        return reachable;
    }

    private static bool IsBlendTreePlayable(AnimationNodeBlendTree blend, IReadOnlyCollection<string> loadedAnimations, HashSet<AnimationNode> visiting)
    {
        using var connectionsVar = blend.Get("node_connections");
        if (connectionsVar.VariantType != Variant.Type.Array) return false;
        using var connectionsArray = connectionsVar.AsGodotArray();
        var edges = new List<(string InputNode, string OutputNode)>(connectionsArray.Count / 3);
        for (int i = 0; i + 2 < connectionsArray.Count; i += 3)
        {
            using var inputVar = connectionsArray[i];
            using var outputVar = connectionsArray[i + 2];
            edges.Add((inputVar.AsString(), outputVar.AsString()));
        }
        foreach (var name in ReachableBlendNodes(edges))
        {
            if (!blend.HasNode(name)) continue;
            if (IsNodePlayable(blend.GetNode(name), loadedAnimations, visiting))
                return true;
        }
        return false;
    }

    private static string? FindStartNode(AnimationNodeStateMachine graph)
    {
        for (int i = 0; i < graph.GetTransitionCount(); i++)
            if (graph.GetTransitionFrom(i) == "Start")
                return graph.GetTransitionTo(i);
        return null;
    }

    private static Dictionary<string, int> ReadStartStates(AnimationTree tree, BehaviourRuntimeData data)
    {
        var starts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var machine in data.Machines)
        {
            var graph = TryFindMachine(tree, machine.Path);
            if (graph == null || FindStartNode(graph) is not { } startName) continue;
            if (StateIdOf(machine, startName) is { } startId)
                starts[machine.Path] = startId;
        }
        return starts;
    }

    private static AnimationNodeStateMachine? TryFindMachine(AnimationTree tree, string path)
    {
        AnimationNode? node = tree.TreeRoot;
        foreach (string part in path["parameters/".Length..].Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            node = node switch
            {
                AnimationNodeStateMachine machine when machine.HasNode(part) => machine.GetNode(part),
                AnimationNodeBlendTree blend when blend.HasNode(part) => blend.GetNode(part),
                _ => null,
            };
            if (node == null) return null;
        }
        return node as AnimationNodeStateMachine;
    }

    internal static bool ValidData(BehaviourRuntimeData data)
    {
        if (data.Variables == null || data.Events == null || data.Machines == null || data.Blends == null || data.Gaps == null ||
            data.MachineClips == null || data.VariableKinds == null || data.Gaps.Any(gap => gap == null) ||
            data.Machines.Count == 0 || data.Variables.Any(string.IsNullOrWhiteSpace) || data.Events.Any(string.IsNullOrWhiteSpace)) return false;
        if (data.InitialValues == null || data.InitialValues.Any(pair => !data.Variables.Contains(pair.Key) || !double.IsFinite(pair.Value))) return false;
        if (data.VectorInitialValues != null && data.VectorInitialValues.Any(pair =>
                !data.Variables.Contains(pair.Key) || pair.Value == null || pair.Value.Length != 4 || !pair.Value.All(float.IsFinite)))
            return false;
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
        if (_evaluator != null)
        {
            if (!_evaluator.TrySetVariable(name, value)) return false;
            if (_evaluator.TryGetVariable(name, out double stored)) _variables[name] = stored;
            return true;
        }
        if (!double.IsFinite(value) || !_variables.ContainsKey(name)) return false;
        _variables[name] = value;
        return true;
    }

    public bool TryGetVariable(string name, out double value)
    {
        value = 0;
        if (_evaluator != null) return _evaluator.TryGetVariable(name, out value);
        return name != null && _variables.TryGetValue(name, out value);
    }

    public bool SetVectorVariable(string name, System.Numerics.Vector4 value)
    {
        if (name == null || _data == null) return false;
        int index = _data.Variables.IndexOf(name);
        if (index < 0 || index >= _data.VariableKinds.Count) return false;
        if (_data.VariableKinds[index] is not ("Vector3" or "Vector4" or "Quaternion")) return false;
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z) || !float.IsFinite(value.W))
            return false;
        _vectorVariables[name] = value;
        return true;
    }

    public bool TryGetVectorVariable(string name, out System.Numerics.Vector4 value)
    {
        value = default;
        return name != null && _vectorVariables.TryGetValue(name, out value);
    }

    public void QueueTransition(RuntimeEdge edge, float delaySeconds)
    {
        if (edge == null || !float.IsFinite(delaySeconds) || delaySeconds < 0f) return;
        _queuedTransitions.Add(new TransitionScheduler.QueuedTransition(edge, delaySeconds));
    }

    public BehaviourVariableKind? VariableKind(string name) => _evaluator?.KindOf(name);

    public bool SendEvent(string name)
    {
        if (!_data.Events.Contains(name)) return false;
        if (_evaluator != null)
        {
            if (!_evaluator.SendEvent(name)) return false;
            _events.Add(name);
            return true;
        }
        _events.Add(name);
        return true;
    }

    public string? ActiveClip => _evaluator?.ActiveClip(0);

    private static BehaviourGraphEvaluator BuildEvaluator(BehaviourRuntimeData data)
    {
        var kinds = data.KindsFor(data.VariableKinds.Count == data.Variables.Count ? data.Variables.Count : 0);
        var variables = new List<BehaviourVariableDefinition>();
        for (int i = 0; i < data.Variables.Count; i++)
        {
            string name = data.Variables[i];
            string kindName = kinds.ElementAtOrDefault(i) ?? "Real";
            var kind = kindName is "Vector3" or "Vector4" or "Quaternion"
                ? BehaviourVariableKind.Unsupported
                : Enum.TryParse<BehaviourVariableKind>(kindName, out var parsed)
                    ? parsed
                    : BehaviourVariableKind.Real;
            variables.Add(new BehaviourVariableDefinition(name, kind, data.InitialValues.GetValueOrDefault(name)));
        }
        var machines = new List<BehaviourMachineDefinition>();
        for (int m = 0; m < data.Machines.Count; m++)
        {
            var machine = data.Machines[m];
            var states = machine.States
                .Select(pair => new BehaviourStateDefinition(pair.Key, ClipFor(data, m, pair.Key)))
                .ToList();
            int start = states.Count > 0 ? states[0].Id : BehaviourGraphEvaluator.AnyState;
            var transitions = machine.Edges
                .Select(edge => new BehaviourTransitionDefinition(edge.From, edge.To, edge.Event, edge.Condition, edge.Duration))
                .ToList();
            machines.Add(new BehaviourMachineDefinition(machine.Path, start, states, transitions));
        }
        return new BehaviourGraphEvaluator(new BehaviourGraphDefinition(variables, data.Events.ToList(), machines));
    }

    private static string ClipFor(BehaviourRuntimeData data, int machine, int stateId)
    {
        if (machine < 0 || stateId < 0) return "";
        int at = machine * 100000 + stateId;
        return at >= 0 && at < data.MachineClips.Count ? data.MachineClips[at] : "";
    }

    public void Reset()
    {
        _events.Clear();
        _queuedTransitions.Clear();
        _evaluator?.Reset();
        if (_data.Variables != null && _variables != null)
        {
            foreach (var name in _data.Variables.Distinct())
                _variables[name] = _data.InitialValues.GetValueOrDefault(name);
        }
        _vectorVariables.Clear();
        if (_data.VectorInitialValues != null)
            foreach (var pair in _data.VectorInitialValues)
                if (pair.Value is { Length: 4 } arr && arr.All(float.IsFinite))
                    _vectorVariables[pair.Key] = new System.Numerics.Vector4(arr[0], arr[1], arr[2], arr[3]);
        foreach (var layer in _layers) layer.Reset();
        foreach (var selector in _selectors) selector.Reset();
        foreach (var clip in _clips) clip.Reset();
        Array.Fill(_machineStateTime, 0f);
        Array.Fill(_machinePrevState, -1);
        RootMotionPosition = Vector3.Zero;
        RootMotionRotation = Quaternion.Identity;
        foreach (var edge in _data.Machines.SelectMany(machine => machine.Edges)) Tree.Set(edge.Parameter, false);
    }

    public bool Advance(double delta)
    {
        ResetMotion();
        if (Failure.Length > 0 || !double.IsFinite(delta) || delta <= 0) return false;
        float dt = (float)delta;
        // Layer fade state is stepped independently; AnimationTree Mix_i wiring awaits bone-mask node emission in BehaviourTreeBuilder.
        foreach (var layer in _layers)
        {
            foreach (var ev in _events) layer.HandleEvent(ev);
            layer.Step(dt);
        }
        foreach (var selector in _selectors)
        {
            if (selector.Selector.IndexVariable.Length > 0 && _variables.TryGetValue(selector.Selector.IndexVariable, out double rawIdx))
                selector.Select((int)Math.Truncate(rawIdx));
            selector.Step(dt);
            var weights = selector.Weights();
            float total = weights.Length > 0 ? weights[0] : 0f;
            for (int i = 1; i < weights.Length; i++)
            {
                total += weights[i];
                Tree.Set(selector.Selector.Path + "Mix_" + i + "/blend_amount", total > 0 ? weights[i] / total : 0f);
            }
        }
        SyncActiveMachineEntries(dt);
        for (int i = 0; i < _clips.Count; i++)
        {
            if (i >= _data.Clips.Count || !IsClipActive(_data.Clips[i].Path)) continue;
            foreach (var triggerEvent in _clips[i].Step(dt))
                DispatchAnimationEvent(triggerEvent);
        }
        TransitionScheduler.AdvanceQueueTimers(_queuedTransitions, dt);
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
        for (int m = 0; m < _data.Machines.Count; m++)
        {
            if (!StepMachine(m, ref ready)) return false;
        }
        if (ready)
        {
            _events.Clear();
            _evaluator?.ClearPendingEvents();
        }
        Tree.Advance(delta);
        RootMotionPosition = Tree.GetRootMotionPosition();
        RootMotionRotation = Tree.GetRootMotionRotation();
        return true;
    }

    private bool StepMachine(int machineIndex, ref bool ready)
    {
        var machine = _data.Machines[machineIndex];
        foreach (var edge in machine.Edges)
            if (ShouldValidateGraphEdge(edge)) Tree.Set(edge.Parameter, false);
        if (!IsActive(machine)) return true;
        var playback = Playback(machine);
        string current = playback.GetCurrentNode();
        if (machine.Path == "parameters/" && machine.States.ContainsValue(current)) ready = true;
        var currentId = StateIdOf(machine, current);
        if (currentId == null) return true;
        float stateTime = machineIndex < _machineStateTime.Length ? _machineStateTime[machineIndex] : 0f;
        _evaluator?.SetCurrentState(machineIndex, currentId.Value);

        var queued = TransitionScheduler.TakeReadyForState(_queuedTransitions, machine.Path + "conditions/", currentId.Value);
        if (queued != null)
        {
            if (queued.SelfTransition)
            {
                playback.Start(current, reset: true);
                OnStateEntered(machineIndex, machine.Path, currentId.Value, current);
            }
            else
            {
                var stateMachine = FindMachine(machine.Path);
                stateMachine.GetTransition(queued.Index).XfadeTime = queued.Duration;
                Tree.Set(queued.Parameter, true);
                if (machine.States.TryGetValue(queued.To, out var targetName))
                    OnStateEntered(machineIndex, machine.Path, queued.To, targetName);
            }
            _evaluator?.SetCurrentState(machineIndex, queued.To);
            return true;
        }

        var chosen = TransitionScheduler.SelectBest(machine.Edges, currentId.Value, _events, Evaluate, stateTime);
        if (chosen is null) return true;
        if (chosen.SelfTransition)
        {
            playback.Start(current, reset: true);
            OnStateEntered(machineIndex, machine.Path, currentId.Value, current);
        }
        else
        {
            var stateMachine = FindMachine(machine.Path);
            stateMachine.GetTransition(chosen.Index).XfadeTime = chosen.Duration;
            Tree.Set(chosen.Parameter, true);
            if (machine.States.TryGetValue(chosen.To, out var targetName))
                OnStateEntered(machineIndex, machine.Path, chosen.To, targetName);
        }
        if (chosen.Event.Length > 0) _events.Remove(chosen.Event);
        _evaluator?.SetCurrentState(machineIndex, chosen.To);
        return true;
    }

    private void SyncActiveMachineEntries(float dt)
    {
        for (int m = 0; m < _data.Machines.Count && m < _machinePrevState.Length; m++)
        {
            var machine = _data.Machines[m];
            if (!IsActive(machine))
            {
                _machinePrevState[m] = -1;
                _machineStateTime[m] = 0f;
                continue;
            }
            var playback = Playback(machine);
            string current = playback.GetCurrentNode();
            var currentId = StateIdOf(machine, current);
            if (currentId == null) continue;
            if (_machinePrevState[m] != currentId.Value)
                OnStateEntered(m, machine.Path, currentId.Value, current);
            else
                _machineStateTime[m] += dt;
        }
    }

    private void OnStateEntered(int machineIndex, string machinePath, int stateId, string stateName)
    {
        if (machineIndex < _machinePrevState.Length)
        {
            _machinePrevState[machineIndex] = stateId;
            _machineStateTime[machineIndex] = 0f;
        }
        ResetClipsUnderPath(machinePath + stateName + "/");
    }

    private void ResetClipsUnderPath(string statePrefix)
    {
        for (int i = 0; i < _clips.Count && i < _data.Clips.Count; i++)
        {
            if (_data.Clips[i].Path.StartsWith(statePrefix, StringComparison.Ordinal))
                _clips[i].Reset();
        }
    }

    internal static bool IsPathSelectedBySelector(string clipPath, string selectorPath, int activeIndex) =>
        !clipPath.StartsWith(selectorPath, StringComparison.Ordinal)
        || clipPath.StartsWith(selectorPath + "Child_" + activeIndex + "/", StringComparison.Ordinal);

    internal static bool ShouldValidateGraphEdge(RuntimeEdge edge) => !edge.SelfTransition;

    internal static (string Library, string LocalName) SplitAnimationKey(string key)
    {
        int slash = key.IndexOf('/');
        return slash >= 0 ? (key[..slash], key[(slash + 1)..]) : ("", key);
    }

    private static (float Duration, bool Loop) ResolveClipMeta(AnimationTree tree, RuntimeClip clip, IReadOnlyCollection<string> loadedAnimations)
    {
        if (string.IsNullOrEmpty(clip.AnimationName))
            return (clip.EnforcedDuration > 0f && float.IsFinite(clip.EnforcedDuration) ? clip.EnforcedDuration : 0f, false);
        string resolved = AnimLibraryNames.Resolve(clip.AnimationName, loadedAnimations) ?? clip.AnimationName;
        Animation? anim = null;
        if (tree.HasAnimation(resolved))
            anim = tree.GetAnimation(resolved);
        else
        {
            var (libraryName, localName) = SplitAnimationKey(resolved);
            if (tree.HasAnimationLibrary(libraryName))
            {
                var lib = tree.GetAnimationLibrary(libraryName);
                if (lib != null && lib.HasAnimation(localName))
                    anim = lib.GetAnimation(localName);
            }
        }
        bool loop = anim != null && anim.LoopMode != Animation.LoopModeEnum.None;
        float duration = clip.EnforcedDuration > 0f && float.IsFinite(clip.EnforcedDuration)
            ? clip.EnforcedDuration
            : (anim != null && anim.Length > 0 ? (float)anim.Length : 0f);
        return (duration, loop);
    }

    private bool IsClipActive(string clipPath)
    {
        foreach (var machine in _data.Machines)
        {
            if (!clipPath.StartsWith(machine.Path, StringComparison.Ordinal)) continue;
            var playback = Playback(machine);
            if (playback == null || !playback.IsPlaying()) return false;
            string current = playback.GetCurrentNode();
            if (!string.IsNullOrEmpty(current) && !clipPath.StartsWith(machine.Path + current + "/", StringComparison.Ordinal))
                return false;
        }
        foreach (var selector in _selectors)
        {
            if (!IsPathSelectedBySelector(clipPath, selector.Selector.Path, selector.ActiveIndex))
                return false;
        }
        return true;
    }

    private static int? StateIdOf(RuntimeMachine machine, string current)
    {
        foreach (var pair in machine.States)
            if (string.Equals(pair.Value, current, StringComparison.Ordinal)) return pair.Key;
        return null;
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
        if (_evaluator != null) return _evaluator.EvaluateCondition(expression);
        if (expression.Length == 0) return true;
        var match = Condition.Match(expression);
        if (!match.Success) return false;
        double value = _variables.TryGetValue(match.Groups[2].Value, out var known) ? known : 0;
        if (match.Groups[1].Value == "!") value = value == 0 ? 1 : 0;
        if (!match.Groups[3].Success) return value != 0;
        double right = double.Parse(match.Groups[4].Value, System.Globalization.CultureInfo.InvariantCulture);
        return match.Groups[3].Value switch
        {
            "==" => value == right, "!=" => value != right,
            "<" => value < right, ">" => value > right,
            "<=" => value <= right, ">=" => value >= right,
            _ => false
        };
    }
}
