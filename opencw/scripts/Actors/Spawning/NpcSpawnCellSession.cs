using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Godot;
using OpenCommonwealth.Runtime.Diagnostics;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Placement;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

internal static class NpcSpawnCellSession
{
    internal const string LeveledResolvedLevelMeta = "fo4_leveled_resolved_level";

    internal static int SpawnCell(
        Node cellRoot,
        bool deferBakes,
        string markerGroup,
        string puppetsName,
        ushort spawnLevel,
        string baseTypeMeta,
        string baseKeyMeta,
        string refKeyMeta,
        string resolvedMeta,
        PuppetBuilder buildPuppet,
        Func<Node3D, Node, bool, Node3D?> spawnMarker,
        Action<Node3D>? deferMarker = null)
    {
        try
        {
            return SpawnCellCore(
                cellRoot,
                deferBakes,
                markerGroup,
                puppetsName,
                spawnLevel,
                baseTypeMeta,
                baseKeyMeta,
                refKeyMeta,
                resolvedMeta,
                buildPuppet,
                spawnMarker,
                deferMarker);
        }
        catch (Exception ex)
        {
            EngineLiveState.Readiness.Fail(Subsystem.Actors, ex);
            throw;
        }
    }

    private static int SpawnCellCore(
        Node cellRoot,
        bool deferBakes,
        string markerGroup,
        string puppetsName,
        ushort spawnLevel,
        string baseTypeMeta,
        string baseKeyMeta,
        string refKeyMeta,
        string resolvedMeta,
        PuppetBuilder buildPuppet,
        Func<Node3D, Node, bool, Node3D?> spawnMarker,
        Action<Node3D>? deferMarker)
    {
        if (!GodotObject.IsInstanceValid(cellRoot)) return 0;
        bool respawned = LeveledSpawnHost.AttachCell(cellRoot);
        spawnLevel = LeveledSpawnHost.LevelForCell(cellRoot, spawnLevel);
        if (cellRoot.IsInsideTree() && cellRoot.GetTree() is { } tree) CompanionCarry.Ensure(tree, buildPuppet);
        var markers = new List<Node3D>();
        NpcSpawnDiagnostics.CollectMarkers(cellRoot, markers, markerGroup);
        if (respawned)
        {
            NpcLeveledResolver.ClearPinsForMarkers(cellRoot, markers, refKeyMeta);
            if (cellRoot.HasMeta(LeveledResolvedLevelMeta)) cellRoot.RemoveMeta(LeveledResolvedLevelMeta);
        }
        bool alreadyResolved = false;
        if (cellRoot.HasMeta(LeveledResolvedLevelMeta))
        {
            using var resolvedLevelMeta = cellRoot.GetMeta(LeveledResolvedLevelMeta);
            alreadyResolved = resolvedLevelMeta.AsInt32() == spawnLevel;
        }
        if (!alreadyResolved)
        {
            if (NpcLeveledResolver.ResolveMarkers(markers, spawnLevel, baseTypeMeta, baseKeyMeta, refKeyMeta, "fo4_chosen_scripts_npc"))
                cellRoot.SetMeta(LeveledResolvedLevelMeta, (int)spawnLevel);
        }
        if (markers.Count == 0) EngineLiveState.Readiness.Ready(Subsystem.Actors);
        if (markers.Count == 0 || cellRoot.HasNode(puppetsName)) return 0;
        EngineLiveState.Readiness.Pending(Subsystem.Actors);
        NpcBakeQueue.CleanLegacy();

        var puppets = new Node3D { Name = puppetsName };
        cellRoot.AddChild(puppets);
        int queued = NpcBakeQueue.PendingCount;
        var sw = Stopwatch.StartNew();
        int spawned = 0;
        for (int i = 0; i < markers.Count; i++)
        {
            var marker = markers[i];
            Node3D? puppet = null;
            if (deferMarker != null && (NpcSpawnFrameBudget.ShouldDeferCellMarker(deferBakes, spawned, sw.Elapsed.TotalMilliseconds)
                || NpcSpawnFrameBudget.ShouldDeferSpawnedMarker(deferBakes, spawned, sw.Elapsed.TotalMilliseconds)))
            {
                deferMarker(marker);
            }
            else
            {
                puppet = spawnMarker(marker, puppets, deferBakes);
                if (puppet != null) spawned++;
            }
            NpcSpawnDiagnostics.TraceMarker(marker, puppet, NpcBakeQueue.IsQueued(marker), refKeyMeta, baseKeyMeta, baseTypeMeta, resolvedMeta);
            RecordSpawnedPuppet(marker, puppet, refKeyMeta, baseKeyMeta);
        }
        int pending = Math.Max(0, NpcBakeQueue.PendingCount - queued);
        if (EngineLiveState.Readiness.StatusOf(Subsystem.Actors).State == ReadyState.Pending) EngineLiveState.Readiness.Ready(Subsystem.Actors);
        NpcSpawnAttachments.BindCellPuppets(cellRoot, puppets);
        GD.Print($"[NpcSpawn] {spawned} of {markers.Count} NPC marker(s) spawned, {pending} queued for a bake.");
        return spawned;
    }

