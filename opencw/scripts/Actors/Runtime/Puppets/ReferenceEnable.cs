using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Placement;

namespace OpenCommonwealth;

public static class ReferenceEnable
{
    public const string AppliedMeta = ReferenceEnableApplier.AppliedMeta;

    private readonly record struct RegisteredCell(
        List<(string Key, Node3D Node)> Entries,
        int ChildCount,
        int EnableVersion,
        Func<string, EnableLink<string>?> Links);

    private static readonly Dictionary<string, List<Node3D>> IndexedNodes = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<Node, RegisteredCell> CellEntries = new();
    private static readonly List<Node> StaleCells = [];
    private static readonly Dictionary<Node3D, WorldRefHandle> Handles = new();
    private static readonly EnableStateRegistry<string> Registry = new(ActorEnableState.SafeLink, ActorEnableState.StateOf, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> PendingRefKeys = new(StringComparer.OrdinalIgnoreCase);
    private static bool _pendingAll;
    private static bool _scheduled;
    private static readonly Dictionary<string, string> PendingActors = new(StringComparer.OrdinalIgnoreCase);
    private static Func<int>? _syncActors;

    public static int IndexedCount
    {
        get
        {
            int total = 0;
            foreach (var list in IndexedNodes.Values) total += list.Count;
            return total;
        }
    }

    public static Node3D? Find(string refKey)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return null;
        if (!IndexedNodes.TryGetValue(PlayTravelRouter.NormalizeKey(refKey), out var list)) return null;
        for (int i = 0; i < list.Count; i++)
        {
            var node = list[i];
            if (GodotObject.IsInstanceValid(node) && node.IsInsideTree()) return node;
        }
        return null;
    }

    public static bool IsLoaded(string refKey) => Find(refKey) is not null;

    public static int Register(Node cellRoot)
    {
        if (!GodotObject.IsInstanceValid(cellRoot)) return 0;
        StaleCells.Clear();
        foreach (var root in CellEntries.Keys)
            if (!GodotObject.IsInstanceValid(root) || root.IsQueuedForDeletion()) StaleCells.Add(root);
        for (int i = 0; i < StaleCells.Count; i++) Forget(StaleCells[i]);
        StaleCells.Clear();

        int childCount = CountRelevantDirectChildren(cellRoot);
        int enableVersion = ActorEnableState.Version;
        var links = ActorEnableState.Links;
        if (CellEntries.TryGetValue(cellRoot, out var existing))
        {
            if (CellRegistrationCachePolicy.CanReuseRegistration(existing.ChildCount, childCount, existing.EnableVersion, enableVersion, ReferenceEquals(existing.Links, links)))
                return 0;
            Forget(cellRoot);
        }

        var found = new List<Node3D>();
        ReferenceEnableApplier.Collect(cellRoot, found);
        var keyed = new List<(string Key, Node3D Node)>(found.Count);
        for (int i = 0; i < found.Count; i++)
            keyed.Add((ReferenceEnableApplier.ReadFormKey(found[i]), found[i]));
        CellEntries[cellRoot] = new RegisteredCell(keyed, childCount, enableVersion, links);
        int changed = 0;
        for (int i = 0; i < keyed.Count; i++)
        {
            var (key, node) = keyed[i];
            var normalized = PlayTravelRouter.NormalizeKey(key);
            if (!IndexedNodes.TryGetValue(normalized, out var list)) IndexedNodes[normalized] = list = new List<Node3D>();
            list.Add(node);
            if (node.ProcessMode == Node.ProcessModeEnum.Disabled) DisableBodiesForDisabledNode(node);
            var handle = new WorldRefHandle(node);
            Handles[node] = handle;
            handle.Register(Registry, normalized);
            changed += handle.Changed;
        }
        return changed;
    }

    private static int CountRelevantDirectChildren(Node cellRoot)
    {
        int count = 0;
        int total = cellRoot.GetChildCount();
        for (int i = 0; i < total; i++)
        {
            var child = cellRoot.GetChild(i);
            if (child.IsQueuedForDeletion()) continue;
            var name = child.Name;
            if (name == NpcPuppetMeta.PuppetsName || name == "Navmesh") continue;
            count++;
        }
        return count;
    }

