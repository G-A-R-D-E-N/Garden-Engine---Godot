using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Editor.Scripting;

public sealed record BehaviorGraphEdge(string FromNodeId, string ToNodeId, string Label = "");

public sealed class BehaviorGraphNode
{
    public string Id { get; set; }
    public string Name { get; set; }
    public string ClassName { get; set; }
    public List<string> Children { get; } = [];
    public Dictionary<string, string> Properties { get; } = new(StringComparer.OrdinalIgnoreCase);

    public BehaviorGraphNode(
        string id,
        string name,
        string className,
        IEnumerable<string>? children = null,
        IEnumerable<KeyValuePair<string, string>>? properties = null)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        Name = name ?? string.Empty;
        ClassName = className ?? string.Empty;
        if (children is not null)
        {
            Children.AddRange(children);
        }
        if (properties is not null)
        {
            foreach (var kv in properties)
            {
                Properties[kv.Key] = kv.Value;
            }
        }
    }
}

public sealed record BehaviorPropertyEdit(
    string NodeId,
    string PropertyName,
    string OriginalValue,
    string NewValue);

/// <summary>
/// Pure C# domain model for Havok .hkx behavior graphs:
/// node/edge topology, fuzzy filtering, and staged property edits.
/// </summary>
public sealed class BehaviorGraphStudioModel
{
    private readonly List<BehaviorGraphNode> _nodes = [];
    private readonly List<BehaviorGraphEdge> _edges = [];
    private readonly Dictionary<(string NodeId, string PropertyName), BehaviorPropertyEdit> _stagedEdits = [];

    public IReadOnlyList<BehaviorGraphNode> Nodes => _nodes;
    public IReadOnlyList<BehaviorGraphEdge> Edges => _edges;
    public IReadOnlyDictionary<(string NodeId, string PropertyName), BehaviorPropertyEdit> StagedEdits => _stagedEdits;
    public bool HasStagedEdits => _stagedEdits.Count > 0;

    public void Clear()
    {
        _nodes.Clear();
        _edges.Clear();
        _stagedEdits.Clear();
    }

    public void AddNode(BehaviorGraphNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        int idx = _nodes.FindIndex(n => string.Equals(n.Id, node.Id, StringComparison.Ordinal));
        if (idx >= 0)
        {
            _nodes[idx] = node;
        }
        else
        {
            _nodes.Add(node);
        }
    }

    public void AddEdge(BehaviorGraphEdge edge)
    {
        ArgumentNullException.ThrowIfNull(edge);
        if (!_edges.Contains(edge))
        {
            _edges.Add(edge);
        }
    }

    public void LoadFromNodes(IEnumerable<BehaviorGraphNode> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        Clear();
        foreach (var node in nodes)
        {
            AddNode(node);
        }

        foreach (var node in _nodes)
        {
            foreach (var childId in node.Children)
            {
                AddEdge(new BehaviorGraphEdge(node.Id, childId));
            }
        }
    }

    public BehaviorGraphNode? GetNode(string id) =>
        _nodes.FirstOrDefault(n => string.Equals(n.Id, id, StringComparison.Ordinal));

    public IReadOnlyList<BehaviorGraphNode> GetChildren(string nodeId)
    {
        var node = GetNode(nodeId);
        if (node is null)
            return [];
        return node.Children
            .Select(GetNode)
            .Where(n => n is not null)
            .Cast<BehaviorGraphNode>()
            .ToArray();
    }

    public IReadOnlyList<BehaviorGraphNode> GetParents(string nodeId)
    {
        return _edges
            .Where(e => string.Equals(e.ToNodeId, nodeId, StringComparison.Ordinal))
            .Select(e => GetNode(e.FromNodeId))
            .Where(n => n is not null)
            .Cast<BehaviorGraphNode>()
            .Distinct()
            .ToArray();
    }

    public IReadOnlyList<BehaviorGraphNode> GetRootNodes()
    {
        var childIds = _edges.Select(e => e.ToNodeId).ToHashSet(StringComparer.Ordinal);
        return _nodes.Where(n => !childIds.Contains(n.Id)).ToArray();
    }

    public IReadOnlyList<BehaviorGraphNode> Filter(string query)
    {
        string needle = (query ?? string.Empty).Trim().ToLowerInvariant();
        if (needle.Length == 0)
            return _nodes.ToArray();

        return _nodes
            .Select((node, index) => (node, index, score: ScoreNode(node, needle)))
            .Where(x => x.score >= 0)
            .OrderBy(x => x.score)
            .ThenBy(x => x.index)
            .Select(x => x.node)
            .ToArray();
    }

    public void StagePropertyEdit(string nodeId, string propertyName, string newValue)
    {
        var node = GetNode(nodeId) ?? throw new KeyNotFoundException($"Behavior node '{nodeId}' not found.");
        string original = node.Properties.GetValueOrDefault(propertyName, string.Empty);
        string next = newValue ?? string.Empty;
        var key = (nodeId, propertyName);

        if (string.Equals(original, next, StringComparison.Ordinal))
        {
            _stagedEdits.Remove(key);
        }
        else
        {
            _stagedEdits[key] = new BehaviorPropertyEdit(nodeId, propertyName, original, next);
        }
    }

    public string GetEffectivePropertyValue(string nodeId, string propertyName)
    {
        if (_stagedEdits.TryGetValue((nodeId, propertyName), out var edit))
            return edit.NewValue;
        var node = GetNode(nodeId);
        return node?.Properties.GetValueOrDefault(propertyName, string.Empty) ?? string.Empty;
    }

    public int ApplyStagedEdits()
    {
        int count = _stagedEdits.Count;
        foreach (var edit in _stagedEdits.Values)
        {
            var node = GetNode(edit.NodeId);
            if (node is not null)
            {
                node.Properties[edit.PropertyName] = edit.NewValue;
            }
        }
        _stagedEdits.Clear();
        return count;
    }

    public void RevertStagedEdits() => _stagedEdits.Clear();

    public bool RevertPropertyEdit(string nodeId, string propertyName) =>
        _stagedEdits.Remove((nodeId, propertyName));

    private static int ScoreNode(BehaviorGraphNode node, string needle)
    {
        string name = node.Name.ToLowerInvariant();
        string cls = node.ClassName.ToLowerInvariant();
        string id = node.Id.ToLowerInvariant();

        if (name == needle || id == needle) return 0;
        if (name.StartsWith(needle, StringComparison.Ordinal)) return 1;
        if (name.Contains(needle, StringComparison.Ordinal)) return 2;
        if (cls.Contains(needle, StringComparison.Ordinal)) return 3;
        if (id.Contains(needle, StringComparison.Ordinal)) return 4;

        // Ordered subsequence fuzzy match against name
        int qi = 0;
        for (int i = 0; i < name.Length && qi < needle.Length; i++)
        {
            if (name[i] == needle[qi]) qi++;
        }
        return qi == needle.Length ? 5 : -1;
    }
}
