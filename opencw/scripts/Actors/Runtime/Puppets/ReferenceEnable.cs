using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text;
using System;
using Godot;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ba2;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Placement;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services;
using Radicle.Interop;
using JsonConvert = Newtonsoft.Json.JsonConvert;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;
using RadicleKey = Radicle.Interop.FormKey;
using ScriptAttachment = OpenCommonwealth.Services.Papyrus.ScriptAttachment;
using ScriptAttachments = OpenCommonwealth.Services.Papyrus.ScriptAttachments;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public static class ReferenceEnable
{
    public const string AppliedMeta = "fo4_enable_applied";
    private const string WasVisibleMeta = "fo4_enable_was_visible";
    private const string WasProcessMeta = "fo4_enable_was_process";
    private const string WasLayerMeta = "fo4_enable_was_layer";
    private const string WasMaskMeta = "fo4_enable_was_mask";

    private static readonly Dictionary<string, List<Node3D>> Nodes = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<Node, List<(string Key, Node3D Node)>> Cells = new();
    private static readonly Dictionary<Node3D, WorldRefHandle> Handles = new();
    private static readonly EnableStateRegistry<string> Registry = new(ActorEnableState.SafeLink, ActorEnableState.StateOf, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Pending = new(StringComparer.OrdinalIgnoreCase);
    private static bool _pendingAll;
    private static bool _scheduled;
    private static readonly Dictionary<string, string> PendingActors = new(StringComparer.OrdinalIgnoreCase);
    private static Func<int>? _syncActors;

    public static int IndexedCount => Nodes.Values.Sum(list => list.Count);

    public static Node3D? Find(string refKey)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return null;
        if (!Nodes.TryGetValue(PlayTravelRouter.NormalizeKey(refKey), out var list)) return null;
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
        foreach (var gone in Cells.Keys.Where(root => !GodotObject.IsInstanceValid(root) || root.IsQueuedForDeletion()).ToList()) Forget(gone);
        if (Cells.ContainsKey(cellRoot)) Forget(cellRoot);
        var found = new List<Node3D>();
        Collect(cellRoot, found);
        var keyed = found.Select(node => (node.GetMeta(CellTscnWriter.FormKeyMeta).AsString(), node)).ToList();
        Cells[cellRoot] = keyed;
        int changed = 0;
        foreach (var (key, node) in keyed)
        {
            var normalized = PlayTravelRouter.NormalizeKey(key);
            if (!Nodes.TryGetValue(normalized, out var list)) Nodes[normalized] = list = new List<Node3D>();
            list.Add(node);
            if (node.ProcessMode == Node.ProcessModeEnum.Disabled) DisableBodiesForDisabledNode(node);
            var handle = new WorldRefHandle(node);
            Handles[node] = handle;
            handle.Register(Registry, normalized);
            changed += handle.Changed;
        }
        return changed;
    }

    /* Constraint: process mode and collision of a node must not change inside a physics callback, so overrides are applied on the next idle frame. */
    public static void Refresh(string? refKey = null)
    {
        if (refKey == null) _pendingAll = true;
        else Pending.Add(PlayTravelRouter.NormalizeKey(refKey));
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
        bool refresh = _pendingAll || Pending.Count > 0;
        _pendingAll = false;
        _scheduled = false;
        Pending.Clear();
        int changed = 0;
        if (refresh)
        {
            foreach (var handle in Handles.Values) handle.Changed = 0;
            Registry.Refresh();
            changed = Handles.Values.Sum(handle => handle.Changed);
        }
        if (actors.Length > 0)
        {
            foreach (var (_, key) in actors) RefLoopAudio.Apply(key, ActorEnableState.StateOf(key) == true);
            changed += _syncActors?.Invoke() ?? 0;
        }
        return changed;
    }

    public static void Forget(Node cellRoot)
    {
        if (!Cells.Remove(cellRoot, out var found)) return;
        foreach (var (key, node) in found)
        {
            var normalized = PlayTravelRouter.NormalizeKey(key);
            if (Nodes.TryGetValue(normalized, out var list) && list.Remove(node) && list.Count == 0) Nodes.Remove(normalized);
            if (Handles.Remove(node, out var handle)) handle.Dispose();
        }
    }

    private static void Collect(Node node, List<Node3D> found)
    {
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
        {
            var child = node.GetChild(i);
            if (child.Name == NpcPuppetMeta.PuppetsName || child.IsQueuedForDeletion()) continue;
            if (child is Node3D item && item.HasMeta(CellTscnWriter.FormKeyMeta) && !item.IsInGroup(NpcPuppetMeta.MarkerGroup)) found.Add(item);
            Collect(child, found);
        }
    }

    public sealed class WorldRefHandle(Node3D node) : IDisposable
    {
        private IDisposable? _registration;
        public int Changed { get; set; }

        public void Register(EnableStateRegistry<string> registry, string key)
        {
            var link = ActorEnableState.SafeLink(key) ?? EnableLink<string>.Of(node.GetMeta(ActorEnableState.DisabledMeta, false).AsBool(),
                node.GetMeta(ActorEnableState.ParentMeta, "").AsString(),
                node.GetMeta(ActorEnableState.OppositeMeta, false).AsBool());
            _registration = registry.Register(key, link, enabled =>
            {
                if (GodotObject.IsInstanceValid(node)) Changed += Apply(node, enabled);
            });
        }

        public void Dispose() => _registration?.Dispose();
    }

    private static int Apply(Node3D node, bool withOverrides)
    {
        bool applied = node.HasMeta(AppliedMeta);
        string key = node.GetMeta(CellTscnWriter.FormKeyMeta).AsString();
        bool wasVisible = applied ? node.GetMeta(WasVisibleMeta).AsBool() : node.Visible;
        var wasProcess = applied ? (Node.ProcessModeEnum)node.GetMeta(WasProcessMeta).AsInt32() : node.ProcessMode;
        bool byMeta = ActorEnableState.IsEnabled(node, false);
        bool compiled = byMeta && (wasVisible || wasProcess != Node.ProcessModeEnum.Disabled);
        bool own = ActorEnableState.StateOf(key) != null;
        bool want = own || withOverrides != byMeta ? withOverrides : compiled;
        if (!want && node.IsInGroup("furniture")) FurnitureOccupancy.Shared.Evict(FurnitureLookup.OccupancyKey(node));
        if (want == compiled && (node is not Light3D || want)) return applied ? Restore(node, wasVisible, wasProcess) : 0;
        if (applied && node.GetMeta(AppliedMeta).AsBool() == want) return 0;
        if (!applied)
        {
            node.SetMeta(WasVisibleMeta, wasVisible);
            node.SetMeta(WasProcessMeta, (int)wasProcess);
        }
        node.SetMeta(AppliedMeta, want);
        node.Visible = want;
        node.ProcessMode = want ? Node.ProcessModeEnum.Inherit : Node.ProcessModeEnum.Disabled;
        SetBodies(node, want);
        return 1;
    }

    private static int Restore(Node3D node, bool wasVisible, Node.ProcessModeEnum wasProcess)
    {
        node.Visible = wasVisible;
        node.ProcessMode = wasProcess;
        SetBodies(node, wasProcess != Node.ProcessModeEnum.Disabled);
        node.RemoveMeta(AppliedMeta);
        node.RemoveMeta(WasVisibleMeta);
        node.RemoveMeta(WasProcessMeta);
        return 1;
    }

    /* Constraint: a body's layer and mask are kept in metadata until restored. */
    public static void DisableBodiesForDisabledNode(Node node)
    {
        if (node.ProcessMode != Node.ProcessModeEnum.Disabled) return;
        if (node is CollisionObject3D self) SetBody(self, false);
        foreach (var child in node.FindChildren("*", "CollisionObject3D", true, false))
            if (child is CollisionObject3D body) SetBody(body, false);
    }

    private static void SetBodies(Node3D node, bool enabled)
    {
        if (node is CollisionObject3D self) SetBody(self, enabled);
        foreach (var child in node.FindChildren("*", "CollisionObject3D", true, false))
            if (child is CollisionObject3D body) SetBody(body, enabled);
    }

    private static void SetBody(CollisionObject3D body, bool enabled)
    {
        if (enabled)
        {
            if (!body.HasMeta(WasLayerMeta)) return;
            body.CollisionLayer = body.GetMeta(WasLayerMeta).AsUInt32();
            body.CollisionMask = body.GetMeta(WasMaskMeta).AsUInt32();
            body.RemoveMeta(WasLayerMeta);
            body.RemoveMeta(WasMaskMeta);
            return;
        }
        if (!body.HasMeta(WasLayerMeta))
        {
            body.SetMeta(WasLayerMeta, (long)body.CollisionLayer);
            body.SetMeta(WasMaskMeta, (long)body.CollisionMask);
        }
        body.CollisionLayer = 0;
        body.CollisionMask = 0;
    }
}

