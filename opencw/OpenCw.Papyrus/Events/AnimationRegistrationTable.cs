namespace OpenCommonwealth.Services.Papyrus.Events
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Vm;

internal sealed record AnimationRegistrationEntry(ScriptInstance Instance, PapyrusValue Sender, string SourceKey, string EventName);

internal readonly record struct AnimationStamp(long Order, bool Sent = false, IReadOnlyList<ScriptInstance>? Recipients = null);

internal sealed class AnimationRegistrationTable
{
    private readonly ReferenceAnimationPlayback playback;
    private readonly List<AnimationRegistrationEntry> _registrations = [];

    public AnimationRegistrationTable(ReferenceAnimationPlayback playback) => this.playback = playback;
    private readonly List<AnimationRegistrationEntry> _unloaded = [];
    private readonly HashSet<string> _charGenSkeletons = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _reloading = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(ReferenceAnimationEvent Event, AnimationStamp Stamp)> _posted = [];
    private readonly List<(string RefKey, string EventName, long Token, long Order, ulong Caller)> _waits = [];
    private readonly List<long> _abandoned = [];

    public bool HasWaits => _waits.Count > 0;
    public bool HasAbandoned => _abandoned.Count > 0;

    public void Wait(string refKey, string eventName, long token) => _waits.Add((refKey, eventName, token, playback.NextOrder(), 0UL));

    public void Claim(long token, ulong caller)
    {
        var at = _waits.FindIndex(wait => wait.Token == token);
        if (at >= 0) _waits[at] = _waits[at] with { Caller = caller };
    }

    public void AbandonDiscarded(IScriptHost host)
    {
        for (int i = 0; i < _waits.Count; i++)
        {
            var wait = _waits[i];
            if (wait.Caller == 0 || host.InstanceAttached(wait.Caller)) continue;
            _abandoned.Add(wait.Token);
            _waits.RemoveAt(i--);
        }
    }

    public void DrainAbandonedInto(List<AnimationWake> wakes)
    {
        foreach (var token in _abandoned) wakes.Add(new AnimationWake(token, false));
        _abandoned.Clear();
    }

    public void ReleaseWaits(ReferenceAnimationEvent raised, long order, List<AnimationWake> wakes)
    {
        for (int i = 0; i < _waits.Count; i++)
        {
            var wait = _waits[i];
            if (wait.Order > order || !ReferenceAnimationNames.Is(wait.RefKey, raised.RefKey) || !raised.Is(wait.EventName)) continue;
            wakes.Add(new AnimationWake(wait.Token, true));
            _waits.RemoveAt(i--);
        }
    }

    public bool Listens(string refKey, string name) =>
        _registrations.Exists(entry => Matches(entry, refKey, name))
        || _waits.Exists(wait => ReferenceAnimationNames.Is(wait.RefKey, refKey) && ReferenceAnimationNames.Is(wait.EventName, name))
        || playback.Track(refKey) is { } track && ReferenceAnimationNames.Is(track.WaitEvent ?? "", name);

    private static bool Matches(AnimationRegistrationEntry entry, string refKey, string name) =>
        ReferenceAnimationNames.Is(entry.SourceKey, refKey) && ReferenceAnimationNames.Is(entry.EventName, name);

    public int Registered => _registrations.Count;
    public int Dropped { get; private set; }
    public bool HasPosted => _posted.Count > 0;
    public bool HasReloading => _reloading.Count > 0;
    public bool HasUnloaded => _unloaded.Count > 0;
    public IReadOnlyList<AnimationRegistrationEntry> Entries => _registrations.Count == 0 ? Array.Empty<AnimationRegistrationEntry>() : _registrations.ToList();
    public IReadOnlyList<string> Reloading => _reloading.Count == 0 ? Array.Empty<string>() : _reloading.ToList();

    public bool Post(string refKey, string animation, string text)
    {
        if (ReferenceAnimationEvent.Read(refKey, animation, text, null) is not { } raised) return false;
        if (!(Listens(refKey, raised.Name) || raised.TextMatches && Listens(refKey, raised.Text)) || !HasRoom(_posted.Count)) return false;
        _posted.Add((raised, new AnimationStamp(playback.NextOrder())));
        return true;
    }

    public bool Send(string refKey, string name)
    {
        if (!_registrations.Exists(entry => Matches(entry, refKey, name)) || !HasRoom(_posted.Count)) return false;
        _posted.Add((new ReferenceAnimationEvent(refKey, "", name), new AnimationStamp(playback.NextOrder(), true)));
        return true;
    }

    public void Defer(AnimationTrack track, string name)
    {
        var recipients = _registrations.Where(entry => Matches(entry, track.RefKey, name)).Select(entry => entry.Instance).ToArray();
        if (recipients.Length == 0 || !HasRoom(playback.DeferredCount)) return;
        track.Owed.Add((name, new AnimationStamp(playback.NextOrder(), true, recipients)));
    }

    private bool HasRoom(int held)
    {
        if (held < ReferenceAnimations.PostCapacity) return true;
        Dropped++;
        return false;
    }

    public void Cancel(long token) => _waits.RemoveAll(wait => wait.Token == token);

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
        Unhook(refKey);
        _reloading.Add(refKey);
    }

    public void CopyKeysInto(HashSet<string> keys)
    {
        foreach (var entry in _registrations) keys.Add(entry.SourceKey);
        foreach (var wait in _waits) keys.Add(wait.RefKey);
    }

    public void Release(string refKey)
    {
        Unhook(refKey);
        for (var i = 0; i < _waits.Count; i++)
        {
            if (!ReferenceAnimationNames.Is(_waits[i].RefKey, refKey)) continue;
            _abandoned.Add(_waits[i].Token);
            _waits.RemoveAt(i--);
        }
    }

    private void Unhook(string refKey)
    {
        _unloaded.AddRange(_registrations.Where(entry => ReferenceAnimationNames.Is(entry.SourceKey, refKey)));
        _registrations.RemoveAll(entry => ReferenceAnimationNames.Is(entry.SourceKey, refKey));
    }

    public IReadOnlyList<(ReferenceAnimationEvent Event, AnimationStamp Stamp)> DrainPosted()
    {
        if (_posted.Count == 0) return Array.Empty<(ReferenceAnimationEvent, AnimationStamp)>();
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
        _abandoned.AddRange(_waits.Select(wait => wait.Token));
        _waits.Clear();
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
}
