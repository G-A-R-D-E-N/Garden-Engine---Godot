using Godot;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Papyrus.LiveState;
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
    string? SaveRefusal(Node? cellRoot);
    string? LoadRefusal(Node cellRoot);
    string? ValidateSaveSession(Node? cellRoot, string? carrySlot, string slot, string filePath);
    bool HasLiveSession(Node? cellRoot);
    void WriteQuestSections(Node? cellRoot, string? carrySlot, string slot, string filePath, IDictionary<string, byte[]> sections);
    void WriteRuntimeSections(Node? cellRoot, IDictionary<string, byte[]> sections);
    IPapyrusRuntimeSnapshot ParseRuntimeSections(IReadOnlyDictionary<string, byte[]> sections);
    bool TryBuildLoadPlan(Node cellRoot, string slot, IReadOnlyDictionary<string, byte[]> sections, IPapyrusRuntimeSnapshot runtimeSnapshot, out IPapyrusLoadPlan? plan, out string? error);
    bool HasAutosaveContent(Node cellRoot);
    void ResetForNewGame();
    void ResetLiveStateAfterLoad();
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
    void LogOutcome(string slot);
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

internal sealed class PapyrusSaveSection : IPapyrusSaveProvider
{
    private sealed record RuntimeSnapshot(
        SceneStateSnapshot Scenes,
        ScriptEventsSnapshot? ScriptEvents,
        IReadOnlyList<SavedTimer>? GameTimers,
        IReadOnlyList<SavedActorValue> ActorValues,
        IReadOnlyList<ActiveMagicEffect> MagicEffects,
        ActorEquipmentSnapshot Equipment) : IPapyrusRuntimeSnapshot;

