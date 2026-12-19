namespace OpenCommonwealth.Services.Papyrus.Events
{
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenCommonwealth.Services.Papyrus.Vm;

public static class ReferenceOpenStates
{
    public const int Open = 1;
    public const int Opening = 2;
    public const int Closed = 3;
    public const int Closing = 4;
}

public sealed record AnimationKey(float Time, string Text);

public sealed record AnimationClip(string Name, float Seconds, IReadOnlyList<AnimationKey> Keys, RootPoseTrack? Root = null, string? PoseBlocked = null, bool Loops = false, TelevisionPlaybackPlan.ScreenClip? Screen = null);

public interface IAnimationClips
{
    AnimationClip? Find(string refKey, string animation);

    ReferenceBehaviourGraph? Graph(string refKey) => null;
}

public interface IAnimationSink
{
    void Started(string refKey, AnimationClip clip);

    void Ended(string refKey, AnimationClip clip, bool completed);

    bool Available(string refKey) => true;

    bool Completed(string refKey, AnimationClip clip) => false;

    void Stepped(string refKey, AnimationClip clip, double seconds)
    {
    }
}

public readonly record struct ReferenceAnimationEvent(string RefKey, string Animation, string Name);

public readonly record struct AnimationWake(long Token, bool Completed);

public sealed record AnimationStep(IReadOnlyList<ReferenceAnimationEvent> Events, IReadOnlyList<AnimationWake> Wakes);

internal sealed class AnimationTrack
{
    public AnimationTrack(string refKey, string animation, AnimationClip clip, string? waitEvent, long token)
    {
        RefKey = refKey;
        Animation = animation;
        Clip = clip;
        WaitEvent = waitEvent;
        Token = token;
    }

    public string RefKey { get; }
    public string Animation { get; }
    public AnimationClip Clip { get; }
    public string? WaitEvent { get; }
    public long Token;
    public double Time;
    public int NextKey;
}

internal sealed record AnimationRegistrationEntry(ScriptInstance Instance, PapyrusValue Sender, string SourceKey, string EventName);

internal sealed class ReferenceAnimationPlayback
{
    private readonly IAnimationClips _clips;
    private readonly IAnimationSink? _sink;
    private readonly Dictionary<string, AnimationTrack> _tracks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _states = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _graphStates = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (ReferenceBehaviourGraphVariables Source, ReferenceBehaviourGraphVariables Own)> _graphVariablesCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string Event, Action Then)> _continuations = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<AnimationWake> _released = [];

    public ReferenceAnimationPlayback(IAnimationClips clips, IAnimationSink? sink)
    {
        _clips = clips;
        _sink = sink;
    }

    public int Playing => _tracks.Count;
    public bool HasReleased => _released.Count > 0;
    public int ReleasedCount => _released.Count;
    public IReadOnlyList<AnimationTrack> Tracks => _tracks.Count == 0 ? Array.Empty<AnimationTrack>() : _tracks.Values.ToList();
    public IReadOnlyList<AnimationWake> Released
    {
        get
        {
            if (_released.Count == 0) return Array.Empty<AnimationWake>();
            var copy = _released.ToList();
            _released.Clear();
            return copy;
        }
    }

    public void CopyTracksInto(List<AnimationTrack> target)
    {
        target.Clear();
        foreach (var track in _tracks.Values) target.Add(track);
    }

    public void DrainReleasedInto(List<AnimationWake> target)
    {
        if (_released.Count == 0) return;
        target.AddRange(_released);
        _released.Clear();
    }

    public int? OpenState(string refKey) => _states.TryGetValue(refKey, out var state) ? state : null;

    public bool Play(string refKey, string animation, string? waitEvent = null, long token = 0)
    {
        var move = Transition(refKey, animation);
        var clip = move is { } target ? _clips.Find(refKey, target.Sequence) : null;
        if (clip is null)
        {
            move = null;
            clip = _clips.Find(refKey, animation);
        }
        if (clip is null || !float.IsFinite(clip.Seconds) || clip.Seconds <= 0) return false;
        if (!_tracks.ContainsKey(refKey) && _tracks.Count >= ReferenceAnimations.Capacity) return false;
        Cut(refKey);
        if (move is { } entered) _graphStates[refKey] = entered.State;
        _tracks[refKey] = new AnimationTrack(refKey, animation, clip, waitEvent, token);
        if (ReferenceAnimationNames.Is(animation, ReferenceAnimations.OpenAnimation)) _states[refKey] = ReferenceOpenStates.Opening;
        else if (ReferenceAnimationNames.Is(animation, ReferenceAnimations.CloseAnimation)) _states[refKey] = ReferenceOpenStates.Closing;
        _sink?.Started(refKey, clip);
        return true;
    }

    public bool PlayThen(string refKey, string animation, string eventName, Action then)
    {
        if (Transition(refKey, animation) is null || !Play(refKey, animation)) return false;
        _continuations[refKey] = (eventName, then);
        return true;
    }

    public BehaviourMove? Transition(string refKey, string name) =>
        _clips.Graph(refKey) is { } graph
            ? graph.Next(_graphStates.TryGetValue(refKey, out var state) ? state : graph.Start, name)
            : null;

    private ReferenceBehaviourGraphVariables? VariablesOf(string refKey)
    {
        var graph = _clips.Graph(refKey);
        if (graph?.VariablesState is not { } source) return null;
        if (_graphVariablesCache.TryGetValue(refKey, out var cached) && ReferenceEquals(cached.Source, source)) return cached.Own;
        var own = ReferenceBehaviourGraphVariables.CopyOf(source);
        _graphVariablesCache[refKey] = (source, own);
        return own;
    }

    public bool SetVariable(string refKey, string name, double value)
    {
        if (string.IsNullOrWhiteSpace(refKey) || string.IsNullOrWhiteSpace(name)) return false;
        var variables = VariablesOf(refKey);
        if (variables is null || !variables.TrySetVariable(name, value)) return false;
        var graph = _clips.Graph(refKey);
        if (graph != null) TryAdvanceGraph(refKey, graph, variables);
        return true;
    }

    public bool TryGetVariable(string refKey, string name, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(refKey) || string.IsNullOrWhiteSpace(name)) return false;
        return VariablesOf(refKey)?.TryGetVariable(name, out value) == true;
    }

    public bool SendGraphEvent(string refKey, string eventName)
    {
        if (string.IsNullOrWhiteSpace(refKey) || string.IsNullOrWhiteSpace(eventName)) return false;
        var graph = _clips.Graph(refKey);
        var variables = VariablesOf(refKey);
        if (graph == null || variables == null) return false;
        if (!variables.SendEvent(eventName)) return false;
        return TryAdvanceGraph(refKey, graph, variables);
    }

    private bool TryAdvanceGraph(string refKey, ReferenceBehaviourGraph graph, ReferenceBehaviourGraphVariables variables)
    {
        var current = _graphStates.TryGetValue(refKey, out var state) ? state : graph.Start;
        if (variables.SelectTransition(current) is not { } transition) return true;
        if (!graph.Sequences.TryGetValue(transition.To, out var sequence))
        {
            variables.RestoreEvent(transition);
            return true;
        }
        _graphStates[refKey] = transition.To;
        bool played = Play(refKey, sequence);
        if (!played)
        {
            _graphStates[refKey] = current;
            variables.RestoreEvent(transition);
        }
        return played;
    }

    public string? ActiveGraphClip(string refKey)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return null;
        var graph = _clips.Graph(refKey);
        if (graph == null) return null;
        var current = _graphStates.TryGetValue(refKey, out var state) ? state : graph.Start;
        return graph.Sequences.TryGetValue(current, out var sequence) ? sequence : null;
    }

    public AnimationTrack? Track(string refKey) => _tracks.TryGetValue(refKey, out var track) ? track : null;

    public bool HasTrack(string refKey) => _tracks.ContainsKey(refKey);

    public bool TryTakeContinuation(string refKey, string raisedName, out Action? then)
    {
        then = null;
        if (!_continuations.TryGetValue(refKey, out var next)) return false;
        if (!(ReferenceAnimationNames.Is(raisedName, next.Event) || ReferenceAnimationNames.Is(raisedName, ReferenceAnimations.DoneEvent) && !_tracks.ContainsKey(refKey))) return false;
        _continuations.Remove(refKey);
        then = next.Then;
        return true;
    }

    public void Step(AnimationTrack track, double seconds, List<ReferenceAnimationEvent> events, List<AnimationWake> wakes)
    {
        track.Time += seconds;
        var length = track.Clip.Seconds;
        var loops = track.Clip.Loops;
        _sink?.Stepped(track.RefKey, track.Clip, loops ? track.Time % length : Math.Min(track.Time, length));
        var keys = track.Clip.Keys;
        var cycleEnd = track.Time >= length;
        var done = cycleEnd && !loops;
        var handover = false;
        while (track.NextKey < keys.Count && (cycleEnd || keys[track.NextKey].Time <= track.Time))
        {
            var text = keys[track.NextKey++].Text;
            Raise(track, text, events, wakes);
            handover |= Transition(track.RefKey, text) is not null;
        }
        if (cycleEnd && loops && !handover)
        {
            track.Time %= length;
            track.NextKey = 0;
        }
        if (!done && !handover) return;
        Finish(track, events, wakes);
    }

    public void Cut(string refKey)
    {
        if (!_tracks.Remove(refKey, out var track)) return;
        _continuations.Remove(refKey);
        Settle(track);
        if (track.Token != 0) _released.Add(new AnimationWake(track.Token, false));
        _sink?.Ended(refKey, track.Clip, false);
    }

    public void Clear()
    {
        foreach (var refKey in _tracks.Keys.ToList()) Cut(refKey);
        _released.Clear();
        _states.Clear();
        _graphStates.Clear();
        _continuations.Clear();
        foreach (var cached in _graphVariablesCache.Values) cached.Own.Reset();
    }

    private void Finish(AnimationTrack track, List<ReferenceAnimationEvent> events, List<AnimationWake> wakes)
    {
        Raise(track, ReferenceAnimations.DoneEvent, events, wakes);
        if (track.Token != 0) wakes.Add(new AnimationWake(track.Token, true));
        _tracks.Remove(track.RefKey);
        Settle(track);
        _sink?.Ended(track.RefKey, track.Clip, true);
        if (track.Clip.Keys.FirstOrDefault(key => Transition(track.RefKey, key.Text) is not null) is { } follow)
            Play(track.RefKey, follow.Text);
    }

    private static void Raise(AnimationTrack track, string name, List<ReferenceAnimationEvent> events, List<AnimationWake> wakes)
    {
        events.Add(new ReferenceAnimationEvent(track.RefKey, track.Animation, name));
        if (track.Token == 0 || !ReferenceAnimationNames.Is(name, track.WaitEvent ?? "")) return;
        wakes.Add(new AnimationWake(track.Token, true));
        track.Token = 0;
    }

    private void Settle(AnimationTrack track)
    {
        if (ReferenceAnimationNames.Is(track.Animation, ReferenceAnimations.OpenAnimation)) _states[track.RefKey] = ReferenceOpenStates.Open;
        else if (ReferenceAnimationNames.Is(track.Animation, ReferenceAnimations.CloseAnimation)) _states[track.RefKey] = ReferenceOpenStates.Closed;
    }

    public bool SinkAvailable(AnimationTrack track) => _sink is null || _sink.Available(track.RefKey);

    public bool SinkCompleted(AnimationTrack track) => _sink?.Completed(track.RefKey, track.Clip) == true;
}

