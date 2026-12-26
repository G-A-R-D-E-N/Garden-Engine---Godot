using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Papyrus.Session;

namespace OpenCommonwealth;

internal interface IPapyrusRuntimeSnapshot
{
}

internal interface IPapyrusSaveProvider
{
    string? SaveRefusal(Node? cellRoot, bool bedSave = false);
    string? LoadRefusal(Node cellRoot);
    string? ValidateSaveSession(Node? cellRoot, string? carrySlot, string slot, string filePath);
    bool HasLiveSession(Node? cellRoot);
    void WriteQuestSections(Node? cellRoot, string? carrySlot, string slot, string filePath, IDictionary<string, byte[]> sections);
    void WriteRuntimeSections(Node? cellRoot, IDictionary<string, byte[]> sections);
    bool SettleBeforeSave(Node? cellRoot);
    IPapyrusRuntimeSnapshot ParseRuntimeSections(IReadOnlyDictionary<string, byte[]> sections);
    bool TryBuildLoadPlan(Node cellRoot, string slot, IReadOnlyDictionary<string, byte[]> sections, IPapyrusRuntimeSnapshot runtimeSnapshot, out IPapyrusLoadPlan? plan, out string? error);
    bool HasAutosaveContent(Node cellRoot);
    void ResetForNewGame();
    void ResetLiveStateAfterLoad(Node? cellRoot);
    void InspectCoSave(Node? cellRoot, string filePath) { }
}

internal interface IPapyrusLoadPlan
{
    bool HasSession { get; }
    void ResetGameTimerClock();
    void RegisterPreStateRollbacks(LoadTransaction transaction);
    bool TryRegisterSessionTransaction(LoadTransaction transaction, out string? error);
    void CaptureActivationBlocks(IDictionary<string, byte[]> target);
    void ApplyActivationBlocks(IReadOnlyDictionary<string, byte[]> sections);
    void RegisterRestoreAndOverlayStages(LoadTransaction transaction);
    void OnActorsStageFailed(Exception error);
    void LogOutcome(string slot, bool committed);
    string FormatFailureDetail(Exception? error);
}

internal static class PapyrusSaveProviders
{
    private static IPapyrusSaveProvider? _current;

    public static IPapyrusSaveProvider Current
    {
        get => _current ?? throw new InvalidOperationException("No Papyrus save provider is installed.");
        set => _current = value;
    }
}

internal sealed record PapyrusRuntimeSnapshot(
    SceneStateSnapshot Scenes,
    ScriptEventsSnapshot? ScriptEvents,
    IReadOnlyList<SavedTimer>? GameTimers,
    IReadOnlyList<SavedActorValue> ActorValues,
    IReadOnlyList<ActiveMagicEffect> MagicEffects,
    ActorEquipmentSnapshot Equipment,
    IReadOnlyList<string> AiDisabledActors,
    IReadOnlyDictionary<string, string> Outfits,
    IReadOnlyDictionary<string, ActorAnimStyle> AnimStyles,
    IReadOnlyList<KeywordChange> Keywords,
    IReadOnlyList<(string OwnerKey, OpenCommonwealth.Services.Papyrus.Actors.ActorBodyPart Part, float Fraction, bool Crippled)>? Limbs = null,
    PapyrusVmSnapshot? VmEvents = null,
    IReadOnlyList<string>? Ghosts = null,
    IReadOnlyList<string>? TalkedToPc = null) : IPapyrusRuntimeSnapshot;

