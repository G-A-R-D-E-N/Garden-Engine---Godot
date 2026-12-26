using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

internal static class SavedSpawns
{
    // Holds the cell of the row a puppet stands for.
    private const string RowCellMeta = "fo4_row_cell";
    private const string UnrebuiltMeta = "gardenUnrebuilt";
    internal const string SavedObjectMeta = "fo4_saved_object";

    public static Node3D? CellRootAt(Node? near, Vector3 at)
    {
        if (WorkshopScene.CellOf(near) is { } own) return own;
        if (PlayTravelHost.CurrentInteriorCell is { } interior)
            return LoadedCells().FirstOrDefault(cell => PlayTravelRouter.KeysEqual(AutosaveCellResetHost.CellKeyOf(cell), interior));
        return ExteriorRootAt(at) ?? AutosaveCellResetHost.FindActiveCellRoot() as Node3D;
    }

    public static Node3D? ExteriorRootAt(Vector3 at)
    {
        var grid = WorldGrid.ToGrid(at);
        foreach (var streamer in WorldspaceStreamer.InTree)
            if (GodotObject.IsInstanceValid(streamer) && streamer.IsInsideTree()
                && streamer.ResidentCellRoot(grid) is { } root && AutosaveCellResetHost.CellKeyOf(root) is not null)
                return root;
        return null;
    }

    public static IEnumerable<Node3D> LoadedCells()
    {
        foreach (var streamer in WorldspaceStreamer.InTree)
        {
            if (!GodotObject.IsInstanceValid(streamer) || !streamer.IsInsideTree()) continue;
            foreach (var root in streamer.ResidentRoots())
                if (AutosaveCellResetHost.CellKeyOf(root) is not null) yield return root;
        }
        var scene = (Engine.GetMainLoop() as SceneTree)?.CurrentScene;
        var player = ActorRegistry.Player?.Node;
        foreach (var host in new[] { GodotObject.IsInstanceValid(player) ? player!.GetParent() : null, scene })
        {
            if (host is null || !GodotObject.IsInstanceValid(host)) continue;
            if (host is Node3D self && AutosaveCellResetHost.CellKeyOf(self) is not null) yield return self;
            foreach (var child in host.GetChildren().OfType<Node3D>())
                if (AutosaveCellResetHost.CellKeyOf(child) is not null) yield return child;
        }
    }

    // Requires: a cell with NPC markers gets its Puppets node from SpawnCell only, which skips the cell if the node already exists.
    public static Node? PuppetsFor(Node3D cell)
    {
        if (cell.GetNodeOrNull(NpcPuppetSpawner.PuppetsName) is { } existing) return existing;
        var markers = new List<Node3D>();
        NpcSpawnDiagnostics.CollectMarkers(cell, markers, NpcPuppetSpawner.MarkerGroup);
        if (markers.Count > 0) return null;
        var puppets = new Node3D { Name = NpcPuppetSpawner.PuppetsName };
        cell.AddChild(puppets);
        return puppets;
    }

    public static void RecordActor(Node3D cell, string token, string npcKey, string baseKey, ulong seed, Transform3D at)
    {
        if (AutosaveCellResetHost.CellKeyOf(cell) is not { } key) return;
        var local = cell.GlobalTransform.AffineInverse() * at;
        var q = local.Basis.GetRotationQuaternion();
        PlacedRows.Actors.Add(new SpawnedActorRow(token, key, npcKey, baseKey, seed,
            local.Origin.X, local.Origin.Y, local.Origin.Z, q.X, q.Y, q.Z, q.W));
    }

    // local is in the destination cell's own space; the row replaces the actor's editor marker.
    public static void Relocate(Node3D puppet, string cell, Transform3D local)
    {
        var token = puppet.GetMeta(NpcPuppetSpawner.RefKeyMeta, "").AsString();
        var baseKey = puppet.GetMeta(NpcPuppetSpawner.BaseKeyMeta, "").AsString();
        if (token.Length == 0 || baseKey.Length == 0) return;
        var npcKey = puppet.GetMeta(NpcPuppetSpawner.ResolvedMeta, baseKey).AsString();
        var seed = PlacedRows.Actors.Find(token)?.Seed ?? NpcPuppetSpawner.SeedFor(token);
        var q = local.Basis.GetRotationQuaternion();
        PlacedRows.Actors.Add(new SpawnedActorRow(token, cell, npcKey, baseKey, seed,
            local.Origin.X, local.Origin.Y, local.Origin.Z, q.X, q.Y, q.Z, q.W));
        puppet.SetMeta(RowCellMeta, cell);
        if (puppet.HasMeta(NpcPuppetSpawner.MarkerMeta)) puppet.RemoveMeta(NpcPuppetSpawner.MarkerMeta);
    }