    private sealed class LoadPlan(
        string slot,
        PapyrusRuntime? papyrus,
        IReadOnlyDictionary<string, byte[]> sections,
        RuntimeSnapshot runtimeSnapshot,
        QuestStateSnapshot? stages,
        QuestScriptSnapshot? scripts,
        PapyrusStateSnapshot? instances,
        IReadOnlyList<QuestStartupInput> decodedStartup,
        PersistentReferencesSnapshot? persistentRefs) : IPapyrusLoadPlan
    {
        private SessionRestoreOutcome? _restored;
        private RestoredStateSnapshot? _actorsBeforeLoad;
        private bool _actorsUndone;

        public bool HasSession => papyrus?.Session is not null;

        public void ResetGameTimerClock() => papyrus?.ResetGameTimerClock();

        public void RegisterPreStateRollbacks(LoadTransaction transaction)
        {
            if (papyrus is null) return;
            ActorValuesSave.RegisterRollback(transaction, papyrus.ActorValueOverlay);
            ActiveMagicEffectsSave.RegisterRollback(transaction, papyrus.ActiveMagicEffects);
            ActorEquipmentSave.RegisterRollback(transaction, papyrus.Equipment);
            var itemEventsBefore = papyrus.CaptureItemEvents();
            transaction.RegisterRollback(_ => papyrus.RestoreItemEvents(itemEventsBefore));
        }

        public bool TryRegisterSessionTransaction(LoadTransaction transaction, out string? error)
        {
            var session = papyrus?.Session;
            try
            {
                SessionSave.RegisterObjectMods(transaction, session, sections);
                SessionSave.RegisterFormLists(transaction, session, sections);
                SessionSave.RegisterFastTravel(transaction, session, sections);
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
            if (papyrus is null) return;
            Copy(papyrus.Blocks.Sections(), target);
        }

        public void ApplyActivationBlocks(IReadOnlyDictionary<string, byte[]> source) =>
            papyrus?.Blocks.Apply(source);

        public void RegisterRestoreAndOverlayStages(LoadTransaction transaction)
        {
            var session = papyrus?.Session;
            _restored = session is null ? null : SessionRestore.Register(transaction, session, instances, scripts, stages, decodedStartup, persistentRefs);

            transaction.Add(LoadStage.Actors, "runtime overlays and spawns", () =>
            {
                if (papyrus is not null)
                    _actorsBeforeLoad = papyrus.CaptureRestoredState();
                var enabledBefore = ActorEnableState.Sections();
                var controlsBefore = PlayHost.InputControls.Sections();
                var imageSpacesBefore = PlayHost.ImageSpaceModifiers.Sections();
                transaction.RegisterRollback(_ =>
                {
                    ActorEnableState.Apply(enabledBefore);
                    PlayHost.InputControls.Apply(controlsBefore);
                    PlayHost.ImageSpaceModifiers.Apply(imageSpacesBefore);
                });
                papyrus?.ClearRestoredState();
                ActorEnableState.Apply(sections);
                PlayHost.InputControls.Apply(sections);
                PlayHost.ImageSpaceModifiers.Apply(sections);
                SpawnService.Refresh();
            }, OnActorsStageFailed, LoadStage.Quests, LoadStage.Scripts, LoadStage.State, LoadStage.Actors);

            if (papyrus is not { Session: not null } runtime) return;
            transaction.Add(LoadStage.Actors, "actor values", () => { if (!_actorsUndone) runtime.ActorValueOverlay.RestoreSnapshot(runtimeSnapshot.ActorValues); }, OnActorsStageFailed, LoadStage.Quests, LoadStage.Scripts, LoadStage.State, LoadStage.Actors);
            transaction.Add(LoadStage.Actors, "magic effects", () => { if (!_actorsUndone) runtime.ActiveMagicEffects.Restore(runtimeSnapshot.MagicEffects); }, OnActorsStageFailed, LoadStage.Quests, LoadStage.Scripts, LoadStage.State, LoadStage.Actors);
            transaction.Add(LoadStage.Actors, "equipment", () => { if (!_actorsUndone) runtime.Equipment.RestoreSnapshot(runtimeSnapshot.Equipment); }, OnActorsStageFailed, LoadStage.Quests, LoadStage.Scripts, LoadStage.State, LoadStage.Actors);
            transaction.Add(LoadStage.Actors, "scene state", () => { if (!_actorsUndone) runtime.RestoreSceneState(runtimeSnapshot.Scenes); }, OnActorsStageFailed, LoadStage.Quests, LoadStage.Scripts, LoadStage.State, LoadStage.Actors);
            if (runtimeSnapshot.ScriptEvents is not null)
                transaction.Add(LoadStage.Actors, "script events", () => { if (!_actorsUndone) runtime.RestoreScriptEvents(runtimeSnapshot.ScriptEvents); }, OnActorsStageFailed, LoadStage.Quests, LoadStage.Scripts, LoadStage.State, LoadStage.Actors);
            if (runtimeSnapshot.GameTimers is not null)
                transaction.Add(LoadStage.Actors, "game timers", () => { if (!_actorsUndone) runtime.RestoreGameTimers(runtimeSnapshot.GameTimers); }, OnActorsStageFailed, LoadStage.Quests, LoadStage.Scripts, LoadStage.State, LoadStage.Actors);
        }

        public void OnActorsStageFailed(Exception error)
        {
            if (papyrus is null || _actorsBeforeLoad is null) return;
            _actorsUndone = true;
            GD.PushWarning($"[Save] {slot}: an actors stage failed; rolling back actor values, script events and scenes; script keywords, hazards and animation playback stay cleared");
            try { papyrus.RestoreRestoredState(_actorsBeforeLoad); }
            catch (Exception undo) { error.Data[LoadTransaction.UndoFailureKey] = undo.Message; }
        }

        public void LogOutcome(string slotName)
        {
            if (_restored?.Instances is not null)
                GD.Print($"[Save] {slotName}: {_restored.Instances.ToLine()}");
            if (_restored?.Scripts?.ToLine() is { } line)
                GD.Print($"[Save] {slotName}: {line}");
            if (_restored is { DroppedQuestStages: > 0 })
                GD.Print($"[Save] {slotName}: dropped {_restored.DroppedQuestStages} saved quest(s) not in this plugin set");
        }

        public string FormatFailureDetail(Exception? error) => SessionRestore.FailureDetail(error);
    }

    [ModuleInitializer]
    internal static void Install() => PapyrusSaveProviders.Current = new PapyrusSaveSection();

    public string? SaveRefusal(Node? cellRoot)
    {
        var runtime = PlayHost.RuntimeOf(cellRoot);
        return SaveGate.SaveRefusal(runtime?.LoadFailure, runtime is { Loading: true });
    }

    public string? LoadRefusal(Node cellRoot)
    {
        var runtime = PlayHost.RuntimeOf(cellRoot);
        return SaveGate.LoadRefusal(runtime?.LoadFailure, runtime is { Loading: true });
    }

    public bool HasLiveSession(Node? cellRoot) => PlayHost.RuntimeOf(cellRoot)?.Session is not null;

    public string? ValidateSaveSession(Node? cellRoot, string? carrySlot, string slot, string filePath)
    {
        var runtime = PlayHost.RuntimeOf(cellRoot);
        if (runtime?.Session is null)
        {
            if (SaveGate.OtherSlotQuestSaveRefusal(carrySlot, slot) is { } otherSlot)
                return otherSlot;
            if (!SaveGate.CarriesSlotQuests(false, carrySlot, slot) && NoSessionWouldDropQuests(filePath) is { } wipe)
                return wipe;
        }
        if (runtime?.Session is { FormLists: null })
        {
            var existing = GeSaveContainer.ReadFile(filePath);
            if (existing.Status is not (GeSaveStatus.Ok or GeSaveStatus.Missing) || existing.Sections.ContainsKey(FormListRuntime.SectionName))
                return "form list runtime is unavailable and existing state cannot be preserved";
        }
        if (runtime?.Session is null)
        {
            var existing = GeSaveContainer.ReadFile(filePath);
            if (existing.Status is not (GeSaveStatus.Ok or GeSaveStatus.Missing)
                || existing.Sections.ContainsKey(ActorValuesSave.SectionName)
                || existing.Sections.ContainsKey(ActiveMagicEffectsSave.SectionName)
                || existing.Sections.ContainsKey(ActorEquipmentSave.SectionName))
                return "actor value, magic effect, or equipment runtime is unavailable and existing state cannot be preserved";
        }
        return null;
    }

    public void WriteQuestSections(Node? cellRoot, string? carrySlot, string slot, string filePath, IDictionary<string, byte[]> sections)
    {
        var runtime = PlayHost.RuntimeOf(cellRoot);
        var quests = runtime?.Session is { } liveSession ? SessionSave.Sections(liveSession)
            : SaveGate.CarriesSlotQuests(false, carrySlot, slot) ? CarriedQuestSections(filePath)
            : new Dictionary<string, byte[]>();
        Copy(quests, sections);
    }

    public void WriteRuntimeSections(Node? cellRoot, IDictionary<string, byte[]> sections)
    {
        var runtime = PlayHost.RuntimeOf(cellRoot);
        if (runtime is not null) Copy(runtime.Blocks.Sections(), sections);
        if (runtime is { Session: not null })
        {
            Copy(runtime.SceneStateSections(), sections);
            Copy(runtime.ScriptEventSections(), sections);
            Copy(runtime.GameTimerSections(), sections);
            Copy(ActorValuesSave.Sections(runtime.ActorValueOverlay), sections);
            Copy(ActiveMagicEffectsSave.Sections(runtime.ActiveMagicEffects), sections);
            Copy(ActorEquipmentSave.Sections(runtime.Equipment), sections);
        }
        Copy(ActorEnableState.Sections(), sections);
        Copy(PlayHost.InputControls.Sections(), sections);
        Copy(PlayHost.ImageSpaceModifiers.Sections(), sections);
    }

    public IPapyrusRuntimeSnapshot ParseRuntimeSections(IReadOnlyDictionary<string, byte[]> sections)
    {
        var snapshot = new RuntimeSnapshot(
            SceneStateSave.Read(sections),
            ScriptEventsSave.Read(sections),
            GameTimersSave.Read(sections),
            ActorValuesSave.Read(sections),
            ActiveMagicEffectsSave.Read(sections),
            ActorEquipmentSave.Read(sections));
        new ActivationBlocks().Apply(sections);
        ActorEnableState.Parse(sections);
        new PlayerControlLock().Apply(sections);
        new ImageSpaceModifierBlender().Apply(sections);
        FormListRuntime.Parse(sections);
        return snapshot;
    }

    public bool TryBuildLoadPlan(Node cellRoot, string slot, IReadOnlyDictionary<string, byte[]> sections, IPapyrusRuntimeSnapshot runtimeSnapshot, out IPapyrusLoadPlan? plan, out string? error)
    {
        plan = null;
        var papyrus = PlayHost.RuntimeOf(cellRoot);
        var session = papyrus?.Session;
        if (sections.ContainsKey(ActivationBlocks.SectionName) && papyrus is null)
        {
            error = "activation state runtime is unavailable";
            return false;
        }
        if (SessionSave.LoadRefusal(sections, session is not null) is { } refusal)
        {
            error = refusal;
            return false;
        }
        if ((sections.ContainsKey(ActorValuesSave.SectionName) || sections.ContainsKey(ActiveMagicEffectsSave.SectionName) || sections.ContainsKey(ActorEquipmentSave.SectionName)) && session is null)
        {
            error = "actor value, magic effect, or equipment runtime is unavailable";
            return false;
        }
        if (sections.ContainsKey(FormListRuntime.SectionName) && session?.FormLists is null)
        {
            error = "form list runtime is unavailable";
            return false;
        }
        QuestStateSnapshot? stages;
        QuestScriptSnapshot? scripts;
        PapyrusStateSnapshot? instances;
        IReadOnlyList<QuestStartupInput> decodedStartup;
        PersistentReferencesSnapshot? persistentRefs;
        try
        {
            stages = sections.ContainsKey(QuestStateSave.SectionName) ? QuestStateSave.Read(sections) : null;
            scripts = sections.ContainsKey(QuestScriptSave.SectionName) ? QuestScriptSave.Read(sections) : null;
            instances = PapyrusStateSave.Read(sections);
            decodedStartup = QuestDecodedStartupSave.Read(sections);
            persistentRefs = PersistentReferencesSave.Read(sections);
        }
        catch (FormatException ex)
        {
            error = $"quest section: {ex.Message}";
            return false;
        }
        plan = new LoadPlan(slot, papyrus, sections, (RuntimeSnapshot)runtimeSnapshot, stages, scripts, instances, decodedStartup, persistentRefs);
        error = null;
        return true;
    }

    public bool HasAutosaveContent(Node cellRoot)
    {
        var runtime = PlayHost.RuntimeOf(cellRoot);
        if (runtime is { Session: not null } liveRuntime
            && (liveRuntime.ActorValueOverlay.Capture().Count > 0
                || liveRuntime.ActiveMagicEffects.Capture().Count > 0
                || liveRuntime.Session?.ObjectMods?.HasMods == true
                || (liveRuntime.Equipment.Capture() is { } equipment && (equipment.Worn.Count > 0 || equipment.Blocked.Count > 0))))
            return true;
        if (runtime?.Session?.FormLists is { } lists && (lists.ListsWithAdditions > 0 || lists.HasMutations))
            return true;
        return runtime?.Session?.QuestStages is { } machine && !machine.Capture().IsEmpty;
    }

    public void ResetForNewGame()
    {
        EngineLiveState.Store.Reset();
        ActorEnableState.ClearAll();
        PlayHost.InputControls.Clear();
        PlayHost.ImageSpaceModifiers.Clear();
        PlayHost.RetireRuntime();
    }

    public void ResetLiveStateAfterLoad() => EngineLiveState.Store.Reset();

    private static string? NoSessionWouldDropQuests(string filePath)
    {
        var read = GeSaveContainer.ReadFile(filePath);
        if (read.Status is GeSaveStatus.Missing)
            return null;
        if (read.Status != GeSaveStatus.Ok)
            return $"existing save cannot be read: {read.Message}";
        return SessionSave.LoadRefusal(read.Sections, false) is { } refusal ? $"would drop saved quest state: {refusal}" : null;
    }

    private static IReadOnlyDictionary<string, byte[]> CarriedQuestSections(string filePath)
    {
        var read = GeSaveContainer.ReadFile(filePath);
        if (read.Status is not (GeSaveStatus.Ok or GeSaveStatus.Missing))
            throw new FormatException($"existing save cannot be read: {read.Message}");
        return SaveCarry.QuestSections(read.Sections);
    }

    private static void Copy(IReadOnlyDictionary<string, byte[]> source, IDictionary<string, byte[]> target)
    {
        foreach (var (sectionName, payload) in source) target[sectionName] = payload;
    }
}
