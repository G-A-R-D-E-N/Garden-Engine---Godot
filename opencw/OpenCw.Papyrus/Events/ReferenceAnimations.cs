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

public sealed record AnimationKey(float Time, string Text, bool Once = false);

public sealed record AnimationClip(string Name, float Seconds, IReadOnlyList<AnimationKey> Keys, RootPoseTrack? Root = null, string? PoseBlocked = null, bool Loops = false, TelevisionPlaybackPlan.ScreenClip? Screen = null);

public interface IAnimationClips
{
    AnimationClip? Find(string refKey, string animation);

    ReferenceBehaviourGraph? Graph(string refKey) => null;

    bool IsActor(string refKey) => false;

    bool Has3D(string refKey) => true;

    bool HasGraph(string refKey) => true;
}

public interface IAnimationSink
{
    void Started(string refKey, AnimationClip clip);

    void Started(string refKey, AnimationClip clip, bool backwards) => Started(refKey, clip);

    void Ended(string refKey, AnimationClip clip, bool completed);

    bool Available(string refKey) => true;

    bool Completed(string refKey, AnimationClip clip) => false;

    void Stepped(string refKey, AnimationClip clip, double seconds)
    {
    }
}

public readonly record struct ReferenceAnimationEvent(string RefKey, string Animation, string Name, string Payload = "", bool TextMatches = false)
{
    public long? LentAt { get; init; }

    public string Text => Payload.Length == 0 ? Name : Name + "." + Payload;

    public bool Is(string eventName) =>
        ReferenceAnimationNames.Is(Name, eventName) || TextMatches && ReferenceAnimationNames.Is(Text, eventName);

    public static ReferenceAnimationEvent? Read(string refKey, string animation, string text, Func<string, bool>? declared)
    {
        if (declared?.Invoke(text) == true) return new ReferenceAnimationEvent(refKey, animation, text);
        var dot = text.IndexOf('.');
        var name = dot < 0 ? text : text[..dot];
        if (declared?.Invoke(name) == false) return null;
        // Invariant: with no declared list the whole text may itself be the event name, so it has to keep matching.
        return dot < 0 ? new ReferenceAnimationEvent(refKey, animation, text) : new ReferenceAnimationEvent(refKey, animation, name, text[(dot + 1)..], declared is null);
    }
}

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
    public ulong Caller;
    public long Order;
    public double Time;
    public int NextKey;
    public bool Looped;
    public bool Backwards { get; init; }
    public List<(string Name, AnimationStamp Stamp)> Owed { get; } = [];
}

