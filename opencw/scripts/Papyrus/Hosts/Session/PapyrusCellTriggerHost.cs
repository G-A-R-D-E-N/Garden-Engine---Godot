using System;
using System.Collections.Generic;
using System.Diagnostics;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Physics;

namespace OpenCommonwealth;

internal sealed class PapyrusCellTriggerHost
{
    private const int MaxPendingTriggers = 256;
    private readonly record struct PendingTriggerEvent(Area3D Volume, PapyrusOwnerId Area, Node Body, PapyrusOwnerId Actor, bool Entering, int Epoch);

    private static StringName? _formKeyMetaSn;
    private static StringName? _triggerVolumesGroupSn;
    private static StringName? _triggerWiredMetaSn;
    private static StringName? _scriptAttachmentsMetaSn;
    private readonly Func<GameSession?> _getSession;
    private readonly ActivateParentGraph _activateParents;
    private readonly ActivateParentBatchLoader _activateParentLoader;
    private readonly Func<PapyrusOwnerId, string?> _actorTypeOf;
    private readonly Func<bool> _isHostReady;
    private readonly Func<Node, bool> _isCurrentCellsHost;
    private readonly Dictionary<Area3D, (Area3D.BodyEnteredEventHandler Enter, Area3D.BodyExitedEventHandler Exit)> _triggerHandlers = new();
    private readonly Dictionary<(Area3D Volume, PapyrusOwnerId Holder), int> _overlapCounts = new();
    private readonly Dictionary<(Area3D Volume, PapyrusOwnerId Holder), int> _queuedEnters = new();
    private readonly Dictionary<(Area3D Volume, PapyrusOwnerId Holder, ulong BodyId), int> _droppedEnters = new();
    private readonly Dictionary<Area3D, int> _volumeEpochs = new();
    private readonly Queue<PendingTriggerEvent> _pendingTriggers = new();
    private bool _subscribedVolumeDisabled;

    internal PapyrusCellTriggerHost(
        Func<GameSession?> getSession,
        ActivateParentGraph activateParents,
        Func<PapyrusOwnerId, string?> actorTypeOf,
        Func<bool> isHostReady,
        Func<Node, bool> isCurrentCellsHost)
    {
        _getSession = getSession;
        _activateParents = activateParents;
        _activateParentLoader = new ActivateParentBatchLoader(activateParents);
        _actorTypeOf = actorTypeOf;
        _isHostReady = isHostReady;
        _isCurrentCellsHost = isCurrentCellsHost;
    }

    internal void RegisterActivateParents(Node root)
    {
        var keys = new List<string>();
        var formKeyMeta = _formKeyMetaSn ??= new("fo4_form_key");
        if (ReferenceEnable.TryCopyCellFormKeys(root, keys))
        {
            if (root.HasMeta(formKeyMeta))
            {
                using var meta = root.GetMeta(formKeyMeta);
                var refKey = meta.AsString();
                if (!string.IsNullOrWhiteSpace(refKey)) keys.Add(refKey);
            }
        }
        else
        {
            CollectFormKeys(root, keys, formKeyMeta);
        }
        if (keys.Count == 0) return;
        _activateParentLoader.Register(
            root,
            keys,
            GameLoader.SessionId,
            RadicleLinkedRefs.ReadActivateParentsBatch,
            static () => GameLoader.SessionId,
            static ex => GD.PushWarning($"[Papyrus] Async activate-parent read failed: {ex.Message}"));
    }

    internal void FlushPendingActivateParents(string? refKey = null) =>
        _activateParentLoader.Flush(GameLoader.SessionId, static root => GodotObject.IsInstanceValid((Node)root), refKey);

    internal void DrainPendingActivateParents() =>
        _activateParentLoader.Drain(GameLoader.SessionId, static root => GodotObject.IsInstanceValid((Node)root));

    internal void UnregisterActivateParents(Node node)
    {
        if (_activateParentLoader.Unregister(node)) return;
        UnregisterActivateParentsWalk(node, _formKeyMetaSn ??= new("fo4_form_key"));
    }

