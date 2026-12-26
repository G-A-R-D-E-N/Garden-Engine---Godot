using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Placement;

namespace OpenCommonwealth;

public static class ReferenceEnable
{
    public const string AppliedMeta = ReferenceEnableApplier.AppliedMeta;

    private readonly record struct RegisteredCell(
        List<(string Key, Node3D Node)> Entries,
        List<(string Key, Node3D Node)>? MarkerEntries,
        int ChildCount,
        int EnableVersion,
        Func<string, EnableLink<string>?> Links);

    private static readonly Dictionary<string, List<Node3D>> IndexedNodes = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<Node, RegisteredCell> CellEntries = new();
    private static readonly List<Node> StaleCells = [];
    private static readonly List<Node3D> CollectScratch = new();
    private static readonly List<Node3D> MarkerScratch = new();
    private static readonly List<(string Key, Node3D Node)> SharedFormKeysScratch = new();
    private static readonly Dictionary<Node3D, WorldRefHandle> Handles = new();
    private static readonly EnableStateRegistry<string> Registry = new(ActorEnableState.SafeLink, ActorEnableState.StateOf, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> PendingRefKeys = new(StringComparer.OrdinalIgnoreCase);
    private static bool _pendingAll;
    private static bool _scheduled;
    private static readonly Dictionary<string, string> PendingActors = new(StringComparer.OrdinalIgnoreCase);
    private static Func<int>? _syncActors;
    private static StringName? _puppetsNameSn;
    private static StringName? _navmeshNameSn;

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

    internal static IEnumerable<(string Key, Node3D Node)> Loaded()
    {
        foreach (var key in IndexedNodes.Keys)
            if (Find(key) is { } node) yield return (key, node);
    }

    public static int Register(Node cellRoot) => Register(cellRoot, null, out _);

    internal static int Register(Node cellRoot, List<(string Key, Node3D Node)>? allFormKeys, out bool collectedAll)
    {
        collectedAll = false;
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

        var found = CollectScratch;
        found.Clear();
        var markers = allFormKeys != null ? MarkerScratch : null;
        markers?.Clear();
        ReferenceEnableApplier.Collect(cellRoot, found, markers);
        var keyed = new List<(string Key, Node3D Node)>(found.Count);
        for (int i = 0; i < found.Count; i++)
            keyed.Add((ReferenceEnableApplier.ReadFormKey(found[i]), found[i]));
        found.Clear();
        List<(string Key, Node3D Node)>? markerKeyed = null;
        if (allFormKeys != null)
            collectedAll = PopulateSharedFormKeys(allFormKeys, keyed, markers!, out markerKeyed);
        CellEntries[cellRoot] = new RegisteredCell(keyed, markerKeyed, childCount, enableVersion, links);
        return IndexAndRegisterEntries(keyed);
    }

    internal static bool TryCopyCellFormKeys(Node cellRoot, List<string> target)
    {
        if (!CellEntries.TryGetValue(cellRoot, out var registered) || registered.MarkerEntries == null)
            return false;
        CopyNonEmptyKeys(registered.Entries, target);
        CopyNonEmptyKeys(registered.MarkerEntries, target);
        return true;
    }

    private static void CopyNonEmptyKeys(List<(string Key, Node3D Node)> entries, List<string> target)
    {
        for (int i = 0; i < entries.Count; i++)
            if (!string.IsNullOrWhiteSpace(entries[i].Key))
                target.Add(entries[i].Key);
    }

    private static bool PopulateSharedFormKeys(
        List<(string Key, Node3D Node)> allFormKeys,
        List<(string Key, Node3D Node)> keyed,
        List<Node3D> markers,
        out List<(string Key, Node3D Node)> markerKeyed)
    {
        allFormKeys.Clear();
        allFormKeys.AddRange(keyed);
        markerKeyed = new List<(string Key, Node3D Node)>(markers.Count);
        for (int i = 0; i < markers.Count; i++)
        {
            var entry = (ReferenceEnableApplier.ReadFormKey(markers[i]), markers[i]);
            markerKeyed.Add(entry);
            allFormKeys.Add(entry);
        }
        markers.Clear();
        return true;
    }

    private static int IndexAndRegisterEntries(List<(string Key, Node3D Node)> keyed)
    {
        int changed = 0;
        for (int i = 0; i < keyed.Count; i++)
        {
            var (key, node) = keyed[i];
            var normalized = PlayTravelRouter.NormalizeKey(key);
            if (!IndexedNodes.TryGetValue(normalized, out var list)) IndexedNodes[normalized] = list = new List<Node3D>(1);
            list.Add(node);
            if (node.ProcessMode == Node.ProcessModeEnum.Disabled) DisableBodiesForDisabledNode(node);
            var link = ActorEnableState.TrySafeLink(normalized) ?? ReferenceEnableApplier.ReadLinkFromMeta(node);
            if (CanDeferRegistration(node, normalized, link)) continue;
            var handle = new WorldRefHandle(node);
            Handles[node] = handle;
            handle.Register(Registry, normalized, link);
            changed += handle.Changed;
        }
        return changed;
    }

    internal static int RegisterAttached(Node3D node, string refKey)
    {
        if (!GodotObject.IsInstanceValid(node) || string.IsNullOrWhiteSpace(refKey)) return 0;
        var normalized = PlayTravelRouter.NormalizeKey(refKey);
        if (!IndexedNodes.TryGetValue(normalized, out var list)) IndexedNodes[normalized] = list = new List<Node3D>(1);
        for (int i = list.Count - 1; i >= 0; i--)
            if (!GodotObject.IsInstanceValid(list[i])) list.RemoveAt(i);
        if (!list.Contains(node)) list.Add(node);
        if (node.ProcessMode == Node.ProcessModeEnum.Disabled) DisableBodiesForDisabledNode(node);
        if (Handles.ContainsKey(node)) return 0;
        var link = ActorEnableState.TrySafeLink(normalized) ?? ReferenceEnableApplier.ReadLinkFromMeta(node);
        var handle = new WorldRefHandle(node);
        Handles[node] = handle;
        node.TreeExiting += () => UnregisterNode(normalized, node);
        if (CanDeferRegistration(node, normalized, link))
        {
            Handles.Remove(node);
            handle.Dispose();
            return 0;
        }
        handle.Register(Registry, normalized, link);
        return handle.Changed;
    }

    private static void UnregisterNode(string normalized, Node3D node)
    {
        if (IndexedNodes.TryGetValue(normalized, out var list) && list.Remove(node) && list.Count == 0)
            IndexedNodes.Remove(normalized);
        if (Handles.Remove(node, out var handle)) handle.Dispose();
    }

    private static bool CanDeferRegistration(Node3D node, string normalized, EnableLink<string> link) =>
        ReferenceEnableApplyPolicy.CanDeferRegistration(
            link.HasParent,
            link.InitiallyDisabled,
            ActorEnableState.StateOf(normalized) != null,
            node.Visible,
            node.ProcessMode == Node.ProcessModeEnum.Disabled,
            node.HasMeta(ReferenceEnableApplier.AppliedMetaSn));

    private static int EnsurePendingHandles(bool pendingAll)
    {
        int changed = 0;
        if (pendingAll)
        {
            var overrideKeys = new List<string>();
            foreach (var (refKey, _) in ActorEnableState.OverrideEntries)
                overrideKeys.Add(PlayTravelRouter.NormalizeKey(refKey));
            for (int i = 0; i < overrideKeys.Count; i++)
                changed += EnsureHandlesRegistered(overrideKeys[i]);
        }
        if (PendingRefKeys.Count > 0)
        {
            var pending = new List<string>(PendingRefKeys);
            PendingRefKeys.Clear();
            for (int i = 0; i < pending.Count; i++)
                changed += EnsureHandlesRegistered(pending[i]);
        }
        return changed;
    }

    private static int EnsureHandlesRegistered(string normalized)
    {
        if (!IndexedNodes.TryGetValue(normalized, out var list)) return 0;
        int changed = 0;
        for (int i = 0; i < list.Count; i++)
        {
            var node = list[i];
            if (!GodotObject.IsInstanceValid(node) || Handles.ContainsKey(node)) continue;
            var handle = new WorldRefHandle(node);
            Handles[node] = handle;
            handle.Register(Registry, normalized);
            changed += handle.Changed;
        }
        return changed;
    }

    internal static List<(string Key, Node3D Node)> SharedFormKeyBuffer => SharedFormKeysScratch;

    private static int CountRelevantDirectChildren(Node cellRoot)
    {
        int count = 0;
        int total = cellRoot.GetChildCount();
        var puppets = _puppetsNameSn ??= new(NpcPuppetMeta.PuppetsName);
        var navmesh = _navmeshNameSn ??= new("Navmesh");
        for (int i = 0; i < total; i++)
        {
            var child = cellRoot.GetChild(i);
            if (child.IsQueuedForDeletion()) continue;
            var name = child.Name;
            if (name == puppets || name == navmesh) continue;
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
        bool pendingAll = _pendingAll;
        bool refresh = pendingAll || PendingRefKeys.Count > 0;
        _pendingAll = false;
        _scheduled = false;
        int changed = 0;
        if (refresh)
        {
            changed += EnsurePendingHandles(pendingAll);
            if (Handles.Count > 0)
            {
                foreach (var handle in Handles.Values) handle.Changed = 0;
                Registry.Refresh();
                foreach (var handle in Handles.Values) changed += handle.Changed;
            }
        }
        else
        {
            PendingRefKeys.Clear();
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

    internal static void Transfer(Node3D node, string refKey, Node destCell)
    {
        if (!GodotObject.IsInstanceValid(node) || !GodotObject.IsInstanceValid(destCell)) return;
        var normalized = PlayTravelRouter.NormalizeKey(refKey);
        foreach (var (cellRoot, reg) in CellEntries.ToArray())
        {
            if (ReferenceEquals(cellRoot, destCell)) continue;
            bool removed = false;
            for (int i = reg.Entries.Count - 1; i >= 0; i--)
            {
                if (ReferenceEquals(reg.Entries[i].Node, node))
                {
                    reg.Entries.RemoveAt(i);
                    removed = true;
                }
            }
            if (reg.MarkerEntries is not null)
            {
                for (int i = reg.MarkerEntries.Count - 1; i >= 0; i--)
                {
                    if (ReferenceEquals(reg.MarkerEntries[i].Node, node))
                    {
                        reg.MarkerEntries.RemoveAt(i);
                        removed = true;
                    }
                }
            }
            if (removed && GodotObject.IsInstanceValid(cellRoot))
                CellEntries[cellRoot] = reg with { ChildCount = CountRelevantDirectChildren(cellRoot) };
        }
        if (CellEntries.TryGetValue(destCell, out var destReg))
        {
            bool alreadyPresent = false;
            for (int i = 0; i < destReg.Entries.Count; i++)
            {
                if (ReferenceEquals(destReg.Entries[i].Node, node)) { alreadyPresent = true; break; }
            }
            if (!alreadyPresent) destReg.Entries.Add((normalized, node));
            CellEntries[destCell] = destReg with { ChildCount = CountRelevantDirectChildren(destCell) };
        }
    }

    /* Constraint: a body's layer and mask are kept in metadata until restored. */
    public static void DisableBodiesForDisabledNode(Node node) =>
        ReferenceEnableApplier.DisableBodiesForDisabledNode(node);

    public sealed class WorldRefHandle(Node3D node) : IDisposable
    {
        private IDisposable? _registration;
        internal Node3D Node => node;
        public int Changed { get; set; }

        public void Register(EnableStateRegistry<string> registry, string key) =>
            _registration = ReferenceEnableApplier.RegisterLink(registry, key, this);

        internal void Register(EnableStateRegistry<string> registry, string key, EnableLink<string> link) =>
            _registration = ReferenceEnableApplier.RegisterLink(registry, key, this, link);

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

    private static bool IsSubDetailShadowPart(GeometryInstance3D mesh)
    {
        if (mesh is not MeshInstance3D { Mesh: not null } mi) return false;
        var size = mi.GetAabb().Size;
        return NpcCrowdBudgetRules.ShouldSkipSubDetailShadow(mi.Name, Math.Max(size.X, Math.Max(size.Y, size.Z)));
    }

    private static void SetShadowed(GeometryInstance3D mesh, bool shadowed)
    {
        if (!GodotObject.IsInstanceValid(mesh)) return;
        if (!mesh.HasMeta(AuthoredMeta)) mesh.SetMeta(AuthoredMeta, (int)mesh.CastShadow);
        if (!shadowed || IsSubDetailShadowPart(mesh))
        {
            mesh.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
            return;
        }
        using var authoredMeta = mesh.GetMeta(AuthoredMeta);
        mesh.CastShadow = (GeometryInstance3D.ShadowCastingSetting)authoredMeta.AsInt32();
    }
}