internal static class ReferenceAnimationNames
{
    public static bool Is(string animation, string name) => string.Equals(animation, name, StringComparison.OrdinalIgnoreCase);
}

internal sealed class AnimationRegistrationTable
{
    private readonly ReferenceAnimationPlayback playback;
    private readonly List<AnimationRegistrationEntry> _registrations = [];

    public AnimationRegistrationTable(ReferenceAnimationPlayback playback) => this.playback = playback;
    private readonly List<AnimationRegistrationEntry> _unloaded = [];
    private readonly HashSet<string> _charGenSkeletons = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _reloading = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ReferenceAnimationEvent> _posted = [];

    public int Registered => _registrations.Count;
    public int PostedCount => _posted.Count;
    public int Dropped { get; private set; }
    public bool HasPosted => _posted.Count > 0;
    public bool HasReloading => _reloading.Count > 0;
    public bool HasUnloaded => _unloaded.Count > 0;
    public IReadOnlyList<AnimationRegistrationEntry> Entries => _registrations.Count == 0 ? Array.Empty<AnimationRegistrationEntry>() : _registrations.ToList();
    public IReadOnlyList<string> Reloading => _reloading.Count == 0 ? Array.Empty<string>() : _reloading.ToList();

    public bool Post(string refKey, string animation, string name)
    {
        var listened = _registrations.Exists(entry => ReferenceAnimationNames.Is(entry.SourceKey, refKey) && ReferenceAnimationNames.Is(entry.EventName, name))
            || playback.Track(refKey) is { } track && ReferenceAnimationNames.Is(track.WaitEvent ?? "", name);
        if (!listened) return false;
        if (_posted.Count >= ReferenceAnimations.PostCapacity)
        {
            Dropped++;
            return false;
        }
        _posted.Add(new ReferenceAnimationEvent(refKey, animation, name));
        return true;
    }