public static class ActorLighting
{
    public const string ShadowedMeta = "fo4_lighting_shadowed";
    public const string AuthoredMeta = "fo4_authored_shadow";

    public static bool Apply(Node puppet, bool shadowed, bool force = false)
    {
        if (!force && puppet.HasMeta(ShadowedMeta) && puppet.GetMeta(ShadowedMeta).AsBool() == shadowed) return false;
        puppet.SetMeta(ShadowedMeta, shadowed);
        foreach (var mesh in puppet.FindChildren("*", nameof(GeometryInstance3D), true, false).OfType<GeometryInstance3D>())
            Set(mesh, shadowed);
        return true;
    }

    public static void Touch(GeometryInstance3D mesh, Node puppet)
    {
        if (puppet.HasMeta(ShadowedMeta)) Set(mesh, puppet.GetMeta(ShadowedMeta).AsBool());
    }

    private static void Set(GeometryInstance3D mesh, bool shadowed)
    {
        if (!mesh.HasMeta(AuthoredMeta)) mesh.SetMeta(AuthoredMeta, (int)mesh.CastShadow);
        mesh.CastShadow = shadowed ? (GeometryInstance3D.ShadowCastingSetting)mesh.GetMeta(AuthoredMeta).AsInt32() : GeometryInstance3D.ShadowCastingSetting.Off;
    }
}
