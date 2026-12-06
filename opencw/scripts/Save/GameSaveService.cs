using Godot;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Ui.MainMenu;
using OpenCommonwealth.UI.MainMenu;

namespace OpenCommonwealth;

internal interface ISaveSlotStorage
{
    string FilePathFor(string directory, string slot);
    bool IsValidSlot(string slot);
    bool IsLimitedMode();
    GeSaveRead ReadContainer(string filePath);
    bool WriteSlot(string directory, string slot, string playerName, int playerLevel, string location, string hostScene, byte[] bytes);
    void ResetPlayClock();
    void RestorePlaytime(string directory, string slot);
    void ResetUiPlaythrough();
    double NowSeconds();
    void LogInfo(string message);
    void LogWarning(string message);
    void LogError(string message);
}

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
        new WorldStoreSaveSection(),
        new PlayerSaveSection(),
        new EnvironmentSaveSection(),
        PapyrusSaveProviders.Current);

    public static string FilePathFor(string directory, string slot) =>
        Coordinator.FilePathFor(directory, slot);

    public static void ClearLedger() => Coordinator.ClearLedger();

    public static void ResetForNewGame() => Coordinator.ResetForNewGame();

    public static void Remember(Node cellRoot) => Coordinator.Remember(cellRoot);

    public static bool Save(string slot, Node? cellRoot, string directory = DefaultDirectory) =>
        Coordinator.Save(slot, cellRoot, directory);

    public static bool Save(string slot, Node? cellRoot, IReadOnlyList<Node> cells, string directory = DefaultDirectory) =>
        Coordinator.Save(slot, cellRoot, cells, directory);

    internal static string? LoadBlockReason(Node cellRoot) => Coordinator.LoadBlockReason(cellRoot);

    public static bool Load(string slot, Node cellRoot, string directory = DefaultDirectory) =>
        Coordinator.Load(slot, cellRoot, directory);

    public static bool Load(string slot, Node cellRoot, IReadOnlyList<Node> cells, string directory = DefaultDirectory) =>
        Coordinator.Load(slot, cellRoot, cells, directory);

    public static void RestoreCell(Node cellRoot) => Coordinator.RestoreCell(cellRoot);

    public static void RestoreActors(Node cellRoot) => Coordinator.RestoreActors(cellRoot);

    public static void RestoreActor(Node3D puppet) => Coordinator.RestoreActor(puppet);

    public static bool OnCellExit(Node cellRoot, string directory = DefaultDirectory) =>
        Coordinator.OnCellExit(cellRoot, directory);
}

internal sealed class SaveCoordinator
{
    private readonly ISaveSlotStorage _storage;
    private readonly ISaveActorLedger _actors;
    private readonly IWorldStoreSaveProvider _stores;
    private readonly IPlayerSaveProvider _player;
    private readonly IEnvironmentSaveProvider _environment;
    private readonly IPapyrusSaveProvider _papyrus;
    private string? _carrySlot;

    public SaveCoordinator(
        ISaveSlotStorage storage,
        ISaveActorLedger actors,
        IWorldStoreSaveProvider stores,
        IPlayerSaveProvider player,
        IEnvironmentSaveProvider environment,
        IPapyrusSaveProvider papyrus)
    {
        _storage = storage;
        _actors = actors;
        _stores = stores;
        _player = player;
        _environment = environment;
        _papyrus = papyrus;
    }

    public string FilePathFor(string directory, string slot) => _storage.FilePathFor(directory, slot);

    public void ClearLedger() => _actors.Clear();

    public void ResetForNewGame()
    {
        ClearLedger();
        _storage.ResetUiPlaythrough();
        _stores.ResetForNewGame();
        _player.ResetForNewGame();
        _papyrus.ResetForNewGame();
        _carrySlot = null;
        _storage.ResetPlayClock();
        _environment.ResetForNewGame();
    }

    public void Remember(Node cellRoot) => _actors.Remember(cellRoot);

    public bool Save(string slot, Node? cellRoot, string directory) =>
        Save(slot, cellRoot, _actors.ResolveSaveCells(cellRoot), directory);