    public bool Register(ScriptInstance instance, PapyrusValue sender, string sourceKey, string eventName)
    {
        if (_registrations.Exists(entry => Same(entry, instance, sourceKey, eventName))) return true;
        if (_registrations.Count >= ReferenceAnimations.RegistrationCapacity) return false;
        _registrations.Add(new AnimationRegistrationEntry(instance, sender, sourceKey, eventName));
        return true;
    }

    public void Unregister(ScriptInstance instance, string sourceKey, string eventName) =>
        _registrations.RemoveAll(entry => Same(entry, instance, sourceKey, eventName));

    public void UnregisterAll(ScriptInstance instance) => _registrations.RemoveAll(entry => ReferenceEquals(entry.Instance, instance));

    public IReadOnlyList<(ScriptInstance Instance, string SourceKey, string EventName, string SenderIdentity)> AnimationRegistrations =>
        _registrations.Where(entry => !entry.Instance.Detached)
            .Select(entry => (entry.Instance, entry.SourceKey, entry.EventName, SenderIdentityOf(entry.Sender))).ToArray();

    public void ClearRegistrations() => _registrations.Clear();

    public void SetCharGenSkeleton(string refKey, bool has)
    {
        if (!(has ? _charGenSkeletons.Add(refKey) : _charGenSkeletons.Remove(refKey))) return;
        _unloaded.AddRange(_registrations.Where(entry => ReferenceAnimationNames.Is(entry.SourceKey, refKey)));
        _registrations.RemoveAll(entry => ReferenceAnimationNames.Is(entry.SourceKey, refKey));
        _reloading.Add(refKey);
    }

