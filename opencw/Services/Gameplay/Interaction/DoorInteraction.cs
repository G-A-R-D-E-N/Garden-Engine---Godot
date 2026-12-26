namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::System.Collections.Generic;
using global::OpenCommonwealth.Services.Ui.Lockpick;
using global::OpenCommonwealth.Services.Ui.Trade;
using LockKind = global::Radicle.Interop.Native.LockKind;

public interface IDoorFacts : ILockFacts
{
    DoorDestination? Destination(string refKey);

    IReadOnlyList<string> RandomDestinations(string refKey) => [];

    string? DoorSpace(string refKey) => null;

    RandomDoorCandidate? RandomSelf(string refKey) => null;

    IReadOnlyList<RandomDoorCandidate> RandomCandidates(string entryKey) => [];
}

public sealed class DoorController
{
    private readonly IDoorFacts _facts;
    private readonly ContainerLedger _unlocks;
    private readonly Func<int, int>? _pickRandom;
    private readonly Dictionary<string, RandomLink> _links = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _lastIndex = new(StringComparer.OrdinalIgnoreCase);

    public DoorController(IDoorFacts facts, ContainerLedger? unlocks = null, Func<int, int>? pickRandom = null)
    {
        _facts = facts;
        _unlocks = unlocks ?? new();
        _pickRandom = pickRandom;
    }

    public ILockFacts Facts => _facts;

    public bool IsOpen(string refKey) => _unlocks.IsOpened(refKey);

    public bool IsLocked(string refKey) => LockGate.Current(_facts, refKey, _unlocks) != LockKind.None;

    public void Lock(string refKey)
    {
        _unlocks.MarkLocked(refKey);
        if (_facts.Destination(refKey)?.DoorKey is { Length: > 0 } linked
            && !string.Equals(linked, refKey, StringComparison.OrdinalIgnoreCase))
            _unlocks.MarkLocked(linked);
    }

    public void Unlock(string refKey)
    {
        _unlocks.MarkUnlocked(refKey);
        if (_facts.Destination(refKey)?.DoorKey is { Length: > 0 } linked
            && !string.Equals(linked, refKey, StringComparison.OrdinalIgnoreCase))
            _unlocks.MarkUnlocked(linked);
    }

    public PromptLock PeekLock(string refKey) => PromptLockFor(LockGate.Decide(_facts, refKey, _unlocks).Access);

    private static PromptLock PromptLockFor(LockAccess access)
    {
        if (access == LockAccess.Open) return PromptLock.None;
        if (access == LockAccess.KeyUnlock) return PromptLock.HasKey;
        if (access == LockAccess.Pick) return PromptLock.Pickable;
        return PromptLock.Locked;
    }

    public static bool Pickable(LockKind kind) => kind is >= LockKind.Novice and <= LockKind.Master;

    public DoorOutcome Activate(string refKey, bool loadDoor)
    {
        var access = LockGate.Decide(_facts, refKey, _unlocks).Access;
        if (access == LockAccess.Pick) return new(DoorAction.Lockpick);
        if (access == LockAccess.Refused) return new(DoorAction.Refuse);
        if (access == LockAccess.KeyUnlock) Unlock(refKey);
        return Unlocked(refKey, loadDoor);
    }

    public void MarkPicked(string refKey) => Unlock(refKey);

    public bool RunTravel(DoorOutcome outcome, bool hasLanding, bool targetInCell, bool hostAccepts, DoorTravelActions actions) =>
        RunTravel(outcome, hasLanding, targetInCell, () => hostAccepts, actions);

    public bool RunTravel(DoorOutcome outcome, bool hasLanding, bool targetInCell, Func<bool> hostAccepts, DoorTravelActions actions) =>
        DoorTravelPlanner.RunTravel(
            outcome.Action == DoorAction.Teleport,
            outcome.OpenStateChanged == true,
            hasLanding,
            targetInCell,
            hostAccepts,
            actions);

    private DoorOutcome Unlocked(string refKey, bool loadDoor)
    {
        if (TryLinked(refKey) is { } linked) return linked;
        if (loadDoor) return LoadDoor(refKey);
        if (TryRoll(refKey) is { } rolled) return rolled;
        return Toggle(refKey);
    }

    private DoorOutcome? TryLinked(string refKey) =>
        _pickRandom is not null && _links.TryGetValue(refKey, out var link) ? Linked(link) : null;

    private DoorOutcome LoadDoor(string refKey) =>
        _facts.Destination(refKey) is { } destination ? new(DoorAction.Teleport, destination, OpenStateChanged: true) : new(DoorAction.Refuse);

    private DoorOutcome? TryRoll(string refKey)
    {
        if (_pickRandom is null) return null;
        if (_facts.Destination(refKey) is not null) return null;
        if (RandomListOf(refKey) is not { } list) return null;
        return Roll(refKey, list);
    }

    private IReadOnlyList<string>? RandomListOf(string refKey) =>
        _facts.RandomDestinations(refKey) is { Count: > 0 } list ? list : null;

    private DoorOutcome Toggle(string refKey)
    {
        var open = !_unlocks.IsOpened(refKey);
        _unlocks.SetOpened(refKey, open);
        return new(open ? DoorAction.Open : DoorAction.Close, OpenStateChanged: open);
    }

    private static DoorOutcome Linked(RandomLink link) => new(DoorAction.Teleport, new DoorDestination(link.DoorKey, link.CellKey), link.Distance, link.Landing, OpenStateChanged: true);

    private DoorOutcome Roll(string refKey, IReadOnlyList<string> list)
    {
        var self = _facts.RandomSelf(refKey);
        var memory = MemoryKey(refKey, self);
        if (PickTarget(refKey, list, memory) is not { } target) return new(DoorAction.Refuse);
        _lastIndex[memory] = target.Index;
        var forward = ForwardLink(target);
        LinkBoth(refKey, self, target, forward);
        return Linked(forward);
    }

    private static string MemoryKey(string refKey, RandomDoorCandidate? self) => self?.BaseKey ?? refKey;

    private RandomTeleportTarget? PickTarget(string refKey, IReadOnlyList<string> list, string memory)
    {
        var last = LastIndexOf(memory);
        return RandomTeleportRule.Pick(list, _facts.DoorSpace(refKey), last, _facts.RandomCandidates, _pickRandom!);
    }

    private int? LastIndexOf(string memory) => _lastIndex.TryGetValue(memory, out var index) ? index : null;

    private static RandomLink ForwardLink(RandomTeleportTarget target) =>
        new(target.Door.RefKey, target.Door.CellKey, RandomTeleportRule.Distance(target.Door.BaseFlags), RandomTeleportRule.LandingAt(target.Door));

    private void LinkBoth(string refKey, RandomDoorCandidate? self, RandomTeleportTarget target, RandomLink forward)
    {
        _links[refKey] = forward;
        _links[target.Door.RefKey] = BackwardLink(refKey, self);
    }

    private static RandomLink BackwardLink(string refKey, RandomDoorCandidate? self) =>
        new(refKey, self?.CellKey, RandomTeleportRule.Distance(self?.BaseFlags ?? 0), self is null ? null : RandomTeleportRule.LandingAt(self));
}

}
