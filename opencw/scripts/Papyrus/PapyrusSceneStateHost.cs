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

internal sealed class PapyrusSceneStateHost(PapyrusRuntime runtime)
{
    private readonly PapyrusSceneLifecycleHost _lifecycle = new();

    private GameSession? Session => runtime.Session;

    internal SceneResumeQueue SceneResumes => _lifecycle.SceneResumes;
    internal SceneRuntime? Scenes => _lifecycle.Scenes;
    internal SceneWorld? SceneHost => _lifecycle.SceneHost;

    internal static EngineObjectReference MemberHandle(string refKey) =>
        PapyrusReferenceLookup.MemberHandle(refKey);

    internal void Bind() =>
        _lifecycle.Bind(Session!, runtime.References.PlayScriptSound, PapyrusBinderLog.PrintUnbound);

    internal void UnhookQuestStart() => _lifecycle.UnhookQuestStart(Session);

    internal void Tick(double delta) => _lifecycle.Tick(delta);

    internal IReadOnlyDictionary<string, byte[]> SceneStateSections() => _lifecycle.SceneStateSections();

    internal void RestoreGameTimers(IReadOnlyList<SavedTimer> saved) =>
        PapyrusRestoredStateHost.RestoreGameTimers(saved, Session!, runtime.GameTimers);

    internal void RestoreScriptEvents(ScriptEventsSnapshot snapshot) =>
        PapyrusRestoredStateHost.RestoreScriptEvents(snapshot, Session!, runtime.Timers, runtime.Registrations, runtime.CustomEvents);

    internal void RestoreSceneState(SceneStateSnapshot snapshot) => _lifecycle.RestoreSceneState(snapshot);

    internal RestoredStateSnapshot CaptureRestoredState() =>
        PapyrusRestoredStateHost.CaptureRestoredState(
            _lifecycle.CaptureSnapshot(),
            runtime.Timers,
            runtime.GameTimers,
            runtime.Registrations,
            runtime.CustomEvents);

    internal void RestoreRestoredState(RestoredStateSnapshot snapshot) =>
        PapyrusRestoredStateHost.RestoreRestoredState(
            snapshot,
            Session,
            runtime.Timers,
            runtime.GameTimers,
            runtime.Registrations,
            runtime.CustomEvents,
            runtime.AnimationPlayback,
            runtime.AttackTiming,
            ClearRestoredCellAndOverlayState,
            _lifecycle.RestoreSceneState);

    internal void ClearRestoredState()
    {
        runtime.References.ClearFastTravel();
        runtime.Equipment.Clear();
        runtime.References.ItemEvents?.Clear();
        NpcDialogue.AbandonActive();
        ScriptEventTables.Clear(runtime.Timers, runtime.GameTimers, runtime.AnimationPlayback, runtime.AttackTiming, runtime.Registrations, runtime.CustomEvents);
        runtime.PoseSink.Clear();
        ClearRestoredCellAndOverlayState();
    }

    internal void ClearReferenceEvents()
    {
        ClearRestoredState();
        runtime.CustomEvents.ForgetAll();
    }

    internal void SuspendScenesIn(Node root, string cell) => _lifecycle.SuspendScenesIn(root, cell);

    internal void ResumeParkedScenes(string cell) => _lifecycle.ResumeParkedScenes(cell);

    private void ClearRestoredCellAndOverlayState()
    {
        runtime.Flow.ClearStoryEvents();
        runtime.Hazards.Clear();
        runtime.Keywords.Clear();
        runtime.References.ClearGameClock();
        runtime.ActorValueOverlay.Clear();
        runtime.ActiveMagicEffects.Clear();
        runtime.ActorRuntimeOverlay.Clear();
        runtime.LocationRefTypes.Clear();
        _lifecycle.Clear();
        runtime.CustomEvents.Clear();
        runtime.Looks?.Clear();
        runtime.ChargenNatives?.Clear();
        runtime.References.Activations?.Clear();
        runtime.DelayedActivations.Clear();
        runtime.References.ClearTranslations();
        OpenCommonwealth.Services.Interaction.PlayerControlLock.Current.Clear();
        PlayImageSpaceHost.Modifiers.Clear();
    }
}
