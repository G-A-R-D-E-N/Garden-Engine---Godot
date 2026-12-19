using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

internal interface ISaveActorLedger
{
    IReadOnlyCollection<NpcActorState> Entries { get; }
    int Count { get; }
    void Clear();
    void Remember(Node cellRoot);
    void Capture(Node cellRoot);
    Node[] ResolveSaveCells(Node? root);
    bool HasPuppets(Node cellRoot);
    void RestoreCell(Node cellRoot);
    void ReenterCell(Node cellRoot);
    void RestoreActors(Node cellRoot);
    void RestoreActor(Node3D puppet);
    void RestoreCellObjects(IReadOnlyList<Node> cells);
    void RegisterActorTransaction(LoadTransaction transaction, IReadOnlyList<Node> cells, IReadOnlyList<NpcActorState> loadedActors, IPapyrusLoadPlan papyrusPlan, Action restoreInteractions, IWorldStoreSaveProvider stores);
}

internal sealed class SaveActorLedger : ISaveActorLedger
{
    // A cell carrying this was loaded to draw the map and is discarded when the map closes.
    public const string MapOnlyMeta = "map_only_cell";

    private readonly Dictionary<string, NpcActorState> _ledger = new(StringComparer.Ordinal);

    public IReadOnlyCollection<NpcActorState> Entries => _ledger.Values;
    public int Count => _ledger.Count;

    public void Clear() => _ledger.Clear();

    public void Remember(Node cellRoot)
    {
        if (!cellRoot.HasMeta(MapOnlyMeta)) AutosaveCellResetHost.RecordCellDeparted(cellRoot);
        Capture(cellRoot);
    }

    public void Capture(Node cellRoot)
    {
        if (cellRoot.GetNodeOrNull<Node3D>(NpcPuppetSpawner.PuppetsName) is not { } puppets) return;
        foreach (var state in NpcActorStates.Capture(puppets)) _ledger[state.RefKey] = state;
    }

    public Node[] ResolveSaveCells(Node? root)
    {
        if (root is null) return [];
        if (root is IStreamedWorldspace streamer) return streamer.ResidentSaveCells();
        if (root.HasMeta(CellCompiler.CellFormKeyMetadata)) return [root];
        var streamers = root.GetChildren().OfType<IStreamedWorldspace>().ToArray();
        var cells = root.GetChildren().Where(child => child.HasMeta(CellCompiler.CellFormKeyMetadata) && !child.IsQueuedForDeletion())
            .Concat(streamers.SelectMany(value => value.ResidentSaveCells())).ToArray();
        return cells.Length == 0 && streamers.Length == 0 ? [root] : cells;
    }

    public bool HasPuppets(Node cellRoot) =>
        cellRoot.GetNodeOrNull<Node3D>(NpcPuppetSpawner.PuppetsName) is { } puppets && puppets.GetChildCount() > 0;

    public void RestoreCell(Node cellRoot)
    {
        ReenterCell(cellRoot);
        ApplyToCell(cellRoot, _ledger.Values, resetUnlisted: false);
        SavedCellObjects.RestoreCell(cellRoot);
    }

    public void ReenterCell(Node cellRoot)
    {
        if (cellRoot.HasMeta(MapOnlyMeta)) return;
        Reenter(cellRoot);
        SavedSpawns.RestoreActors(cellRoot);
    }

    private void Reenter(Node cellRoot)
    {
        var cellKey = AutosaveCellResetHost.CellKeyOf(cellRoot);
        var due = AutosaveCellResetHost.RecordCellEntered(cellRoot);
        if (cellKey is null) return;
        if (due) HarvestedPlants.Current.Regrow(cellKey);
        var service = AutosaveCellResetHost.Service;
        var retry = !due ? service.PendingResets(cellKey) : null;
        if (!due && retry is null) return;
        service.SetPendingResets(cellKey, ResetCell(cellRoot, retry));
    }

    public void RestoreActors(Node cellRoot) => ApplyToCell(cellRoot, _ledger.Values, resetUnlisted: false);

