namespace OpenCommonwealth.Services.Papyrus.Scenes
{
using System;
using System.Collections.Generic;
using System.Linq;

public sealed class PackageOverrideBook<T> where T : class
{
    public sealed class Invocation
    {
        internal Invocation(string actor, string package, T value)
        {
            Actor = actor;
            Package = package;
            Value = value;
        }

        public string Actor { get; }
        public string Package { get; }
        public T Value { get; internal set; }
    }

    private readonly Dictionary<string, List<Invocation>> _byActor = new(StringComparer.Ordinal);

    public int Revision { get; private set; }

    public int Count => _byActor.Values.Sum(list => list.Count);

    public Invocation Begin(string actor, string package, T value)
    {
        if (!_byActor.TryGetValue(actor, out var list)) _byActor[actor] = list = new List<Invocation>();
        var invocation = new Invocation(actor, package, value);
        list.Add(invocation);
        Revision++;
        return invocation;
    }

    public bool End(Invocation invocation)
    {
        if (!_byActor.TryGetValue(invocation.Actor, out var list) || !list.Remove(invocation)) return false;
        if (list.Count == 0) _byActor.Remove(invocation.Actor);
        Revision++;
        return true;
    }

    public bool End(string actor, string package)
    {
        if (!_byActor.TryGetValue(actor, out var list)) return false;
        var invocation = list.LastOrDefault(entry => entry.Package == package);
        return invocation is not null && End(invocation);
    }

    public Invocation? InvocationOf(string actor) => _byActor.TryGetValue(actor, out var list) && list.Count > 0 ? list[^1] : null;

    public T? Of(string actor) => InvocationOf(actor)?.Value;

    public T? Reread(string actor, Func<Invocation, T?> read)
    {
        if (InvocationOf(actor) is not { } invocation) return null;
        if (read(invocation) is { } fresh) invocation.Value = fresh;
        return invocation.Value;
    }

