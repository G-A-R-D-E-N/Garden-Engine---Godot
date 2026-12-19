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
    private readonly Dictionary<string, List<SceneRunState>> _parkedScenes = new();
    private bool _sceneTickFailed;

    internal SceneResumeQueue SceneResumes { get; } = new();
    internal SceneRuntime? Scenes { get; private set; }
    internal SceneWorld? SceneHost { get; private set; }

    internal void Bind(GameSession session, SceneWorld.PlaySoundDelegate playSound, Action<AdapterReport> printUnbound)
    {
        EngineLiveState.Readiness.Pending(Subsystem.Scenes);
        try
        {
            (SceneHost, Scenes) = PapyrusSceneAdapterBinding.Bind(session, playSound, printUnbound, OnQuestStartedForScenes);
            ActorRegistry.Registered -= OnActorRegistered;
            ActorRegistry.Registered += OnActorRegistered;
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
        PapyrusSceneAdapterBinding.UnhookQuestStart(session, OnQuestStartedForScenes);
    }

    internal void Tick(double delta)
    {
        var clean = true;
        try { SceneHost?.Tick(delta); }
        catch (Exception error) { clean = false; GD.PushError($"[Scene] speech tick failed: {error}"); SceneFailed(error); }
        try
        {
            if (Scenes is not null)
            {
                foreach (var refusal in SceneResumes.Tick(delta, Scenes).newRefusals)
                    GD.PushWarning($"[Scene] {refusal}");
            }
        }
        catch (Exception error) { clean = false; GD.PushError($"[Scene] resume failed: {error}"); SceneFailed(error); }
        try { Scenes?.Tick(delta); }
        catch (Exception error) { clean = false; GD.PushError($"[Scene] tick failed: {error}"); SceneFailed(error); }
        if (!clean || !_sceneTickFailed) return;
        _sceneTickFailed = false;
        EngineLiveState.Readiness.Ready(Subsystem.Scenes);
    }

    internal IReadOnlyDictionary<string, byte[]> SceneStateSections() =>
        PapyrusRestoredStateHost.SceneStateSections(Scenes, SceneResumes, _parkedScenes.Values.SelectMany(states => states), SceneHost);

    internal SceneStateSnapshot CaptureSnapshot() =>
        PapyrusRestoredStateHost.CaptureSceneSnapshot(Scenes, SceneResumes, _parkedScenes.Values.SelectMany(states => states), SceneHost);

    internal void RestoreSceneState(SceneStateSnapshot snapshot) =>
        PapyrusRestoredStateHost.RestoreSceneState(snapshot, Scenes, SceneHost, SceneResumes);

    internal void SuspendScenesIn(Node root, string cell)
    {
        if (Scenes is null) return;
        foreach (var state in Scenes.Capture())
        {
            var inCell = Scenes.ActorsOf(state.Scene).Any(key => ActorRegistry.Find(key) is { } identity && GodotObject.IsInstanceValid(identity.Node) && root.IsAncestorOf(identity.Node));
            if (!inCell || !Scenes.Stop(state.Scene)) continue;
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
        if (Scenes is not { ParkedCount: > 0 } scenes) return;
        if (identity.Kind == ActorKind.Player) scenes.NotifyActorLoaded(SceneRuntime.PlayerRefKey);
        else if (!string.IsNullOrWhiteSpace(identity.RefKey)) scenes.NotifyActorLoaded(identity.RefKey);
    }

    private void OnQuestStartedForScenes(string quest) => Scenes?.StartQuestScenes(quest);

    private void SceneFailed(Exception error)
    {
        if (EngineLiveState.Readiness.StatusOf(Subsystem.Scenes).State == ReadyState.Failed) return;
        _sceneTickFailed = true;
        EngineLiveState.Readiness.Fail(Subsystem.Scenes, error);
    }
}