    public void RestoreActor(Node3D puppet)
    {
        if (puppet.HasMeta(NpcPuppetSpawner.RefKeyMeta)
            && _ledger.TryGetValue(puppet.GetMeta(NpcPuppetSpawner.RefKeyMeta).AsString(), out var state)
            && puppet.GetParent() is { } puppets)
            NpcActorStates.Apply(puppets, [state]);
    }

    public void RestoreCellObjects(IReadOnlyList<Node> cells) => SavedCellObjects.RestoreCells(cells);

    public void RegisterActorTransaction(LoadTransaction transaction, IReadOnlyList<Node> cells, IReadOnlyList<NpcActorState> loadedActors, IPapyrusLoadPlan papyrusPlan, Action restoreInteractions, IWorldStoreSaveProvider stores)
    {
        transaction.Add(LoadStage.Actors, "actor snapshot", () =>
        {
            var ledgerBefore = _ledger.ToArray();
            var actorsBefore = cells.Select(cell => (Cell: cell, Puppets: cell.GetNodeOrNull<Node3D>(NpcPuppetSpawner.PuppetsName)))
                .Where(entry => entry.Puppets is not null)
                .Select(entry => (entry.Cell, States: NpcActorStates.Capture(entry.Puppets!).ToArray())).ToArray();
            transaction.RegisterRollback(_ =>
            {
                _ledger.Clear();
                foreach (var pair in ledgerBefore) _ledger[pair.Key] = pair.Value;
                foreach (var entry in actorsBefore) ApplyToCell(entry.Cell, entry.States, resetUnlisted: false);
            });
        }, papyrusPlan.OnActorsStageFailed, LoadStage.Quests, LoadStage.Scripts, LoadStage.State, LoadStage.Actors);

        transaction.Add(LoadStage.Actors, "package restart", () =>
        {
            foreach (var cell in cells) RestartPackages(cell);
        }, papyrusPlan.OnActorsStageFailed, LoadStage.Quests, LoadStage.Scripts, LoadStage.State, LoadStage.Actors);

        transaction.Add(LoadStage.Actors, "actor ledger and cell", () =>
        {
            stores.EnsureExperienceCurve();
            var spawnedBefore = SpawnedActors();
            transaction.RegisterRollback(_ =>
            {
                foreach (var node in SpawnedActors().Select(actor => actor.Node).Except(spawnedBefore.Select(actor => actor.Node)))
                    NpcPuppetSpawner.Despawn(node);
            });
            _ledger.Clear();
            foreach (var state in loadedActors) _ledger[state.RefKey] = state;
            foreach (var cell in cells)
            {
                SavedSpawns.RestoreActors(cell);
                ApplyToCell(cell, loadedActors, resetUnlisted: true);
            }
            restoreInteractions();
            RestoreCellObjects(cells);
            DespawnUnsaved(loadedActors);
        }, papyrusPlan.OnActorsStageFailed, LoadStage.Quests, LoadStage.Scripts, LoadStage.State, LoadStage.Actors);
    }

    private static ActorIdentity[] SpawnedActors() => ActorRegistry.Npcs(includeDisabled: true)
        .Where(actor => actor.RefKey.StartsWith(SpawnService.DynamicPrefix, StringComparison.Ordinal) && actor.Node.HasMeta(NpcPuppetSpawner.DynamicMeta))
        .ToArray();

