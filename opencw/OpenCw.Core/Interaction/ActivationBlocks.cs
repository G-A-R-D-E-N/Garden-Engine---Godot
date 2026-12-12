using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenCommonwealth.Services.Interaction;

public sealed class ActivationBlocks
{
    public const string SectionName = "activation.blocks.json";

    private readonly Dictionary<string, (string RefKey, bool HideText)> _entries = new(StringComparer.Ordinal);

    public void Set(string refKey, bool blocked, bool hideText)
    {
        var key = Normalize(refKey);
        if (blocked) _entries[key] = (refKey, hideText);
        else _entries.Remove(key);
    }

    public bool IsBlocked(string refKey) => _entries.ContainsKey(Normalize(refKey));

    public bool HidesText(string refKey) => _entries.TryGetValue(Normalize(refKey), out var entry) && entry.HideText;

    private readonly Dictionary<string, string> _textOverrides = new(StringComparer.Ordinal);

    public void SetTextOverride(string refKey, string? messageKey)
    {
        if (messageKey is null) _textOverrides.Remove(Normalize(refKey));
        else _textOverrides[Normalize(refKey)] = messageKey;
    }

    public string? TextOverride(string refKey) => _textOverrides.GetValueOrDefault(Normalize(refKey));

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (_entries.Count == 0 && _textOverrides.Count == 0) return new Dictionary<string, byte[]>();
        var blocked = new List<(string RefKey, bool HideText)>(_entries.Count);
        foreach (var entry in _entries.Values) blocked.Add(entry);
        blocked.Sort(static (a, b) => StringComparer.Ordinal.Compare(a.RefKey, b.RefKey));

        var texts = new List<KeyValuePair<string, string>>(_textOverrides.Count);
        foreach (var pair in _textOverrides) texts.Add(pair);
        texts.Sort(static (a, b) => StringComparer.Ordinal.Compare(a.Key, b.Key));

        var rows = new JsonArray();
        for (int i = 0; i < blocked.Count; i++)
            rows.Add((JsonNode)new JsonObject { ["ref"] = blocked[i].RefKey, ["hideText"] = blocked[i].HideText });
        for (int i = 0; i < texts.Count; i++)
            rows.Add((JsonNode)new JsonObject { ["ref"] = texts[i].Key, ["text"] = texts[i].Value });
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(rows.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var held = new Dictionary<string, (string RefKey, bool HideText)>(StringComparer.Ordinal);
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try
            {
                foreach (var node in JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonArray ?? throw new FormatException("activation blocks are not a list"))
                {
                    var key = node?["ref"]?.GetValue<string>() is { Length: > 0 } raw ? raw : throw new FormatException("activation block has no ref");
                    if (node["text"]?.GetValue<string>() is { } text) texts[Normalize(key)] = text;
                    else held[Normalize(key)] = (key, node["hideText"]?.GetValue<bool>() ?? false);
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new FormatException("activation blocks are malformed", ex); }
        }
        _textOverrides.Clear();
        _entries.Clear();
        foreach (var (key, text) in texts) _textOverrides[key] = text;
        foreach (var (key, entry) in held) _entries[key] = entry;
    }

    internal static string Normalize(string refKey)
    {
        var colon = refKey.IndexOf(':');
        if (colon <= 0 || colon == refKey.Length - 1) return refKey;
        var idSpan = refKey.AsSpan(0, colon);
        if (!uint.TryParse(idSpan, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var localId)) return refKey;
        var plugin = refKey[(colon + 1)..].ToLowerInvariant();
        return $"{localId:X8}:{plugin}";
    }
}

public readonly record struct ActivateChildLink(string ChildRefKey, float DelaySeconds);

public readonly record struct DueChildActivation(
    string ParentRefKey,
    string ChildRefKey,
    object? Activator,
    int Hop = 1,
    IReadOnlySet<string>? Visited = null);

public sealed class ActivateParentGraph
{
    public const byte ParentActivateOnlyFlag = 0x01;

    private readonly HashSet<string> _parentOnly = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<ActivateChildLink>> _childrenByParent = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _parentsByChild = new(StringComparer.Ordinal);

    public void Register(string childRefKey, byte? flags, IEnumerable<(string ParentRefKey, float Delay)> parents)
    {
        if (string.IsNullOrWhiteSpace(childRefKey)) return;
        UnregisterChild(childRefKey);
        var childNorm = ActivationBlocks.Normalize(childRefKey);
        if (((flags ?? 0) & ParentActivateOnlyFlag) != 0)
            _parentOnly.Add(childNorm);

        var parentNorms = new List<string>();
        foreach (var (parentRefKey, rawDelay) in parents)
        {
            if (string.IsNullOrWhiteSpace(parentRefKey)) continue;
            var parentNorm = ActivationBlocks.Normalize(parentRefKey);
            var delay = float.IsFinite(rawDelay) && rawDelay > 0f ? rawDelay : 0f;
            if (!_childrenByParent.TryGetValue(parentNorm, out var list))
                _childrenByParent[parentNorm] = list = new List<ActivateChildLink>();
            if (!HasChildLink(list, childNorm, delay))
                list.Add(new ActivateChildLink(childRefKey, delay));
            if (!parentNorms.Contains(parentNorm))
                parentNorms.Add(parentNorm);
        }
        if (parentNorms.Count > 0)
            _parentsByChild[childNorm] = parentNorms;
    }

