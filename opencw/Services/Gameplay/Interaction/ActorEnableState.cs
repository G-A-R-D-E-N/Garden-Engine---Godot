using System.Collections.Generic;
using System;
using Godot;
using OpenCommonwealth.Services.Gameplay;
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

    private static readonly ActorEnableOverrideStore Store = new();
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
        if (!GodotObject.IsInstanceValid(marker)) return false;
        bool disabled;
        using (var disabledVar = marker.GetMeta(DisabledMeta, false))
            disabled = disabledVar.AsBool();
        string formKey;
        using (var formKeyVar = marker.GetMeta(CellTscnWriter.FormKeyMeta, ""))
            formKey = formKeyVar.AsString();
        try
        {
            if (Links == RadicleLinks && RadicleVerdict(formKey, withOverrides) is { } verdict) return verdict;
            string parent;
            using (var parentVar = marker.GetMeta(ParentMeta, ""))
                parent = parentVar.AsString();
            bool opposite;
            using (var oppositeVar = marker.GetMeta(OppositeMeta, false))
                opposite = oppositeVar.AsBool();
            var own = EnableLink<string>.Of(disabled, parent, opposite);
            return EnableState.Enabled(formKey, own, Lookup, withOverrides ? StateOf : _ => null);
        }
        catch (Exception ex)
        {
            WarnOnce("throw:" + formKey, $"{marker.Name}: enable chain failed ({ex.GetType().Name}: {ex.Message}); using the ref's own flag.");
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
        foreach (var (refKey, enabled) in Store.Entries)
            if (GameLoader.TryParseKey(refKey, out var key)) byKey[key] = enabled;
        _overridesVersion = Version;
        var list = new List<RefEnableOverride>(byKey.Count);
        foreach (var pair in byKey)
            list.Add(new RefEnableOverride(pair.Key, pair.Value));
        return _overrides = list;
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

    public static int Version => Store.Version;

    public static void Set(string refKey, bool enabled) =>
        Store.Set(PlayTravelRouter.NormalizeKey(refKey), enabled);

    public static bool Clear(string refKey) =>
        Store.Clear(PlayTravelRouter.NormalizeKey(refKey), refKey);

    public static void ClearAll()
    {
        Store.ClearAll();
        Warned.Clear();
    }

    public static bool? StateOf(string refKey) =>
        Store.StateOf(PlayTravelRouter.NormalizeKey(refKey), refKey);

    public static bool Any => Store.Any;

    public const string SectionName = ActorEnableOverrideStore.SectionName;

    public static IReadOnlyDictionary<string, byte[]> Sections() => Store.SerializeSections();

    /* Constraint: throws FormatException on a malformed section and touches nothing; a save without the section reads as no overrides. */
    public static Dictionary<string, bool> Parse(IReadOnlyDictionary<string, byte[]> sections) =>
        ActorEnableOverrideStore.ParseSections(sections);

    public static void Apply(IReadOnlyDictionary<string, byte[]> sections) =>
        Store.ApplySections(sections);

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
            ClutterBodies.FreezeForPickup(holder);
            holder.SetMeta(visibleMeta, holder.Visible);
            holder.SetMeta(processMeta, (int)holder.ProcessMode);
            holder.Visible = false;
            holder.ProcessMode = Node.ProcessModeEnum.Disabled;
            SetTakenCollisions(holder, true);
        }
        else if (holder.HasMeta(processMeta))
        {
            SetTakenCollisions(holder, true);
            if (holder.HasMeta(ClutterBodies.SpecMeta)) ClutterBodies.WakeForBump(holder, double.MaxValue);
            using (var visibleVar = holder.GetMeta(visibleMeta))
                holder.Visible = visibleVar.AsBool();
            using (var processVar = holder.GetMeta(processMeta))
                holder.ProcessMode = (Node.ProcessModeEnum)processVar.AsInt32();
            holder.RemoveMeta(visibleMeta);
            holder.RemoveMeta(processMeta);
        }
    }

    private static void SetTakenCollisions(Node node, bool taken)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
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
                using (var layerVar = collision.GetMeta(layerMeta))
                    collision.CollisionLayer = (uint)layerVar.AsInt64();
                using (var maskVar = collision.GetMeta(maskMeta))
                    collision.CollisionMask = (uint)maskVar.AsInt64();
                collision.RemoveMeta(layerMeta);
                collision.RemoveMeta(maskMeta);
            }
        }
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            SetTakenCollisions(node.GetChild(i), taken);
    }
}