    private void UnregisterActivateParentsWalk(Node node, StringName formKeyMeta)
    {
        if (ReferenceEnableApplier.IsNonFormKeyLeaf(node, formKeyMeta)) return;
        if (node.HasMeta(formKeyMeta))
        {
            using var meta = node.GetMeta(formKeyMeta);
            var refKey = meta.AsString();
            if (!string.IsNullOrWhiteSpace(refKey))
                _activateParents.UnregisterChild(refKey);
        }
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            UnregisterActivateParentsWalk(node.GetChild(i), formKeyMeta);
    }

    internal int PendingTriggerCount => _pendingTriggers.Count;

    internal void WireIfTriggerVolume(
        Node node,
        IReadOnlySet<string>? aliasTriggerEnter = null,
        IReadOnlySet<string>? aliasTriggerLeave = null)
    {
        if (node is not Area3D area || !area.IsInGroup(_triggerVolumesGroupSn ??= new("trigger_volumes"))) return;
        if (!PapyrusReferenceLookup.TryOwner(area, out var triggerOwner)) return;
        if (!HasTriggerListener(area, triggerOwner, aliasTriggerEnter, aliasTriggerLeave)) return;
        WireTriggerHandler(area, triggerOwner);
    }

    internal bool HasTriggerListener(
        Node node,
        PapyrusOwnerId triggerOwner,
        IReadOnlySet<string>? aliasTriggerEnter,
        IReadOnlySet<string>? aliasTriggerLeave)
    {
        if (node.HasMeta(_scriptAttachmentsMetaSn ??= new(ScriptAttachments.MetadataKey))) return true;
        if (aliasTriggerEnter is { Count: > 0 } && aliasTriggerEnter.Contains(triggerOwner.Discriminator)) return true;
        if (aliasTriggerLeave is { Count: > 0 } && aliasTriggerLeave.Contains(triggerOwner.Discriminator)) return true;
        return _getSession()?.HasReferenceOwner(triggerOwner) == true;
    }

    internal void WireTriggerHandler(Area3D area, PapyrusOwnerId owner)
    {
        if (!GodotObject.IsInstanceValid(area)) return;
        if (area.HasMeta(ReferenceEnableApplier.WasMaskMetaSn))
            area.SetMeta(ReferenceEnableApplier.WasMaskMetaSn, (long)PhysicsLayers.TriggerActorMask);
        else
            area.CollisionMask = PhysicsLayers.TriggerActorMask;
        area.Monitoring = true;
        var wiredMeta = _triggerWiredMetaSn ??= new("papyrus_trigger_wired");
        if (area.HasMeta(wiredMeta)) return;
        area.SetMeta(wiredMeta, true);
        Area3D.BodyEnteredEventHandler entered = body => { if (GodotObject.IsInstanceValid(area) && GodotObject.IsInstanceValid(body) && _isCurrentCellsHost(area)) EnqueueTrigger(area, owner, body, true); };
        Area3D.BodyExitedEventHandler exited = body => { if (GodotObject.IsInstanceValid(area) && GodotObject.IsInstanceValid(body) && _isCurrentCellsHost(area)) EnqueueTrigger(area, owner, body, false); };
        if (!_subscribedVolumeDisabled)
        {
            ReferenceEnableApplier.TriggerVolumeDisabled += OnVolumeDisabled;
            _subscribedVolumeDisabled = true;
        }
        _triggerHandlers[area] = (entered, exited);
        NodeWrappers.Hold(area);
        area.BodyEntered += entered;
        area.BodyExited += exited;
    }

    internal void UnwireTriggerHandlers(Node node)
    {
        if (_triggerHandlers.Count == 0) return;
        bool nodeValid = GodotObject.IsInstanceValid(node);
        List<Area3D>? drop = null;
        foreach (var area in _triggerHandlers.Keys)
        {
            if (!GodotObject.IsInstanceValid(area) || ReferenceEquals(area, node) || (nodeValid && node.IsAncestorOf(area)))
                (drop ??= new List<Area3D>()).Add(area);
        }
        if (drop == null) return;
        for (int i = 0; i < drop.Count; i++) UnwireTriggerHandler(drop[i]);
    }

    internal void UnwireAll()
    {
        _activateParentLoader.Clear();
        _pendingTriggers.Clear();
        _overlapCounts.Clear();
        _queuedEnters.Clear();
        _droppedEnters.Clear();
        _volumeEpochs.Clear();
        if (_subscribedVolumeDisabled)
        {
            ReferenceEnableApplier.TriggerVolumeDisabled -= OnVolumeDisabled;
            _subscribedVolumeDisabled = false;
        }
        if (_triggerHandlers.Count == 0) return;
        foreach (var area in new List<Area3D>(_triggerHandlers.Keys)) UnwireTriggerHandler(area);
    }

