using System.Collections.Generic;
using System;
using Godot;
using OpenCommonwealth.Services.Gameplay;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Placement;
using OpenCommonwealth.Services;
using Radicle.Interop;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

public static class ActorEnableState
{
    public const string DisabledMeta = "fo4_initially_disabled";
    public const string ParentMeta = "fo4_enable_parent";
    public const string OppositeMeta = "fo4_enable_parent_opposite";
    public const string PopInMeta = "fo4_enable_parent_pop_in";

    private static StringName? _disabledMetaSn;
    private static StringName? _parentMetaSn;
    private static StringName? _oppositeMetaSn;
    private static StringName? _popInMetaSn;
    private static StringName? _formKeyMetaSn;
    private static StringName DisabledMetaSn => _disabledMetaSn ??= new(DisabledMeta);
    private static StringName ParentMetaSn => _parentMetaSn ??= new(ParentMeta);
    private static StringName OppositeMetaSn => _oppositeMetaSn ??= new(OppositeMeta);
    private static StringName PopInMetaSn => _popInMetaSn ??= new(PopInMeta);
    private static StringName FormKeyMetaSn => _formKeyMetaSn ??= new(CellTscnWriter.FormKeyMeta);

    private static readonly ActorEnableOverrideStore Store = new();
    private static readonly HashSet<string> Warned = new(StringComparer.Ordinal);
    private static EnableLinks? _radicle;
    private static readonly LoadSession.EnvStamp RadicleStamp = new();

    private static readonly Func<string, EnableLink<string>?> RadicleLinks = RadicleLink;
    private static List<RefEnableOverride>? _overrides;
    private static int _overridesVersion = -1;

    public static Func<string, EnableLink<string>?> Links { get; set; } = RadicleLinks;

    public static bool IsEnabled(Node3D marker) => IsEnabled(marker, true);

