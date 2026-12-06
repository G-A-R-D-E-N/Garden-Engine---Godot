using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Text;
using System;
using Godot;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Placement;
using OpenCommonwealth.Services;
using Radicle.Interop;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

public static class ActorEnableState
{
    public const string DisabledMeta = "fo4_initially_disabled";
    public const string ParentMeta = "fo4_enable_parent";
    public const string OppositeMeta = "fo4_enable_parent_opposite";

    private static readonly Dictionary<string, bool> Changed = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Warned = new(StringComparer.Ordinal);
    private static EnableLinks? _radicle;
    private static readonly LoadSession.EnvStamp RadicleStamp = new();

    private static readonly Func<string, EnableLink<string>?> RadicleLinks = RadicleLink;
    private static List<RefEnableOverride>? _overrides;
    private static int _overridesVersion = -1;

    /* Constraint: a custom Links (probes and streaming tests with non-FormKey keys) bypasses Radicle and uses the managed chain walk. */
    public static Func<string, EnableLink<string>?> Links { get; set; } = RadicleLinks;

    public static bool IsEnabled(Node3D marker) => IsEnabled(marker, true);

    public static bool IsEnabled(string refKey, bool withOverrides = true)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return false;
        try
        {
            if (Links == RadicleLinks && RadicleVerdict(refKey, withOverrides) is { } verdict) return verdict;
            if (Links(refKey) is { } link)
                return EnableState.Enabled(refKey, link, Lookup, withOverrides ? StateOf : _ => null);
            return withOverrides ? StateOf(refKey) ?? true : true;
        }
        catch (Exception ex)
        {
            WarnOnce("throw:" + refKey, $"{refKey}: enable chain failed ({ex.GetType().Name}: {ex.Message}); falling back to override state.");
            return withOverrides ? StateOf(refKey) ?? true : true;
        }
    }

    public static bool IsEnabled(Node3D marker, bool withOverrides)
    {
        bool disabled = marker.GetMeta(DisabledMeta, false).AsBool();
        try
        {
            if (Links == RadicleLinks && RadicleVerdict(marker.GetMeta(CellTscnWriter.FormKeyMeta, "").AsString(), withOverrides) is { } verdict) return verdict;
            string parent = marker.GetMeta(ParentMeta, "").AsString();
            var own = EnableLink<string>.Of(disabled, parent, marker.GetMeta(OppositeMeta, false).AsBool());
            return EnableState.Enabled(marker.GetMeta(CellTscnWriter.FormKeyMeta, "").AsString(), own, Lookup, withOverrides ? StateOf : _ => null);
        }
        catch (Exception ex)
        {
            WarnOnce("throw:" + marker.GetMeta(CellTscnWriter.FormKeyMeta, "").AsString(), $"{marker.Name}: enable chain failed ({ex.GetType().Name}: {ex.Message}); using the ref's own flag.");
            return !disabled;
        }
    }

    /* Constraint: null means Radicle cannot decide (no environment, not a placed reference, bad key) and the caller falls back to the marker's own metadata. */
    internal static bool? RadicleVerdict(string refKey, bool withOverrides)
    {
        if (!GameLoader.TryParseKey(refKey, out var key)) return null;
        try
        {
            var env = GameLoader.Records.Environment;
            if (env.Winner(key) is not { } placed || env.Info(placed).Deleted) return null;
            return env.RefEnableState(placed, withOverrides ? CurrentOverrides() : null).Enabled;
        }
        catch (Exception ex)
        {
            WarnOnce("radicle-verdict:" + refKey, $"{refKey}: Radicle enable state failed ({ex.GetType().Name}: {ex.Message}); using the marker's own flags.");
            return null;
        }
    }

    private static List<RefEnableOverride> CurrentOverrides()
    {
        if (_overrides != null && _overridesVersion == Version) return _overrides;
        var byKey = new Dictionary<RadicleKey, bool>();
        foreach (var (refKey, enabled) in Changed)
            if (GameLoader.TryParseKey(refKey, out var key)) byKey[key] = enabled;
        _overridesVersion = Version;
        return _overrides = byKey.Select(pair => new RefEnableOverride(pair.Key, pair.Value)).ToList();
    }

    public static EnableLink<string>? SafeLink(string refKey)
    {
        try { return Lookup(refKey); }
        catch (Exception ex)
        {
            WarnOnce("link-throw:" + refKey, $"enable link {refKey} failed ({ex.GetType().Name}: {ex.Message}); using available metadata.");
            return null;
        }
    }

    private static EnableLink<string>? Lookup(string refKey)
    {
        var link = Links(refKey);
        if (link == null) WarnOnce("link:" + refKey, $"enable parent {refKey} is unresolved (no Radicle environment or no such reference); treated as having no parent.");
        return link;
    }

    internal static Action<string> Warn { get; set; } = static message => GD.PrintErr(message);

    private static void WarnOnce(string id, string message)
    {
        if (Warned.Add(id)) Warn("[NpcSpawn] " + message);
    }

    public static int Version { get; private set; }

    public static void Set(string refKey, bool enabled)
    {
        var key = PlayTravelRouter.NormalizeKey(refKey);
        if (!Changed.TryGetValue(key, out var held) || held != enabled) Version++;
        Changed[key] = enabled;
    }

    public static bool Clear(string refKey)
    {
        var removed = Changed.Remove(PlayTravelRouter.NormalizeKey(refKey)) | Changed.Remove(refKey);
        if (removed) Version++;
        return removed;
    }

    public static void ClearAll()
    {
        Changed.Clear();
        Version++;
        Warned.Clear();
    }

    public static bool? StateOf(string refKey) =>
        Changed.TryGetValue(PlayTravelRouter.NormalizeKey(refKey), out var enabled) ? enabled
        : Changed.TryGetValue(refKey, out var raw) ? raw : null;

    public static bool Any => Changed.Count > 0;

    public const string SectionName = "actor.enable.json";

    public static IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (Changed.Count == 0) return new Dictionary<string, byte[]>();
        var rows = new JsonArray(Changed.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => (JsonNode)new JsonObject { ["ref"] = pair.Key, ["enabled"] = pair.Value }).ToArray());
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(rows.ToJsonString()) };
    }

    /* Constraint: throws FormatException on a malformed section and touches nothing; a save without the section reads as no overrides. */
    public static Dictionary<string, bool> Parse(IReadOnlyDictionary<string, byte[]> sections)
    {
        var held = new Dictionary<string, bool>(StringComparer.Ordinal);
        if (!sections.TryGetValue(SectionName, out var payload)) return held;
        try
        {
            foreach (var node in JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonArray ?? throw new FormatException("actor enable states are not a list"))
                held[node?["ref"]?.GetValue<string>() is { Length: > 0 } key ? key : throw new FormatException("an actor enable state has no ref")] =
                    node["enabled"]?.GetValue<bool>() ?? throw new FormatException("an actor enable state has no enabled flag");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException) { throw new FormatException("actor enable states are malformed", ex); }
        return held;
    }

    public static void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var held = Parse(sections);
        Changed.Clear();
        Version++;
        foreach (var (key, enabled) in held) Changed[key] = enabled;
    }

    private static EnableLink<string>? RadicleLink(string refKey)
    {
        RadicleEnvironment env;
        try { env = GameLoader.Records.Environment; }
        catch (Exception ex)
        {
            WarnOnce("radicle-link", $"enable links unavailable ({ex.GetType().Name}: {ex.Message}); enable parents are unresolved.");
            return null;
        }
        if (RadicleStamp.Changed(env)) _radicle = null;
        _radicle ??= new EnableLinks(env);
        return _radicle.Link(refKey);
    }
}