    private void OnVolumeDisabled(Area3D area)
    {
        if (!_triggerHandlers.ContainsKey(area)) return;
        ClearVolumeState(area);
    }

    private void ClearVolumeState(Area3D area)
    {
        _volumeEpochs[area] = _volumeEpochs.GetValueOrDefault(area) + 1;
        List<(Area3D, PapyrusOwnerId)>? stale = null;
        foreach (var key in _overlapCounts.Keys)
            if (ReferenceEquals(key.Volume, area)) (stale ??= new()).Add(key);
        if (stale != null)
            for (int i = 0; i < stale.Count; i++) _overlapCounts.Remove(stale[i]);

        stale = null;
        foreach (var key in _queuedEnters.Keys)
            if (ReferenceEquals(key.Volume, area)) (stale ??= new()).Add(key);
        if (stale != null)
            for (int i = 0; i < stale.Count; i++) _queuedEnters.Remove(stale[i]);

        List<(Area3D, PapyrusOwnerId, ulong)>? staleDropped = null;
        foreach (var key in _droppedEnters.Keys)
            if (ReferenceEquals(key.Volume, area)) (staleDropped ??= new()).Add(key);
        if (staleDropped != null)
            for (int i = 0; i < staleDropped.Count; i++) _droppedEnters.Remove(staleDropped[i]);
    }

    private void UnwireTriggerHandler(Area3D area)
    {
        if (!_triggerHandlers.Remove(area, out var handlers)) return;
        ClearVolumeState(area);
        NodeWrappers.Unhold(area);
        if (!GodotObject.IsInstanceValid(area)) return;
        area.BodyEntered -= handlers.Enter;
        area.BodyExited -= handlers.Exit;
        area.Monitoring = false;
        area.CollisionMask = 0;
        var wiredMeta = _triggerWiredMetaSn ??= new("papyrus_trigger_wired");
        if (area.HasMeta(wiredMeta)) area.RemoveMeta(wiredMeta);
    }

    private void EnqueueTrigger(Area3D volume, PapyrusOwnerId area, Node body, bool entering)
    {
        if (!ActorEnableState.IsEnabled(volume)) return;
        if (!Detects(body)) return;
        if (!TryHolder(body, out var actor)) return;
        var key = (volume, actor);
        var dKey = (volume, actor, body.GetInstanceId());
        if (entering)
        {
            if (_pendingTriggers.Count >= MaxPendingTriggers)
            {
                _droppedEnters[dKey] = _droppedEnters.GetValueOrDefault(dKey) + 1;
                return;
            }
            _queuedEnters[key] = _queuedEnters.GetValueOrDefault(key) + 1;
        }
        else
        {
            if (_droppedEnters.TryGetValue(dKey, out int dropped))
            {
                if (dropped <= 1) _droppedEnters.Remove(dKey);
                else _droppedEnters[dKey] = dropped - 1;
                return;
            }
            if (_pendingTriggers.Count >= MaxPendingTriggers && !_overlapCounts.ContainsKey(key) && !_queuedEnters.ContainsKey(key))
                return;
        }
        int epoch = _volumeEpochs.GetValueOrDefault(volume);
        _pendingTriggers.Enqueue(new PendingTriggerEvent(volume, area, body, actor, entering, epoch));
    }