    public IReadOnlyList<ReferenceAnimationEvent> DrainPosted()
    {
        if (_posted.Count == 0) return Array.Empty<ReferenceAnimationEvent>();
        var posted = _posted.ToList();
        _posted.Clear();
        return posted;
    }

    public void PruneMissing(IScriptHost host)
    {
        for (int i = _registrations.Count - 1; i >= 0; i--)
            if (!host.HasInstance(_registrations[i].Instance)) _registrations.RemoveAt(i);
    }

    public IReadOnlyList<AnimationRegistrationEntry> TakeUnloaded(Func<ScriptInstance, bool> canHandle)
    {
        if (_unloaded.Count == 0) return Array.Empty<AnimationRegistrationEntry>();
        var unloaded = _unloaded.Where(entry => canHandle(entry.Instance)).ToList();
        _unloaded.Clear();
        return unloaded;
    }

    public IReadOnlyList<string> TakeReloading()
    {
        if (_reloading.Count == 0) return Array.Empty<string>();
        var reloaded = _reloading.ToList();
        _reloading.Clear();
        return reloaded;
    }

    public void Clear()
    {
        _posted.Clear();
        Dropped = 0;
        _registrations.Clear();
        _unloaded.Clear();
        _charGenSkeletons.Clear();
        _reloading.Clear();
    }