    public void Clear()
    {
        if (_byActor.Count == 0) return;
        _byActor.Clear();
        Revision++;
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.Scenes
{
using System;
using System.Collections.Generic;
using System.Linq;

public sealed record AliasFillDef(string Quest, int AliasId, bool Specific, string Target, string? ExternalQuest = null, int? ExternalAlias = null);

public sealed record AliasCreateDef(string Quest, int AliasId, string Object, int AtAlias, bool Inside, bool Conditioned, bool Disabled);

public sealed record AliasFillFailure(string Quest, int AliasId, string FillType, bool Required, string Reason);

public sealed record AliasFillReport(IReadOnlyList<AliasFillDef> Fills, IReadOnlyList<AliasFillFailure> Failures)
{
    public bool HasRequiredFailures => Failures.Any(failure => failure.Required);
}

public sealed record ForcedAlias(string Quest, int Alias, string? RefKey);

public sealed record AliasCollection(string Quest, int Alias, IReadOnlyList<string> Refs);

public sealed class QuestAliasResolver
{
    private readonly Func<string, IReadOnlyList<AliasFillDef>> _fillsSource;
    private readonly Func<AliasFillDef, string?> _liveSource;
    private readonly Func<object?>? _versionSource;
    private readonly Func<string, string?>? _cellOfAnchor;
    private object? _version;

    public QuestAliasResolver(Func<string, IReadOnlyList<AliasFillDef>> fills, Func<AliasFillDef, string?> live, Func<object?>? version = null)
        : this(fills, live, version, null)
    {
    }

    public QuestAliasResolver(Func<string, IReadOnlyList<AliasFillDef>> fills, Func<AliasFillDef, string?> live, Func<object?>? version, Func<string, string?>? cellOfAnchor)
    {
        _fillsSource = fills;
        _liveSource = live;
        _versionSource = version;
        _cellOfAnchor = cellOfAnchor;
    }

    private sealed class SlotComparer : IEqualityComparer<(string Quest, int Alias)>
    {
        public static readonly SlotComparer Instance = new();

        public bool Equals((string Quest, int Alias) a, (string Quest, int Alias) b) => a.Alias == b.Alias && FormKeyComparer.Instance.Equals(a.Quest, b.Quest);

        public int GetHashCode((string Quest, int Alias) slot) => HashCode.Combine(FormKeyComparer.Instance.GetHashCode(slot.Quest), slot.Alias);
    }

    private readonly Dictionary<(string Quest, int Alias), string?> _forced = new(SlotComparer.Instance);
    private readonly Dictionary<string, IReadOnlyList<AliasFillDef>> _fills = new(FormKeyComparer.Instance);
    private readonly Dictionary<(string Quest, int Alias), List<string>> _members = new(SlotComparer.Instance);
    private readonly Dictionary<(string Quest, int Alias), (AliasCreateDef Create, Func<string, AliasCreateDef, string?> PlaceAt, IReadOnlyList<(string Quest, int Alias)> Anchors, List<string> Targets)> _pendingCreates = new(SlotComparer.Instance);
    private readonly Dictionary<(string Quest, int Alias), HashSet<(string Quest, int Alias)>> _createWaiters = new(SlotComparer.Instance);
    private readonly Dictionary<string, HashSet<(string Quest, int Alias)>> _createsByTarget = new(FormKeyComparer.Instance);
    private readonly HashSet<(string Quest, int Alias)> _unindexedCreates = new(SlotComparer.Instance);
    private int _remainingPlacementBudget = int.MaxValue;

    public Action<string>? OnReferenceHeld { get; set; }

    public event Action<string>? AliasChanged;

    public QuestAliasGrants Grants { get; } = new();

    private void AlignWithVersion()
    {
        var stamp = _versionSource?.Invoke();
        if (ReferenceEquals(stamp, _version)) return;
        _fills.Clear();
        _version = stamp;
    }

    public string? Resolve(string quest, int alias) => Resolve(quest, alias, new HashSet<(string Quest, int Alias)>(SlotComparer.Instance), true);

    public bool TryForced(string quest, int alias, out string? value) => _forced.TryGetValue((quest, alias), out value);

    public string? Inspect(string quest, int alias) => Resolve(quest, alias, new HashSet<(string Quest, int Alias)>(SlotComparer.Instance), false);

    public string? Inspect(string quest, int alias, Func<string, IReadOnlyList<AliasFillDef>> fillsSource) =>
        Resolve(quest, alias, new HashSet<(string Quest, int Alias)>(SlotComparer.Instance), false, fillsSource);

    // Constraint: the copy shares no mutable state and reads no live world, so one worker thread may use it while the game keeps running.
    public QuestAliasResolver Snapshot(Func<string, IReadOnlyList<AliasFillDef>> records, IReadOnlyList<(string NpcKey, string BaseKey, string RefKey)> living, Func<string, bool> exists)
    {
        var copy = new QuestAliasResolver(records, fill => fill.Specific
            // Constraint: the player reference counts as present even without a record.
            ? FormKeyComparer.Instance.Equals(fill.Target, SceneRuntime.PlayerRefKey) || exists(fill.Target) ? fill.Target : null
            : living.FirstOrDefault(npc => Matches(npc, fill.Target)).RefKey);
        foreach (var pair in _forced) copy._forced[pair.Key] = pair.Value;
        return copy;
    }

    private static bool Matches((string NpcKey, string BaseKey, string RefKey) npc, string target) =>
        FormKeyComparer.Instance.Equals(npc.NpcKey, target) || FormKeyComparer.Instance.Equals(npc.BaseKey, target);

    private string? Resolve(string quest, int alias, HashSet<(string Quest, int Alias)> visited, bool hold, Func<string, IReadOnlyList<AliasFillDef>>? fillsOverride = null)
    {
        if (!visited.Add((quest, alias))) return null;
        if (_forced.TryGetValue((quest, alias), out var forced))
        {
            if (hold && !string.IsNullOrWhiteSpace(forced)) OnReferenceHeld?.Invoke(forced);
            return forced;
        }
        AlignWithVersion();
        if (!_fills.TryGetValue(quest, out var list))
        {
            list = (fillsOverride ?? _fillsSource)(quest);
            if (list.Count > 0) _fills[quest] = list;
        }
        var found = list.FirstOrDefault(fill => fill.AliasId == alias);
        var resolved = found is null ? null
            : found.ExternalQuest is { } externalQuest && found.ExternalAlias is { } externalAlias
                ? Resolve(externalQuest, externalAlias, visited, hold, fillsOverride)
                // Constraint: the player is never among the live NPCs, so a unique-actor fill on the player base must be answered here.
                : !found.Specific && FormKeyComparer.Instance.Equals(found.Target, SceneRuntime.PlayerBaseKey)
                    ? SceneRuntime.PlayerRefKey
                    : _liveSource(found);
        if (hold && !string.IsNullOrWhiteSpace(resolved)) OnReferenceHeld?.Invoke(resolved);
        return resolved;
    }

    public IEnumerable<(string Quest, int Alias)> ActiveSlotsFor(string refKey)
    {
        AlignWithVersion();
        foreach (var pair in _forced)
            if (pair.Value is { } forced && FormKeyComparer.Instance.Equals(forced, refKey))
                yield return pair.Key;
        foreach (var list in _fills.Values.ToArray())
            foreach (var fill in list)
            {
                if (_forced.ContainsKey((fill.Quest, fill.AliasId))) continue;
                if (Resolve(fill.Quest, fill.AliasId) is { } resolved && FormKeyComparer.Instance.Equals(resolved, refKey))
                    yield return (fill.Quest, fill.AliasId);
            }
    }

    public IEnumerable<(string Quest, int Alias)> UniqueSlotsOf(
        string refKey,
        IReadOnlyList<(string NpcKey, string BaseKey, string RefKey)> placed,
        Func<string, IReadOnlyList<AliasFillDef>>? fillsSource = null)
    {
        AlignWithVersion();
        foreach (var list in _fills.Values.ToArray())
            foreach (var fill in list)
                if (!fill.Specific && !AnchorChainOf(fill.Quest, fill.AliasId).Any(slot => _forced.ContainsKey(slot))
                    && Resolve(fill.Quest, fill.AliasId, new HashSet<(string Quest, int Alias)>(SlotComparer.Instance), false, fillsSource) is null
                    && FormKeyComparer.Instance.Equals(placed.FirstOrDefault(npc => Matches(npc, fill.Target)).RefKey, refKey))
                    yield return (fill.Quest, fill.AliasId);
    }

    public void CreateReferences(IEnumerable<AliasCreateDef> creates, Func<string, AliasCreateDef, string?> placeAt)
    {
        var queued = new List<((string Quest, int Alias) Slot, AliasCreateDef Create)>();
        foreach (var create in creates)
        {
            if (create.Inside || create.Conditioned) continue;
            var slot = (create.Quest, create.AliasId);
            if (_forced.ContainsKey(slot))
            {
                RemovePendingCreate(slot);
                continue;
            }
            AddPendingCreate(slot, create, placeAt);
            queued.Add((slot, create));
        }
        foreach (var (slot, create) in queued)
        {
            if (_forced.ContainsKey(slot) || TryPlaceCreate(create, placeAt))
                RemovePendingCreate(slot);
        }
    }

    public void RetryCreates() => RetryCreates(int.MaxValue);

    public void RetryCreates(int maxPlacements)
    {
        var budget = Math.Max(0, maxPlacements);
        foreach (var slot in _pendingCreates.Keys.ToArray())
        {
            if (budget <= 0) break;
            budget -= RetryPending(slot) ? 1 : 0;
        }
    }

    public int RetryCreatesForTarget(string targetOrCellKey, int maxPlacements = int.MaxValue)
    {
        if (string.IsNullOrWhiteSpace(targetOrCellKey)) return 0;
        var budget = Math.Max(0, maxPlacements);
        if (budget == 0) return 0;
        var previousBudget = _remainingPlacementBudget;
        _remainingPlacementBudget = Math.Min(previousBudget, budget);
        var startBudget = _remainingPlacementBudget;
        try
        {
            if (_createsByTarget.TryGetValue(targetOrCellKey, out var slots))
            {
                foreach (var slot in slots.ToArray())
                {
                    if (_remainingPlacementBudget <= 0) break;
                    RetryPending(slot);
                }
            }
            if (_remainingPlacementBudget > 0 && _unindexedCreates.Count > 0)
                RetryUnindexedCreates();
            return startBudget - _remainingPlacementBudget;
        }
        finally
        {
            _remainingPlacementBudget = previousBudget == int.MaxValue
                ? int.MaxValue
                : Math.Max(0, previousBudget - (startBudget - _remainingPlacementBudget));
        }
    }

    private void RetryUnindexedCreates()
    {
        foreach (var slot in _unindexedCreates.ToArray())
        {
            if (_remainingPlacementBudget <= 0) break;
            if (RetryPending(slot)) continue;
            if (_pendingCreates.TryGetValue(slot, out var entry) && TargetKeysOf(entry.Anchors).HasCellTarget)
                AddPendingCreate(slot, entry.Create, entry.PlaceAt);
        }
    }

    private bool RetryPending((string Quest, int Alias) slot)
    {
        if (!_pendingCreates.TryGetValue(slot, out var entry)) return false;
        if (_forced.ContainsKey(slot))
        {
            RemovePendingCreate(slot);
            return false;
        }
        if (_remainingPlacementBudget <= 0) return false;
        if (TryPlaceCreate(entry.Create, entry.PlaceAt))
        {
            RemovePendingCreate(slot);
            return true;
        }
        return false;
    }

    public int PendingCreateCountForTarget(string targetOrCellKey) =>
        !string.IsNullOrWhiteSpace(targetOrCellKey) && _createsByTarget.TryGetValue(targetOrCellKey, out var slots) ? slots.Count : 0;

    public bool HasPendingCreatesForTarget(string targetOrCellKey) =>
        PendingCreateCountForTarget(targetOrCellKey) > 0;

    public bool HasPendingCreatesForRetry(string targetOrCellKey) =>
        PendingCreateCountForTarget(targetOrCellKey) > 0 || _unindexedCreates.Count > 0;

    private bool TryPlaceCreate(AliasCreateDef create, Func<string, AliasCreateDef, string?> placeAt)
    {
        if (_remainingPlacementBudget <= 0) return false;
        if (Resolve(create.Quest, create.AtAlias) is not { Length: > 0 } anchor) return false;
        if (placeAt(anchor, create) is not { Length: > 0 } placed) return false;
        if (_remainingPlacementBudget != int.MaxValue) _remainingPlacementBudget--;
        ForceRefTo(create.Quest, create.AliasId, placed);
        return true;
    }

    private void AddPendingCreate((string Quest, int Alias) slot, AliasCreateDef create, Func<string, AliasCreateDef, string?> placeAt)
    {
        RemovePendingCreate(slot);
        var anchors = AnchorChainOf(create.Quest, create.AtAlias);
        var (targets, hasCellTarget) = TargetKeysOf(anchors);
        _pendingCreates[slot] = (create, placeAt, anchors, targets);
        foreach (var anchorSlot in anchors)
        {
            if (!_createWaiters.TryGetValue(anchorSlot, out var waiters))
                _createWaiters[anchorSlot] = waiters = new HashSet<(string Quest, int Alias)>(SlotComparer.Instance);
            waiters.Add(slot);
        }
        if (!hasCellTarget || targets.Count == 0)
            _unindexedCreates.Add(slot);
        foreach (var target in targets)
        {
            if (!_createsByTarget.TryGetValue(target, out var slots))
                _createsByTarget[target] = slots = new HashSet<(string Quest, int Alias)>(SlotComparer.Instance);
            slots.Add(slot);
        }
    }

    private (List<string> Targets, bool HasCellTarget) TargetKeysOf(IReadOnlyList<(string Quest, int Alias)> anchors)
    {
        var targets = new List<string>();
        var hasCellTarget = false;
        foreach (var (quest, alias) in anchors)
        {
            AlignWithVersion();
            var fill = _fills.TryGetValue(quest, out var list) ? list.FirstOrDefault(item => item.AliasId == alias) : null;
            if (fill is not null && !string.IsNullOrWhiteSpace(fill.Target)) targets.Add(fill.Target);
            var resolved = Resolve(quest, alias);
            if (!string.IsNullOrWhiteSpace(resolved))
            {
                targets.Add(resolved);
                if (_cellOfAnchor is null)
                {
                    hasCellTarget = true;
                }
                else if (_cellOfAnchor(resolved) is { Length: > 0 } cell)
                {
                    hasCellTarget = true;
                    targets.Add(cell);
                }
            }
        }
        return (targets, hasCellTarget);
    }

    private void RemovePendingCreate((string Quest, int Alias) slot)
    {
        if (!_pendingCreates.Remove(slot, out var entry)) return;
        foreach (var anchorSlot in entry.Anchors)
        {
            if (_createWaiters.TryGetValue(anchorSlot, out var waiters) && waiters.Remove(slot) && waiters.Count == 0)
                _createWaiters.Remove(anchorSlot);
        }
        _unindexedCreates.Remove(slot);
        foreach (var target in entry.Targets)
        {
            if (_createsByTarget.TryGetValue(target, out var slots) && slots.Remove(slot) && slots.Count == 0)
                _createsByTarget.Remove(target);
        }
    }

    private List<(string Quest, int Alias)> AnchorChainOf(string quest, int alias)
    {
        var chain = new List<(string Quest, int Alias)>();
        var visited = new HashSet<(string Quest, int Alias)>(SlotComparer.Instance);
        var current = (quest, alias);
        while (visited.Add(current))
        {
            chain.Add(current);
            AlignWithVersion();
            if (!_fills.TryGetValue(current.quest, out var list))
            {
                list = _fillsSource(current.quest);
                if (list.Count > 0) _fills[current.quest] = list;
            }
            var fill = list.FirstOrDefault(item => item.AliasId == current.alias);
            if (fill?.ExternalQuest is { } extQuest && fill.ExternalAlias is { } extAlias)
            {
                current = (extQuest, extAlias);
                continue;
            }
            break;
        }
        return chain;
    }

    private void RefreshWaiters((string Quest, int Alias) anchorSlot)
    {
        if (!_createWaiters.TryGetValue(anchorSlot, out var waiters) || waiters.Count == 0) return;
        foreach (var slot in waiters.ToArray())
        {
            if (!_pendingCreates.TryGetValue(slot, out var entry)) continue;
            AddPendingCreate(slot, entry.Create, entry.PlaceAt);
        }
    }

    private void RetryWaiters((string Quest, int Alias) anchorSlot)
    {
        if (!_createWaiters.TryGetValue(anchorSlot, out var waiters) || waiters.Count == 0) return;
        foreach (var slot in waiters.ToArray())
        {
            if (!_pendingCreates.TryGetValue(slot, out var entry)) continue;
            if (_forced.ContainsKey(slot) || (_remainingPlacementBudget > 0 && TryPlaceCreate(entry.Create, entry.PlaceAt)))
                RemovePendingCreate(slot);
            else
                AddPendingCreate(slot, entry.Create, entry.PlaceAt);
        }
    }

    public void InvalidateFills() => _fills.Clear();

    public void ClearAll()
    {
        _forced.Clear();
        _fills.Clear();
        _members.Clear();
        _pendingCreates.Clear();
        _createWaiters.Clear();
        _createsByTarget.Clear();
        _unindexedCreates.Clear();
        Grants.Clear();
    }

    public IReadOnlyList<ForcedAlias> Capture() =>
        _forced.OrderBy(pair => pair.Key.Quest, StringComparer.Ordinal).ThenBy(pair => pair.Key.Alias).Select(pair => new ForcedAlias(pair.Key.Quest, pair.Key.Alias, pair.Value)).ToArray();

    public void Restore(IEnumerable<ForcedAlias> forced, IEnumerable<AliasCollection>? collections = null)
    {
        _forced.Clear();
        _members.Clear();
        _pendingCreates.Clear();
        _createWaiters.Clear();
        _createsByTarget.Clear();
        _unindexedCreates.Clear();
        foreach (var alias in forced)
        {
            _forced[(alias.Quest, alias.Alias)] = alias.RefKey;
            if (!string.IsNullOrWhiteSpace(alias.RefKey)) OnReferenceHeld?.Invoke(alias.RefKey);
        }
        foreach (var collection in collections ?? [])
            foreach (var key in collection.Refs) AddMember(collection.Quest, collection.Alias, key);
    }

    public IReadOnlyList<AliasCollection> CaptureCollections() =>
        _members.Where(pair => pair.Value.Count > 0).OrderBy(pair => pair.Key.Quest, StringComparer.Ordinal).ThenBy(pair => pair.Key.Alias)
            .Select(pair => new AliasCollection(pair.Key.Quest, pair.Key.Alias, pair.Value.ToArray())).ToArray();

    public IReadOnlyList<string> Members(string quest, int alias) => _members.TryGetValue((quest, alias), out var list) ? list : Array.Empty<string>();

    public bool AddMember(string quest, int alias, string refKey)
    {
        if (!_members.TryGetValue((quest, alias), out var list)) _members[(quest, alias)] = list = new List<string>();
        if (list.Contains(refKey, FormKeyComparer.Instance)) return false;
        list.Add(refKey);
        if (!string.IsNullOrWhiteSpace(refKey)) OnReferenceHeld?.Invoke(refKey);
        return true;
    }

    public bool RemoveMember(string quest, int alias, string refKey) =>
        _members.TryGetValue((quest, alias), out var list) && list.RemoveAll(member => FormKeyComparer.Instance.Equals(member, refKey)) > 0;

    public void ClearMembers(string quest, int alias) => _members.Remove((quest, alias));

    public void ForceRefTo(string quest, int alias, string refKey)
    {
        _forced[(quest, alias)] = refKey;
        if (!string.IsNullOrWhiteSpace(refKey))
        {
            OnReferenceHeld?.Invoke(refKey);
            RetryWaiters((quest, alias));
        }
        AliasChanged?.Invoke(quest);
    }

    public void Clear(string quest, int alias)
    {
        _forced[(quest, alias)] = null;
        RefreshWaiters((quest, alias));
        AliasChanged?.Invoke(quest);
    }

    public void ClearQuest(string quest)
    {
        foreach (var key in _forced.Keys.Where(key => FormKeyComparer.Instance.Equals(key.Quest, quest)).ToArray()) _forced.Remove(key);
        foreach (var key in _members.Keys.Where(key => FormKeyComparer.Instance.Equals(key.Quest, quest)).ToArray()) _members.Remove(key);
        foreach (var key in _pendingCreates.Keys.Where(key => FormKeyComparer.Instance.Equals(key.Quest, quest)).ToArray()) RemovePendingCreate(key);
    }
}
}