    internal int DrainPendingTriggers(TimeSpan budget)
    {
        if (_pendingTriggers.Count == 0) return 0;
        var session = _getSession();
        if (!_isHostReady() || session is null) return 0;
        long start = budget > TimeSpan.Zero ? Stopwatch.GetTimestamp() : 0;
        int drained = 0;
        while (_pendingTriggers.Count > 0)
        {
            if (drained > 0 && budget > TimeSpan.Zero && Stopwatch.GetElapsedTime(start) >= budget)
                break;
            var item = _pendingTriggers.Dequeue();
            if (item.Epoch != _volumeEpochs.GetValueOrDefault(item.Volume)) continue;
            if (item.Entering)
            {
                var qKey = (item.Volume, item.Actor);
                if (_queuedEnters.TryGetValue(qKey, out int qCount))
                {
                    if (qCount <= 1) _queuedEnters.Remove(qKey);
                    else _queuedEnters[qKey] = qCount - 1;
                }
            }
            if (!GodotObject.IsInstanceValid(item.Volume) || !GodotObject.IsInstanceValid(item.Body)) continue;
            if (!item.Volume.IsInsideTree() || !item.Volume.Monitoring || !_isCurrentCellsHost(item.Volume)) continue;
            if (item.Entering && !ActorEnableState.IsEnabled(item.Volume)) continue;
            Trigger(session, item.Volume, item.Area, item.Body, item.Actor, item.Entering);
            drained++;
        }
        return drained;
    }

    private void Trigger(GameSession session, Area3D volume, PapyrusOwnerId area, Node body, PapyrusOwnerId actor, bool entering)
    {
        if (!ActorEnableState.IsEnabled(volume)) return;
        if (!Detects(body)) return;
        var name = entering ? "OnTriggerEnter" : "OnTriggerLeave";
        var key = (volume, actor);
        if (entering)
        {
            int next = _overlapCounts.GetValueOrDefault(key) + 1;
            _overlapCounts[key] = next;
            if (next != 1) return;
        }
        else
        {
            if (!_overlapCounts.TryGetValue(key, out int current)) return;
            if (current > 1) { _overlapCounts[key] = current - 1; return; }
            _overlapCounts.Remove(key);
        }
        var batch = session.Trigger(area, actor, entering, _actorTypeOf(actor));
        if (batch.Delivered == 0 && batch.Refused == 0) return;
        GD.Print($"[Papyrus] {name} {area.Key} by {actor.Key}: delivered={batch.Delivered} refused={batch.Refused} no-handler={batch.NoHandler}");
        foreach (var outcome in batch.Outcomes.Where(outcome => outcome.Result == EventDelivery.Refused))
            GD.Print($"[Papyrus] {name} {outcome.Owner.Key} {outcome.Result}: {outcome.Reason ?? "no reason given"}{(session.Host is RadicleScriptHost radicle && radicle.LastNativeFailure is { } failure ? $"; last native failure: {failure}" : "")}");
    }

    private static bool Detects(Node body) => body is not StaticBody3D || body.Name == NpcPickBody.BodyName;

    private static bool TryHolder(Node? body, out PapyrusOwnerId owner)
    {
        owner = default;
        while (body is not null && !PapyrusReferenceLookup.TryOwner(body, out owner)) body = body.GetParent();
        return body is not null;
    }

    internal static void RegisterNatives(IScriptHost host) =>
        host.TryRegisterNative(new NativeId("ObjectReference", "GetTriggerObjectCount"),
            (receiver, _) => PapyrusValue.FromInt(ObjectsInside(EnableNativeAdapters.ObjectKey(receiver))),
            NativeTargetKind.EngineObject);

    // Requires: main thread; only wired volumes report bodies, so a reference without one counts 0.
    private static int ObjectsInside(string refKey)
    {
        if (Engine.GetMainLoop() is not SceneTree tree) return 0;
        var inside = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in tree.GetNodesInGroup(_triggerVolumesGroupSn ??= new("trigger_volumes")))
        {
            if (node is not Area3D area || !area.Monitoring || !ActorEnableState.IsEnabled(area)
                || !PapyrusReferenceLookup.TryOwner(area, out var volume) || !string.Equals(volume.Discriminator, refKey, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var body in area.GetOverlappingBodies())
                if (Detects(body) && TryHolder(body, out var holder) && ActorRegistry.Find(holder) is not null) inside.Add(holder.Key);
        }
        return inside.Count;
    }

    private static void CollectFormKeys(Node node, List<string> keys, StringName formKeyMeta)
    {
        if (ReferenceEnableApplier.IsNonFormKeyLeaf(node, formKeyMeta)) return;
        if (node.HasMeta(formKeyMeta))
        {
            using var meta = node.GetMeta(formKeyMeta);
            var refKey = meta.AsString();
            if (!string.IsNullOrWhiteSpace(refKey))
                keys.Add(refKey);
        }
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            CollectFormKeys(node.GetChild(i), keys, formKeyMeta);
    }
}