    public static bool IsEnabled(string refKey, bool withOverrides = true)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return false;
        return ReadableState(refKey, withOverrides) ?? (withOverrides ? StateOf(refKey) ?? true : true);
    }

    private static bool? ReadableState(string refKey, bool withOverrides)
    {
        try
        {
            if (Links == RadicleLinks && RadicleVerdict(refKey, withOverrides) is { } verdict) return verdict;
            if (Links(refKey) is { } link)
                return EnableState.Enabled(refKey, link, Lookup, withOverrides ? StateOf : _ => null);
        }
        catch (Exception ex)
        {
            WarnOnce("throw:" + refKey, $"{refKey}: enable chain failed ({ex.GetType().Name}: {ex.Message}); falling back to override state.");
        }
        return null;
    }

    public static bool IsEnabled(Node3D marker, bool withOverrides)
    {
        if (!GodotObject.IsInstanceValid(marker)) return false;
        bool disabled = false;
        if (marker.HasMeta(DisabledMetaSn))
        {
            using var disabledVar = marker.GetMeta(DisabledMetaSn);
            disabled = disabledVar.AsBool();
        }
        string formKey = "";
        if (marker.HasMeta(FormKeyMetaSn))
        {
            using var formKeyVar = marker.GetMeta(FormKeyMetaSn);
            formKey = formKeyVar.AsString();
        }
        try
        {
            if (Links == RadicleLinks && RadicleVerdict(formKey, withOverrides) is { } verdict) return verdict;
            string parent = "";
            if (marker.HasMeta(ParentMetaSn))
            {
                using var parentVar = marker.GetMeta(ParentMetaSn);
                parent = parentVar.AsString();
            }
            bool opposite = false;
            if (parent.Length > 0 && marker.HasMeta(OppositeMetaSn))
            {
                using var oppositeVar = marker.GetMeta(OppositeMetaSn);
                opposite = oppositeVar.AsBool();
            }
            bool popIn = false;
            if (parent.Length > 0 && marker.HasMeta(PopInMetaSn))
            {
                using var popInVar = marker.GetMeta(PopInMetaSn);
                popIn = popInVar.AsBool();
            }
            var own = EnableLink<string>.Of(disabled, parent, opposite, popIn);
            return EnableState.Enabled(formKey, own, Lookup, withOverrides ? StateOf : _ => null);
        }
        catch (Exception ex)
        {
            WarnOnce("throw:" + formKey, $"{marker.Name}: enable chain failed ({ex.GetType().Name}: {ex.Message}); using the ref's own flag.");
            return !disabled;
        }
    }

    internal static bool? RadicleVerdict(string refKey, bool withOverrides)
    {
        if (!PlayRecordAccess.HasRecords || !GameLoader.TryParseKey(refKey, out var key)) return null;
        if (!PlayRecordAccess.TryReadRecords(records =>
            {
                if (records.Winner(key) is not { } placed || records.Info(placed).Deleted) return (bool?)null;
                return records.Environment.RefEnableState(placed, withOverrides ? CurrentOverrides() : null).Enabled;
            }, out var verdict, ex =>
            WarnOnce("radicle-verdict:" + refKey, $"{refKey}: Radicle enable state failed ({ex.GetType().Name}: {ex.Message}); using the marker's own flags.")))
            return null;
        return verdict;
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

    internal static EnableLink<string>? TrySafeLink(string refKey)
    {
        if (Links == RadicleLinks && !PlayRecordAccess.HasRecords) return null;
        try { return Links(refKey); }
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

    public static event Action? Changed;

    public static void Set(string refKey, bool enabled)
    {
        var before = Version;
        Store.Set(PlayTravelRouter.NormalizeKey(refKey), enabled);
        if (Version != before) Changed?.Invoke();
    }

    public static bool Clear(string refKey)
    {
        var cleared = Store.Clear(PlayTravelRouter.NormalizeKey(refKey), refKey);
        if (cleared) Changed?.Invoke();
        return cleared;
    }

    public static void ClearAll()
    {
        Store.ClearAll();
        Warned.Clear();
        Changed?.Invoke();
    }

    public static bool? StateOf(string refKey) =>
        Store.Any ? Store.StateOf(PlayTravelRouter.NormalizeKey(refKey), refKey) : null;

    public static bool Any => Store.Any;

    internal static IEnumerable<KeyValuePair<string, bool>> OverrideEntries => Store.Entries;

    /* Requires: main thread. Water stores key refs as FormKey text; `applied` lets a cleared override restore. */
    internal static void SyncWater(HashSet<string> applied, IEnumerable<string> changeable, Func<string, bool?, bool> set)
    {
        var direct = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, enabled) in OverrideEntries)
            direct[GameLoader.TryParseKey(key, out var form) ? form.ToString() : key] = enabled;
        var keys = new HashSet<string>(direct.Keys, StringComparer.OrdinalIgnoreCase);
        keys.UnionWith(applied);
        keys.UnionWith(changeable);
        applied.Clear();
        foreach (var key in keys)
        {
            bool? state = direct.TryGetValue(key, out var own) ? own : Any ? ReadableState(key, true) : null;
            set(key, state);
            if (state is not null) applied.Add(key);
        }
    }

    public const string SectionName = ActorEnableOverrideStore.SectionName;

    public static IReadOnlyDictionary<string, byte[]> Sections() => Store.SerializeSections();

    public static Dictionary<string, bool> Parse(IReadOnlyDictionary<string, byte[]> sections) =>
        ActorEnableOverrideStore.ParseSections(sections);

    public static void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        Store.ApplySections(sections);
        Changed?.Invoke();
    }

    private static EnableLink<string>? RadicleLink(string refKey)
    {
        if (!PlayRecordAccess.HasRecords) return null;
        if (!PlayRecordAccess.TryReadRecords(records =>
            {
                if (RadicleStamp.Changed(records.Environment)) _radicle = null;
                _radicle ??= new EnableLinks(records.Environment);
                return _radicle.Link(refKey);
            }, out var link, ex =>
            WarnOnce("radicle-link", $"enable links unavailable ({ex.GetType().Name}: {ex.Message}); enable parents are unresolved.")))
            return null;
        return link;
    }
}

public static class TakenReference
{
    public static (uint Layer, uint Mask, bool ClearMeta) ComputeCollisionTransition(
        bool taken,
        uint currentLayer,
        uint currentMask,
        uint? savedLayer,
        uint? savedMask)
    {
        if (taken) return (0u, 0u, false);
        if (savedLayer is { } layer && savedMask is { } mask) return (layer, mask, true);
        return (currentLayer, currentMask, false);
    }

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
            SetTakenCollisions(holder, false);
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
            uint? savedLayer = null;
            uint? savedMask = null;
            if (collision.HasMeta(layerMeta) && collision.HasMeta(maskMeta))
            {
                using (var layerVar = collision.GetMeta(layerMeta))
                    savedLayer = (uint)layerVar.AsInt64();
                using (var maskVar = collision.GetMeta(maskMeta))
                    savedMask = (uint)maskVar.AsInt64();
            }
            if (taken && !collision.HasMeta(layerMeta))
            {
                collision.SetMeta(layerMeta, (long)collision.CollisionLayer);
                collision.SetMeta(maskMeta, (long)collision.CollisionMask);
            }
            var (layer, mask, clearMeta) = ComputeCollisionTransition(
                taken, collision.CollisionLayer, collision.CollisionMask, savedLayer, savedMask);
            collision.CollisionLayer = layer;
            collision.CollisionMask = mask;
            if (clearMeta)
            {
                collision.RemoveMeta(layerMeta);
                collision.RemoveMeta(maskMeta);
            }
        }
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            SetTakenCollisions(node.GetChild(i), taken);
    }
}
