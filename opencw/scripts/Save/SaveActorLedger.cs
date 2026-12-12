using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Save;

namespace OpenCommonwealth;

internal interface ISaveActorLedger
{
    IReadOnlyCollection<NpcActorState> Entries { get; }
    int Count { get; }
    void Clear();
    void Remember(Node cellRoot);
    Node[] ResolveSaveCells(Node? root);
    bool HasPuppets(Node cellRoot);
    void RestoreCell(Node cellRoot);
    void RestoreActors(Node cellRoot);
    void RestoreActor(Node3D puppet);
    void RestoreCellObjects(IReadOnlyList<Node> cells);
    void RegisterActorTransaction(LoadTransaction transaction, IReadOnlyList<Node> cells, IReadOnlyList<NpcActorState> loadedActors, IPapyrusLoadPlan papyrusPlan, Action restoreInteractions, IWorldStoreSaveProvider stores);
}

internal sealed class SaveActorLedger : ISaveActorLedger
{
    private readonly Dictionary<string, NpcActorState> _ledger = new(StringComparer.Ordinal);

    public IReadOnlyCollection<NpcActorState> Entries => _ledger.Values;
    public int Count => _ledger.Count;

    public void Clear() => _ledger.Clear();

    public void Remember(Node cellRoot)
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
        ApplyToCell(cellRoot, _ledger.Values, resetUnlisted: false);
        SavedCellObjects.RestoreCell(cellRoot);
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
            _ledger.Clear();
            foreach (var state in loadedActors) _ledger[state.RefKey] = state;
            foreach (var cell in cells) ApplyToCell(cell, loadedActors, resetUnlisted: true);
            restoreInteractions();
            RestoreCellObjects(cells);
        }, papyrusPlan.OnActorsStageFailed, LoadStage.Quests, LoadStage.Scripts, LoadStage.State, LoadStage.Actors);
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
        ActorCombat.RestoreAlive(puppet);
        if (!puppet.HasMeta(NpcPuppetSpawner.MarkerMeta)) return;
        if (cellRoot.GetNodeOrNull<Node3D>(puppet.GetMeta(NpcPuppetSpawner.MarkerMeta).AsNodePath()) is { } marker)
            puppet.GlobalTransform = marker.GlobalTransform;
    }
}