    private static string SenderIdentityOf(PapyrusValue sender)
    {
        if (sender.Reference is EngineObjectReference engine) return engine.Identity;
        if (sender.Reference is ScriptInstance script) return script.Owner?.Key ?? script.ScriptName;
        return "";
    }

    private static bool Same(AnimationRegistrationEntry entry, ScriptInstance instance, string sourceKey, string eventName) =>
        ReferenceEquals(entry.Instance, instance)
        && ReferenceAnimationNames.Is(entry.SourceKey, sourceKey)
        && ReferenceAnimationNames.Is(entry.EventName, eventName);
}

internal sealed class AnimationDelivery
{
    private static readonly Func<ScriptInstance, bool> CanHandleUnloaded =
        static instance => instance.DefinesFunction(ReferenceAnimations.UnregisteredHandlerName);
    private static readonly AnimationStep EmptyStep = new(Array.Empty<ReferenceAnimationEvent>(), Array.Empty<AnimationWake>());

    private readonly ReferenceAnimationPlayback _playback;
    private readonly AnimationRegistrationTable _registrations;
    private readonly List<AnimationTrack> _tracksScratch = [];
    private List<ReferenceAnimationEvent>? _eventsScratch = [];
    private List<AnimationWake>? _wakesScratch = [];

    public AnimationDelivery(ReferenceAnimationPlayback playback, AnimationRegistrationTable registrations)
    {
        _playback = playback;
        _registrations = registrations;
    }

    public int Skipped { get; private set; }
    public int Refused { get; private set; }

    public AnimationStep Advance(double seconds)
    {
        if (_playback.Playing == 0 && !_playback.HasReleased && !_registrations.HasPosted) return EmptyStep;
        var events = new List<ReferenceAnimationEvent>();
        var wakes = new List<AnimationWake>();
        AdvanceInto(seconds, events, wakes);
        return new AnimationStep(events, wakes);
    }

    private void AdvanceInto(double seconds, List<ReferenceAnimationEvent> events, List<AnimationWake> wakes)
    {
        events.Clear();
        wakes.Clear();
        _playback.DrainReleasedInto(wakes);
        CutUnavailableSinks();
        _playback.DrainReleasedInto(wakes);
        DrainPostedEvents(events, wakes);
        StepActiveTracks(seconds, events, wakes);
    }

    private void CutUnavailableSinks()
    {
        if (_playback.Playing == 0) return;
        _playback.CopyTracksInto(_tracksScratch);
        for (int i = 0; i < _tracksScratch.Count; i++)
            if (!_playback.SinkAvailable(_tracksScratch[i])) _playback.Cut(_tracksScratch[i].RefKey);
    }

    private void DrainPostedEvents(List<ReferenceAnimationEvent> events, List<AnimationWake> wakes)
    {
        if (_registrations.PostedCount == 0) return;
        foreach (var posted in _registrations.DrainPosted())
        {
            events.Add(posted);
            if (_playback.Track(posted.RefKey) is { } waiting && waiting.Token != 0 && ReferenceAnimationNames.Is(posted.Name, waiting.WaitEvent ?? ""))
            {
                wakes.Add(new AnimationWake(waiting.Token, true));
                waiting.Token = 0;
            }
        }
    }