    public bool Save(string slot, Node? cellRoot, IReadOnlyList<Node> cells, string directory)
    {
        if (!_storage.IsValidSlot(slot)) return false;
        if (_storage.IsLimitedMode())
        {
            _storage.LogError($"[Save] Could not save {slot}: limited mode has no active record environment.");
            return false;
        }
        if (_papyrus.SaveRefusal(cellRoot) is { } refusal)
        {
            _storage.LogError($"[Save] Could not save {slot}: {refusal}");
            return false;
        }
        foreach (var cell in cells) Remember(cell);
        SaveInteractionParticipants.CaptureAll();
        var filePath = _storage.FilePathFor(directory, slot);
        if (_papyrus.ValidateSaveSession(cellRoot, _carrySlot, slot, filePath) is { } sessionRefusal)
        {
            _storage.LogError($"[Save] Could not save {slot}: {sessionRefusal}");
            return false;
        }
        byte[] bytes;
        try
        {
            var sections = new Dictionary<string, byte[]>();
            _papyrus.WriteQuestSections(cellRoot, _carrySlot, slot, filePath, sections);
            _stores.WriteSections(_storage.NowSeconds(), sections);
            _papyrus.WriteRuntimeSections(cellRoot, sections);
            _player.WriteSections(sections);
            _environment.WriteSections(sections);
            bytes = NpcActorSave.Pack(_actors.Entries, NpcActorSave.Codec, sections);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            _storage.LogError($"[Save] Could not pack {slot}: {ex.Message}");
            return false;
        }
        var location = _player.CaptureLocationName();
        _stores.EnsureExperienceCurve();
        var hostScene = _player.DetectHostScene(cellRoot);
        if (!_storage.WriteSlot(directory, slot, _player.CapturePlayerName(), _stores.PlayerLevel, location, hostScene, bytes))
            return false;
        if (_papyrus.HasLiveSession(cellRoot)) _carrySlot = slot;
        return true;
    }

    public string? LoadBlockReason(Node cellRoot) => _papyrus.LoadRefusal(cellRoot);

    public bool Load(string slot, Node cellRoot, string directory) =>
        Load(slot, cellRoot, _actors.ResolveSaveCells(cellRoot), directory);

    public bool Load(string slot, Node cellRoot, IReadOnlyList<Node> cells, string directory)
    {
        if (!_storage.IsValidSlot(slot)) return false;
        if (LoadBlockReason(cellRoot) is { } reason)
        {
            _storage.LogError($"[Save] Could not load {slot}: {reason}");
            return false;
        }
        var read = _storage.ReadContainer(_storage.FilePathFor(directory, slot));
        var loaded = NpcActorSave.Decode(read, NpcActorSave.Codec);
        if (loaded.Status != GeSaveStatus.Ok)
        {
            _storage.LogError($"[Save] Could not load {slot}: {loaded.Message}");
            return false;
        }
        IPlayerLoadSnapshot playerSnapshot;
        IEnvironmentLoadSnapshot envSnapshot;
        IPapyrusRuntimeSnapshot runtimeSnapshot;
        try
        {
            playerSnapshot = _player.ParseLoad(read.Sections);
            envSnapshot = _environment.ParseLoad(read.Sections);
            runtimeSnapshot = _papyrus.ParseRuntimeSections(read.Sections);
            _stores.ValidateSections(read.Sections);
        }
        catch (FormatException ex)
        {
            _storage.LogError($"[Save] Could not load {slot}: saved state section: {ex.Message}");
            return false;
        }
        if (!_papyrus.TryBuildLoadPlan(cellRoot, slot, read.Sections, runtimeSnapshot, out var papyrusPlan, out var planError) || papyrusPlan is null)
        {
            _storage.LogError($"[Save] Could not load {slot}: {planError}");
            return false;
        }
        if (envSnapshot.CheckAvailability() is { } envError)
        {
            _storage.LogError($"[Save] Could not load {slot}: {envError}");
            return false;
        }
        var transaction = new LoadTransaction();
        papyrusPlan.RegisterPreStateRollbacks(transaction);
        envSnapshot.RegisterTransaction(transaction, papyrusPlan.ResetGameTimerClock);
        if (!papyrusPlan.TryRegisterSessionTransaction(transaction, out var sessionError))
        {
            _storage.LogError($"[Save] Could not load {slot}: {sessionError}");
            return false;
        }
        transaction.Add(LoadStage.State, "containers, perks, factions, globals and ledgers", () =>
        {
            var before = _stores.CaptureSections(_storage.NowSeconds());
            papyrusPlan.CaptureActivationBlocks(before);
            transaction.RegisterRollback(_ =>
            {
                _stores.ApplySections(before, _storage.NowSeconds());
                papyrusPlan.ApplyActivationBlocks(before);
                _actors.RestoreCellObjects(cells);
            });
            _stores.ApplySections(read.Sections, _storage.NowSeconds());
            papyrusPlan.ApplyActivationBlocks(read.Sections);
        }, null, LoadStage.Quests, LoadStage.Scripts);
        papyrusPlan.RegisterRestoreAndOverlayStages(transaction);
        _actors.RegisterActorTransaction(transaction, cells, loaded.Actors, papyrusPlan, SaveInteractionParticipants.RestoreAll, _stores);

        var result = transaction.Run();
        papyrusPlan.LogOutcome(slot);
        foreach (var warning in result.Warnings) _storage.LogWarning($"[Save] {slot}: {warning.Line}");
        foreach (var skipped in result.Skipped) _storage.LogError($"[Save] {slot}: {skipped.Line}");
        foreach (var failure in result.Failures) _storage.LogError($"[Save] Could not load {slot}: {failure.Line}{papyrusPlan.FormatFailureDetail(failure.Error)}");
        if (!result.Succeeded) return false;
        _papyrus.ResetLiveStateAfterLoad();
        playerSnapshot.Apply(_stores.PlayerLevel);
        envSnapshot.ApplyAfterCommit();
        _carrySlot = papyrusPlan.HasSession ? slot : null;
        _storage.RestorePlaytime(directory, slot);
        UI.PipBoy.LocalMapRooms.Forget();
        return true;
    }

