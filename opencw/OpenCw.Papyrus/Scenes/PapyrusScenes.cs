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
        public T Value { get; }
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

public sealed record AliasFillFailure(string Quest, int AliasId, string FillType, bool Required, string Reason);

public sealed record AliasFillReport(IReadOnlyList<AliasFillDef> Fills, IReadOnlyList<AliasFillFailure> Failures)
{
    public bool HasRequiredFailures => Failures.Any(failure => failure.Required);
}

public sealed record ForcedAlias(string Quest, int Alias, string? RefKey);

public sealed record AliasCollection(string Quest, int Alias, IReadOnlyList<string> Refs);

public sealed class QuestAliasResolver(Func<string, IReadOnlyList<AliasFillDef>> fills, Func<AliasFillDef, string?> live, Func<object?>? version = null)
{
    private object? _version;

    private sealed class SlotComparer : IEqualityComparer<(string Quest, int Alias)>
    {
        public static readonly SlotComparer Instance = new();

        public bool Equals((string Quest, int Alias) a, (string Quest, int Alias) b) => a.Alias == b.Alias && FormKeyComparer.Instance.Equals(a.Quest, b.Quest);

        public int GetHashCode((string Quest, int Alias) slot) => HashCode.Combine(FormKeyComparer.Instance.GetHashCode(slot.Quest), slot.Alias);
    }

    private readonly Dictionary<(string Quest, int Alias), string?> _forced = new(SlotComparer.Instance);
    private readonly Dictionary<string, IReadOnlyList<AliasFillDef>> _fills = new(FormKeyComparer.Instance);
    private readonly Dictionary<(string Quest, int Alias), List<string>> _members = new(SlotComparer.Instance);

    public Action<string>? OnReferenceHeld { get; set; }

    private void AlignWithVersion()
    {
        var stamp = version?.Invoke();
        if (ReferenceEquals(stamp, _version)) return;
        _fills.Clear();
        _version = stamp;
    }

    public string? Resolve(string quest, int alias) => Resolve(quest, alias, new HashSet<(string Quest, int Alias)>(SlotComparer.Instance), true);

    public string? Inspect(string quest, int alias) => Resolve(quest, alias, new HashSet<(string Quest, int Alias)>(SlotComparer.Instance), false);

    private string? Resolve(string quest, int alias, HashSet<(string Quest, int Alias)> visited, bool hold)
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
            list = fills(quest);
            if (list.Count > 0) _fills[quest] = list;
        }
        var found = list.FirstOrDefault(fill => fill.AliasId == alias);
        var resolved = found is null ? null
            : found.ExternalQuest is { } externalQuest && found.ExternalAlias is { } externalAlias
                ? Resolve(externalQuest, externalAlias, visited, hold)
                : live(found);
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

    public void InvalidateFills() => _fills.Clear();

    public void ClearAll()
    {
        _forced.Clear();
        _fills.Clear();
        _members.Clear();
    }

    public IReadOnlyList<ForcedAlias> Capture() =>
        _forced.OrderBy(pair => pair.Key.Quest, StringComparer.Ordinal).ThenBy(pair => pair.Key.Alias).Select(pair => new ForcedAlias(pair.Key.Quest, pair.Key.Alias, pair.Value)).ToArray();

    public void Restore(IEnumerable<ForcedAlias> forced, IEnumerable<AliasCollection>? collections = null)
    {
        _forced.Clear();
        _members.Clear();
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
        if (!string.IsNullOrWhiteSpace(refKey)) OnReferenceHeld?.Invoke(refKey);
    }

    public void Clear(string quest, int alias) => _forced[(quest, alias)] = null;

    public void ClearQuest(string quest)
    {
        foreach (var key in _forced.Keys.Where(key => FormKeyComparer.Instance.Equals(key.Quest, quest)).ToArray()) _forced.Remove(key);
        foreach (var key in _members.Keys.Where(key => FormKeyComparer.Instance.Equals(key.Quest, quest)).ToArray()) _members.Remove(key);
    }
}
}
