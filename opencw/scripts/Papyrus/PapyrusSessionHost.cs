using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Ui;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

internal sealed class PapyrusSessionHost
{
    private readonly PapyrusStoryEventHost _story = new();
    private readonly PapyrusSessionUiBridge _ui = new();
    private readonly PapyrusActorCombatEventBridge _actorEvents;
    private readonly PapyrusQuestStartupHost _quests;
    private readonly Func<GameSession?> _getSession;
    private readonly Func<string, int, string?> _aliasRef;
    private string? _reportedNativeFailure;

    internal PapyrusSessionHost(Func<GameSession?> getSession, Func<string, bool> givesXp, Action onUnresolvedKiller,
        Func<string, int, string?> aliasRef)
    {
        _getSession = getSession;
        _aliasRef = aliasRef;
        _actorEvents = new PapyrusActorCombatEventBridge(new PapyrusActorCombatEventBridgeConfig(getSession, givesXp, onUnresolvedKiller,
            () => ScriptRuntimeAccess.CurrentActorLimbs?.Invoke(),
            ActorEventRulesSource,
            ActorEventCrippleFraction,
            QueueStoryKill));
        _quests = new PapyrusQuestStartupHost(_ui);
    }

    private void QueueStoryKill(string dead, string? killer) =>
        _story.QueueEngineStoryEvent("OnKillActor", new[]
        {
            PlayerStoryEvents.ActorReference(dead),
            killer is null ? PapyrusValue.None : PlayerStoryEvents.ActorReference(killer),
            PlayerStoryEvents.ActorLocation(dead),
            PapyrusValue.FromInt(0),
            PapyrusValue.FromInt(1),
        });

    private void QueueStoryCrime(CrimeEvent crime, bool recorded, int bounty)
    {
        try { RaiseStoryCrime(crime, recorded, bounty); }
        catch (Exception error) when (error is not OutOfMemoryException) { Godot.GD.PushWarning($"[Papyrus] crime story event not raised: {error.Message}"); }
    }

    private void RaiseStoryCrime(CrimeEvent crime, bool recorded, int bounty)
    {
        var violent = crime.Kind is CrimeKind.Attack or CrimeKind.Murder;
        var victim = violent && crime.Ref.Length > 0 ? PlayerStoryEvents.ActorReference(crime.Ref) : PapyrusValue.None;
        var player = PlayerStoryEvents.ActorReference(PlayerIdentity.PlayerRefKey);
        if (recorded && crime.Kind == CrimeKind.Attack)
            _story.QueueEngineStoryEvent("OnStoryAssaultActor", new[] { victim, player, PlayerStoryEvents.ActorLocation(crime.Ref), PapyrusValue.FromInt(0) });
        if (bounty > 0 && crime.Faction is { } faction)
            _story.QueueEngineStoryEvent("OnStoryCrimeGold", new[]
            {
                victim,
                player,
                PapyrusValue.FromObject(new EngineObjectReference(faction) { ScriptType = "Faction" }),
                PapyrusValue.FromInt(bounty),
                PapyrusValue.FromInt(0),
            });
    }

    internal UiReport? HeadlessUiReport => _ui.HeadlessUiReport;

    internal IUiService? HeadlessUiService => _ui.HeadlessService;

    internal bool ActorEventsBound => _actorEvents.IsBound;

    private GameSession? Session => _getSession();

    private static OpenCommonwealth.Services.Papyrus.Actors.IActorBodyPartSource? ActorEventRulesSource() =>
        PlayRecordAccess.HasRecords
            ? PlayRecordAccess.TryReadRecords(records => (OpenCommonwealth.Services.Papyrus.Actors.IActorBodyPartSource)new OpenCommonwealth.Services.Papyrus.Actors.RadicleActorBodyPartSource(records.Environment, () => Services.LoadSession.IsCurrent(records.Environment) ? records.Strings : null), out var source) ? source : null
            : null;

    private static float ActorEventCrippleFraction() =>
        PlayRecordAccess.HasRecords
            ? PlayRecordAccess.TryReadRecords(records => OpenCommonwealth.Services.Papyrus.Actors.LimbGameSettings.CrippleFraction(records.Environment), out var fraction) ? fraction : 0f
            : 0f;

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
        Action<Exception> onQuestCleanupFailed, TimeSpan slice, out string? refusal) =>
        _quests.Start(session, new QuestStartupActions(prepareNewGameOverlays, adoptQuestNatives, onQuestCleanupFailed, slice, _aliasRef), out refusal);

    internal void LoadStoryTree(GameSession? session = null) => _story.LoadStoryTree(session);

    internal void QueueScriptStoryEvent(string keyword, IReadOnlyList<PapyrusValue> arguments) =>
        _story.QueueScriptStoryEvent(keyword, arguments);

    internal void QueueEngineStoryEvent(string eventName, IReadOnlyList<PapyrusValue> arguments) =>
        _story.QueueEngineStoryEvent(eventName, arguments);

    internal void ConfigureStoryHost(Func<double?> elapsedHours)
    {
        _story.GetSession = _getSession;
        // The story clock must be absolute hours; elapsedHours consumes the game-timer delta.
        _story.ElapsedHours = () => EnvironmentController.Active?.Clock.CalendarHours;
    }

    internal void WireStoryHost(Func<double?> elapsedHours)
    {
        ConfigureStoryHost(elapsedHours);
        if (Session is { } session) _story.BindSession(session);
    }

    internal void DrainStoryEvents() => _story.DrainStoryEvents(Session);

    internal void ClearStoryEvents() => _story.Clear(Session);

    internal void ResetStory() => _story.Reset(Session);

    internal IStoryEventWaiter StoryWaiter => _story;

    internal void ReportNativeFailure() => PapyrusNativeFailureReporter.Report(Session, ref _reportedNativeFailure);

    internal int PumpHeadlessUi() => _ui.Pump();

    internal void DetachUi() => _ui.Detach();

    internal void ClearQuestsIfBound() => _quests.ClearIfBound();

    internal void ReleaseQuests() => _quests.Release();

    internal void BindActorEvents(GameSession session) => _actorEvents.Bind(session);

    internal void SubscribeActorEvents()
    {
        _actorEvents.Subscribe();
        UnsubscribePlayerEvents();
        CrimeLedger.Current.Reported += QueueStoryCrime;
    }

    private void UnsubscribePlayerEvents()
    {
        CrimeLedger.Current.Reported -= QueueStoryCrime;
    }

    internal void UnsubscribeActorEvents()
    {
        _actorEvents.Unsubscribe();
        UnsubscribePlayerEvents();
    }

    internal void UnbindActorEvents() => _actorEvents.Unbind();

    internal void AttachUi(GameSession session) => _ui.Attach(session);

    internal void DetachUiOnFailure(GameSession? failedSession) => _ui.DetachOnFailure(failedSession);

    internal void BindQuests(GameSession session) => _quests.Bind(session);
}
