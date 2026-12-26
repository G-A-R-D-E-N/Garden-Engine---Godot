using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;

namespace OpenCommonwealth;

internal sealed class PapyrusSceneLifecycleHost
{
    private const double SceneTickInterval = 0.05;
    private readonly Dictionary<string, List<SceneRunState>> _parkedScenes = new();
    private double _sceneTickAccum;
    private bool _sceneTickFailed;
    private GameSession? _boundSession;

    internal SceneResumeQueue SceneResumes { get; } = new();
    internal SceneRuntime? Scenes { get; private set; }
    internal SceneWorld? SceneHost { get; private set; }

    internal void Bind(GameSession session, SceneWorld.PlaySoundDelegate playSound, Action<AdapterReport> printUnbound)
    {
        EngineLiveState.Readiness.Pending(Subsystem.Scenes);
        try
        {
            _boundSession = session;
            (SceneHost, Scenes) = PapyrusSceneAdapterBinding.Bind(session, playSound, printUnbound, OnQuestStartedForScenes, OnQuestStoppedForScenes);
            SceneResumes.Follow(Scenes);
            ActorRegistry.Registered -= OnActorRegistered;
            ActorRegistry.Registered += OnActorRegistered;
            ActorRegistry.Unregistered -= OnActorUnregistered;
            ActorRegistry.Unregistered += OnActorUnregistered;
        }
        catch (Exception error)
        {
            EngineLiveState.Readiness.Fail(Subsystem.Scenes, error);
            throw;
        }
        EngineLiveState.Readiness.Ready(Subsystem.Scenes);
    }

    internal void UnhookQuestStart(GameSession? session)
    {
        ActorRegistry.Registered -= OnActorRegistered;
        ActorRegistry.Unregistered -= OnActorUnregistered;
        PapyrusSceneAdapterBinding.UnhookQuestStart(session, OnQuestStartedForScenes, OnQuestStoppedForScenes);
    }

    private static readonly TimeSpan SceneTickBudget = TimeSpan.FromMilliseconds(2.5);

    internal void Tick(double delta)
    {
        _sceneTickAccum += delta;
        bool draining = Scenes?.HasPendingTick == true;
        if (!draining && _sceneTickAccum < SceneTickInterval) return;
        double step = _sceneTickAccum;
        _sceneTickAccum = 0.0;
        var clean = true;
        try { SceneHost?.Tick(step); }
        catch (Exception error) { clean = false; GD.PushError($"[Scene] speech tick failed: {error}"); SceneFailed(error); }
        try
        {
            if (Scenes is not null)
            {
                foreach (var refusal in SceneResumes.Tick(step, Scenes).newRefusals)
                    GD.PushWarning($"[Scene] {refusal}");
            }
        }
        catch (Exception error) { clean = false; GD.PushError($"[Scene] resume failed: {error}"); SceneFailed(error); }
        try { Scenes?.TickBudgeted(step, SceneTickBudget); }
        catch (Exception error) { clean = false; GD.PushError($"[Scene] tick failed: {error}"); SceneFailed(error); }
        if (!clean || !_sceneTickFailed) return;
        _sceneTickFailed = false;
        EngineLiveState.Readiness.Ready(Subsystem.Scenes);
    }

    internal IReadOnlyDictionary<string, byte[]> SceneStateSections() =>
        PapyrusRestoredStateHost.SceneStateSections(Scenes, SceneResumes, ParkedStates(), SceneHost);

    internal SceneStateSnapshot CaptureSnapshot() =>
        PapyrusRestoredStateHost.CaptureSceneSnapshot(Scenes, SceneResumes, ParkedStates(), SceneHost);

    private IEnumerable<SceneRunState> ParkedStates() =>
        _parkedScenes.Values.SelectMany(states => states).Where(state => Scenes?.IsDropped(state.Scene) != true);

    internal void RestoreSceneState(SceneStateSnapshot snapshot) =>
        PapyrusRestoredStateHost.RestoreSceneState(snapshot, Scenes, SceneHost, SceneResumes);

    internal void SuspendScenesIn(Node root, string cell)
    {
        if (Scenes is null) return;
        foreach (var state in Scenes.Capture())
        {
            var inCell = Scenes.ActorsOf(state.Scene).Any(key => ActorRegistry.Find(key) is { } identity && GodotObject.IsInstanceValid(identity.Node) && root.IsAncestorOf(identity.Node));
            if (!inCell || !Scenes.Suspend(state.Scene)) continue;
            foreach (var earlier in _parkedScenes.Values) earlier.RemoveAll(old => old.Scene == state.Scene);
            if (!_parkedScenes.TryGetValue(cell, out var parked)) _parkedScenes[cell] = parked = new List<SceneRunState>();
            parked.Add(state);
            GD.Print($"[Scene] {state.Scene} parked at phase {state.Phase}: its cell {cell} was left");
        }
    }

    internal void ResumeParkedScenes(string cell)
    {
        Scenes?.WakeParkedScenes();
        if (!_parkedScenes.Remove(cell, out var states)) return;
        SceneResumes.Enqueue(states);
        GD.Print($"[Scene] {states.Count} parked scene(s) wait for their actors in {cell}");
    }

    internal void Clear()
    {
        Scenes?.StopAll();
        Scenes?.ForgetReports();
        SceneHost?.ClearAll();
        SceneResumes.Clear();
        _parkedScenes.Clear();
    }

    private void OnActorRegistered(ActorIdentity identity)
    {
        SceneHost?.ActorLoaded();
        SceneHost?.Aliases.InvalidateActiveSlots();
        if (Scenes is not { ParkedCount: > 0 } scenes) return;
        if (identity.Kind == ActorKind.Player) scenes.NotifyActorLoaded(SceneRuntime.PlayerRefKey);
        else if (!string.IsNullOrWhiteSpace(identity.RefKey)) scenes.NotifyActorLoaded(identity.RefKey);
    }

    private void OnActorUnregistered(ActorIdentity _) => SceneHost?.Aliases.InvalidateActiveSlots();

    private void OnQuestStartedForScenes(string quest) => Scenes?.StartQuestScenes(quest);

    private void OnQuestStoppedForScenes(string quest)
    {
        if (_boundSession is { } session) Scenes?.QuestStopped(quest, session.StoppingQuestsForLoad, session.RollingBackQuestStarts, SceneResumes);
    }

    private void SceneFailed(Exception error)
    {
        if (EngineLiveState.Readiness.StatusOf(Subsystem.Scenes).State == ReadyState.Failed) return;
        _sceneTickFailed = true;
        EngineLiveState.Readiness.Fail(Subsystem.Scenes, error);
    }
}
