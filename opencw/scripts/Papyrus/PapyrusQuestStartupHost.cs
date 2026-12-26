using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Records;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Workshop;

namespace OpenCommonwealth;

internal sealed record QuestStartupActions(Action PrepareNewGameOverlays, Action AdoptQuestNatives,
    Action<Exception> OnQuestCleanupFailed, TimeSpan Slice, Func<string, int, string?> AliasRef);

internal sealed class PapyrusQuestStartupHost
{
    private readonly PapyrusSessionUiBridge _ui;
    private IQuestState? _boundQuests;
    private GameSession? _boundSession;
    private IEnumerator<QuestStartupResult?>? _starting;

    internal PapyrusQuestStartupHost(PapyrusSessionUiBridge ui) => _ui = ui;

    internal void Bind(GameSession session)
    {
        _boundSession = session;
        var store = EngineLiveState.Store;
        store.Quests = _boundQuests = SessionQuestState.From(session);
        BindSessionServices(store, session);
    }

    internal void ClearIfBound() => EngineLiveState.Store.ClearQuestsIf(_boundQuests);

    internal void Release()
    {
        var store = EngineLiveState.Store;
        store.ClearQuestsIf(_boundQuests);
        if (_boundSession is not null)
        {
            ClearSessionServices(store);
            _boundSession = null;
        }
        _boundQuests = null;
    }

    private static string ResolveRef(string actorKey) =>
        string.Equals(actorKey, LiveStateStore.PlayerKey, StringComparison.Ordinal) ? SceneRuntime.PlayerRefKey : actorKey;