    public void RestoreCell(Node cellRoot) => _actors.RestoreCell(cellRoot);

    public void RestoreActors(Node cellRoot) => _actors.RestoreActors(cellRoot);

    public void RestoreActor(Node3D puppet) => _actors.RestoreActor(puppet);

    public bool OnCellExit(Node cellRoot, string directory)
    {
        if (!cellRoot.IsInsideTree()) return false;
        var hasPuppets = _actors.HasPuppets(cellRoot);
        SaveInteractionParticipants.CaptureAll();
        var hasItems = _stores.HasAutosaveContent(_storage.NowSeconds());
        return (hasPuppets || hasItems || _actors.Count > 0 || _player.HasAutosaveContent() || _papyrus.HasAutosaveContent(cellRoot))
            && Save(SaveSlotConstants.AutoSlot, cellRoot, directory);
    }
}

internal sealed class SaveSlotStorage : ISaveSlotStorage
{
    private TimeSpan _playBase;
    private ulong _playMark = Time.GetTicksMsec();
    private bool _playKnown = true;

    public string FilePathFor(string directory, string slot) =>
        ProjectSettings.GlobalizePath(directory.TrimEnd('/') + "/" + slot + GeSaveContainer.Extension);

    public bool IsValidSlot(string slot) => SaveInfoFile.IsValidId(slot);

    public bool IsLimitedMode() => RecordEnvironmentStatus.Limited;

    public GeSaveRead ReadContainer(string filePath) => GeSaveContainer.ReadFile(filePath);

    public bool WriteSlot(string directory, string slot, string playerName, int playerLevel, string location, string hostScene, byte[] bytes)
    {
        var kind = slot == SaveSlotConstants.QuickSlot ? SaveKind.Quick : slot == SaveSlotConstants.AutoSlot ? SaveKind.Auto : SaveKind.Manual;
        var name = slot == SaveSlotConstants.QuickSlot ? "Quick save" : slot == SaveSlotConstants.AutoSlot ? "Autosave" : slot;
        var info = new SaveSlotInfo(slot, name, playerName, playerLevel, CurrentPlaytime(), location, DateTimeOffset.Now, "", kind, hostScene);
        return new DiskSaveSource(directory).WriteSlot(info, bytes);
    }

    public void ResetPlayClock() => StartPlayClock(TimeSpan.Zero);

    public void RestorePlaytime(string directory, string slot)
    {
        if (new DiskSaveSource(directory).Info(slot) is { } loadedInfo && loadedInfo.Playtime > TimeSpan.Zero)
        {
            StartPlayClock(loadedInfo.Playtime);
            return;
        }
        _playKnown = false;
        LogWarning($"[Save] {slot} has no readable play time; play time is unknown until a new game starts");
    }

    public void ResetUiPlaythrough() => UiRuntimeHost.Current?.ResetPlaythrough();

    public double NowSeconds() => Time.GetTicksMsec() / 1000.0;

    public void LogInfo(string message) => GD.Print(message);

    public void LogWarning(string message) => GD.PushWarning(message);

    public void LogError(string message) => GD.PrintErr(message);

    private void StartPlayClock(TimeSpan carried)
    {
        _playBase = carried;
        _playMark = Time.GetTicksMsec();
        _playKnown = true;
    }

    private TimeSpan CurrentPlaytime() =>
        _playKnown ? _playBase + TimeSpan.FromMilliseconds(Time.GetTicksMsec() - _playMark) : TimeSpan.Zero;
}