    public void UnregisterChild(string childRefKey)
    {
        if (string.IsNullOrWhiteSpace(childRefKey)) return;
        var childNorm = ActivationBlocks.Normalize(childRefKey);
        _parentOnly.Remove(childNorm);
        if (!_parentsByChild.Remove(childNorm, out var parents)) return;
        foreach (var parentNorm in parents)
        {
            if (!_childrenByParent.TryGetValue(parentNorm, out var list)) continue;
            for (int i = list.Count - 1; i >= 0; i--)
                if (ActivationBlocks.Normalize(list[i].ChildRefKey) == childNorm) list.RemoveAt(i);
            if (list.Count == 0) _childrenByParent.Remove(parentNorm);
        }
    }

    private static bool HasChildLink(List<ActivateChildLink> list, string childNorm, float delay)
    {
        for (int i = 0; i < list.Count; i++)
            if (ActivationBlocks.Normalize(list[i].ChildRefKey) == childNorm && Math.Abs(list[i].DelaySeconds - delay) < 0.0001f)
                return true;
        return false;
    }

    public bool IsParentActivateOnly(string refKey) =>
        !string.IsNullOrWhiteSpace(refKey) && _parentOnly.Contains(ActivationBlocks.Normalize(refKey));

    public IReadOnlyList<ActivateChildLink> ChildrenOf(string parentRefKey) =>
        !string.IsNullOrWhiteSpace(parentRefKey) && _childrenByParent.TryGetValue(ActivationBlocks.Normalize(parentRefKey), out var list)
            ? list
            : Array.Empty<ActivateChildLink>();

    public void Clear()
    {
        _parentOnly.Clear();
        _childrenByParent.Clear();
        _parentsByChild.Clear();
    }
}

public sealed class DelayedActivationQueue
{
    public const int Capacity = 256;
    public const int MaxChainHops = 16;

    private sealed class Entry(
        string parentRefKey,
        string childRefKey,
        object? activator,
        double remainingSeconds,
        int hop,
        IReadOnlySet<string> visited)
    {
        public string ParentRefKey { get; } = parentRefKey;
        public string ChildRefKey { get; } = childRefKey;
        public object? Activator { get; } = activator;
        public double RemainingSeconds { get; set; } = remainingSeconds;
        public int Hop { get; } = hop;
        public IReadOnlySet<string> Visited { get; } = visited;
    }

    private readonly List<Entry> _pending = new();

    public int Pending => _pending.Count;

    public int Dropped { get; private set; }

    public int EnqueueFromParent(
        string parentRefKey,
        ActivateParentGraph graph,
        object? activator = null,
        IReadOnlySet<string>? visited = null,
        int hop = 0)
    {
        if (hop >= MaxChainHops) return 0;
        var parentNorm = ActivationBlocks.Normalize(parentRefKey);
        var seen = visited is not null
            ? new HashSet<string>(visited, StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        seen.Add(parentNorm);

        var queued = 0;
        foreach (var link in graph.ChildrenOf(parentRefKey))
        {
            var childNorm = ActivationBlocks.Normalize(link.ChildRefKey);
            if (seen.Contains(childNorm)) continue;
            var childVisited = new HashSet<string>(seen, StringComparer.Ordinal) { childNorm };
            if (Enqueue(parentRefKey, link.ChildRefKey, link.DelaySeconds, activator, hop + 1, childVisited))
                queued++;
        }
        return queued;
    }

    public bool Enqueue(
        string parentRefKey,
        string childRefKey,
        float delaySeconds,
        object? activator = null,
        int hop = 1,
        IReadOnlySet<string>? visited = null)
    {
        if (_pending.Count >= Capacity)
        {
            Dropped++;
            return false;
        }
        var delay = float.IsFinite(delaySeconds) && delaySeconds > 0f ? delaySeconds : 0d;
        var chainVisited = visited ?? new HashSet<string>(StringComparer.Ordinal)
        {
            ActivationBlocks.Normalize(parentRefKey),
            ActivationBlocks.Normalize(childRefKey),
        };
        _pending.Add(new Entry(parentRefKey, childRefKey, activator, delay, hop, chainVisited));
        return true;
    }

    public IReadOnlyList<DueChildActivation> Advance(double deltaSeconds)
    {
        if (_pending.Count == 0) return Array.Empty<DueChildActivation>();
        var step = double.IsFinite(deltaSeconds) && deltaSeconds > 0d ? deltaSeconds : 0d;
        List<DueChildActivation>? due = null;
        int write = 0;
        for (int i = 0; i < _pending.Count; i++)
        {
            var entry = _pending[i];
            entry.RemainingSeconds -= step;
            if (entry.RemainingSeconds <= 0d)
            {
                due ??= new List<DueChildActivation>();
                due.Add(new DueChildActivation(entry.ParentRefKey, entry.ChildRefKey, entry.Activator, entry.Hop, entry.Visited));
            }
            else
            {
                _pending[write++] = entry;
            }
        }
        if (write < _pending.Count)
            _pending.RemoveRange(write, _pending.Count - write);
        return due is null ? Array.Empty<DueChildActivation>() : due;
    }

    public void Clear() => _pending.Clear();
}