internal sealed class PapyrusLoadPlan(
    string slot,
    PapyrusRuntime? papyrus,
    IReadOnlyDictionary<string, byte[]> sections,
    PapyrusRuntimeSnapshot runtimeSnapshot,
    QuestStateSnapshot? stages,
    QuestScriptSnapshot? scripts,
    PapyrusStateSnapshot? instances,
    IReadOnlyList<QuestStartupInput> decodedStartup,
    PersistentReferencesSnapshot? persistentRefs) : IPapyrusLoadPlan
{
    private SessionRestoreOutcome? _restored;
    private RestoredStateSnapshot? _actorsBeforeLoad;
    private TransientLoadSnapshot? _transientBeforeLoad;
    private bool _actorsUndone;
    private bool _aiRestored;
    private Action? _restoreWaits;

    public bool HasSession => papyrus?.Session is not null;

    public void ResetGameTimerClock() => papyrus?.ResetGameTimerClock();

    private static bool SavePreservesVmWaits(PapyrusStateSnapshot? instances, PapyrusRuntimeSnapshot snapshot) =>
        instances is not null && snapshot.VmEvents is not null;

    public void RegisterPreStateRollbacks(LoadTransaction transaction)
    {
        if (papyrus is null) return;
        // Ordering: the first Quests step, so no wait the load starts is dropped.
        // Only drop waits when the incoming save does not carry persisted VM state/waits.
        if (papyrus.ChargenNatives is { } natives && !SavePreservesVmWaits(instances, runtimeSnapshot))
            transaction.Add(LoadStage.Quests, "script waits of the replaced game", () => _restoreWaits = natives.DropScriptWaits());
        ActorValuesSave.RegisterRollback(transaction, papyrus.ActorValueOverlay);
        ActorLimbsSave.RegisterRollback(transaction, papyrus.ActorLimbs);
        ActiveMagicEffectsSave.RegisterRollback(transaction, papyrus.ActiveMagicEffects);
        ActorEquipmentSave.RegisterRollback(transaction, papyrus.Equipment);
        ActorRuntimeSave.RegisterRollback(transaction, papyrus.ActorRuntimeOverlay);
        ScriptKeywordsSave.RegisterRollback(transaction, papyrus.Keywords);
        // Invariant: registered before the VM rollback, so it runs after that rollback's overlay cleanup.
        var mountsBefore = ActorMountState.Current.Capture();
        transaction.RegisterRollback(_ => ActorMountState.Current.Restore(mountsBefore));
        var teammatesBefore = papyrus.Teammates.Capture();
        transaction.RegisterRollback(_ => papyrus.Teammates.Restore(teammatesBefore));
        if (papyrus.ChargenNatives?.CaptureLoaded3D() is { } restoreLoaded) transaction.RegisterRollback(_ => restoreLoaded());
        var itemEventsBefore = papyrus.SceneState.CaptureItemEvents();
        transaction.RegisterRollback(_ => papyrus.SceneState.RestoreItemEvents(itemEventsBefore));
        var vmBefore = papyrus.SceneState.CaptureRestoredState();
        var transientBefore = papyrus.SceneState.CaptureTransientState();
        transaction.RegisterRollback(_ =>
        {
            papyrus.SceneState.RestoreRestoredState(vmBefore);
            papyrus.SceneState.RestoreTransientState(transientBefore);
        });
    }

    public bool TryRegisterSessionTransaction(LoadTransaction transaction, out string? error)
    {
        var session = papyrus?.Session;
        try
        {
            SessionSave.RegisterObjectMods(transaction, session, sections);
            SessionSave.RegisterFormLists(transaction, session, sections);
            SessionSave.RegisterLeveledLists(transaction, session, sections);
            SessionSave.RegisterFastTravel(transaction, session, sections);
            SessionSave.RegisterRadio(transaction, session, sections);
            SessionSave.RegisterSoundSnapshots(transaction, sections);
            SessionSave.RegisterStoryCooldowns(transaction, session, sections);
            SessionSave.RegisterF4seCoSave(transaction, session, sections);
            error = null;
            return true;
        }
        catch (FormatException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public void CaptureActivationBlocks(IDictionary<string, byte[]> target)
    {
        foreach (var (sectionName, payload) in ReferenceOverrides.Current.Sections())
            target[sectionName] = payload;
        if (papyrus is null) return;
        foreach (var (sectionName, payload) in papyrus.Blocks.Sections())
            target[sectionName] = payload;
    }

    public void ApplyActivationBlocks(IReadOnlyDictionary<string, byte[]> source)
    {
        ReferenceOverrides.Current.Apply(source);
        papyrus?.Blocks.Apply(source);
    }

    public void RegisterRestoreAndOverlayStages(LoadTransaction transaction)
    {
        RegisterSessionRestore(transaction);
        // Ordering: registered after the session restore so it runs first; waits that quest recovery starts are then kept.
        transaction.RegisterRollback(_ => _restoreWaits?.Invoke());
        transaction.Add(LoadStage.Actors, "runtime overlays and spawns", () => ApplyRuntimeOverlaysAndSpawns(transaction), OnActorsStageFailed, LoadStage.Quests, LoadStage.Scripts, LoadStage.State, LoadStage.Actors);

        if (papyrus is not { Session: not null } runtime) return;
        AddActorOverlayStages(transaction, runtime);
        AddSceneAndEventStages(transaction, runtime);
    }

    private void RegisterSessionRestore(LoadTransaction transaction)
    {
        var session = papyrus?.Session;
        _restored = session is null ? null : SessionRestore.Register(transaction, session, instances, scripts, stages, decodedStartup, persistentRefs);
    }

    private void ApplyRuntimeOverlaysAndSpawns(LoadTransaction transaction)
    {
        if (papyrus is not null)
        {
            _actorsBeforeLoad = papyrus.SceneState.CaptureRestoredState();
            _transientBeforeLoad = papyrus.SceneState.CaptureTransientState();
        }
        var enabledBefore = ActorEnableState.Sections();
        var controlsBefore = PlayerControlLock.Current.Sections();
        var imageSpacesBefore = PlayImageSpaceHost.Modifiers.Sections();
        var talkedToPcBefore = EngineLiveState.Store.CaptureTalkedToPC();
        RegisterRuntimeSectionRollback(transaction, enabledBefore, controlsBefore, imageSpacesBefore, talkedToPcBefore);
        papyrus?.SceneState.ClearRestoredState();
        papyrus?.Teammates.Apply(sections);
        ActorEnableState.Apply(sections);
        PlayerControlLock.Current.Apply(sections);
        PlayImageSpaceHost.Modifiers.Apply(sections);
        EngineLiveState.Store.RestoreTalkedToPC(runtimeSnapshot.TalkedToPc ?? []);
        SpawnService.Refresh();
    }

    private static void RegisterRuntimeSectionRollback(
        LoadTransaction transaction,
        IReadOnlyDictionary<string, byte[]> enabledBefore,
        IReadOnlyDictionary<string, byte[]> controlsBefore,
        IReadOnlyDictionary<string, byte[]> imageSpacesBefore,
        IReadOnlyList<string> talkedToPcBefore) =>
        transaction.RegisterRollback(_ =>
        {
            ActorEnableState.Apply(enabledBefore);
            SpawnService.SyncWater();
            PlayerControlLock.Current.Apply(controlsBefore);
            PlayImageSpaceHost.Modifiers.Apply(imageSpacesBefore);
            EngineLiveState.Store.RestoreTalkedToPC(talkedToPcBefore);
        });

    private void AddActorStage(LoadTransaction transaction, string owner, Action run) =>
        transaction.Add(LoadStage.Actors, owner, () => { if (!_actorsUndone) run(); }, OnActorsStageFailed, LoadStage.Quests, LoadStage.Scripts, LoadStage.State, LoadStage.Actors);

    private void AddActorOverlayStages(LoadTransaction transaction, PapyrusRuntime runtime)
    {
        AddActorStage(transaction, "actor values", () => runtime.ActorValueOverlay.RestoreSnapshot(runtimeSnapshot.ActorValues));
        AddActorStage(transaction, "actor limbs", () => { if (runtimeSnapshot.Limbs is not null) runtime.ActorLimbs.Restore(runtimeSnapshot.Limbs); });
        AddActorStage(transaction, "actor AI state", () =>
        {
            runtime.ActorRuntimeOverlay.RestoreAiDisabled(runtimeSnapshot.AiDisabledActors);
            runtime.ActorRuntimeOverlay.RestoreGhosts(runtimeSnapshot.Ghosts ?? []);
            _aiRestored = true;
        });
        AddActorStage(transaction, "actor outfits and movement styles", () => RestoreOutfits(runtime));
        AddActorStage(transaction, "script keywords", () => runtime.Keywords.Restore(runtimeSnapshot.Keywords));
        AddActorStage(transaction, "magic effects", () => runtime.ActiveMagicEffects.Restore(runtimeSnapshot.MagicEffects));
        AddActorStage(transaction, "equipment", () =>
        {
            runtime.Equipment.RestoreSnapshot(runtimeSnapshot.Equipment);
            OpenCommonwealth.Services.Ui.PipBoy.PlayerGearSync.Current?.Pull();
        });
    }

    private void RestoreOutfits(PapyrusRuntime runtime)
    {
        var overlay = runtime.ActorRuntimeOverlay;
        var changed = overlay.CaptureOutfits().Count > 0 || runtimeSnapshot.Outfits.Count > 0
            || overlay.CaptureAnimStyles().Count > 0 || runtimeSnapshot.AnimStyles.Count > 0;
        overlay.RestoreOutfits(runtimeSnapshot.Outfits);
        overlay.RestoreAnimStyles(runtimeSnapshot.AnimStyles);
        if (changed) SpawnService.SyncActors();
    }

    private void AddSceneAndEventStages(LoadTransaction transaction, PapyrusRuntime runtime)
    {
        AddActorStage(transaction, "scene state", () => runtime.SceneState.RestoreSceneState(runtimeSnapshot.Scenes));
        if (runtimeSnapshot.ScriptEvents is not null)
            AddActorStage(transaction, "script events", () => runtime.SceneState.RestoreScriptEvents(runtimeSnapshot.ScriptEvents));
        if (runtimeSnapshot.GameTimers is not null)
            AddActorStage(transaction, "game timers", () => runtime.SceneState.RestoreGameTimers(runtimeSnapshot.GameTimers));
        if (runtimeSnapshot.VmEvents is not null)
            AddActorStage(transaction, "papyrus vm events", () => runtime.SceneState.RestoreVmEvents(runtimeSnapshot.VmEvents));
    }

    public void OnActorsStageFailed(Exception error)
    {
        if (papyrus is null || _actorsBeforeLoad is null) return;
        _actorsUndone = true;
        GD.PushWarning($"[Save] {slot}: an actors stage failed; rolling back actor values, script keywords, script events and scenes; hazards and animation playback stay cleared");
        try
        {
            papyrus.SceneState.RestoreRestoredState(_actorsBeforeLoad);
            if (_transientBeforeLoad is not null)
                papyrus.SceneState.RestoreTransientState(_transientBeforeLoad);
        }
        catch (Exception undo) { error.Data[LoadTransaction.UndoFailureKey] = undo.Message; }
    }

    public void LogOutcome(string slotName, bool committed)
    {
        if (runtimeSnapshot.AiDisabledActors.Count > 0 && committed && _aiRestored && !_actorsUndone)
            GD.Print($"[Save] {slotName}: {runtimeSnapshot.AiDisabledActors.Count} actor(s) restored with AI off: {string.Join(", ", runtimeSnapshot.AiDisabledActors)}");
        else if (runtimeSnapshot.AiDisabledActors.Count > 0)
            GD.PushWarning($"[Save] {slotName}: {runtimeSnapshot.AiDisabledActors.Count} saved AI-off actor(s) not restored: {(committed ? "no Papyrus session" : "the load failed or rolled back")}");
        if (_restored?.Instances is not null)
            GD.Print($"[Save] {slotName}: {_restored.Instances.ToLine()}");
        if (_restored?.Scripts?.ToLine() is { } line)
            GD.Print($"[Save] {slotName}: {line}");
        if (_restored is { DroppedQuestStages: > 0 })
            GD.Print($"[Save] {slotName}: dropped {_restored.DroppedQuestStages} saved quest(s) not in this plugin set");
    }

    public string FormatFailureDetail(Exception? error) => SessionRestore.FailureDetail(error);
}
