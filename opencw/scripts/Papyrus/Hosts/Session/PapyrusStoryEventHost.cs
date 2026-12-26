using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Records;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using RadicleCore = Radicle.Interop;

namespace OpenCommonwealth;

internal sealed class PapyrusStoryEventHost : IStoryEventWaiter
{
    private readonly StoryEventQueue _storyEvents = new();
    private readonly PendingStoryEventBuffer _pendingEvents = new();
    private readonly Random _chooser = new();
    private StoryManagerTree? _storyManagerTree;
    private Task<StoryManagerTree?>? _loadingStoryTree;
    private GameSession? _bound;
    private bool _warnedMissingClock;
    private bool _warnedMissingRecords;

    internal Func<GameSession?>? GetSession { get; set; }
    internal Func<double?>? ElapsedHours { get; set; }

    internal void LoadStoryTree(GameSession? session = null)
    {
        _storyManagerTree = null;
        _loadingStoryTree = null;
        if (session is not null && PapyrusSessionLoader.TryGetStoryTreeTask(session, out var task) && task is not null)
        {
            _loadingStoryTree = task;
            PollPendingStoryTree();
            return;
        }
        if (GameLoader.ActiveRecords is not { } records || !LoadSession.IsCurrent(records.Environment)) return;
        var sessionId = GameLoader.SessionId;
        var assetCacheRoot = ProjectSettings.GlobalizePath(AssetCachePaths.Root);
        _loadingStoryTree = Task.Run(() => PapyrusSessionLoader.LoadStoryTreeCached(records, sessionId, assetCacheRoot));
        PollPendingStoryTree();
    }

    private void AdoptStoryTree(StoryManagerTree? tree)
    {
        _storyManagerTree = tree;
        if (_bound is not null || GetSession?.Invoke() is not null)
            FlushPendingEvents();
    }

    private void PollPendingStoryTree()
    {
        if (_loadingStoryTree is null || !_loadingStoryTree.IsCompleted) return;
        var completed = _loadingStoryTree;
        _loadingStoryTree = null;
        StoryManagerTree? loaded = null;
        if (completed.IsCompletedSuccessfully) loaded = completed.Result;
        else if (completed.Exception is { } ex)
            GD.PushWarning($"[Papyrus] Story Manager background load failed: {ex.GetBaseException().Message}");
        AdoptStoryTree(loaded);
    }

    private void FlushPendingEvents()
    {
        var buffered = _pendingEvents.TakeAll();
        if (buffered.Count == 0) return;
        for (int i = 0; i < buffered.Count; i++)
        {
            var item = buffered[i];
            if (_storyManagerTree is null)
            {
                if (item.Token != 0) Complete(_bound ?? GetSession?.Invoke(), item.Token, false);
                continue;
            }
            if (item.IsScript)
            {
                if (!EnqueueScript(_storyManagerTree, item.NameOrKeyword, item.Arguments, item.Token) && item.Token != 0)
                    Complete(_bound ?? GetSession?.Invoke(), item.Token, false);
            }
            else
            {
                EnqueueEngine(_storyManagerTree, item.NameOrKeyword, item.Arguments);
            }
        }
    }

    internal void BindSession(GameSession session)
    {
        if (ReferenceEquals(_bound, session)) return;
        _bound = session;
        _storyEvents.UseTracker(session.StoryTracker);
        session.StoryClockHours = NowHours;
        if (_loadingStoryTree is null)
            FlushPendingEvents();
    }

    internal void QueueScriptStoryEvent(string keyword, IReadOnlyList<PapyrusValue> arguments)
    {
        PollPendingStoryTree();
        if (_storyManagerTree is null)
        {
            if (_loadingStoryTree is not null && _pendingEvents.TryEnqueue(true, keyword, arguments)) return;
            GD.PushWarning("[Papyrus] Story Manager tree unavailable; story event dropped");
            return;
        }
        if (!EnqueueScript(_storyManagerTree, keyword, arguments, 0))
            GD.PushWarning("[Papyrus] Story Manager script event has no supported route");
    }

