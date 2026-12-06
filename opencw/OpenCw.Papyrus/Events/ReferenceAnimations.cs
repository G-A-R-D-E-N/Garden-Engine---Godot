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

public sealed record AnimationClip(string Name, float Seconds, IReadOnlyList<AnimationKey> Keys, RootPoseTrack? Root = null, string? PoseBlocked = null);

public interface IAnimationClips
{
    AnimationClip? Find(string refKey, string animation);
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

public sealed class ReferenceAnimations(IAnimationClips clips, IAnimationSink? sink = null)
{
    public const int Capacity = 64;
    public const int RegistrationCapacity = 256;
    public const int PostCapacity = 256;
    public const string OpenAnimation = "Open";
    public const string CloseAnimation = "Close";
    public const string DoneEvent = "done";
    public const string HandlerName = "OnAnimationEvent";

    private static long s_lastToken = 1L << 40;

    private sealed class Track(string refKey, string animation, AnimationClip clip, string? waitEvent, long token)
    {
        public string RefKey => refKey;
        public string Animation => animation;
        public AnimationClip Clip => clip;
        public string? WaitEvent => waitEvent;
        public long Token = token;
        public double Time;
        public int NextKey;
    }

    private sealed record Registration(ScriptInstance Instance, PapyrusValue Sender, string SourceKey, string EventName);

    private readonly Dictionary<string, Track> _tracks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _states = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<AnimationWake> _released = [];
    private readonly List<Registration> _registrations = [];
    private readonly List<ReferenceAnimationEvent> _posted = [];

    public int Playing => _tracks.Count;

    public int Registered => _registrations.Count;

    public int Skipped { get; private set; }

    public int Dropped { get; private set; }

    public int Refused { get; private set; }

    public static long NextToken() => Interlocked.Increment(ref s_lastToken);

    public int? OpenState(string refKey) => _states.TryGetValue(refKey, out var state) ? state : null;

    public bool Play(string refKey, string animation, string? waitEvent = null, long token = 0)
    {
        if (clips.Find(refKey, animation) is not { } clip || !float.IsFinite(clip.Seconds) || clip.Seconds <= 0) return false;
        if (!_tracks.ContainsKey(refKey) && _tracks.Count >= Capacity) return false;
        Cut(refKey);
        _tracks[refKey] = new Track(refKey, animation, clip, waitEvent, token);
        if (Is(animation, OpenAnimation)) _states[refKey] = ReferenceOpenStates.Opening;
        else if (Is(animation, CloseAnimation)) _states[refKey] = ReferenceOpenStates.Closing;
        sink?.Started(refKey, clip);
        return true;
    }

    public bool Post(string refKey, string animation, string name)
    {
        bool listened = _registrations.Exists(entry => string.Equals(entry.SourceKey, refKey, StringComparison.OrdinalIgnoreCase) && string.Equals(entry.EventName, name, StringComparison.OrdinalIgnoreCase))
            || _tracks.TryGetValue(refKey, out var track) && string.Equals(track.WaitEvent, name, StringComparison.OrdinalIgnoreCase);
        if (!listened) return false;
        if (_posted.Count >= PostCapacity)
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
        if (_registrations.Count >= RegistrationCapacity) return false;
        _registrations.Add(new Registration(instance, sender, sourceKey, eventName));
        return true;
    }

    public void Unregister(ScriptInstance instance, string sourceKey, string eventName) =>
        _registrations.RemoveAll(entry => Same(entry, instance, sourceKey, eventName));

    public AnimationStep Advance(double seconds)
    {
        var events = new List<ReferenceAnimationEvent>();
        var wakes = new List<AnimationWake>(_released);
        _released.Clear();
        foreach (var track in _tracks.Values.ToList())
            if (sink is not null && !sink.Available(track.RefKey)) Cut(track.RefKey);
        wakes.AddRange(_released);
        _released.Clear();
        foreach (var posted in _posted)
        {
            events.Add(posted);
            if (_tracks.TryGetValue(posted.RefKey, out var waiting) && waiting.Token != 0 && string.Equals(posted.Name, waiting.WaitEvent, StringComparison.OrdinalIgnoreCase))
            {
                wakes.Add(new AnimationWake(waiting.Token, true));
                waiting.Token = 0;
            }
        }
        _posted.Clear();
        if (double.IsFinite(seconds) && seconds > 0)
            foreach (var track in _tracks.Values.ToList()) Step(track, seconds, events, wakes);
        foreach (var track in _tracks.Values.ToList())
            if (sink?.Completed(track.RefKey, track.Clip) == true) Finish(track, events, wakes);
        return new AnimationStep(events, wakes);
    }