    private static T? SafeService<T>(Func<T> read) where T : struct
    {
        try { return read(); }
        catch (UnimplementedNativeException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    private static void BindSessionServices(LiveStateStore store, GameSession session)
    {
        var services = session.Services;
        store.WorldQuery = services.WorldQuery;
        store.IsScenePlaying = scene => SafeService(() => services.QuestScenes.IsScenePlaying(scene.ToString()));
        store.IsInScene = refKey => SafeService(() => services.QuestScenes.IsActorInScene(refKey));
        store.HasMagicEffect = (refKey, mgef) => SafeService(() => services.ActorState.HasActorMagicEffect(refKey, mgef.ToString()));
        store.IsHostileToActor = (actorRef, targetRef) => SafeService(() =>
            services.ActorState.TryGetActorReaction(actorRef, targetRef, out var reaction) && reaction == ActorRelationNativeAdapters.EnemyReaction);
        store.IsInCombat = actorKey => SafeService(() => services.ActorState.IsActorInCombat(ResolveRef(actorKey)));
        store.IsSneaking = actorKey => SafeService(() => services.ActorState.IsActorSneaking(ResolveRef(actorKey)));
        store.IsBleedingOut = actorKey => SafeService(() => services.ActorState.IsActorBleedingOut(ResolveRef(actorKey)));
        store.HasPerk = (actorKey, perk) => SafeService(() => services.ActorState.HasActorPerk(ResolveRef(actorKey), perk.ToString()));
        store.IsItemEquipped = (refKey, item) => SafeService(() => services.Inventory.IsItemEquipped(refKey, item.ToString()));
        store.WornHasKeyword = (refKey, kw) => SafeService(() => services.Inventory.WornHasKeyword(refKey, kw.ToString()));
        store.AliasLocation = (quest, aliasId) =>
        {
            try
            {
                return services.QuestScenes.TryGetAliasLocation(quest.ToString(), aliasId, out var loc)
                    && !string.IsNullOrWhiteSpace(loc) && GameLoader.TryParseKey(loc, out var parsed)
                        ? parsed
                        : null;
            }
            catch (UnimplementedNativeException) { return null; }
            catch (InvalidOperationException) { return null; }
        };
        store.WorkshopResourceDamage = (workshopRef, av) =>
            services.ActorState.TryGetActorValue(workshopRef, av.ToString(), out var entry)
                ? Math.Max(0.0, -entry.DamageDelta)
                : null;
        store.CanProduceForWorkshop = refKey =>
        {
            if (DestroyedReferences.Current.Contains(refKey) || NativeWorldState.Current.Destruction.Of(refKey) is not null)
                return false;
            if (WorkshopPowerGrid.Current.NodeOf(refKey) is { Kind: PowerNodeKind.Consumer, Powered: false }
                or { Kind: PowerNodeKind.Switch, SwitchOn: false })
                return false;
            return true;
        };
    }

    private static void ClearSessionServices(LiveStateStore store)
    {
        store.WorldQuery = null;
        store.IsScenePlaying = null;
        store.IsInScene = null;
        store.HasMagicEffect = null;
        store.IsHostileToActor = null;
        store.IsInCombat = null;
        store.IsSneaking = null;
        store.IsBleedingOut = null;
        store.HasPerk = null;
        store.IsItemEquipped = null;
        store.WornHasKeyword = null;
        store.AliasLocation = null;
        store.WorkshopResourceDamage = null;
        store.CanProduceForWorkshop = null;
    }

    internal bool? Start(GameSession session, QuestStartupActions actions, out string? refusal)
    {
        refusal = null;
        if (_starting is null)
        {
            _ui.Attach(session);
            actions.PrepareNewGameOverlays();
            Bind(session);
            PapyrusSessionLoader.MarkQuestsPending();
        }
        try
        {
            var result = Advance(session, actions);
            if (result is null) return null;
            return Finish(result, out refusal);
        }
        catch (QuestCleanupException error)
        {
            FailCleanup(session, error, actions);
            return false;
        }
        catch (Exception error)
        {
            PapyrusSessionLoader.MarkQuestsFailed(error);
            throw;
        }
    }

    private QuestStartupResult? Advance(GameSession session, QuestStartupActions actions)
    {
        if (_starting is null)
        {
            session.QuestStages.LogEntrySelector = (quest, stage) => PapyrusSessionLoader.SelectLogEntry(session, actions.AliasRef, quest, stage);
            session.QuestStages.StageRules = quest => GameLoader.TryParseKey(quest, out var key)
                && PlayRecordAccess.TryReadRecords(records => StoryQuestRules.StageRules(RecordEnvironmentAdapter.Of(records.Environment), key), out var rules,
                    ex => GD.PushWarning($"[Papyrus] quest stage rules read failed for {quest}: {ex.Message}")) ? rules : null;
            session.BindQuestNatives(PapyrusSessionLoader.QuestOwners(session));
            actions.AdoptQuestNatives();
            _starting = session.StartNewGameSteps().GetEnumerator();
        }
        var began = System.Diagnostics.Stopwatch.GetTimestamp();
        QuestStartupResult? result = null;
        while (_starting.MoveNext())
        {
            result = _starting.Current;
            if (result is null && System.Diagnostics.Stopwatch.GetElapsedTime(began) >= actions.Slice) return null;
        }
        if (result is null) throw new InvalidOperationException("quest startup ended without a result");
        return result;
    }

    private void FailCleanup(GameSession session, QuestCleanupException error, QuestStartupActions actions)
    {
        PapyrusSessionLoader.MarkQuestsFailed(error);
        PapyrusSessionLoader.MarkVmFailed(error);
        Release();
        actions.OnQuestCleanupFailed(error);
        _ui.DetachOnFailure(session);
    }

    private static bool Finish(QuestStartupResult result, out string? refusal)
    {
        if (result.Reasons.Count == 0)
        {
            PapyrusSessionLoader.MarkQuestsReady();
            refusal = null;
            return true;
        }
        refusal = string.Join("; ", result.Reasons);
        PapyrusSessionLoader.MarkQuestsFailed(new InvalidOperationException(refusal));
        GD.PrintErr($"[Papyrus] quest startup blocked {result.Blocked.Count} quest(s), {result.Started} started: {refusal}");
        return true;
    }
}
