using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

internal static class SavedSpawns
{
    public static Node3D? CellRootAt(Node? near, Vector3 at)
    {
        if (WorkshopScene.CellOf(near) is { } own) return own;
        if (PlayTravelHost.CurrentInteriorCell is { } interior)
            return LoadedCells().FirstOrDefault(cell => PlayTravelRouter.KeysEqual(AutosaveCellResetHost.CellKeyOf(cell), interior));
        var grid = WorldGrid.ToGrid(at);
        foreach (var streamer in WorldspaceStreamer.InTree)
            if (GodotObject.IsInstanceValid(streamer) && streamer.IsInsideTree()
                && streamer.ResidentCellRoot(grid) is { } root && AutosaveCellResetHost.CellKeyOf(root) is not null)
                return root;
        return AutosaveCellResetHost.FindActiveCellRoot() as Node3D;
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

    public static void RestoreActors(Node cellRoot)
    {
        if (PlacedRows.Actors.IsEmpty || cellRoot is not Node3D cell || !cell.IsInsideTree()
            || AutosaveCellResetHost.CellKeyOf(cell) is not { } key) return;
        foreach (var row in PlacedRows.Actors.All.Where(saved => PlayTravelRouter.KeysEqual(saved.Cell, key)).ToArray())
        {
            try
            {
                Restore(cell, row);
            }
            catch (Exception ex)
            {
                GD.PushWarning($"[Save] spawned actor {row.Token} ({row.NpcKey}) could not be re-created; its saved row is kept. {ex.Message}");
            }
        }
    }

    private static void Restore(Node3D cell, SpawnedActorRow row)
    {
        if (ActorRegistry.Find(row.Token) is { } live)
        {
            if (string.Equals(live.BaseKey, row.BaseKey, StringComparison.OrdinalIgnoreCase)) return;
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
        var puppet = NpcPuppetSpawner.Build(row.NpcKey, row.BaseKey, row.Token, row.Seed, row.Token.Replace(':', '_'), puppets, at, true);
        if (puppet is null)
        {
            GD.PushWarning($"[Save] spawned actor {row.Token} ({row.NpcKey}) could not be re-created; its saved row is kept.");
            return;
        }
        NpcPuppetMeta.NotifyPuppetSpawned(puppet);
        ReferenceEnableApplier.ApplyCurrent(puppet);
    }
}