    /* Constraint: process mode and collision of a node must not change inside a physics callback, so overrides are applied on the next idle frame. */
    public static void Refresh(string? refKey = null)
    {
        if (refKey == null) _pendingAll = true;
        else PendingRefKeys.Add(PlayTravelRouter.NormalizeKey(refKey));
        if (_scheduled) return;
        _scheduled = true;
        Callable.From(() => { Flush(); }).CallDeferred();
    }

    public static void QueueActorRefresh(string refKey, Func<int> syncActors)
    {
        _syncActors = syncActors;
        PendingActors[PlayTravelRouter.NormalizeKey(refKey)] = refKey;
        Refresh(refKey);
    }

    public static int Flush()
    {
        var actors = PendingActors.ToArray();
        PendingActors.Clear();
        bool refresh = _pendingAll || PendingRefKeys.Count > 0;
        _pendingAll = false;
        _scheduled = false;
        PendingRefKeys.Clear();
        int changed = 0;
        if (refresh)
        {
            foreach (var handle in Handles.Values) handle.Changed = 0;
            Registry.Refresh();
            foreach (var handle in Handles.Values) changed += handle.Changed;
        }
        if (actors.Length > 0)
        {
            foreach (var (_, key) in actors) ReferenceEnableApplier.SyncActorAudio(key);
            changed += _syncActors?.Invoke() ?? 0;
        }
        return changed;
    }

    public static void Forget(Node cellRoot)
    {
        if (!CellEntries.Remove(cellRoot, out var registered)) return;
        var found = registered.Entries;
        for (int i = 0; i < found.Count; i++)
        {
            var (key, node) = found[i];
            var normalized = PlayTravelRouter.NormalizeKey(key);
            if (IndexedNodes.TryGetValue(normalized, out var list) && list.Remove(node) && list.Count == 0) IndexedNodes.Remove(normalized);
            if (Handles.Remove(node, out var handle)) handle.Dispose();
        }
    }

    /* Constraint: a body's layer and mask are kept in metadata until restored. */
    public static void DisableBodiesForDisabledNode(Node node) =>
        ReferenceEnableApplier.DisableBodiesForDisabledNode(node);

    public sealed class WorldRefHandle(Node3D node) : IDisposable
    {
        private IDisposable? _registration;
        public int Changed { get; set; }

        public void Register(EnableStateRegistry<string> registry, string key) =>
            _registration = ReferenceEnableApplier.RegisterLink(registry, key, node, delta => Changed += delta);

        public void Dispose() => _registration?.Dispose();
    }
}

public static class ActorLighting
{
    public const string ShadowedMeta = "fo4_lighting_shadowed";
    public const string AuthoredMeta = "fo4_authored_shadow";

    public static bool Apply(Node puppet, bool shadowed, bool force = false)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return false;
        if (!force && puppet.HasMeta(ShadowedMeta))
        {
            using var shadowedMeta = puppet.GetMeta(ShadowedMeta);
            if (shadowedMeta.AsBool() == shadowed) return false;
        }
        puppet.SetMeta(ShadowedMeta, shadowed);
        ApplyShadowedRecursive(puppet, shadowed);
        return true;
    }

    private static void ApplyShadowedRecursive(Node root, bool shadowed)
    {
        int count = root.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            var child = root.GetChild(i);
            if (!GodotObject.IsInstanceValid(child)) continue;
            if (child is GeometryInstance3D mesh) SetShadowed(mesh, shadowed);
            ApplyShadowedRecursive(child, shadowed);
        }
    }

    public static void Touch(GeometryInstance3D mesh, Node puppet)
    {
        if (!GodotObject.IsInstanceValid(mesh) || !GodotObject.IsInstanceValid(puppet) || !puppet.HasMeta(ShadowedMeta)) return;
        using var shadowedMeta = puppet.GetMeta(ShadowedMeta);
        SetShadowed(mesh, shadowedMeta.AsBool());
    }

    private static void SetShadowed(GeometryInstance3D mesh, bool shadowed)
    {
        if (!GodotObject.IsInstanceValid(mesh)) return;
        if (!mesh.HasMeta(AuthoredMeta)) mesh.SetMeta(AuthoredMeta, (int)mesh.CastShadow);
        if (!shadowed)
        {
            mesh.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
            return;
        }
        using var authoredMeta = mesh.GetMeta(AuthoredMeta);
        mesh.CastShadow = (GeometryInstance3D.ShadowCastingSetting)authoredMeta.AsInt32();
    }
}