    private void StepActiveTracks(double seconds, List<ReferenceAnimationEvent> events, List<AnimationWake> wakes)
    {
        if (_playback.Playing == 0) return;
        if (double.IsFinite(seconds) && seconds > 0)
        {
            _playback.CopyTracksInto(_tracksScratch);
            for (int i = 0; i < _tracksScratch.Count; i++) _playback.Step(_tracksScratch[i], seconds, events, wakes);
        }
        if (_playback.Playing == 0) return;
        _playback.CopyTracksInto(_tracksScratch);
        for (int i = 0; i < _tracksScratch.Count; i++)
            if (_playback.SinkCompleted(_tracksScratch[i])) _playback.Step(_tracksScratch[i], _tracksScratch[i].Clip.Seconds, events, wakes);
    }

    public int Deliver(IScriptHost host, double seconds, Action<ReferenceAnimationEvent>? raised)
    {
        if (_registrations.Registered > 0) _registrations.PruneMissing(host);
        if (_playback.Playing == 0 && !_playback.HasReleased && !_registrations.HasPosted
            && !_registrations.HasReloading && !_registrations.HasUnloaded)
            return 0;
        var reloaded = _registrations.TakeReloading();
        var unloaded = _registrations.HasUnloaded
            ? _registrations.TakeUnloaded(CanHandleUnloaded)
            : Array.Empty<AnimationRegistrationEntry>();
        var delivered = 0;
        if (_playback.Playing > 0 || _playback.HasReleased || _registrations.HasPosted)
        {
            var events = _eventsScratch ?? [];
            var wakes = _wakesScratch ?? [];
            _eventsScratch = null;
            _wakesScratch = null;
            try
            {
                AdvanceInto(seconds, events, wakes);
                for (int i = 0; i < wakes.Count; i++)
                {
                    var wake = wakes[i];
                    host.CompleteLatent(wake.Token, PapyrusValue.FromBool(wake.Completed));
                }
                for (int i = 0; i < unloaded.Count; i++)
                    delivered += Send(host, unloaded[i], ReferenceAnimations.UnregisteredHandlerName, unloaded[i].EventName);
                for (int i = 0; i < events.Count; i++)
                    delivered += DeliverRaised(host, events[i], raised);
            }
            finally
            {
                events.Clear();
                wakes.Clear();
                _eventsScratch ??= events;
                _wakesScratch ??= wakes;
            }
        }
        else
        {
            for (int i = 0; i < unloaded.Count; i++)
                delivered += Send(host, unloaded[i], ReferenceAnimations.UnregisteredHandlerName, unloaded[i].EventName);
        }
        for (int i = 0; i < reloaded.Count; i++) _registrations.Post(reloaded[i], "", ReferenceAnimations.GraphStartEvent);
        return delivered;
    }

    private int DeliverRaised(IScriptHost host, ReferenceAnimationEvent raisedEvent, Action<ReferenceAnimationEvent>? raised)
    {
        raised?.Invoke(raisedEvent);
        if (_playback.TryTakeContinuation(raisedEvent.RefKey, raisedEvent.Name, out var then)) then!();
        var delivered = 0;
        foreach (var entry in _registrations.Entries)
        {
            if (!ReferenceAnimationNames.Is(entry.SourceKey, raisedEvent.RefKey) || !ReferenceAnimationNames.Is(entry.EventName, raisedEvent.Name)) continue;
            delivered += Send(host, entry, ReferenceAnimations.HandlerName, raisedEvent.Name);
        }
        return delivered;
    }

    private int Send(IScriptHost host, AnimationRegistrationEntry entry, string handler, string eventName)
    {
        if (entry.Instance.Detached || !host.HasInstance(entry.Instance) || !entry.Instance.DefinesFunction(handler))
        {
            Skipped++;
            return 0;
        }
        var result = host.RunEvent(entry.Instance, handler, entry.Sender, PapyrusValue.FromString(eventName));
        if (result.Completed || result.Reason == VmStopReason.Waiting) return 1;
        Refused++;
        return 0;
    }

