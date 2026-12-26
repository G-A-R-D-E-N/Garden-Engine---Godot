using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenCommonwealth.Services.Interaction;

public readonly record struct OwnerOverride(string? Owner, string? ActorRef, bool NoCrime);

public sealed class ReferenceOverrides
{
    public const string SectionName = "papyrus.referenceOverrides.json";

    public static ReferenceOverrides Current { get; } = new();

    private readonly Dictionary<(string Ref, string Keyword), string?> _links = new();
    private readonly Dictionary<string, OwnerOverride> _owners = new(StringComparer.Ordinal);

    public bool IsEmpty => _links.Count == 0 && _owners.Count == 0;

    public void SetLink(string refKey, string? keywordKey, string? target) => _links[LinkKey(refKey, keywordKey)] = target;

    public bool TryGetLink(string refKey, string? keywordKey, out string? target)
    {
        target = null;
        return _links.Count > 0 && _links.TryGetValue(LinkKey(refKey, keywordKey), out target);
    }

    public IReadOnlyList<string> ChildrenOf(string target, string? keywordKey)
    {
        var wantedKeyword = LinkKey("", keywordKey).Item2;
        var wantedTarget = ActivationBlocks.Normalize(target);
        return _links.Where(link => link.Key.Keyword == wantedKeyword && link.Value is not null
                && string.Equals(ActivationBlocks.Normalize(link.Value), wantedTarget, StringComparison.Ordinal))
            .Select(link => link.Key.Ref).ToArray();
    }

    public void SetOwner(string refKey, OwnerOverride owner) => _owners[ActivationBlocks.Normalize(refKey)] = owner;

    public bool TryGetOwner(string refKey, out OwnerOverride owner)
    {
        owner = default;
        return _owners.Count > 0 && _owners.TryGetValue(ActivationBlocks.Normalize(refKey), out owner);
    }

    public void Clear()
    {
        _links.Clear();
        _owners.Clear();
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (IsEmpty) return new Dictionary<string, byte[]>();
        var links = new JsonArray();
        foreach (var (key, target) in _links.OrderBy(pair => pair.Key.Ref, StringComparer.Ordinal).ThenBy(pair => pair.Key.Keyword, StringComparer.Ordinal))
            links.Add((JsonNode)new JsonObject { ["ref"] = key.Ref, ["keyword"] = key.Keyword, ["target"] = target });
        var owners = new JsonArray();
        foreach (var (refKey, held) in _owners.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            owners.Add((JsonNode)new JsonObject { ["ref"] = refKey, ["owner"] = held.Owner, ["actor"] = held.ActorRef, ["noCrime"] = held.NoCrime });
        var root = new JsonObject { ["links"] = links, ["owners"] = owners };
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var links = new Dictionary<(string, string), string?>();
        var owners = new Dictionary<string, OwnerOverride>(StringComparer.Ordinal);
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try
            {
                var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject ?? throw new FormatException("reference overrides are not an object");
                foreach (var node in root["links"] as JsonArray ?? new JsonArray())
                    links[LinkKey(Text(node, "ref"), node!["keyword"]?.GetValue<string>())] = node["target"]?.GetValue<string>();
                foreach (var node in root["owners"] as JsonArray ?? new JsonArray())
                    owners[ActivationBlocks.Normalize(Text(node, "ref"))] = new OwnerOverride(
                        node!["owner"]?.GetValue<string>(), node["actor"]?.GetValue<string>(), node["noCrime"]?.GetValue<bool>() ?? false);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new FormatException("reference overrides are malformed", ex); }
        }
        _links.Clear();
        _owners.Clear();
        foreach (var (key, target) in links) _links[key] = target;
        foreach (var (key, held) in owners) _owners[key] = held;
    }

    private static string Text(JsonNode? node, string name) =>
        node?[name]?.GetValue<string>() is { Length: > 0 } value ? value : throw new FormatException($"reference override has no {name}");

    private static (string, string) LinkKey(string refKey, string? keywordKey) =>
        (ActivationBlocks.Normalize(refKey), string.IsNullOrEmpty(keywordKey) ? "" : ActivationBlocks.Normalize(keywordKey));
}