    public static void SettleReleased(string token)
    {
        if (!token.StartsWith(SpawnService.DynamicPrefix, StringComparison.Ordinal) || PlacedRows.Actors.Find(token) is null
            || ActorRegistry.Find(token)?.Node is not { } puppet || !GodotObject.IsInstanceValid(puppet) || !puppet.IsInsideTree()
            || ReleaseCellOf(puppet) is not { } cell || AutosaveCellResetHost.CellKeyOf(cell) is not { } key
            || PuppetsFor(cell) is not { } puppets) return;
        if (puppet.GetParent() != puppets) puppet.Reparent(puppets, true);
        Relocate(puppet, key, cell.GlobalTransform.AffineInverse() * puppet.GlobalTransform);
        GameSaveService.Capture(cell);
    }

    // A follower walks between exterior cells without being reparented, so its position decides outdoors.
    private static Node3D? ReleaseCellOf(Node3D puppet) =>
        (PlayTravelHost.CurrentInteriorCell is null ? ExteriorRootAt(puppet.GlobalPosition) : null)
        ?? CellRootAt(puppet, puppet.GlobalPosition);

    public static bool DespawnStale()
    {
        var gone = ActorRegistry.Npcs(includeDisabled: true)
            .Where(actor => !ContainerLedger.Current.Companions.IsCompanion(actor.RefKey) && !actor.Node.HasMeta(UnrebuiltMeta)
                && (PlacedRows.Actors.Find(actor.RefKey) is { } row
                    ? StandingCellOf(actor.Node) is { } standing && !PlayTravelRouter.KeysEqual(standing, row.Cell)
                    : actor.Node.HasMeta(RowCellMeta) && !actor.RefKey.StartsWith(SpawnService.DynamicPrefix, StringComparison.Ordinal)))
            .ToArray();
        foreach (var actor in gone) NpcPuppetSpawner.Despawn(actor.Node);
        return gone.Length > 0;
    }

    private static string? StandingCellOf(Node3D puppet) =>
        AutosaveCellResetHost.CellKeyOf(WorkshopScene.CellOf(puppet))
        ?? (puppet.HasMeta(RowCellMeta) ? puppet.GetMeta(RowCellMeta).AsString() : null);

    // Requires: the pre-load rows are back in PlacedRows.
    public static void UndoLoad(IReadOnlySet<Node3D> present, IReadOnlyList<Node> cells)
    {
        foreach (var actor in ActorRegistry.Npcs(includeDisabled: true)
                     .Where(actor => actor.Node.HasMeta(NpcPuppetSpawner.MarkerMeta)
                         ? PlacedRows.Actors.Find(actor.RefKey) is not null
                         : !present.Contains(actor.Node))
                     .ToArray())
            NpcPuppetSpawner.Despawn(actor.Node);
        SpawnService.SyncActors();
        foreach (var cell in cells) RestoreActors(cell);
    }

    public static bool HoldsMarkerOf(Node3D cell, Node3D puppet)
    {
        var token = puppet.GetMeta(NpcPuppetSpawner.RefKeyMeta, "").AsString();
        return token.Length > 0 && cell.IsInsideTree() && cell.GetTree().GetNodesInGroup(NpcPuppetSpawner.MarkerGroup)
            .Any(marker => marker.GetMeta(NpcPuppetSpawner.RefKeyMeta, "").AsString() == token && cell.IsAncestorOf(marker));
    }

    public static void ReturnToMarker(Node3D puppet)
    {
        var token = puppet.GetMeta(NpcPuppetSpawner.RefKeyMeta, "").AsString();
        if (!token.StartsWith(SpawnService.DynamicPrefix, StringComparison.Ordinal)) PlacedRows.Actors.Remove(token);
    }

    public static List<Node3D> RestoreObjects(Node cellRoot)
    {
        var created = new List<Node3D>();
        if (cellRoot is not Node3D cell || !cell.IsInsideTree()
            || AutosaveCellResetHost.CellKeyOf(cell) is not { } key) return created;
        var rows = PlacedRows.Objects.All.Where(saved => PlayTravelRouter.KeysEqual(saved.Cell, key)).ToArray();
        var keep = new HashSet<string>(rows.Select(saved => saved.Token), StringComparer.OrdinalIgnoreCase);
        var removedAny = false;
        foreach (var child in cell.GetChildren().OfType<Node3D>().ToArray())
        {
            if (!child.HasMeta(SavedObjectMeta) || !child.HasMeta("fo4_form_key")) continue;
            var token = child.GetMeta("fo4_form_key").AsString();
            if (keep.Contains(token)) continue;
            cell.RemoveChild(child);
            child.QueueFree();
            removedAny = true;
        }
        if (rows.Length == 0)
        {
            if (removedAny) ReferenceEnable.Register(cell);
            return created;
        }
        foreach (var row in rows)
        {
            var name = row.Token.Replace(':', '_');
            if (cell.GetNodeOrNull(name) is not null) continue;
            if (row.DynamicFormId != 0) DynamicFormIdAllocator.Current.Reserve(row.DynamicFormId);
            var node = LiveFormPlacer.BuildObjectNode(row.BaseKey, row.Signature, row.Token, out _);
            node.SetMeta(SavedObjectMeta, true);
            cell.AddChild(node);
            node.GlobalTransform = cell.GlobalTransform * new Transform3D(
                new Basis(NpcActorStates.SanitizeRotation(row.Qx, row.Qy, row.Qz, row.Qw)),
                new Vector3(row.X, row.Y, row.Z));
            created.Add(node);
            ReferenceEnable.Register(cell);
        }
        if (removedAny) ReferenceEnable.Register(cell);
        return created;
    }

