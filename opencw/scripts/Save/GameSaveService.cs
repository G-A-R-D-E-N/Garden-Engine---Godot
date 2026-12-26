using Godot;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using OpenCommonwealth.Core;

namespace OpenCommonwealth;

public sealed class GameSaveOrchestrator : INewGameReset
{
    public void ResetWorldForNewGame() => GameSaveService.ResetForNewGame();
}

internal static class SaveStreamerHooks
{
    [ModuleInitializer]
    internal static void Install()
    {
        StreamedCellHooks.CellRemembering += cell => GameSaveService.Remember(cell);
        StreamedCellHooks.CellRestoring += cell => GameSaveService.RestoreCell(cell);
        NpcPuppetMeta.PuppetSpawned += puppet => GameSaveService.RestoreActor(puppet);
        Services.Ui.Trade.ContainerLedger.Current.OpenByDefault = DoorOpenAccess.OpenByDefault;
        Services.Ui.Trade.ContainerLedger.Current.LockedByDefault = DoorOpenAccess.LockedByDefault;
    }
}

public static class GameSaveService
{
    public const string DefaultDirectory = SaveSlotConstants.DefaultDirectory;
    public const string QuickSlot = SaveSlotConstants.QuickSlot;
    public const string AutoSlot = SaveSlotConstants.AutoSlot;

    private static readonly SaveCoordinator Coordinator = new(
        new SaveSlotStorage(),
        new SaveActorLedger(),
        new FrozenRagdollSaveSection(new MovedReferenceSaveSection(new WorldStoreSaveSection())),
        new PlayerSaveSection(),
        new EnvironmentSaveSection(),
        PapyrusSaveProviders.Current);

    public static string FilePathFor(string directory, string slot) =>
        Coordinator.FilePathFor(directory, slot);

    public static System.TimeSpan? PlayTime => Coordinator.PlayTime;

    public static void ClearLedger() => Coordinator.ClearLedger();

    public static void ResetForNewGame() => Coordinator.ResetForNewGame();

    public static void Remember(Node cellRoot) => Coordinator.Remember(cellRoot);

    public static bool Save(string slot, Node? cellRoot, string directory = DefaultDirectory) =>
        Coordinator.Save(slot, cellRoot, directory);

    public static bool Save(string slot, Node? cellRoot, IReadOnlyList<Node> cells, string directory = DefaultDirectory) =>
        Coordinator.Save(slot, cellRoot, cells, directory);

    public static bool SaveAtBed(string slot, Node? cellRoot, string directory = DefaultDirectory) =>
        Coordinator.SaveAtBed(slot, cellRoot, directory);

    internal static string? LoadBlockReason(Node cellRoot) => Coordinator.LoadBlockReason(cellRoot);

    public static bool Load(string slot, Node cellRoot, string directory = DefaultDirectory) =>
        KeepingDropMotion(cellRoot, () => Coordinator.Load(slot, cellRoot, directory));

    public static bool Load(string slot, Node cellRoot, IReadOnlyList<Node> cells, string directory = DefaultDirectory) =>
        KeepingDropMotion(cellRoot, () => Coordinator.Load(slot, cellRoot, cells, directory));

    private static bool KeepingDropMotion(Node cellRoot, Func<bool> load)
    {
        var resume = DroppedRefSpawner.CaptureMotion(cellRoot);
        var loaded = load();
        if (!loaded) resume();
        return loaded;
    }

    public static void RestoreCell(Node cellRoot) => Coordinator.RestoreCell(cellRoot);

    public static void ReenterCell(Node cellRoot) => Coordinator.ReenterCell(cellRoot);

    public static void RestoreActors(Node cellRoot) => Coordinator.RestoreActors(cellRoot);

    public static void RestoreActor(Node3D puppet) => Coordinator.RestoreActor(puppet);

    internal static bool KeepsReference(string refKey) => Coordinator.KeepsReference(refKey);

    public static void Capture(Node cellRoot) => Coordinator.Capture(cellRoot);

    public static bool OnCellExit(Node cellRoot, string directory = DefaultDirectory) =>
        Coordinator.OnCellExit(cellRoot, directory);
}