    internal void QueueEngineStoryEvent(string eventName, IReadOnlyList<PapyrusValue> arguments)
    {
        try
        {
            PollPendingStoryTree();
            if (_storyManagerTree is null)
            {
                if (_loadingStoryTree is not null) _pendingEvents.TryEnqueue(false, eventName, arguments);
                return;
            }
            if (!EnqueueEngine(_storyManagerTree, eventName, arguments))
                GD.Print($"[Papyrus] Story Manager engine event {eventName} has no supported route");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { GD.PushWarning($"[Papyrus] Story Manager engine event {eventName} failed: {ex.Message}"); }
    }

    public bool TrySend(string keyword, IReadOnlyList<PapyrusValue> arguments, long token)
    {
        PollPendingStoryTree();
        if (_storyManagerTree is null)
            return _loadingStoryTree is not null && _pendingEvents.TryEnqueue(true, keyword, arguments, token);
        return EnqueueScript(_storyManagerTree, keyword, arguments, token);
    }

    private bool EnqueueScript(StoryManagerTree tree, string keyword, IReadOnlyList<PapyrusValue> arguments, long token)
    {
        var values = new PapyrusValue[arguments.Count + 1];
        values[0] = PapyrusValue.FromObject(new EngineObjectReference(keyword) { ScriptType = "Keyword" });
        for (int i = 0; i < arguments.Count; i++) values[i + 1] = arguments[i];
        return Enqueue(tree, StoryEventData.Script, "OnStoryScript", values, token);
    }

    private bool EnqueueEngine(StoryManagerTree tree, string eventName, IReadOnlyList<PapyrusValue> arguments)
    {
        var eventType = StoryEventData.TypeOf(eventName);
        return eventType != 0 && Enqueue(tree, eventType, eventName, arguments, 0);
    }

    private bool Enqueue(StoryManagerTree tree, uint eventType, string eventName, IReadOnlyList<PapyrusValue> arguments, long token)
    {
        var session = _bound ?? GetSession?.Invoke();
        return session is not null && _storyEvents.Enqueue(tree, eventType, eventName, arguments, Context(session), token);
    }

    private StoryDispatchContext Context(GameSession session) => new(
        NodeVerdict,
        quest => session.IsStoryQuestRunning(quest.ToString()),
        () => _chooser.Next(),
        quest => CanStart(session, quest),
        quest => ReadRecords(env => StoryQuestRules.IsRunOnce(env, quest), true),
        quest => session.CountsTowardStoryLimit(quest.ToString()));

    private RadicleCore.RuleVerdict NodeVerdict(StoryTreeNode node, IReadOnlyList<RadicleCore.QuestStoredCondition> conditions) =>
        conditions.Count == 0
            ? RadicleCore.RuleVerdict.True
            : ReadRecords(env => StoryQuestRules.NodeVerdict(env, node.Header.Key, conditions, PlayerConditions(env)),
                RadicleCore.RuleVerdict.Unevaluable);

    private bool CanStart(GameSession session, RadicleCore.FormKey quest)
    {
        try
        {
            return ReadRecords(env => StoryQuestRules.ConditionsPass(env, quest, PlayerConditions(env)), false)
                && session.CanStartStoryQuest(quest.ToString(), _storyEvents.Dispatching);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            GD.PushWarning($"[Papyrus] Story quest {quest} could not be checked: {error.Message}");
            return false;
        }
    }

    private static QuestConditionContext PlayerConditions(IRecordEnvironment env) => new(
        EngineLiveState.Store,
        global => GlobalVariables.Current.Get(global.ToString()) ?? env.GlobalValue(global),
        Actor: LiveStateStore.PlayerKey);

    private T ReadRecords<T>(Func<IRecordEnvironment, T> read, T otherwise)
    {
        if (GameLoader.ActiveRecords is { } records
            && LoadSession.TryRead(records.Environment, () => read(RecordEnvironmentAdapter.Of(records.Environment)), out var value))
            return value;
        if (!_warnedMissingRecords)
        {
            _warnedMissingRecords = true;
            GD.PushWarning("[Papyrus] Story Manager record read skipped: no current record environment");
        }
        return otherwise;
    }

    internal void DrainStoryEvents(GameSession? session)
    {
        if (session is null) return;
        BindSession(session);
        PollPendingStoryTree();
        _storyEvents.Drain(quest =>
        {
            try
            {
                var result = session.StartStoryQuest(quest, _storyEvents.Dispatching);
                if (!result.Applied) GD.PushWarning($"[Papyrus] Story quest {quest} refused: {string.Join("; ", result.Reasons)}");
                return result.Applied && session.Quests.Started.Contains(quest);
            }
            catch (Exception error)
            {
                GD.PushWarning($"[Papyrus] Story quest {quest} start failed: {error.Message}");
                return false;
            }
        }, (quest, name, args) =>
        {
            try { session.Events.Send(new EngineEvent(name, args, PapyrusOwnerId.ForForm(quest))); }
            catch (Exception error) { GD.PushWarning($"[Papyrus] Story event {name} for {quest} failed: {error.Message}"); }
        }, (token, started) => Complete(session, token, started), session.IsStoryQuestRunning, NowHours());
    }

    private double NowHours()
    {
        var hours = ElapsedHours?.Invoke();
        if (hours is { } value && !double.IsNaN(value)) return value;
        if (!_warnedMissingClock)
        {
            _warnedMissingClock = true;
            GD.PushWarning("[Papyrus] Story Manager clock unavailable; quest cooldowns will fail closed until game hours are available");
        }
        return double.NaN;
    }

    internal void Clear(GameSession? session) => Release(session);

    internal void Reset(GameSession? session)
    {
        Release(session);
        _bound?.StoryTracker.Clear();
        _storyManagerTree = null;
        _loadingStoryTree = null;
        _bound = null;
        _warnedMissingClock = false;
        _warnedMissingRecords = false;
    }

    private void Release(GameSession? session)
    {
        foreach (var token in _pendingEvents.ClearLatentTokens()) Complete(session, token, false);
        foreach (var token in _storyEvents.Clear()) Complete(session, token, false);
    }

    private static void Complete(GameSession? session, long token, bool started)
    {
        if (session is null) return;
        try
        {
            if (!session.Host.CompleteLatent(token, PapyrusValue.FromBool(started)))
                GD.PushWarning($"[Papyrus] Story event wait {token} was refused: its script stays waiting");
        }
        catch (Exception error) { GD.PushWarning($"[Papyrus] Story event wait {token} could not complete: {error.Message}"); }
    }
}
