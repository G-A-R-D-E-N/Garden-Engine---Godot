namespace OpenCommonwealth.Services.Papyrus.Events
{
using System;
using System.Collections.Generic;
using System.Linq;

public enum AnimationEventKind
{
    Other,
    SoundPlay,
    AttackSwing,
    AttackPreHit,
    AttackHit,
    AttackWindowStart,
    AttackWindowEnd,
    CharGen,
    FaceArchetype,
}

public readonly record struct ClassifiedAnimationEvent(string RefKey, string Name, AnimationEventKind Kind, string Argument);

public interface IAnimationEventConsumer
{
    void Handle(ClassifiedAnimationEvent raised);
}

public static class AnimationEventNames
{
    public const string SoundPlayPrefix = "SoundPlay.";
    public const string SoundPlayAtPrefix = "SoundPlayAt.";
    public const string FaceArchetypePrefix = "AnimFaceArchetype:";

    public static AnimationEventKind Classify(string name, out string argument)
    {
        argument = "";
        if (name.StartsWith(SoundPlayAtPrefix, StringComparison.OrdinalIgnoreCase))
        {
            argument = name[SoundPlayAtPrefix.Length..].Split('.', 2)[0].Trim();
            return argument.Length > 0 ? AnimationEventKind.SoundPlay : AnimationEventKind.Other;
        }
        if (name.StartsWith(SoundPlayPrefix, StringComparison.OrdinalIgnoreCase))
        {
            argument = name[SoundPlayPrefix.Length..].Trim();
            return argument.Length > 0 ? AnimationEventKind.SoundPlay : AnimationEventKind.Other;
        }
        if (name.StartsWith(FaceArchetypePrefix, StringComparison.OrdinalIgnoreCase))
        {
            argument = name[FaceArchetypePrefix.Length..].Trim();
            return argument.Length > 0 ? AnimationEventKind.FaceArchetype : AnimationEventKind.Other;
        }
        return name.ToLowerInvariant() switch
        {
            "weaponswing" or "weaponleftswing" => AnimationEventKind.AttackSwing,
            "prehitframe" => AnimationEventKind.AttackPreHit,
            "hitframe" => AnimationEventKind.AttackHit,
            "attackwinstart" => AnimationEventKind.AttackWindowStart,
            "attackwinend" => AnimationEventKind.AttackWindowEnd,
            "maleatmirror" or "femaleatmirror" or "chargenskeletonreset" or "firstpersoninitialized" or "initiatestart" or "dyn_talkgeneric" or "dyn_donotinterrupt" => AnimationEventKind.CharGen,
            _ => AnimationEventKind.Other,
        };
    }

    public static string? SoundNode(string name) =>
        name.StartsWith(SoundPlayAtPrefix, StringComparison.OrdinalIgnoreCase)
        && name[SoundPlayAtPrefix.Length..].Split('.', 2) is [_, var node] && node.Trim() is { Length: > 0 } trimmed ? trimmed : null;

    public static bool IsFootstep(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var trimmed = name.Trim();
        if (trimmed.StartsWith("SoundPlay.FST", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("SoundPlayAt.FST", StringComparison.OrdinalIgnoreCase))
            return true;
        return trimmed.StartsWith("Foot", StringComparison.OrdinalIgnoreCase)
            && trimmed.Length > 4
            && (trimmed.Equals("FootLeft", StringComparison.OrdinalIgnoreCase)
                || trimmed.Equals("FootRight", StringComparison.OrdinalIgnoreCase)
                || trimmed.Equals("FootFront", StringComparison.OrdinalIgnoreCase)
                || trimmed.Equals("FootBack", StringComparison.OrdinalIgnoreCase)
                || trimmed.Equals("FootLeftBack", StringComparison.OrdinalIgnoreCase)
                || trimmed.Equals("FootRightBack", StringComparison.OrdinalIgnoreCase)
                || trimmed.Equals("FootScuffLeft", StringComparison.OrdinalIgnoreCase)
                || trimmed.Equals("FootScuffRight", StringComparison.OrdinalIgnoreCase)
                || trimmed.Equals("FootJump", StringComparison.OrdinalIgnoreCase)
                || trimmed.Equals("FootLand", StringComparison.OrdinalIgnoreCase)
                || trimmed.Equals("FootSplash", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("FootWalk", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("FootRun", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("FootSprint", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("FootSneak", StringComparison.OrdinalIgnoreCase));
    }
}

public sealed class AnimationEventRouter(Action<string>? log = null)
{
    private readonly List<IAnimationEventConsumer> _consumers = [];

    public int Dispatched { get; private set; }

    public int Faulted { get; private set; }

    public int Consumers => _consumers.Count;

    public void Add(IAnimationEventConsumer consumer)
    {
        if (!_consumers.Contains(consumer)) _consumers.Add(consumer);
    }

    public void Remove(IAnimationEventConsumer consumer) => _consumers.Remove(consumer);

    public bool Dispatch(string refKey, string name)
    {
        if (string.IsNullOrWhiteSpace(refKey) || string.IsNullOrWhiteSpace(name)) return false;
        var raised = new ClassifiedAnimationEvent(refKey, name, AnimationEventNames.Classify(name, out var argument), argument);
        Dispatched++;
        foreach (var consumer in _consumers.ToArray())
        {
            try { consumer.Handle(raised); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Faulted++;
                log?.Invoke($"animation event {name} on {refKey}: {consumer.GetType().Name} failed: {error.Message}");
            }
        }
        return true;
    }
}

public sealed class PapyrusAnimationConsumer(ReferenceAnimations animations, Action<string>? warn = null) : IAnimationEventConsumer
{
    public void Handle(ClassifiedAnimationEvent raised)
    {
        int dropped = animations.Dropped;
        animations.Post(raised.RefKey, "", raised.Name);
        if (dropped == 0 && animations.Dropped > 0) warn?.Invoke($"animation events are being dropped: the Papyrus post queue is full ({ReferenceAnimations.PostCapacity}).");
    }
}

public sealed class AttackTiming : IAnimationEventConsumer
{
    private readonly HashSet<string> _open = new(StringComparer.OrdinalIgnoreCase);

    public event Action<string, AnimationEventKind>? Phase;

    public bool IsWindowOpen(string refKey) => _open.Contains(refKey);

    public void Handle(ClassifiedAnimationEvent raised)
    {
        if (raised.Kind == AnimationEventKind.AttackWindowStart) _open.Add(raised.RefKey);
        else if (raised.Kind == AnimationEventKind.AttackWindowEnd) _open.Remove(raised.RefKey);
        else if (raised.Kind != AnimationEventKind.AttackSwing && raised.Kind != AnimationEventKind.AttackPreHit && raised.Kind != AnimationEventKind.AttackHit) return;
        Phase?.Invoke(raised.RefKey, raised.Kind);
    }

    public void Clear() => _open.Clear();
}

public sealed class MeleeHitWindow : IDisposable
{
    public const double DefaultFallbackSeconds = 0.25;

    private readonly string _actorRefKey;
    private AttackTiming? _timing;
    private Action? _pending;
    private double _remainingSeconds;
    private bool _disposed;

    public MeleeHitWindow(string actorRefKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actorRefKey);
        _actorRefKey = actorRefKey;
    }

    public bool HasPending => _pending is not null;

    public bool IsWindowOpen => _timing?.IsWindowOpen(_actorRefKey) == true;

    public void Bind(AttackTiming? timing)
    {
        if (ReferenceEquals(_timing, timing)) return;
        if (_timing is not null) _timing.Phase -= OnPhase;
        _timing = timing;
        if (_timing is not null && !_disposed) _timing.Phase += OnPhase;
    }

    public void Queue(Action resolveHit, double fallbackSeconds = DefaultFallbackSeconds)
    {
        ArgumentNullException.ThrowIfNull(resolveHit);
        if (_timing is null)
        {
            resolveHit();
            return;
        }
        Flush();
        _pending = resolveHit;
        _remainingSeconds = double.IsFinite(fallbackSeconds) && fallbackSeconds > 0 ? fallbackSeconds : DefaultFallbackSeconds;
    }

    public void Tick(double deltaSeconds)
    {
        if (_pending is null) return;
        if (!double.IsFinite(deltaSeconds) || deltaSeconds <= 0) return;
        _remainingSeconds -= deltaSeconds;
        if (_remainingSeconds <= 0) Flush();
    }

    public void Flush()
    {
        if (_pending is not { } action) return;
        _pending = null;
        _remainingSeconds = 0;
        action();
    }

    public void Clear()
    {
        _pending = null;
        _remainingSeconds = 0;
    }

    private void OnPhase(string refKey, AnimationEventKind kind)
    {
        if (_pending is null) return;
        if (!string.Equals(refKey, _actorRefKey, StringComparison.OrdinalIgnoreCase)) return;
        if (kind is AnimationEventKind.AttackHit or AnimationEventKind.AttackWindowStart or AnimationEventKind.AttackWindowEnd)
            Flush();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_timing is not null)
        {
            _timing.Phase -= OnPhase;
            _timing = null;
        }
        Clear();
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.Events
{
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Vm;

public sealed class DeferredActivations(
    PapyrusEventBridge events,
    Func<string, IReadOnlyList<(string ChildRefKey, float DelaySeconds)>>? activateChildren = null,
    Action<string, PapyrusValue, bool>? onDelivered = null)
{
    public const int Capacity = 256;
    public const int MaxChainHops = 16;

    private readonly List<PendingActivation> _pending = new();

    private sealed class PendingActivation(
        string target,
        PapyrusValue activator,
        double remainingSeconds,
        bool fromActivateParent,
        int hop,
        HashSet<string> visited)
    {
        public string Target { get; } = target;
        public PapyrusValue Activator { get; } = activator;
        public double RemainingSeconds { get; set; } = remainingSeconds;
        public bool FromActivateParent { get; } = fromActivateParent;
        public int Hop { get; } = hop;
        public HashSet<string> Visited { get; } = visited;
    }

    public int Pending => _pending.Count;

    public int Dropped { get; private set; }

    public int Unrouted { get; private set; }

    public static Action<string, PapyrusValue, bool> ChildrenOnly(Action<string, PapyrusValue> childDefault) =>
        (target, activator, fromActivateParent) => { if (fromActivateParent) childDefault(target, activator); };

    public bool Enqueue(string targetKey, PapyrusValue activator) => Enqueue(targetKey, activator, 0, false);

    public bool Enqueue(string targetKey, PapyrusValue activator, double delaySeconds, bool fromActivateParent = false) =>
        EnqueueInternal(targetKey, activator, delaySeconds, fromActivateParent, 0, new HashSet<string>(StringComparer.Ordinal) { NormalizeKey(targetKey) });

    private bool EnqueueInternal(
        string targetKey,
        PapyrusValue activator,
        double delaySeconds,
        bool fromActivateParent,
        int hop,
        HashSet<string> visited)
    {
        if (_pending.Count >= Capacity)
        {
            Dropped++;
            return false;
        }
        var delay = double.IsFinite(delaySeconds) && delaySeconds > 0 ? delaySeconds : 0;
        _pending.Add(new PendingActivation(targetKey, activator, delay, fromActivateParent, hop, visited));
        return true;
    }

    public int EnqueueChildren(string parentKey, PapyrusValue activator) =>
        EnqueueChildren(parentKey, activator, new HashSet<string>(StringComparer.Ordinal) { NormalizeKey(parentKey) }, 0);

    private int EnqueueChildren(string parentKey, PapyrusValue activator, HashSet<string> visited, int hop)
    {
        if (activateChildren is null || hop >= MaxChainHops) return 0;
        var seen = new HashSet<string>(visited, StringComparer.Ordinal) { NormalizeKey(parentKey) };
        var queued = 0;
        foreach (var (childKey, delay) in activateChildren(parentKey))
        {
            var childNorm = NormalizeKey(childKey);
            if (seen.Contains(childNorm)) continue;
            var childVisited = new HashSet<string>(seen, StringComparer.Ordinal) { childNorm };
            if (EnqueueInternal(childKey, activator, delay, fromActivateParent: true, hop + 1, childVisited)) queued++;
        }
        return queued;
    }

    public int Drain() => Drain(0);

    public int Drain(double deltaSeconds)
    {
        if (_pending.Count == 0) return 0;
        var step = double.IsFinite(deltaSeconds) && deltaSeconds > 0 ? deltaSeconds : 0;
        var due = new List<PendingActivation>();
        var keep = new List<PendingActivation>(_pending.Count);
        foreach (var item in _pending)
        {
            item.RemainingSeconds -= step;
            if (item.RemainingSeconds <= 0) due.Add(item);
            else keep.Add(item);
        }
        _pending.Clear();
        _pending.AddRange(keep);

        var sent = 0;
        foreach (var item in due)
        {
            var routed = events.TryFindReference(item.Target, out var owner);
            if (routed) events.Send(new EngineEvent("OnActivate", new[] { item.Activator }, owner));
            else Unrouted++;
            EnqueueChildren(item.Target, item.Activator, item.Visited, item.Hop);
            onDelivered?.Invoke(item.Target, item.Activator, item.FromActivateParent);
            if (routed) sent++;
        }
        return sent;
    }

    public void Clear() => _pending.Clear();

    public sealed record PendingSnapshot(string Target, PapyrusValue Activator, double RemainingSeconds, bool FromActivateParent, int Hop, IReadOnlyList<string> Visited);

    public IReadOnlyList<PendingSnapshot> CapturePending() =>
        _pending.Select(item => new PendingSnapshot(item.Target, item.Activator, item.RemainingSeconds, item.FromActivateParent, item.Hop, item.Visited.ToArray())).ToArray();

    public void RestorePending(IReadOnlyList<PendingSnapshot> saved)
    {
        _pending.Clear();
        foreach (var item in saved)
            _pending.Add(new PendingActivation(item.Target, item.Activator, item.RemainingSeconds, item.FromActivateParent, item.Hop, new HashSet<string>(item.Visited, StringComparer.Ordinal)));
    }

    private static string NormalizeKey(string refKey)
    {
        var colon = refKey.IndexOf(':');
        if (colon <= 0 || colon == refKey.Length - 1)
        {
            return uint.TryParse(refKey, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var bareId)
                ? $"{bareId:X8}"
                : refKey.ToLowerInvariant();
        }
        var idSpan = refKey.AsSpan(0, colon);
        if (!uint.TryParse(idSpan, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var localId))
            return refKey.ToLowerInvariant();
        return $"{localId:X8}:{refKey[(colon + 1)..].ToLowerInvariant()}";
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.Events
{
using System;
using System.Collections.Generic;
using System.Linq;
using Radicle.Interop;

public static class NifAnimationClips
{
    public static AnimationClip? From(IEnumerable<NifAnimSequenceInfo> sequences, Func<int, IReadOnlyList<NifAnimTextKeyInfo>> textKeys, string animation,
        NifRoot? root = null, Func<int, float, IReadOnlyList<NifAnimPoseInfo>>? poses = null)
    {
        foreach (var sequence in sequences)
        {
            if (!string.Equals(sequence.Name, animation, StringComparison.OrdinalIgnoreCase)) continue;
            var seconds = (sequence.StopTime - sequence.StartTime) / sequence.Frequency;
            if (!float.IsFinite(seconds) || seconds <= 0) return null;
            var (track, blocked) = Pose(sequence, seconds, root, poses);
            var keys = Keys(sequence, seconds, textKeys);
            var screen = TelevisionPlaybackPlan.Classify(sequence.Controlled.Select(entry => entry.NodeName), (int)sequence.Cycle, keys, seconds);
            return TelevisionPlaybackPlan.ResolveClip(new AnimationClip(sequence.Name, seconds, keys, track, blocked, screen?.Loops ?? false, screen), screen);
        }
        return null;
    }

    private static (RootPoseTrack? Track, string? Blocked) Pose(NifAnimSequenceInfo sequence, float seconds, NifRoot? root, Func<int, float, IReadOnlyList<NifAnimPoseInfo>>? poses)
    {
        if (root is not { } rest || poses is null || sequence.Controlled.Length == 0) return (null, null);
        var others = sequence.Controlled.Count(entry => !string.Equals(entry.NodeName, rest.Name, StringComparison.OrdinalIgnoreCase));
        if (others > 0) return (null, $"it animates {others} node(s) besides the root, which the merged mesh cannot address");
        try { return RootPoseTrack.From(sequence, rest, time => poses(sequence.Block, time), seconds) is { } track ? (track, null) : (null, "the root pose could not be read"); }
        catch (RadicleException) { return (null, "the root pose could not be read"); }
    }

    private static IReadOnlyList<AnimationKey> Keys(NifAnimSequenceInfo sequence, float seconds, Func<int, IReadOnlyList<NifAnimTextKeyInfo>> textKeys)
    {
        if (sequence.TextKeysRef < 0) return [];
        IReadOnlyList<NifAnimTextKeyInfo> raw;
        try { raw = textKeys(sequence.TextKeysRef); }
        catch (RadicleException) { return []; }
        return raw
            .SelectMany(key => key.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(line => new AnimationKey((key.Time - sequence.StartTime) / sequence.Frequency, line)))
            .Where(key => float.IsFinite(key.Time) && key.Time >= 0 && key.Time <= seconds)
            .OrderBy(key => key.Time)
            .ToList();
    }
}
}