    internal static void RecordSpawnedPuppet(Node3D marker, Node3D? puppet, string refKeyMeta, string baseKeyMeta)
    {
        if (puppet == null || !GodotObject.IsInstanceValid(puppet) || !GodotObject.IsInstanceValid(marker)) return;
        using var baseMeta = marker.GetMeta(baseKeyMeta, "");
        using var refMeta = marker.GetMeta(refKeyMeta, "");
        string baseKey = baseMeta.AsString();
        bool unique = NpcSpawnStats.BaseFlags.TryGetFlag(baseKey, ActorBaseFlag.Unique, out var flag) && flag;
        puppet.SetMeta("is_unique_actor", unique);
        RuntimeDiagnosticsMonitor.TrackPuppetSpawn(puppet, refMeta.AsString(), baseKey, unique);
    }

    internal static int DespawnAll(Node cellRoot, string puppetsName)
    {
        if (!GodotObject.IsInstanceValid(cellRoot)) return 0;
        var puppets = cellRoot.GetNodeOrNull(puppetsName);
        var cellKey = AutosaveCellResetHost.CellKeyOf(cellRoot);
        LeveledSpawnHost.DetachCell(cellRoot, AutosaveCellResetHost.IsLocationCleared(cellKey));
        if (puppets is null) return 0;
        CompanionCarry.Rescue(puppets, false);
        int count = puppets.GetChildCount();
        cellRoot.RemoveChild(puppets);
        puppets.QueueFree();
        NpcSpawnAttachments.UnbindCellPuppets(cellRoot);
        return count;
    }

    internal static bool IsCellCleared(Node? puppets)
    {
        if (puppets is null || !GodotObject.IsInstanceValid(puppets)) return false;
        var companion = OpenCommonwealth.Services.Ui.Trade.ContainerLedger.Current.Companions.Current?.RefKey;
        bool sawCombatant = false;
        for (int i = 0, count = puppets.GetChildCount(); i < count; i++)
        {
            var puppet = puppets.GetChild(i);
            if (companion is not null && puppet.HasMeta(NpcPuppetSpawner.RefKeyMeta)
                && string.Equals(puppet.GetMeta(NpcPuppetSpawner.RefKeyMeta).AsString(), companion, StringComparison.OrdinalIgnoreCase)) continue;
            if (puppet.HasMeta(NpcPuppetSpawner.StartsDeadMeta) || ActorCombat.Of(puppet) is not { } combat) continue;
            sawCombatant = true;
            if (!combat.State.IsDead) return false;
        }
        return sawCombatant;
    }

    internal static bool IsMarkerEnabled(Node3D marker) => ActorEnableState.IsEnabled(marker);

    internal static bool SkipsMarker(string refKey) =>
        PlacedRows.Actors.Find(refKey) is not null || CompanionCarry.SkipsMarker(refKey)
        || OffscreenSimulation.IsElsewhere(refKey) || OffscreenSimulation.ArrivedElsewhere(refKey);

    internal static void FailActorReadiness(string message) =>
        EngineLiveState.Readiness.Fail(Subsystem.Actors, new InvalidOperationException(message));

    internal static void FailActorReadiness(Exception ex) =>
        EngineLiveState.Readiness.Fail(Subsystem.Actors, ex);

    internal static RadiclePackageSource PackageSource => RadiclePackageSource.Instance;

    internal static void ApplyLighting(Node3D puppet) => ActorLighting.Apply(puppet, true);

    internal static bool TryParseNpcKey(string npcKey, string name, out RadicleKey key)
    {
        if (GameLoader.TryParseKey(npcKey, out key) && Path.GetFileName(key.Plugin) == key.Plugin) return true;
        GD.PrintErr($"[NpcSpawn] {name}: base form key '{npcKey}' does not parse; no puppet.");
        return false;
    }

    internal static int Sync(
        Node3D marker,
        string puppetsName,
        bool? appliedEnabled,
        Node3D? existingPuppet,
        Action<bool> recordApplied,
        Func<Node3D, Node?> puppetsFor,
        Func<Node3D, Node, bool, Node3D?> spawnMarker,
        Action<Node3D> despawn)
    {
        bool enabled = IsMarkerEnabled(marker);
        bool isQueued = NpcBakeQueue.IsQueued(marker);
        var action = NpcSpawnSyncPlan.Decide(appliedEnabled, existingPuppet != null, isQueued, enabled);
        if (action == SpawnSyncAction.None)
        {
            recordApplied(enabled);
            return 0;
        }
        if (existingPuppet is not null)
        {
            recordApplied(false);
            despawn(existingPuppet);
            return 1;
        }
        var puppets = puppetsFor(marker) ?? NpcSpawnDiagnostics.EnsurePuppetsContainer(marker, puppetsName);
        if (puppets is null) return 0;
        var spawned = spawnMarker(marker, puppets, true);
        return spawned != null || NpcBakeQueue.IsQueued(marker) ? 1 : 0;
    }
}
