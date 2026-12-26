using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveState;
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
    bool KeepsReference(string refKey);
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

    public void Clear()
    {
        _ledger.Clear();
        FrozenRagdollPoseStore.Current.Clear();
        OffscreenSimulation.Actors.Clear();
    }

    public void Remember(Node cellRoot)
    {
        if (!cellRoot.HasMeta(MapOnlyMeta))
        {
            AutosaveCellResetHost.RecordCellDeparted(cellRoot);
            OffscreenSimulation.Depart(cellRoot);
        }
        Capture(cellRoot);
    }

    public void Capture(Node cellRoot)
    {
        if (cellRoot.GetNodeOrNull<Node3D>(NpcPuppetSpawner.PuppetsName) is not { } puppets) return;
        foreach (var state in NpcActorStates.Capture(puppets)) _ledger[state.RefKey] = state;
        FrozenRagdollPoseStore.Current.CaptureCell(cellRoot);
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
        SavedSpawns.RestoreObjects(cellRoot);
        SavedSpawns.RestoreActors(cellRoot);
    }

    private void Reenter(Node cellRoot)
    {
        var cellKey = AutosaveCellResetHost.CellKeyOf(cellRoot);
        var due = AutosaveCellResetHost.RecordCellEntered(cellRoot);
        if (cellKey is null) return;
        var service = AutosaveCellResetHost.Service;
        if (due) HarvestedPlants.Current.Regrow(cellKey, refKey => service.ZoneNeverResets(refKey, cellKey) || service.FlaggedNoRespawn(refKey));
        var retry = !due ? service.PendingResets(cellKey) : null;
        if (!due && retry is null)
        {
            CleanupCorpsesAndPiles(cellRoot, ContainerLedger.Current, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            return;
        }
        service.SetPendingResets(cellKey, ResetCell(cellRoot, cellKey, retry));
    }

    public void RestoreActors(Node cellRoot) => ApplyToCell(cellRoot, _ledger.Values, resetUnlisted: false);

    public void RestoreActor(Node3D puppet)
    {
        bool mismatched = false;
        if (puppet.HasMeta(NpcPuppetSpawner.RefKeyMeta)
            && _ledger.TryGetValue(puppet.GetMeta(NpcPuppetSpawner.RefKeyMeta).AsString(), out var state)
            && puppet.GetParent() is { } puppets)
            mismatched = NpcActorStates.Apply(puppets, [state]).Mismatched.Count > 0;
        if (!mismatched)
            FrozenRagdollPoseStore.Current.ApplyToPuppet(puppet);
        // Invariant: a ledger entry older than the off-screen record must not move the actor back on a later cell restore.
        if (OffscreenSimulation.Settle(puppet) && puppet.GetParent() is { } host)
            foreach (var moved in NpcActorStates.Capture(host))
                if (_ledger.ContainsKey(moved.RefKey) && moved.RefKey == puppet.GetMeta(NpcPuppetSpawner.RefKeyMeta).AsString())
                    _ledger[moved.RefKey] = moved;
    }

    public void RestoreCellObjects(IReadOnlyList<Node> cells) => SavedCellObjects.RestoreCells(cells);

    public void RegisterActorTransaction(LoadTransaction transaction, IReadOnlyList<Node> cells, IReadOnlyList<NpcActorState> loadedActors, IPapyrusLoadPlan papyrusPlan, Action restoreInteractions, IWorldStoreSaveProvider stores)
    {
        // Registered before any step runs, so it undoes actor swaps after the store rollbacks restore the rows.
        Action? rebuild = null;
        transaction.RegisterRollback(_ => rebuild?.Invoke());
        transaction.Add(LoadStage.Actors, "actor snapshot", () =>
        {
            var ledgerBefore = _ledger.ToArray();
            var actorsBefore = PosedIn(cells);
            transaction.RegisterRollback(_ =>
            {
                _ledger.Clear();
                foreach (var pair in ledgerBefore) _ledger[pair.Key] = pair.Value;
                foreach (var entry in actorsBefore) ApplyToCell(entry.Cell, entry.States, resetUnlisted: false);
            });
        }, papyrusPlan.OnActorsStageFailed, LoadStage.Quests, LoadStage.Scripts, LoadStage.State, LoadStage.Actors);

        var savedWithPackage = loadedActors
            .Where(state => !string.IsNullOrEmpty(state.PackageId))
            .Select(state => state.RefKey)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        transaction.Add(LoadStage.Actors, "package restart", () =>
        {
            foreach (var cell in cells) RestartPackages(cell, savedWithPackage);
        }, papyrusPlan.OnActorsStageFailed, LoadStage.Quests, LoadStage.Scripts, LoadStage.State, LoadStage.Actors);

        transaction.Add(LoadStage.Actors, "actor ledger and cell", () =>
        {
            stores.EnsureExperienceCurve();
            var spawnedBefore = SpawnedActors();
            var createdObjects = new List<Node3D>();
            var present = ActorRegistry.Npcs(includeDisabled: true).Select(actor => actor.Node).ToHashSet();
            var posed = PosedIn(cells);
            var liveCorpsePoses = FrozenRagdollPoseSceneBridge.SnapshotLiveCorpsePoses(cells);
            rebuild = () =>
            {
                SavedSpawns.UndoLoad(present, cells);
                foreach (var entry in posed) ApplyToCell(entry.Cell, entry.States, resetUnlisted: false);
                FrozenRagdollPoseSceneBridge.RestoreLiveCorpsePoses(liveCorpsePoses);
            };
            transaction.RegisterRollback(_ =>
            {
                foreach (var obj in createdObjects)
                {
                    if (!GodotObject.IsInstanceValid(obj)) continue;
                    var parent = obj.GetParent();
                    parent?.RemoveChild(obj);
                    obj.QueueFree();
                    if (parent is Node3D cellNode) ReferenceEnable.Register(cellNode);
                }
                foreach (var node in SpawnedActors().Select(actor => actor.Node).Except(spawnedBefore.Select(actor => actor.Node)))
                    NpcPuppetSpawner.Despawn(node);
            });
            _ledger.Clear();
            foreach (var state in loadedActors) _ledger[state.RefKey] = state;
            foreach (var cell in cells)
            {
                createdObjects.AddRange(SavedSpawns.RestoreObjects(cell));
                SavedSpawns.RestoreActors(cell, loading: true);
                ApplyToCell(cell, loadedActors, resetUnlisted: true);
            }
            restoreInteractions();
            RestoreCellObjects(cells);
            DespawnUnsaved(loadedActors);
            OffscreenSimulation.ResumeHeld(cells);
            OffscreenSimulation.DespawnElsewhere(cells);
        }, papyrusPlan.OnActorsStageFailed, LoadStage.Quests, LoadStage.Scripts, LoadStage.State, LoadStage.Actors);
    }

    private static (Node Cell, NpcActorState[] States)[] PosedIn(IReadOnlyList<Node> cells) =>
        cells.Select(cell => (Cell: cell, Puppets: cell.GetNodeOrNull<Node3D>(NpcPuppetSpawner.PuppetsName)))
            .Where(entry => entry.Puppets is not null)
            .Select(entry => (entry.Cell, States: NpcActorStates.Capture(entry.Puppets!).ToArray())).ToArray();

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
        // A marker puppet whose reference has a saved row stands where the save says it no longer is.
        foreach (var actor in ActorRegistry.Npcs(includeDisabled: true)
                     .Where(actor => actor.Node.HasMeta(NpcPuppetSpawner.MarkerMeta) && PlacedRows.Actors.Find(actor.RefKey) is not null)
                     .ToArray())
            NpcPuppetSpawner.Despawn(actor.Node);
        if (SavedSpawns.DespawnStale()) SpawnService.SyncActors();
    }

    public bool KeepsReference(string refKey) =>
        LeavesUntouched(refKey) || ContainerLedger.Current.HoldsTrackedReference(refKey);

    private bool LeavesUntouched(string refKey) =>
        string.Equals(refKey, ContainerLedger.Current.Companions.Current?.RefKey, StringComparison.OrdinalIgnoreCase)
        || _ledger.TryGetValue(refKey, out var state) && !state.Enabled;

    private static void RestoreObjects(Node cellRoot, string cellKey, IReadOnlyList<string> refKeys)
    {
        var service = AutosaveCellResetHost.Service;
        foreach (var key in refKeys)
        {
            if (DestroyedReferences.Current.Contains(key) && !service.ZoneNeverResets(key, cellKey) && !service.FlaggedNoRespawn(key))
            {
                DestroyedReferences.Current.Set(key, false);
                DestructibleHost.Clear(key);
            }
            if (!service.RestoresReference(key)) continue;
            ScriptedLockLevels.Current.Clear(key);
            ContainerLedger.Current.RestoreAuthoredState(key);
        }
        SavedCellInteraction.Apply(cellRoot);
    }

    private HashSet<string> ResetCell(Node cellRoot, string cellKey, IReadOnlySet<string>? only)
    {
        var failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var containers = ContainerLedger.Current;
        var reverted = new HashSet<string>(StringComparer.Ordinal);
        var refKeys = cellRoot.FindChildren("*", "", true, false)
            .Where(node => node.HasMeta(NpcPuppetSpawner.RefKeyMeta))
            .Select(node => node.GetMeta(NpcPuppetSpawner.RefKeyMeta).AsString())
            .Distinct()
            .ToList();
        if (only is null) RestoreObjects(cellRoot, cellKey, refKeys);
        var expired = refKeys.Where(key => only is null ? AutosaveCellResetHost.Service.ResetsReference(key) : only.Contains(key));
        foreach (var key in expired)
        {
            if (LeavesUntouched(key)) continue;
            if (!containers.ResetContainer(key))
            {
                failed.Add(key);
                continue;
            }
            if (_ledger.Remove(key)) reverted.Add(key);
        }
        CleanupCorpsesAndPiles(cellRoot, containers, reverted);
        return failed;
    }

    private void CleanupCorpsesAndPiles(Node cellRoot, ContainerLedger containers, HashSet<string> reverted)
    {
        if (cellRoot.GetNodeOrNull<Node3D>(NpcPuppetSpawner.PuppetsName) is not { } puppets) return;
        var nowHours = AutosaveCellResetHost.NowGameHours;
        var resetService = AutosaveCellResetHost.Service as OpenCommonwealth.Services.Simulation.AutosaveCellResetService;
        var mutation = PapyrusRuntime.Find(cellRoot)?.Session?.Services?.WorldMutation as OpenCommonwealth.Simulation.Services.WorldMutationService;
        var clearedCorpses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var puppet in puppets.GetChildren().OfType<Node3D>().ToArray())
        {
            if (!puppet.HasMeta(NpcPuppetSpawner.RefKeyMeta)) continue;
            var key = puppet.GetMeta(NpcPuppetSpawner.RefKeyMeta).AsString();
            if (reverted.Contains(key))
            {
                ResetPuppet(cellRoot, puppet);
                PapyrusCellHost.MarkReset(cellRoot, puppet);
                if (!puppet.HasMeta(NpcPuppetSpawner.StartsDeadMeta)) ActorCombat.Of(puppet)?.State.RestoreAlive();
                continue;
            }
            if (resetService is not null && !LeavesUntouched(key) && _ledger.TryGetValue(key, out var savedState) && !savedState.Alive
                && !resetService.IsPersistentReference(key)
                && mutation?.IsPersistentSpawn(key) != true
                && resetService.ShouldClearCorpse(savedState.DeathTime, nowHours, containers.HoldsTrackedReference(key)))
            {
                clearedCorpses.Add(key);
                if (key.StartsWith(SpawnService.DynamicPrefix, StringComparison.Ordinal))
                {
                    _ledger.Remove(key);
                    PlacedRows.Actors.Remove(key);
                    NpcPuppetSpawner.Despawn(puppet);
                }
                else
                {
                    FrozenRagdollPoseStore.Current.Remove(key);
                    puppet.SetMeta(NpcPuppetSpawner.EnabledMeta, false);
                    puppet.Visible = false;
                }
            }
        }
        var piles = cellRoot.FindChildren("*", "", true, false)
            .Where(node => node.HasMeta("fo4_pile_actor") && node.HasMeta(NpcPuppetSpawner.RefKeyMeta))
            .Select(node => (Node: node, PileRef: node.GetMeta(NpcPuppetSpawner.RefKeyMeta).AsString(), LinkedActor: node.GetMeta("fo4_pile_actor").AsString()))
            .ToArray();
        if (piles.Length > 0)
        {
            var orphans = OpenCommonwealth.Services.Simulation.AutosaveCellResetService.CleanupOrphanPiles(
                piles.Select(p => (p.PileRef, (string?)p.LinkedActor)),
                actorKey => !clearedCorpses.Contains(actorKey) && ActorRegistry.Find(actorKey) is not null).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var pile in piles)
                if (orphans.Contains(pile.PileRef)) pile.Node.QueueFree();
        }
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
        var mismatched = report.Mismatched.Count > 0
            ? new HashSet<string>(report.Mismatched, StringComparer.OrdinalIgnoreCase)
            : null;
        FrozenRagdollPoseStore.Current.ApplyToCell(cellRoot, mismatched);
        if (report.Mismatched.Count > 0)
            GD.PrintErr($"[Save] {report.Mismatched.Count} saved NPC(s) were for another base form and were not applied.");
    }

    private static void RestartPackages(Node cellRoot, HashSet<string> savedWithPackage)
    {
        if (cellRoot.GetNodeOrNull<Node3D>(NpcPuppetSpawner.PuppetsName) is not { } puppets) return;
        foreach (var puppet in puppets.GetChildren().OfType<Node3D>())
        {
            if (puppet.HasMeta(NpcPuppetSpawner.RefKeyMeta) && savedWithPackage.Contains(puppet.GetMeta(NpcPuppetSpawner.RefKeyMeta).AsString()))
                continue;
            puppet.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName)?.RestartAfterLoad();
        }
    }

    private static void ResetPuppet(Node cellRoot, Node3D puppet)
    {
        if (puppet.HasMeta(NpcPuppetSpawner.RefKeyMeta))
            FrozenRagdollPoseStore.Current.Remove(puppet.GetMeta(NpcPuppetSpawner.RefKeyMeta).AsString());
        if (puppet.HasMeta("fo4_death_time")) puppet.RemoveMeta("fo4_death_time");
        puppet.SetMeta(NpcPuppetSpawner.EnabledMeta, true);
        if (!puppet.HasMeta(NpcPuppetSpawner.StartsDeadMeta)) ActorCombat.RestoreAlive(puppet);
        if (!puppet.HasMeta(NpcPuppetSpawner.MarkerMeta)) return;
        if (cellRoot.GetNodeOrNull<Node3D>(puppet.GetMeta(NpcPuppetSpawner.MarkerMeta).AsNodePath()) is { } marker)
            puppet.GlobalTransform = marker.GlobalTransform;
    }
}
