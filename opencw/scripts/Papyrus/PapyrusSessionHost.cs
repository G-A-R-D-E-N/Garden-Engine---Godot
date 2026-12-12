using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Ui;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth;

internal sealed class PapyrusSessionHost(Func<GameSession?> getSession, Func<string, bool> givesXp, Action onUnresolvedKiller,
    Func<string, int, string?> aliasRef)
{
    private readonly PapyrusStoryEventHost _story = new();
    private readonly PapyrusSessionUiBridge _ui = new();
    private readonly PapyrusActorCombatEventBridge _actorEvents = new(getSession, givesXp, onUnresolvedKiller);
    private IQuestState? _boundQuests;
    private string? _reportedNativeFailure;
    private IEnumerator<QuestStartupResult?>? _starting;

    private GameSession? Session => getSession();

    internal UiReport? HeadlessUiReport => _ui.HeadlessUiReport;

    internal IUiService? HeadlessUiService => _ui.HeadlessService;

    internal bool ActorEventsBound => _actorEvents.IsBound;

    internal static int CaptureSessionId() => PapyrusSessionLoader.CaptureSessionId();

    internal static bool IsSessionCurrent(int sessionId) => PapyrusSessionLoader.IsSessionCurrent(sessionId);

    internal static bool IsPlayerReference(string refKey) => PapyrusSessionLoader.IsPlayerReference(refKey);

    internal static void MarkVmPending() => PapyrusSessionLoader.MarkVmPending();

    internal static void MarkVmReady() => PapyrusSessionLoader.MarkVmReady();

    internal static void MarkVmFailed(Exception error) => PapyrusSessionLoader.MarkVmFailed(error);

    internal static Task<GameSession> StartLoadGameSession(int sessionId) => PapyrusSessionLoader.StartLoadGameSession(sessionId);

    internal static string CacheFingerprint() => PapyrusSessionLoader.CacheFingerprint();

    internal static void WireDecodeQuest(GameSession session) => PapyrusSessionLoader.WireDecodeQuest(session);

    internal bool? StartQuests(GameSession session, Action prepareNewGameOverlays, Action adoptQuestNatives,
        Action<Exception> onQuestCleanupFailed, TimeSpan slice, out string? refusal)
    {
        refusal = null;
        if (_starting is null)
        {
            AttachUi(session);
            prepareNewGameOverlays();
            BindQuests(session);
            PapyrusSessionLoader.MarkQuestsPending();
        }
        QuestStartupResult? result = null;
        try
        {
            if (_starting is null)
            {
                session.QuestStages.LogEntrySelector = (quest, stage) => PapyrusSessionLoader.SelectLogEntry(session, aliasRef, quest, stage);
                session.BindQuestNatives(PapyrusSessionLoader.QuestOwners(session));
                adoptQuestNatives();
                _starting = session.StartNewGameSteps().GetEnumerator();
            }
            var began = System.Diagnostics.Stopwatch.GetTimestamp();
            while (_starting.MoveNext())
            {
                result = _starting.Current;
                if (result is null && System.Diagnostics.Stopwatch.GetElapsedTime(began) >= slice) return null;
            }
            if (result is null) throw new InvalidOperationException("quest startup ended without a result");
        }
        catch (QuestCleanupException error)
        {
            PapyrusSessionLoader.MarkQuestsFailed(error);
            PapyrusSessionLoader.MarkVmFailed(error);
            ReleaseQuests();
            onQuestCleanupFailed(error);
            DetachUiOnFailure(session);
            return false;
        }
        catch (Exception error)
        {
            PapyrusSessionLoader.MarkQuestsFailed(error);
            throw;
        }
        if (result.Reasons.Count == 0)
        {
            PapyrusSessionLoader.MarkQuestsReady();
            return true;
        }
        refusal = string.Join("; ", result.Reasons);
        PapyrusSessionLoader.MarkQuestsFailed(new InvalidOperationException(refusal));
        GD.PrintErr($"[Papyrus] quest startup blocked {result.Blocked.Count} quest(s), {result.Started} started: {refusal}");
        return true;
    }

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