    public void ClearCounters()
    {
        Skipped = 0;
        Refused = 0;
    }
}

public sealed class ReferenceAnimations
{
    public const int Capacity = 64;
    public const int RegistrationCapacity = 256;
    public const int PostCapacity = 256;
    public const string OpenAnimation = "Open";
    public const string CloseAnimation = "Close";
    public const string DoneEvent = "done";
    public const string HandlerName = "OnAnimationEvent";
    public const string UnregisteredHandlerName = "OnAnimationEventUnregistered";
    public const string GraphStartEvent = "initiateStart";

    private static long s_lastToken = 1L << 40;
    private readonly ReferenceAnimationPlayback _playback;
    private readonly AnimationRegistrationTable _registrations;
    private readonly AnimationDelivery _delivery;

    public ReferenceAnimations(IAnimationClips clips, IAnimationSink? sink = null)
    {
        _playback = new ReferenceAnimationPlayback(clips, sink);
        _registrations = new AnimationRegistrationTable(_playback);
        _delivery = new AnimationDelivery(_playback, _registrations);
    }

    public event Action<ReferenceAnimationEvent>? Raised;

    public int Playing => _playback.Playing;
    public int Registered => _registrations.Registered;
    public int Skipped => _delivery.Skipped;
    public int Dropped => _registrations.Dropped;
    public int Refused => _delivery.Refused;

    public static long NextToken() => Interlocked.Increment(ref s_lastToken);

    public bool IsPlaying(string refKey, string animation) =>
        _playback.Track(refKey) is { } track && ReferenceAnimationNames.Is(track.Animation, animation);

    public int? OpenState(string refKey) => _playback.OpenState(refKey);

    public bool SetVariable(string refKey, string name, double value) => _playback.SetVariable(refKey, name, value);

    public bool TryGetVariable(string refKey, string name, out double value) => _playback.TryGetVariable(refKey, name, out value);

    public bool SendGraphEvent(string refKey, string eventName) => _playback.SendGraphEvent(refKey, eventName);

    public string? ActiveGraphClip(string refKey) => _playback.ActiveGraphClip(refKey);

    public bool Play(string refKey, string animation, string? waitEvent = null, long token = 0) =>
        _playback.Play(refKey, animation, waitEvent, token);

    public bool PlayThen(string refKey, string animation, string eventName, Action then) =>
        _playback.PlayThen(refKey, animation, eventName, then);

    public bool Post(string refKey, string animation, string name) => _registrations.Post(refKey, animation, name);

    public bool Register(ScriptInstance instance, PapyrusValue sender, string sourceKey, string eventName) =>
        _registrations.Register(instance, sender, sourceKey, eventName);

    public void Unregister(ScriptInstance instance, string sourceKey, string eventName) =>
        _registrations.Unregister(instance, sourceKey, eventName);

    public void UnregisterAll(ScriptInstance instance) => _registrations.UnregisterAll(instance);

    public IReadOnlyList<(ScriptInstance Instance, string SourceKey, string EventName, string SenderIdentity)> AnimationRegistrations =>
        _registrations.AnimationRegistrations;

    public void ClearRegistrations() => _registrations.ClearRegistrations();

    public bool RegisterRestored(ScriptInstance instance, string sourceKey, string eventName, PapyrusValue sender) =>
        Register(instance, sender, sourceKey, eventName);

    public void SetCharGenSkeleton(string refKey, bool has) => _registrations.SetCharGenSkeleton(refKey, has);

    public AnimationStep Advance(double seconds) => _delivery.Advance(seconds);

    public int Deliver(IScriptHost host, double seconds) => _delivery.Deliver(host, seconds, raised => Raised?.Invoke(raised));

    public void Clear()
    {
        _playback.Clear();
        _registrations.Clear();
        _delivery.ClearCounters();
    }
}
}