internal sealed class ReferenceAnimationPlayback
{
    private readonly IAnimationClips _clips;
    private readonly IAnimationSink? _sink;
    private readonly Dictionary<string, AnimationTrack> _tracks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _states = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _graphStates = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (ReferenceBehaviourGraphVariables Source, ReferenceBehaviourGraphVariables Own)> _graphVariablesCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string Event, Action Then, long Order)> _continuations = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<AnimationWake> _released = [];
    private readonly Dictionary<long, (int Left, bool Completed)> _shared = [];
    private readonly List<(ReferenceAnimationEvent Event, AnimationStamp Stamp)> _queued = [];
    private long _order;
    private const int FeedbackRounds = 5;

    public ReferenceAnimationPlayback(IAnimationClips clips, IAnimationSink? sink)
    {
        _clips = clips;
        _sink = sink;
    }

    public int Playing => _tracks.Count;
    public bool HasReleased => _released.Count > 0;
    public int ReleasedCount => _released.Count;
    public bool HasQueued => _queued.Count > 0;

    public long NextOrder() => ++_order;

    public void Share(long token, int tracks) => _shared[token] = (tracks, true);

    public void CountOff(List<AnimationWake> wakes)
    {
        if (_shared.Count == 0) return;
        for (var i = 0; i < wakes.Count; i++)
        {
            var token = wakes[i].Token;
            if (!_shared.TryGetValue(token, out var held)) continue;
            var completed = held.Completed && wakes[i].Completed;
            if (held.Left == 1)
            {
                _shared.Remove(token);
                wakes[i] = new AnimationWake(token, completed);
            }
            else
            {
                _shared[token] = (held.Left - 1, completed);
                wakes.RemoveAt(i--);
            }
        }
    }

    private void Queue(string refKey, string animation, string name, string payload = "") =>
        _queued.Add((new ReferenceAnimationEvent(refKey, animation, name, payload), new AnimationStamp(NextOrder())));

    public void DrainQueuedInto(List<ReferenceAnimationEvent> events, List<AnimationStamp> stamps)
    {
        _queued.Sort(static (first, second) => first.Stamp.Order.CompareTo(second.Stamp.Order));
        foreach (var (raised, stamp) in _queued)
        {
            events.Add(raised);
            stamps.Add(stamp);
        }
        _queued.Clear();
    }

    public int DeferredCount => _tracks.Values.Sum(track => track.Owed.Count) + _queued.Count(queued => queued.Stamp.Recipients is not null);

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

    public bool Play(string refKey, string animation, string? waitEvent = null, long token = 0, bool backwards = false)
    {
        var move = Transition(refKey, animation);
        var clip = move is { } target ? _clips.Find(refKey, target.Sequence) : null;
        int? alignedState = null;
        if (clip is null)
        {
            move = null;
            clip = _clips.Find(refKey, animation);
            if (clip is not null) alignedState = MatchUniqueGraphSequenceState(refKey, clip.Name);
        }
        if (clip is null || !Start(refKey, animation, clip, move, waitEvent, token, backwards: backwards)) return false;
        if (alignedState is { } state) _graphStates[refKey] = state;
        return true;
    }

    // Align graph state only when a single state owns the clip, without firing synthetic enter/exit notifies.
    private int? MatchUniqueGraphSequenceState(string refKey, string sequence)
    {
        if (_clips.Graph(refKey) is not { } graph) return null;
        int? matched = null;
        foreach (var pair in graph.Sequences)
        {
            if (!ReferenceAnimationNames.Is(pair.Value, sequence)) continue;
            if (matched is not null) return null;
            matched = pair.Key;
        }
        return matched;
    }

    private bool Start(string refKey, string animation, AnimationClip clip, BehaviourMove? move, string? waitEvent, long token,
        long requested = 0, int round = 0, bool backwards = false)
    {
        if (!float.IsFinite(clip.Seconds) || clip.Seconds <= 0) return false;
        if (!_tracks.ContainsKey(refKey) && _tracks.Count >= ReferenceAnimations.Capacity) return false;
        Cut(refKey);
        var mark = NextOrder();
        if (move is { } entered) clip = Enter(refKey, animation, entered.State, clip);
        var track = new AnimationTrack(refKey, animation, clip, waitEvent, token)
        {
            Order = requested == 0 ? mark : requested,
            Backwards = backwards,
            Time = backwards ? clip.Seconds : 0,
            NextKey = backwards ? clip.Keys.Count - 1 : 0,
        };
        _tracks[refKey] = track;
        if (ReferenceAnimationNames.Is(animation, ReferenceAnimations.OpenAnimation)) _states[refKey] = ReferenceOpenStates.Opening;
        else if (ReferenceAnimationNames.Is(animation, ReferenceAnimations.CloseAnimation)) _states[refKey] = ReferenceOpenStates.Closing;
        _sink?.Started(refKey, clip, backwards);
        if (move is { } current && round < FeedbackRounds) FeedBack(track, current.State, mark, round + 1);
        return true;
    }

    private void FeedBack(AnimationTrack track, int state, long mark, int round)
    {
        if (_clips.Graph(track.RefKey) is not { } graph) return;
        var next = _queued
            .Where(queued => queued.Stamp.Order > mark && ReferenceAnimationNames.Is(queued.Event.RefKey, track.RefKey))
            .Select(queued => graph.Next(state, queued.Event.Name))
            .FirstOrDefault(move => move is { } found && found.State != state);
        if (next is not { } target || _clips.Find(track.RefKey, target.Sequence) is not { } clip) return;
        var token = track.Token;
        track.Token = 0;
        if (!Start(track.RefKey, track.Animation, clip, target, track.WaitEvent, token, track.Order, round)) track.Token = token;
    }

    private AnimationClip Enter(string refKey, string animation, int state, AnimationClip clip)
    {
        if (_clips.Graph(refKey) is not { } graph) return clip;
        var from = _graphStates.TryGetValue(refKey, out var current) ? current : graph.Start;
        _graphStates[refKey] = state;
        if (from != state)
        {
            foreach (var (name, payload) in graph.EventsOf(from)?.Exit ?? []) Queue(refKey, animation, name, payload);
            if (graph.ChangeEvent is { } changed) Queue(refKey, animation, changed);
            foreach (var (name, payload) in graph.EventsOf(state)?.Enter ?? []) Queue(refKey, animation, name, payload);
        }
        return graph.WithTriggers(state, clip);
    }

    public bool HasQueuedSince(string refKey, string eventName, long mark) =>
        _queued.Exists(queued => queued.Stamp.Order > mark && ReferenceAnimationNames.Is(queued.Event.RefKey, refKey) && queued.Event.Is(eventName));

    public AnimationTrack? Awaiting(string refKey, string eventName) =>
        Track(refKey) is { } track && (track.Backwards
            ? track.Clip.Keys.Take(track.Clip.Loops ? track.Clip.Keys.Count : track.NextKey + 1)
            : track.Clip.Keys.Skip(track.Clip.Loops ? 0 : track.NextKey))
            .Any(key => !(key.Once && track.Looped) && Read(track, key.Text)?.Is(eventName) == true)
            ? track
            : null;

    private ReferenceAnimationEvent? Read(AnimationTrack track, string text)
    {
        Func<string, bool>? declared = ReferenceBehaviourGraph.IsClipFile(track.Clip.Name) && _clips.Graph(track.RefKey)?.VariablesState is { } variables
            ? variables.HasEvent
            : null;
        return ReferenceAnimationEvent.Read(track.RefKey, track.Animation, text, declared);
    }

    private string? MovingName(AnimationTrack track, string text)
    {
        if (Read(track, text) is not { } raised) return null;
        if (Transition(track.RefKey, raised.Name) is not null) return raised.Name;
        return raised.TextMatches && Transition(track.RefKey, raised.Text) is not null ? raised.Text : null;
    }

    private void QueueOwed(AnimationTrack track)
    {
        foreach (var (name, stamp) in track.Owed) _queued.Add((new ReferenceAnimationEvent(track.RefKey, "", name), stamp));
        track.Owed.Clear();
    }

    public bool PlayThen(string refKey, string animation, string eventName, Action then)
    {
        if (Transition(refKey, animation) is null || !Play(refKey, animation)) return false;
        _continuations[refKey] = (eventName, then, Track(refKey)?.Order ?? NextOrder());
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
        var played = _clips.Find(refKey, sequence) is { } clip
            && Start(refKey, sequence, clip, new BehaviourMove(transition.To, sequence), null, 0);
        if (!played) variables.RestoreEvent(transition);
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

    public bool TryTakeContinuation(ReferenceAnimationEvent raised, long order, out Action? then)
    {
        then = null;
        if (!_continuations.TryGetValue(raised.RefKey, out var next) || order < next.Order) return false;
        var own = raised.LentAt < next.Order ? raised with { TextMatches = false } : raised;
        if (!(own.Is(next.Event) || own.Is(ReferenceAnimations.DoneEvent) && !_tracks.ContainsKey(raised.RefKey))) return false;
        _continuations.Remove(raised.RefKey);
        then = next.Then;
        return true;
    }

    public void Step(AnimationTrack track, double seconds, List<ReferenceAnimationEvent> events, List<AnimationWake> wakes)
    {
        var length = track.Clip.Seconds;
        var loops = track.Clip.Loops;
        if (track.Backwards)
        {
            track.Time -= seconds;
            var cycleEndBack = track.Time <= 0;
            var sample = loops && track.Time < 0 ? ((track.Time % length) + length) % length : Math.Max(0, track.Time);
            _sink?.Stepped(track.RefKey, track.Clip, sample);
            var backKeys = track.Clip.Keys;
            var doneBack = cycleEndBack && !loops;
            float? backHandover = null;
            while (track.NextKey >= 0 && (cycleEndBack || backKeys[track.NextKey].Time >= track.Time))
            {
                var key = backKeys[track.NextKey];
                if (key.Time <= 0 && key.Time < backHandover) break;
                track.NextKey--;
                if (key.Once && track.Looped || Read(track, key.Text) is not { } raised) continue;
                Raise(track, raised, events, wakes);
                if (MovingName(track, key.Text) is not null) backHandover ??= key.Time;
            }
            if (cycleEndBack && loops && backHandover is null)
            {
                track.Time = sample;
                track.NextKey = backKeys.Count - 1;
                track.Looped = true;
            }
            if (!doneBack && backHandover is null) return;
            Finish(track, events, wakes);
            return;
        }
        track.Time += seconds;
        _sink?.Stepped(track.RefKey, track.Clip, loops ? track.Time % length : Math.Min(track.Time, length));
        var keys = track.Clip.Keys;
        var cycleEnd = track.Time >= length;
        var done = cycleEnd && !loops;
        float? handover = null;
        while (track.NextKey < keys.Count && (cycleEnd || keys[track.NextKey].Time <= track.Time))
        {
            var key = keys[track.NextKey];
            if (key.Time >= length && key.Time > handover) break;
            track.NextKey++;
            if (key.Once && track.Looped || Read(track, key.Text) is not { } raised) continue;
            Raise(track, raised, events, wakes);
            if (MovingName(track, key.Text) is not null) handover ??= key.Time;
        }
        if (cycleEnd && loops && handover is null)
        {
            track.Time %= length;
            track.NextKey = 0;
            track.Looped = true;
        }
        if (!done && handover is null) return;
        Finish(track, events, wakes);
    }

    public void Cut(string refKey)
    {
        if (!_tracks.Remove(refKey, out var track)) return;
        _continuations.Remove(refKey);
        QueueOwed(track);
        Settle(track);
        if (track.Token != 0) _released.Add(new AnimationWake(track.Token, false));
        _sink?.Ended(refKey, track.Clip, false);
    }

    public void Claim(long token, ulong caller)
    {
        foreach (var track in _tracks.Values)
            if (track.Token == token) track.Caller = caller;
    }

    public void AbandonDiscarded(IScriptHost host)
    {
        foreach (var track in _tracks.Values)
        {
            if (track.Token == 0 || track.Caller == 0 || host.InstanceAttached(track.Caller)) continue;
            _released.Add(new AnimationWake(track.Token, false));
            track.Token = 0;
        }
    }

    public void Clear()
    {
        foreach (var refKey in _tracks.Keys.ToList()) Cut(refKey);
        _released.Clear();
        _shared.Clear();
        _queued.Clear();
        _states.Clear();
        _graphStates.Clear();
        _continuations.Clear();
        foreach (var cached in _graphVariablesCache.Values) cached.Own.Reset();
    }

    private void Finish(AnimationTrack track, List<ReferenceAnimationEvent> events, List<AnimationWake> wakes)
    {
        Raise(track, new ReferenceAnimationEvent(track.RefKey, track.Animation, ReferenceAnimations.DoneEvent), events, wakes);
        if (track.Token != 0) wakes.Add(new AnimationWake(track.Token, true));
        _tracks.Remove(track.RefKey);
        QueueOwed(track);
        Settle(track);
        _sink?.Ended(track.RefKey, track.Clip, true);
        if (track.Clip.Keys.Select(key => MovingName(track, key.Text)).FirstOrDefault(name => name is not null) is { } follow)
            Play(track.RefKey, follow);
    }

    private static void Raise(AnimationTrack track, ReferenceAnimationEvent raised, List<ReferenceAnimationEvent> events, List<AnimationWake> wakes)
    {
        events.Add(raised);
        track.Owed.RemoveAll(owed => raised.Is(owed.Name));
        if (track.Token == 0 || !raised.Is(track.WaitEvent ?? "")) return;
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
    private List<AnimationStamp>? _stampsScratch = [];

    public AnimationDelivery(ReferenceAnimationPlayback playback, AnimationRegistrationTable registrations)
    {
        _playback = playback;
        _registrations = registrations;
    }

    public int Skipped { get; private set; }
    public int Refused { get; private set; }

    private bool Pending => _playback.Playing > 0 || _playback.HasReleased || _playback.HasQueued || _registrations.HasPosted || _registrations.HasAbandoned;

    public AnimationStep Advance(double seconds)
    {
        if (!Pending) return EmptyStep;
        var events = new List<ReferenceAnimationEvent>();
        var wakes = new List<AnimationWake>();
        AdvanceInto(seconds, events, [], wakes);
        return new AnimationStep(events, wakes);
    }

    private void AdvanceInto(double seconds, List<ReferenceAnimationEvent> events, List<AnimationStamp> stamps, List<AnimationWake> wakes)
    {
        events.Clear();
        stamps.Clear();
        wakes.Clear();
        _registrations.DrainAbandonedInto(wakes);
        _playback.DrainReleasedInto(wakes);
        CutUnavailableSinks();
        _playback.DrainReleasedInto(wakes);
        DrainNotifications(events, stamps, wakes);
        StepActiveTracks(seconds, events, wakes);
        while (stamps.Count < events.Count) stamps.Add(new AnimationStamp(_playback.NextOrder()));
        if (_registrations.HasWaits)
            for (int i = 0; i < events.Count; i++)
                if (!stamps[i].Sent) _registrations.ReleaseWaits(events[i], stamps[i].Order, wakes);
        Coalesce(events, stamps);
        _playback.CountOff(wakes);
    }

    // Invariant: the later of two equal events is the one kept, so a continuation begun between them still runs.
    private static void Coalesce(List<ReferenceAnimationEvent> events, List<AnimationStamp> stamps)
    {
        for (var later = events.Count - 1; later > 0; later--)
            for (var earlier = later - 1; earlier >= 0; earlier--)
            {
                if (stamps[later].Sent || stamps[earlier].Sent) continue;
                var (first, second) = (events[earlier], events[later]);
                if (!ReferenceAnimationNames.Is(first.RefKey, second.RefKey) || !ReferenceAnimationNames.Is(first.Name, second.Name)) continue;
                var same = ReferenceAnimationNames.Is(first.Payload, second.Payload);
                if (!same && !Opposed(first.Payload, second.Payload)) continue;
                var lentAt = stamps[earlier].Order;
                events.RemoveAt(earlier);
                stamps.RemoveAt(earlier);
                later--;
                if (same)
                {
                    if (first.TextMatches && !second.TextMatches) events[later] = second with { TextMatches = true, LentAt = lentAt };
                    continue;
                }
                events.RemoveAt(later);
                stamps.RemoveAt(later);
                break;
            }
    }

    private static bool Opposed(string first, string second) =>
        ReferenceAnimationNames.Is(first, "Enter") && ReferenceAnimationNames.Is(second, "Exit")
        || ReferenceAnimationNames.Is(first, "Exit") && ReferenceAnimationNames.Is(second, "Enter");

    private void DrainNotifications(List<ReferenceAnimationEvent> events, List<AnimationStamp> stamps, List<AnimationWake> wakes)
    {
        _playback.DrainQueuedInto(events, stamps);
        foreach (var (posted, stamp) in _registrations.DrainPosted())
        {
            var at = stamps.FindIndex(later => later.Order > stamp.Order);
            if (at < 0) at = stamps.Count;
            events.Insert(at, posted);
            stamps.Insert(at, stamp);
        }
        for (int i = 0; i < events.Count; i++)
            if (!stamps[i].Sent) Wake(events[i], stamps[i].Order, wakes);
    }

    private void Wake(ReferenceAnimationEvent raised, long order, List<AnimationWake> wakes)
    {
        if (_playback.Track(raised.RefKey) is not { } waiting || waiting.Order > order || waiting.Token == 0
            || !raised.Is(waiting.WaitEvent ?? "")) return;
        wakes.Add(new AnimationWake(waiting.Token, true));
        waiting.Token = 0;
    }

    private void CutUnavailableSinks()
    {
        if (_playback.Playing == 0) return;
        _playback.CopyTracksInto(_tracksScratch);
        for (int i = 0; i < _tracksScratch.Count; i++)
            if (!_playback.SinkAvailable(_tracksScratch[i])) _playback.Cut(_tracksScratch[i].RefKey);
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
        if (_registrations.HasWaits) _registrations.AbandonDiscarded(host);
        if (_playback.Playing > 0) _playback.AbandonDiscarded(host);
        if (!Pending && !_registrations.HasReloading && !_registrations.HasUnloaded)
            return 0;
        var reloaded = _registrations.TakeReloading();
        var unloaded = _registrations.HasUnloaded
            ? _registrations.TakeUnloaded(CanHandleUnloaded)
            : Array.Empty<AnimationRegistrationEntry>();
        var delivered = 0;
        if (Pending)
        {
            var events = _eventsScratch ?? [];
            var wakes = _wakesScratch ?? [];
            var stamps = _stampsScratch ?? [];
            _eventsScratch = null;
            _wakesScratch = null;
            _stampsScratch = null;
            try
            {
                AdvanceInto(seconds, events, stamps, wakes);
                for (int i = 0; i < wakes.Count; i++)
                {
                    var wake = wakes[i];
                    host.CompleteLatent(wake.Token, PapyrusValue.FromBool(wake.Completed));
                }
                for (int i = 0; i < unloaded.Count; i++)
                    delivered += Send(host, unloaded[i], ReferenceAnimations.UnregisteredHandlerName, unloaded[i].EventName);
                for (int i = 0; i < events.Count; i++)
                    delivered += DeliverRaised(host, events[i], stamps[i], raised);
            }
            finally
            {
                events.Clear();
                wakes.Clear();
                _eventsScratch ??= events;
                _wakesScratch ??= wakes;
                _stampsScratch ??= stamps;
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

    private int DeliverRaised(IScriptHost host, ReferenceAnimationEvent raisedEvent, AnimationStamp stamp, Action<ReferenceAnimationEvent>? raised)
    {
        raised?.Invoke(raisedEvent);
        if (_playback.TryTakeContinuation(raisedEvent, stamp.Order, out var then)) then!();
        var delivered = 0;
        foreach (var entry in _registrations.Entries)
        {
            if (!ReferenceAnimationNames.Is(entry.SourceKey, raisedEvent.RefKey) || !raisedEvent.Is(entry.EventName)) continue;
            if (stamp.Recipients?.Contains(entry.Instance) == false) continue;
            delivered += Send(host, entry, ReferenceAnimations.HandlerName, entry.EventName);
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
    private readonly Action<ReferenceAnimationEvent> _raiseEvent;
    private readonly IAnimationClips _clips;
    private readonly HashSet<string> _warned = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _present = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _listened = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _unseen = [];
    private int _probe;

    public Action<string>? Warn { get; set; }

    public ReferenceAnimations(IAnimationClips clips, IAnimationSink? sink = null)
    {
        _clips = clips;
        _playback = new ReferenceAnimationPlayback(clips, sink);
        _registrations = new AnimationRegistrationTable(_playback);
        _delivery = new AnimationDelivery(_playback, _registrations);
        _raiseEvent = OnRaised;
    }

    private void OnRaised(ReferenceAnimationEvent raised) => Raised?.Invoke(raised);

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

    public bool SendRequest(string refKey, string eventName)
    {
        var mark = _playback.NextOrder();
        var accepted = _playback.SendGraphEvent(refKey, eventName);
        var listened = _registrations.Listens(refKey, eventName);
        if (_clips.Graph(refKey)?.Ignores(eventName) == true)
        {
            if (listened) WarnOnce(refKey, eventName, "the graph does not know it, so listeners hear nothing");
            return accepted;
        }
        if (_playback.HasQueuedSince(refKey, eventName, mark)) return accepted || listened;
        if (_playback.Awaiting(refKey, eventName) is { } track)
        {
            _registrations.Defer(track, eventName);
            return accepted || listened;
        }
        if (listened) WarnOnce(refKey, eventName, "no authored source is known, so only registrations hear the sent name");
        return _registrations.Send(refKey, eventName) || accepted;
    }

    public void ReportUnsourced(string refKey, string eventName)
    {
        if (_registrations.Listens(refKey, eventName))
            WarnOnce(refKey, eventName, "no authored source is known, so the sent name is delivered");
    }

    private void WarnOnce(string refKey, string eventName, string reason)
    {
        if (_warned.Add(refKey + "|" + eventName)) Warn?.Invoke($"animation event {eventName} sent to {refKey}: {reason}");
    }

    public bool RefusesWaitingPlay(string refKey, string animation) => RefusesOnActor(refKey, animation, "PlayAnimationAndWait");

    public bool PlayFromScript(string refKey, string animation) => PlayFromScript(refKey, animation, backwards: false);

    public bool PlayFromScript(string refKey, string animation, bool backwards) =>
        !RefusesOnActor(refKey, animation, "PlayAnimation") && Play(refKey, animation, null, 0, backwards);

    public bool PlaySyncedAndWait(string refKey, string animation, string eventName, string? otherKey, string otherAnimation, string otherEvent, long token)
    {
        const string native = "PlaySyncedAnimationAndWaitSS";
        if (otherKey is null)
        {
            if (_warned.Add(native + "|" + refKey)) Warn?.Invoke($"ObjectReference.{native} on {refKey}: the second reference is None, so nothing is sent");
            return false;
        }
        if (RefusesOnActor(refKey, animation, native) || RefusesOnActor(otherKey, otherAnimation, native)) return false;
        var accepted = Play(refKey, animation, eventName, token) ? 1 : 0;
        if (Play(otherKey, otherAnimation, otherEvent, token)) accepted++;
        if (accepted > 0 && token != 0) _playback.Share(token, accepted);
        return accepted > 0;
    }

    private bool RefusesOnActor(string refKey, string animation, string native)
    {
        if (!_clips.IsActor(refKey)) return false;
        if (_warned.Add(native + "|" + refKey + "|" + animation))
            Warn?.Invoke($"ObjectReference.{native} {animation} on {refKey}: it does nothing on an actor");
        return true;
    }

    private string? CannotListen(string refKey) =>
        !_clips.Has3D(refKey) ? "the reference has no 3D"
        : !_clips.HasGraph(refKey) ? "the reference has no behaviour graph"
        : null;

    public bool WaitForEvent(string refKey, string eventName, long token)
    {
        if (string.IsNullOrWhiteSpace(refKey) || string.IsNullOrWhiteSpace(eventName)) return false;
        if (_clips.IsActor(refKey))
        {
            if (_warned.Add("wait|" + refKey + "|" + eventName))
                Warn?.Invoke($"ObjectReference.WaitForAnimationEvent {eventName} on {refKey}: actor behaviour events are not raised, so the script continues");
            return false;
        }
        if (CannotListen(refKey) is { } reason)
        {
            Warn?.Invoke($"ObjectReference.WaitForAnimationEvent {eventName} on {refKey}: {reason}, so the script continues");
            return false;
        }
        _registrations.Wait(refKey, eventName, token);
        _present.Add(refKey);
        return true;
    }

    public void CancelWait(long token) => _registrations.Cancel(token);

    public void Claim(long token, ulong caller)
    {
        _registrations.Claim(token, caller);
        _playback.Claim(token, caller);
    }

    public string? ActiveGraphClip(string refKey) => _playback.ActiveGraphClip(refKey);

    public bool Play(string refKey, string animation, string? waitEvent = null, long token = 0) =>
        _playback.Play(refKey, animation, waitEvent, token);

    public bool Play(string refKey, string animation, string? waitEvent, long token, bool backwards) =>
        _playback.Play(refKey, animation, waitEvent, token, backwards);

    public bool PlayThen(string refKey, string animation, string eventName, Action then) =>
        _playback.PlayThen(refKey, animation, eventName, then);

    public bool Post(string refKey, string animation, string name) => _registrations.Post(refKey, animation, name);

    public bool Register(ScriptInstance instance, PapyrusValue sender, string sourceKey, string eventName)
    {
        var reason = CannotListen(sourceKey);
        if (reason is null)
        {
            _present.Add(sourceKey);
            return _registrations.Register(instance, sender, sourceKey, eventName);
        }
        if (_warned.Add("register|" + sourceKey + "|" + eventName))
            Warn?.Invoke($"RegisterForAnimationEvent {eventName} on {sourceKey}: {reason}, so nothing is registered");
        return false;
    }

    public void Unregister(ScriptInstance instance, string sourceKey, string eventName) =>
        _registrations.Unregister(instance, sourceKey, eventName);

    public void UnregisterAll(ScriptInstance instance) => _registrations.UnregisterAll(instance);

    public IReadOnlyList<(ScriptInstance Instance, string SourceKey, string EventName, string SenderIdentity)> AnimationRegistrations =>
        _registrations.AnimationRegistrations;

    public void ClearRegistrations()
    {
        _registrations.ClearRegistrations();
        _present.Clear();
    }

    private void ReleaseUnloaded()
    {
        if (_registrations.Registered == 0 && !_registrations.HasWaits) return;
        _listened.Clear();
        _unseen.Clear();
        _registrations.CopyKeysInto(_listened);
        foreach (var refKey in _listened)
        {
            if (!_present.Contains(refKey)) _unseen.Add(refKey);
            else if (!_clips.Has3D(refKey))
            {
                _present.Remove(refKey);
                _registrations.Release(refKey);
                _playback.Cut(refKey);
            }
        }
        if (_unseen.Count == 0) return;
        // Invariant: one unseen reference is probed per call, because finding an unloaded one is a scene scan.
        var probed = _unseen[(int)((uint)_probe++ % (uint)_unseen.Count)];
        if (!_clips.Has3D(probed)) return;
        if (_clips.HasGraph(probed)) _present.Add(probed);
        else _registrations.Release(probed);
    }

    // A save is restored before its cells have 3D, so a restored registration is not checked against them.
    public bool RegisterRestored(ScriptInstance instance, string sourceKey, string eventName, PapyrusValue sender) =>
        _registrations.Register(instance, sender, sourceKey, eventName);

    public void SetCharGenSkeleton(string refKey, bool has) => _registrations.SetCharGenSkeleton(refKey, has);

    public AnimationStep Advance(double seconds)
    {
        ReleaseUnloaded();
        return _delivery.Advance(seconds);
    }

    public int Deliver(IScriptHost host, double seconds)
    {
        ReleaseUnloaded();
        return _delivery.Deliver(host, seconds, _raiseEvent);
    }

    public void Clear()
    {
        _playback.Clear();
        _registrations.Clear();
        _delivery.ClearCounters();
        _warned.Clear();
        _present.Clear();
    }
}
}
