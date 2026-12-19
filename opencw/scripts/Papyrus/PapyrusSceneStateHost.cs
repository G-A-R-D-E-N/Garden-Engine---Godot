using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth;

internal sealed record TransientLoadSnapshot(double? GameClock, object? Translations, IReadOnlyList<DeferredActivations.PendingSnapshot>? Activations);

internal sealed class PapyrusSceneStateDeps
{
    public PapyrusSceneStateDeps(
        PapyrusReferenceHost references,
        PapyrusSessionHost flow,
        RestoredStateTables tables,
        KeywordOverlay keywords,
        LocationRefTypeOverlay locationRefTypes,
        Action<bool> clearActorAndWorldOverlays)
    {
        References = references;
        Flow = flow;
        Tables = tables;
        Keywords = keywords;
        LocationRefTypes = locationRefTypes;
        ClearActorAndWorldOverlays = clearActorAndWorldOverlays;
    }

    public PapyrusReferenceHost References { get; }
    public PapyrusSessionHost Flow { get; }
    public RestoredStateTables Tables { get; }
    public KeywordOverlay Keywords { get; }
    public LocationRefTypeOverlay LocationRefTypes { get; }
    public Action<bool> ClearActorAndWorldOverlays { get; }
}

internal sealed class PapyrusSceneStateHost
{
    private readonly Func<GameSession?> _getSession;
    private readonly PapyrusSceneStateDeps _deps;
    private readonly PapyrusSceneLifecycleHost _lifecycle = new();

    internal PapyrusSceneStateHost(Func<GameSession?> getSession, PapyrusSceneStateDeps deps)
    {
        _getSession = getSession;
        _deps = deps;
    }

    internal RestoredStateTables Tables => _deps.Tables;
    private PapyrusReferenceHost References => _deps.References;
    private GameSession? Session => _getSession();

    internal SceneResumeQueue SceneResumes => _lifecycle.SceneResumes;
    internal SceneRuntime? Scenes => _lifecycle.Scenes;
    internal SceneWorld? SceneHost => _lifecycle.SceneHost;

    internal static EngineObjectReference MemberHandle(string refKey) => PapyrusReferenceLookup.MemberHandle(refKey);

    internal void Bind()
    {
        _lifecycle.Bind(Session!, References.Audio.PlayScriptSound, PapyrusBinderLog.PrintUnbound);
        _deps.Keywords.Granted = SceneHost!.Aliases.Grants.GivesKeyword;
    }
    internal void UnhookQuestStart() => _lifecycle.UnhookQuestStart(Session);
    internal void Tick(double delta) => _lifecycle.Tick(delta);
    internal IReadOnlyDictionary<string, byte[]> SceneStateSections() => _lifecycle.SceneStateSections();

    internal IReadOnlyDictionary<string, byte[]> ScriptEventSections() =>
        ScriptEventsSave.Sections(Tables.Timers, Tables.Registrations, Tables.CustomEvents);

    internal IReadOnlyDictionary<string, byte[]> GameTimerSections() => GameTimersSave.Sections(Tables.GameTimers);

    internal IReadOnlyDictionary<string, byte[]> VmEventSections() =>
        PapyrusVmSave.Sections(References.Audio.AnimationPlayback, Tables.Updates!);

    internal bool HasVmEventContent =>
        References.Audio.AnimationPlayback.AnimationRegistrations.Count > 0
        || Tables.Updates!.Pending.Count > 0
        || Tables.Updates.PendingGameTime.Count > 0;

    internal IReadOnlyList<ReferenceItemEvent> CaptureItemEvents() =>
        References.ItemEvents?.Queued ?? System.Array.Empty<ReferenceItemEvent>();

    internal void RestoreItemEvents(IEnumerable<ReferenceItemEvent> events) => References.ItemEvents?.Restore(events);

    internal TransientLoadSnapshot CaptureTransientState() => new(
        References.CaptureGameClock(),
        References.CaptureTranslations(),
        References.CaptureActivations());

    internal void RestoreTransientState(TransientLoadSnapshot snapshot)
    {
        References.RestoreGameClock(snapshot.GameClock);
        References.RestoreTranslations(snapshot.Translations);
        References.RestoreActivations(snapshot.Activations);
    }

    internal void RestoreGameTimers(IReadOnlyList<SavedTimer> saved) =>
        PapyrusRestoredStateHost.RestoreGameTimers(saved, Session!, Tables.GameTimers);

    internal void RestoreVmEvents(PapyrusVmSnapshot snapshot) =>
        PapyrusRestoredStateHost.RestoreVmEvents(snapshot, Session!, References.Audio.AnimationPlayback, Tables.Updates!);

    internal void RestoreScriptEvents(ScriptEventsSnapshot snapshot) =>
        PapyrusRestoredStateHost.RestoreScriptEvents(snapshot, Session!, Tables.Timers, Tables.Registrations, Tables.CustomEvents);

    internal void RestoreSceneState(SceneStateSnapshot snapshot) => _lifecycle.RestoreSceneState(snapshot);

    internal RestoredStateSnapshot CaptureRestoredState() =>
        PapyrusRestoredStateHost.CaptureRestoredState(_lifecycle.CaptureSnapshot(), Tables, References.Audio.AnimationPlayback, Tables.Updates!);

    internal void RestoreRestoredState(RestoredStateSnapshot snapshot) =>
        PapyrusRestoredStateHost.RestoreRestoredState(snapshot,
            new PapyrusRestoredStateArgs(Session, Tables, ClearRestoredCellAndOverlayState, _lifecycle.RestoreSceneState));

    internal void ClearRestoredState()
    {
        References.ClearFastTravel();
        References.ItemEvents?.Clear();
        ScriptEventTables.Clear(Tables.Timers, Tables.GameTimers, References.Audio.AnimationPlayback, Tables.AttackTiming, Tables.Registrations, Tables.CustomEvents);
        Tables.Updates?.Clear();
        References.Audio.ClearPoseSink();
        ClearRestoredCellAndOverlayState(abandonDialogueAndEquipment: true);
    }

    internal void ClearReferenceEvents()
    {
        ClearRestoredState();
        Tables.CustomEvents.ForgetAll();
    }

    internal void SuspendScenesIn(Node root, string cell) => _lifecycle.SuspendScenesIn(root, cell);
    internal void ResumeParkedScenes(string cell) => _lifecycle.ResumeParkedScenes(cell);

    private void ClearRestoredCellAndOverlayState() => ClearRestoredCellAndOverlayState(abandonDialogueAndEquipment: false);

    private void ClearRestoredCellAndOverlayState(bool abandonDialogueAndEquipment)
    {
        _deps.Flow.ClearStoryEvents();
        _deps.Keywords.Clear();
        References.ClearGameClock();
        _deps.LocationRefTypes.Clear();
        _lifecycle.Clear();
        Tables.CustomEvents.Clear();
        References.Activations?.Clear();
        References.ClearTranslations();
        _deps.ClearActorAndWorldOverlays(abandonDialogueAndEquipment);
    }
}
