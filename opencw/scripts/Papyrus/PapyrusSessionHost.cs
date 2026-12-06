using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Ui;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth;

internal sealed class PapyrusSessionHost(Func<GameSession?> getSession, Func<string, bool> givesXp, Action onUnresolvedKiller)
{
    private readonly PapyrusStoryEventHost _story = new();
    private readonly PapyrusSessionUiBridge _ui = new();
    private readonly PapyrusActorCombatEventBridge _actorEvents = new(getSession, givesXp, onUnresolvedKiller);
    private IQuestState? _boundQuests;
    private string? _reportedNativeFailure;

    private GameSession? Session => getSession();

    internal UiReport? HeadlessUiReport => _ui.HeadlessUiReport;

    internal IUiService? HeadlessUiService => _ui.HeadlessService;

    internal bool ActorEventsBound => _actorEvents.IsBound;

    internal static GameSession LoadGameSession(int sessionId, string[] dataRoots, string[] pluginPaths,
        string cacheRoot, string assetCacheRoot) =>
        PapyrusSessionLoader.LoadGameSession(sessionId, dataRoots, pluginPaths, cacheRoot, assetCacheRoot);

    internal static string CacheFingerprint() => PapyrusSessionLoader.CacheFingerprint();

    internal static void WireDecodeQuest(GameSession session) => PapyrusSessionLoader.WireDecodeQuest(session);

    internal void LoadStoryTree() => _story.LoadStoryTree();

    internal void QueueScriptStoryEvent(string keyword, IReadOnlyList<PapyrusValue> arguments) =>
        _story.QueueScriptStoryEvent(keyword, arguments);

    internal void DrainStoryEvents() => _story.DrainStoryEvents(Session);

    internal void ClearStoryEvents() => _story.Clear(Session);

    internal void ResetStory() => _story.Reset(Session);

    internal IStoryEventWaiter StoryWaiter => _story;

    internal void ReportNativeFailure()
    {
        if (Session?.Host is RadicleScriptHost radicle && radicle.LastNativeFailure is { } failure && failure != _reportedNativeFailure)
        {
            _reportedNativeFailure = failure;
            GD.Print($"[Papyrus] native failure: {failure}");
        }
    }

    internal int PumpHeadlessUi() => _ui.Pump();

    internal void DetachUi() => _ui.Detach();

    internal void ClearQuestsIfBound() => EngineLiveState.Store.ClearQuestsIf(_boundQuests);

    internal void ReleaseQuests()
    {
        EngineLiveState.Store.ClearQuestsIf(_boundQuests);
        _boundQuests = null;
    }

    internal void BindActorEvents(GameSession session) => _actorEvents.Bind(session);

    internal void SubscribeActorEvents() => _actorEvents.Subscribe();

    internal void UnsubscribeActorEvents() => _actorEvents.Unsubscribe();

    internal void UnbindActorEvents() => _actorEvents.Unbind();

    internal void AttachUi(GameSession session) => _ui.Attach(session);

    internal void DetachUiOnFailure(GameSession? failedSession) => _ui.DetachOnFailure(failedSession);

    internal void BindQuests(GameSession session) => EngineLiveState.Store.Quests = _boundQuests = SessionQuestState.From(session);
}