    public static void RestoreActors(Node cellRoot, bool loading = false)
    {
        if (PlacedRows.Actors.IsEmpty || cellRoot is not Node3D cell || !cell.IsInsideTree()
            || AutosaveCellResetHost.CellKeyOf(cell) is not { } key) return;
        foreach (var row in PlacedRows.Actors.All.Where(saved => PlayTravelRouter.KeysEqual(saved.Cell, key)).ToArray())
        {
            try
            {
                Restore(cell, row, loading);
            }
            catch (Exception ex)
            {
                GD.PushWarning($"[Save] spawned actor {row.Token} ({row.NpcKey}) could not be re-created; its saved row is kept. {ex.Message}");
            }
        }
    }

    private static void Restore(Node3D cell, SpawnedActorRow row, bool loading)
    {
        if (ContainerLedger.Current.Companions.Current is { } held && held.RefKey == row.Token
            && (held.State == CompanionState.Follow || held.Spot is not null)) return;
        var name = row.Token.Replace(':', '_');
        var dynamic = row.Token.StartsWith(SpawnService.DynamicPrefix, StringComparison.Ordinal);
        if (ActorRegistry.Find(row.Token) is { } live)
        {
            // A load trusts where the puppet stands; streaming trusts the row it was built from, so a moved puppet stays.
            var stood = loading ? StandingCellOf(live.Node) : live.Node.HasMeta(RowCellMeta) ? live.Node.GetMeta(RowCellMeta).AsString() : null;
            if (!live.Node.HasMeta(NpcPuppetSpawner.MarkerMeta)
                && string.Equals(live.BaseKey, row.BaseKey, StringComparison.OrdinalIgnoreCase)
                && (stood is null || PlayTravelRouter.KeysEqual(stood, row.Cell)))
            {
                if (loading) live.Node.SetMeta(RowCellMeta, row.Cell);
                if (live.Node.HasMeta(UnrebuiltMeta)) live.Node.RemoveMeta(UnrebuiltMeta);
                return;
            }
            // The stale puppet goes only when its replacement can be built, so a failed rig never removes the actor.
            if (PuppetsFor(cell) is not { } parent
                || !NpcPuppetSpawner.CanBuild(row.NpcKey, row.Token, row.Seed, name, parent, dynamic))
            {
                GD.PushWarning($"[Save] spawned actor {row.Token} ({row.NpcKey}) cannot be re-created yet; the live one is kept.");
                live.Node.SetMeta(UnrebuiltMeta, true);
                return;
            }
            NpcPuppetSpawner.Despawn(live.Node);
        }
        if (PuppetsFor(cell) is not { } puppets)
        {
            GD.PushWarning($"[Save] spawned actor {row.Token} ({row.NpcKey}): the cell's actors are not spawned yet; its saved row is kept.");
            return;
        }
        if (puppets.GetChildren().Any(child => child.GetMeta(NpcPuppetSpawner.RefKeyMeta, "").AsString() == row.Token)) return;
        var at = cell.GlobalTransform * new Transform3D(new Basis(NpcActorStates.SanitizeRotation(row.Qx, row.Qy, row.Qz, row.Qw)),
            new Vector3(row.X, row.Y, row.Z));
        var puppet = NpcPuppetSpawner.Build(row.NpcKey, row.BaseKey, row.Token, row.Seed, name, puppets, at, dynamic);
        if (puppet is null)
        {
            GD.PushWarning($"[Save] spawned actor {row.Token} ({row.NpcKey}) could not be re-created; its saved row is kept.");
            return;
        }
        puppet.SetMeta(RowCellMeta, row.Cell);
        NpcPuppetMeta.NotifyPuppetSpawned(puppet);
        ReferenceEnableApplier.ApplyCurrent(puppet);
    }
}