    // Must stay the last load step: a despawned actor cannot be rolled back.
    private static void DespawnUnsaved(IReadOnlyList<NpcActorState> loadedActors)
    {
        var saved = loadedActors.Select(state => state.RefKey).Concat(PlacedRows.Actors.All.Select(row => row.Token))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var actor in SpawnedActors())
            if (!saved.Contains(actor.RefKey)) NpcPuppetSpawner.Despawn(actor.Node);
    }

    private HashSet<string> ResetCell(Node cellRoot, IReadOnlySet<string>? only)
    {
        var failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var containers = ContainerLedger.Current;
        var companion = containers.Companions.Current?.RefKey;
        var reverted = new HashSet<string>(StringComparer.Ordinal);
        var expired = cellRoot.FindChildren("*", "", true, false)
            .Where(node => node.HasMeta(NpcPuppetSpawner.RefKeyMeta))
            .Select(node => node.GetMeta(NpcPuppetSpawner.RefKeyMeta).AsString())
            .Distinct()
            .Where(key => only is null ? AutosaveCellResetHost.Service.ResetsReference(key) : only.Contains(key));
        foreach (var key in expired)
        {
            if (string.Equals(key, companion, StringComparison.OrdinalIgnoreCase)) continue;
            if (_ledger.TryGetValue(key, out var state) && !state.Enabled) continue;
            if (!containers.ResetContainer(key))
            {
                failed.Add(key);
                continue;
            }
            if (_ledger.Remove(key)) reverted.Add(key);
        }
        if (cellRoot.GetNodeOrNull<Node3D>(NpcPuppetSpawner.PuppetsName) is not { } puppets) return failed;
        foreach (var puppet in puppets.GetChildren().OfType<Node3D>())
        {
            if (!puppet.HasMeta(NpcPuppetSpawner.RefKeyMeta) || !reverted.Contains(puppet.GetMeta(NpcPuppetSpawner.RefKeyMeta).AsString())) continue;
            ResetPuppet(cellRoot, puppet);
            if (!puppet.HasMeta(NpcPuppetSpawner.StartsDeadMeta)) ActorCombat.Of(puppet)?.State.RestoreAlive();
        }
        return failed;
    }

    private static void ApplyToCell(Node cellRoot, IEnumerable<NpcActorState> states, bool resetUnlisted)
    {
        if (cellRoot.GetNodeOrNull<Node3D>(NpcPuppetSpawner.PuppetsName) is not { } puppets) return;
        var listed = states.ToList();
        var listedKeys = new HashSet<string>(listed.Select(state => state.RefKey), StringComparer.Ordinal);
        var present = puppets.GetChildren().OfType<Node3D>().Where(puppet => puppet.HasMeta(NpcPuppetSpawner.RefKeyMeta)).ToList();
        if (resetUnlisted)
        {
            foreach (var puppet in present.Where(puppet => !listedKeys.Contains(puppet.GetMeta(NpcPuppetSpawner.RefKeyMeta).AsString())))
                ResetPuppet(cellRoot, puppet);
        }
        var presentKeys = new HashSet<string>(present.Select(puppet => puppet.GetMeta(NpcPuppetSpawner.RefKeyMeta).AsString()), StringComparer.Ordinal);
        var here = listed.Where(state => presentKeys.Contains(state.RefKey)).ToList();
        var report = NpcActorStates.Apply(puppets, here);
        if (report.Mismatched.Count > 0)
            GD.PrintErr($"[Save] {report.Mismatched.Count} saved NPC(s) were for another base form and were not applied.");
    }

    private static void RestartPackages(Node cellRoot)
    {
        if (cellRoot.GetNodeOrNull<Node3D>(NpcPuppetSpawner.PuppetsName) is not { } puppets) return;
        foreach (var puppet in puppets.GetChildren().OfType<Node3D>())
            puppet.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName)?.RestartAfterLoad();
    }

    private static void ResetPuppet(Node cellRoot, Node3D puppet)
    {
        puppet.SetMeta(NpcPuppetSpawner.EnabledMeta, true);
        if (!puppet.HasMeta(NpcPuppetSpawner.StartsDeadMeta)) ActorCombat.RestoreAlive(puppet);
        if (!puppet.HasMeta(NpcPuppetSpawner.MarkerMeta)) return;
        if (cellRoot.GetNodeOrNull<Node3D>(puppet.GetMeta(NpcPuppetSpawner.MarkerMeta).AsNodePath()) is { } marker)
            puppet.GlobalTransform = marker.GlobalTransform;
    }
}
