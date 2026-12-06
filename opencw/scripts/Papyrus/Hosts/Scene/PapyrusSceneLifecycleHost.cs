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
        try { BindOnce(session, playSound, printUnbound); }
        catch (Exception error)
        {
            EngineLiveState.Readiness.Fail(Subsystem.Scenes, error);
            throw;
        }
        EngineLiveState.Readiness.Ready(Subsystem.Scenes);
    }

    internal void UnhookQuestStart(GameSession? session)
    {
        if (session is not null) session.QuestStages.QuestStarted -= OnQuestStartedForScenes;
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
        SceneStateSave.Sections((Scenes?.Capture() ?? []).Concat(SceneResumes.States).Concat(_parkedScenes.Values.SelectMany(states => states)), SceneHost?.Aliases);

    internal SceneStateSnapshot CaptureSnapshot()
    {
        var runs = (Scenes?.Capture() ?? []).Concat(SceneResumes.States).Concat(_parkedScenes.Values.SelectMany(states => states)).DistinctBy(run => run.Scene).ToArray();
        return new SceneStateSnapshot(runs, SceneHost?.Aliases.Capture() ?? Array.Empty<ForcedAlias>(), SceneHost?.Aliases.CaptureCollections());
    }

    internal void RestoreSceneState(SceneStateSnapshot snapshot) =>
        SceneStateSave.Restore(snapshot, Scenes, SceneHost?.Aliases, SceneResumes);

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

    private void OnQuestStartedForScenes(string quest) => Scenes?.StartQuestScenes(quest);

    private void BindOnce(GameSession session, SceneWorld.PlaySoundDelegate playSound, Action<AdapterReport> printUnbound)
    {
        SceneHost = new SceneWorld(session, playSound);
        SceneHost.Aliases.OnReferenceHeld = refKey => session.PromoteToPersistent(refKey);
        session.ResolveQuestAlias = SceneHost.Aliases.Resolve;
        Scenes = new SceneRuntime(
            key => RadicleSceneSource.Read(GameLoader.Records.Environment, key),
            SceneHost,
            message => GD.Print($"[Scene] {message}"),
            quest => GameLoader.HasLoadOrder ? RadicleSceneSource.ReadBeginOnQuestStartScenes(GameLoader.Records.Environment, quest) : Array.Empty<string>(),
            (scene, quest, fragments, script, function) => session.RunSceneFragment(scene, quest, fragments, script, function));
        session.QuestStages.QuestStarted -= OnQuestStartedForScenes;
        session.QuestStages.QuestStarted += OnQuestStartedForScenes;
        Action<string> sceneLog = message => GD.Print($"[Scene] {message}");
        session.SceneWorld = SceneHost;
        session.SceneLog = sceneLog;
        printUnbound(new SceneNativeAdapters(session.Host, session.Gate, Scenes, SceneHost, sceneLog, SceneHost.Aliases.Resolve).Bind());
        var locations = new LoadedAliasLocations();
        var references = new AliasReferenceCallbacks(PapyrusReferenceLookup.MemberHandle);
        session.AliasReferenceHost = references;
        session.AliasLocations = locations;
        printUnbound(new AliasNativeAdapters(session.Host, session.Gate, SceneHost.Aliases, references)
        {
            Locations = locations,
        }.Bind());
        printUnbound(new CollectionAliasNativeAdapters(session.Host, session.Gate, SceneHost.Aliases, references).Bind());
    }

    private sealed class LoadedAliasLocations : IAliasLocationSource
    {
        public bool TryLocationOfAlias(string quest, int alias, out string? location)
        {
            location = null;
            return GameLoader.HasLoadOrder && RadicleSceneSource.TryReadLocationAlias(GameLoader.Records.Environment, quest, alias, out location);
        }
    }

    private void SceneFailed(Exception error)
    {
        if (EngineLiveState.Readiness.StatusOf(Subsystem.Scenes).State == ReadyState.Failed) return;
        _sceneTickFailed = true;
        EngineLiveState.Readiness.Fail(Subsystem.Scenes, error);
    }
}
