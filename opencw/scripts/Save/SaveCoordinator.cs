using Godot;
using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Save;

namespace OpenCommonwealth;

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

    public TimeSpan? PlayTime => _storage.PlayTime();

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

    public bool Save(string slot, Node? cellRoot, IReadOnlyList<Node> cells, string directory) =>
        SaveInternal(slot, cellRoot, cells, directory, bedSave: false);

    public bool SaveAtBed(string slot, Node? cellRoot, string directory) =>
        SaveInternal(slot, cellRoot, _actors.ResolveSaveCells(cellRoot), directory, bedSave: true);

    private bool SaveInternal(string slot, Node? cellRoot, IReadOnlyList<Node> cells, string directory, bool bedSave)
    {
        if (!_storage.IsValidSlot(slot)) return false;
        if (_storage.IsLimitedMode())
        {
            _storage.LogError($"[Save] Could not save {slot}: limited mode has no active record environment.");
            return false;
        }
        if (SurvivalGate.SaveRefusal(bedSave) is { } survivalRefusal)
        {
            _storage.LogError($"[Save] Could not save {slot}: {survivalRefusal}");
            return false;
        }
        if (_papyrus.SaveRefusal(cellRoot, bedSave) is { } refusal)
        {
            _storage.LogError($"[Save] Could not save {slot}: {refusal}");
            return false;
        }
        if (!_papyrus.SettleBeforeSave(cellRoot))
        {
            _storage.LogError($"[Save] Could not save {slot}: held scene endings have not run.");
            return false;
        }
        foreach (var cell in cells) _actors.Capture(cell);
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
        var filePath = _storage.FilePathFor(directory, slot);
        var read = _storage.ReadContainer(filePath);
        var loaded = NpcActorSave.DecodeNpcActors(read, NpcActorSave.Codec);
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
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _storage.LogError($"[Save] Could not load {slot}: saved state section: {ex.Message}");
            return false;
        }
        _papyrus.InspectCoSave(cellRoot, filePath);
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
            var restoreShaders = _stores.CaptureShaderRollback();
            papyrusPlan.CaptureActivationBlocks(before);
            transaction.RegisterRollback(_ =>
            {
                _stores.ApplySections(before, _storage.NowSeconds());
                restoreShaders();
                papyrusPlan.ApplyActivationBlocks(before);
                _actors.RestoreCellObjects(cells);
            });
            _stores.ApplySections(read.Sections, _storage.NowSeconds());
            papyrusPlan.ApplyActivationBlocks(read.Sections);
        }, null, LoadStage.Quests, LoadStage.Scripts);
        papyrusPlan.RegisterRestoreAndOverlayStages(transaction);
        _actors.RegisterActorTransaction(transaction, cells, loaded.Actors, papyrusPlan, SaveInteractionParticipants.RestoreAll, _stores);

        var undoPlaytime = _storage.RestorePlaytime(directory, slot);
        var result = transaction.Run();
        papyrusPlan.LogOutcome(slot, result.Succeeded);
        foreach (var warning in result.Warnings) _storage.LogWarning($"[Save] {slot}: {warning.Line}");
        foreach (var skipped in result.Skipped) _storage.LogError($"[Save] {slot}: {skipped.Line}");
        foreach (var failure in result.Failures) _storage.LogError($"[Save] Could not load {slot}: {failure.Line}{papyrusPlan.FormatFailureDetail(failure.Error)}");
        if (!result.Succeeded)
        {
            undoPlaytime();
            return false;
        }
        WeaponHitEffectsHost.Clear();
        LiveCrimeAlarms.ForgetFriendHits();
        _papyrus.ResetLiveStateAfterLoad(cellRoot);
        WorkshopArtilleryRuntime.Clear();
        WorkshopTrapRuntime.Clear();
        playerSnapshot.Apply(_stores.PlayerLevel);
        envSnapshot.ApplyAfterCommit();
        _carrySlot = papyrusPlan.HasSession ? slot : null;
        UI.PipBoy.LocalMapRooms.Forget();
        return true;
    }

    public void RestoreCell(Node cellRoot) => _actors.RestoreCell(cellRoot);

    public void ReenterCell(Node cellRoot) => _actors.ReenterCell(cellRoot);

    public void RestoreActors(Node cellRoot) => _actors.RestoreActors(cellRoot);

    public void RestoreActor(Node3D puppet) => _actors.RestoreActor(puppet);

    public bool KeepsReference(string refKey) => _actors.KeepsReference(refKey);

    public void Capture(Node cellRoot) => _actors.Capture(cellRoot);

    public bool OnCellExit(Node cellRoot, string directory)
    {
        if (!cellRoot.IsInsideTree()) return false;
        Capture(cellRoot);
        if (SurvivalGate.AutosaveRefusal() is not null) return false;
        var hasPuppets = _actors.HasPuppets(cellRoot);
        SaveInteractionParticipants.CaptureAll();
        var hasItems = _stores.HasAutosaveContent(_storage.NowSeconds());
        if (!(hasPuppets || hasItems || _actors.Count > 0 || _player.HasAutosaveContent() || _papyrus.HasAutosaveContent(cellRoot)))
            return false;
        return AutosaveCellResetHost.RequestCellTransitionAutosave(slot => Save(slot, cellRoot, directory));
    }
}