    public int Deliver(IScriptHost host, double seconds)
    {
        _registrations.RemoveAll(entry => !host.Instances.Contains(entry.Instance));
        var step = Advance(seconds);
        foreach (var wake in step.Wakes) host.CompleteLatent(wake.Token, PapyrusValue.FromBool(wake.Completed));
        var delivered = 0;
        foreach (var raised in step.Events)
            foreach (var entry in _registrations.ToList())
            {
                if (!string.Equals(entry.SourceKey, raised.RefKey, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(entry.EventName, raised.Name, StringComparison.OrdinalIgnoreCase)) continue;
                if (entry.Instance.Detached || !host.Instances.Contains(entry.Instance) || !entry.Instance.DefinesFunction(HandlerName))
                {
                    Skipped++;
                    continue;
                }
                var result = host.RunEvent(entry.Instance, HandlerName, entry.Sender, PapyrusValue.FromString(raised.Name));
                if (result.Completed || result.Reason == VmStopReason.Waiting) delivered++;
                else Refused++;
            }
        return delivered;
    }

    public void Clear()
    {
        foreach (var refKey in _tracks.Keys.ToList()) Cut(refKey);
        _released.Clear();
        _posted.Clear();
        Dropped = 0;
        _registrations.Clear();
        _states.Clear();
    }

    private void Step(Track track, double seconds, List<ReferenceAnimationEvent> events, List<AnimationWake> wakes)
    {
        track.Time += seconds;
        var length = track.Clip.Seconds;
        sink?.Stepped(track.RefKey, track.Clip, Math.Min(track.Time, length));
        var keys = track.Clip.Keys;
        var done = track.Time >= length;
        while (track.NextKey < keys.Count && (done || keys[track.NextKey].Time <= track.Time))
            Raise(track, keys[track.NextKey++].Text, events, wakes);
        if (!done) return;
        Finish(track, events, wakes);
    }

    private void Finish(Track track, List<ReferenceAnimationEvent> events, List<AnimationWake> wakes)
    {
        Raise(track, DoneEvent, events, wakes);
        if (track.Token != 0) wakes.Add(new AnimationWake(track.Token, true));
        _tracks.Remove(track.RefKey);
        Settle(track);
        sink?.Ended(track.RefKey, track.Clip, true);
    }

    private static void Raise(Track track, string name, List<ReferenceAnimationEvent> events, List<AnimationWake> wakes)
    {
        events.Add(new ReferenceAnimationEvent(track.RefKey, track.Animation, name));
        if (track.Token == 0 || !string.Equals(name, track.WaitEvent, StringComparison.OrdinalIgnoreCase)) return;
        wakes.Add(new AnimationWake(track.Token, true));
        track.Token = 0;
    }

    private void Cut(string refKey)
    {
        if (!_tracks.Remove(refKey, out var track)) return;
        Settle(track);
        if (track.Token != 0) _released.Add(new AnimationWake(track.Token, false));
        sink?.Ended(refKey, track.Clip, false);
    }

    private void Settle(Track track)
    {
        if (Is(track.Animation, OpenAnimation)) _states[track.RefKey] = ReferenceOpenStates.Open;
        else if (Is(track.Animation, CloseAnimation)) _states[track.RefKey] = ReferenceOpenStates.Closed;
    }

    private static bool Is(string animation, string name) => string.Equals(animation, name, StringComparison.OrdinalIgnoreCase);

    private static bool Same(Registration entry, ScriptInstance instance, string sourceKey, string eventName) =>
        ReferenceEquals(entry.Instance, instance)
        && string.Equals(entry.SourceKey, sourceKey, StringComparison.OrdinalIgnoreCase)
        && string.Equals(entry.EventName, eventName, StringComparison.OrdinalIgnoreCase);
}
}