internal static class TakenReference
{
    public static void SetTaken(Node3D holder, bool taken)
    {
        const string visibleMeta = "save_taken_visible";
        const string processMeta = "save_taken_process_mode";
        if (taken)
        {
            if (holder.HasMeta(processMeta)) return;
            holder.SetMeta(visibleMeta, holder.Visible);
            holder.SetMeta(processMeta, (int)holder.ProcessMode);
            holder.Visible = false;
            holder.ProcessMode = Node.ProcessModeEnum.Disabled;
            SetTakenCollisions(holder, true);
        }
        else if (holder.HasMeta(processMeta))
        {
            SetTakenCollisions(holder, false);
            holder.Visible = holder.GetMeta(visibleMeta).AsBool();
            holder.ProcessMode = (Node.ProcessModeEnum)holder.GetMeta(processMeta).AsInt32();
            holder.RemoveMeta(visibleMeta);
            holder.RemoveMeta(processMeta);
        }
    }

    private static void SetTakenCollisions(Node node, bool taken)
    {
        const string layerMeta = "save_taken_collision_layer";
        const string maskMeta = "save_taken_collision_mask";
        if (node is CollisionObject3D collision)
        {
            if (taken)
            {
                collision.SetMeta(layerMeta, (long)collision.CollisionLayer);
                collision.SetMeta(maskMeta, (long)collision.CollisionMask);
                collision.CollisionLayer = 0;
                collision.CollisionMask = 0;
            }
            else if (collision.HasMeta(layerMeta))
            {
                collision.CollisionLayer = (uint)collision.GetMeta(layerMeta).AsInt64();
                collision.CollisionMask = (uint)collision.GetMeta(maskMeta).AsInt64();
                collision.RemoveMeta(layerMeta);
                collision.RemoveMeta(maskMeta);
            }
        }
        foreach (var child in node.GetChildren()) SetTakenCollisions(child, taken);
    }
}
