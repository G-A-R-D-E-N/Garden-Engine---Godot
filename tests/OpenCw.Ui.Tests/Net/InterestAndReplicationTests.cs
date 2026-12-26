using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenCommonwealth.Core;
using OpenCommonwealth.Net.Interest;
using OpenCommonwealth.Net.Replication;
using Xunit;

namespace OpenCommonwealth.Net.Tests;

public sealed class InterestAndReplicationTests
{
    [Fact]
    public void MultiCellAoiIsolatesInteriorsAndExteriorsAndAppliesDistanceTiersAndMtuBudget()
    {
        var manager = new InterestManager(new InterestConfig(
            ExteriorGridRadius: 2,
            HighTierDistanceMeters: 50.0,
            MediumTierDistanceMeters: 150.0,
            HighTierIntervalTicks: 1,
            MediumTierIntervalTicks: 2,
            LowTierIntervalTicks: 6,
            MtuPayloadBudgetBytes: 248,
            SnapshotHeaderReserveBytes: 48));

        var peerExt = new PeerId(2u);
        var peerIntA = new PeerId(3u);

        manager.UpdatePlayer(new PlayerInterestState(peerExt, "Commonwealth", null, 0, 0, new EngineVector3(0, 0, 0)));
        manager.UpdatePlayer(new PlayerInterestState(peerIntA, "Commonwealth", "Vault111Int", 0, 0, new EngineVector3(0, 0, 0)));

        manager.UpsertEntity(new TrackedNetEntity(1u, "ext:near", "Commonwealth", null, 0, 0, new EngineVector3(20, 0, 0), 1, Priority: 2.0f, EstimatedBytes: 60));
        manager.UpsertEntity(new TrackedNetEntity(2u, "ext:mid", "Commonwealth", null, 1, 0, new EngineVector3(100, 0, 0), 1, Priority: 1.0f, EstimatedBytes: 60));
        manager.UpsertEntity(new TrackedNetEntity(3u, "ext:far", "Commonwealth", null, 2, 0, new EngineVector3(240, 0, 0), 1, Priority: 1.0f, EstimatedBytes: 60));
        manager.UpsertEntity(new TrackedNetEntity(4u, "ext:oob", "Commonwealth", null, 5, 0, new EngineVector3(600, 0, 0), 1, Priority: 1.0f, EstimatedBytes: 60));
        manager.UpsertEntity(new TrackedNetEntity(5u, "int:a", "Commonwealth", "Vault111Int", 0, 0, new EngineVector3(5, 0, 0), 1, Priority: 1.0f, EstimatedBytes: 60));
        manager.UpsertEntity(new TrackedNetEntity(6u, "int:b", "Commonwealth", "SanctuaryRootCellar", 0, 0, new EngineVector3(5, 0, 0), 1, Priority: 1.0f, EstimatedBytes: 60));

        var extDiff = manager.ComputeAoiDiff(peerExt);
        Assert.Equal(new uint[] { 1u, 2u, 3u }, extDiff.EnteredEntityIds);
        Assert.Empty(extDiff.ExitedEntityIds);

        var intDiff = manager.ComputeAoiDiff(peerIntA);
        Assert.Equal(new uint[] { 5u }, intDiff.EnteredEntityIds);

        Assert.Equal(InterestTier.High, manager.ComputeTier(20.0));
        Assert.Equal(InterestTier.Medium, manager.ComputeTier(100.0));
        Assert.Equal(InterestTier.Low, manager.ComputeTier(240.0));

        manager.UpsertEntity(new TrackedNetEntity(7u, "ext:extra1", "Commonwealth", null, 0, 0, new EngineVector3(10, 0, 0), 1, Priority: 3.0f, EstimatedBytes: 80));
        manager.UpsertEntity(new TrackedNetEntity(8u, "ext:extra2", "Commonwealth", null, 0, 0, new EngineVector3(15, 0, 0), 1, Priority: 2.5f, EstimatedBytes: 80));
        manager.ComputeAoiDiff(peerExt);

        var tick1 = manager.SelectEntitiesForSnapshot(peerExt, currentTick: 1UL);
        Assert.True(tick1.EstimatedBytesUsed <= 200);
        Assert.True(tick1.DeferredEntityCount > 0);
        Assert.Contains(7u, tick1.SelectedEntityIds);

        var tick2 = manager.SelectEntitiesForSnapshot(peerExt, currentTick: 2UL);
        Assert.True(tick2.EstimatedBytesUsed <= 200);
        Assert.Contains(1u, tick2.SelectedEntityIds);

        manager.UpdatePlayer(new PlayerInterestState(peerExt, "Commonwealth", "Vault111Int", 0, 0, new EngineVector3(0, 0, 0)));
        var transitioned = manager.ComputeAoiDiff(peerExt);
        Assert.Equal(new uint[] { 5u }, transitioned.EnteredEntityIds);
        Assert.Equal(new uint[] { 1u, 2u, 3u, 7u, 8u }, transitioned.ExitedEntityIds);
    }

    [Fact]
    public void ReplicatedEngineServicesCapturesMutationsIntoJournal()
    {
        var backing = new StubEngineServices();
        var journal = new ReplicationJournal();
        journal.AdvanceTick(42UL);
        var replicated = new ReplicatedEngineServices(backing, journal);

        Assert.True(replicated.WorldMutation.SetDoorLocked("door:01", true, true));
        Assert.True(replicated.WorldMutation.SetOpenState("door:01", false, false));
        Assert.True(replicated.WorldMutation.SetGlobalValue("GameHour", 14.5));
        Assert.True(replicated.ActorState.DamageActorValue("npc:01", "Health", 25.0));
        Assert.True(replicated.ActorState.KillActor("npc:01", "000014:Fallout4.esm"));
        Assert.True(replicated.ActorPresentation.SendAnimationEvent("npc:01", "WeaponFire"));
        Assert.True(replicated.Factions.AddToFaction("npc:02", "faction:minutemen"));
        Assert.True(replicated.Inventory.AddItem("000014:Fallout4.esm", "item:stimpak", 3));
        Assert.True(replicated.QuestScenes.SetQuestStage("MQ101", 30));
        var soundHandle = replicated.AudioVisual.PlaySound("sfx:pipboy", "000014:Fallout4.esm");
        Assert.True(soundHandle.IsValid);
        replicated.UiMenus.ShowNotification("Quest Updated");

        var batch = journal.FlushBatch();
        Assert.Equal(42UL, batch.Tick);
        Assert.Equal(11, batch.Entries.Count);
        Assert.Equal(0, journal.PendingCount);
        Assert.Contains(batch.Entries, static e => e.Kind == ReplicationDeltaKind.DoorLock && e.TargetKey == "door:01" && e.BoolValue);
        Assert.Contains(batch.Entries, static e => e.Kind == ReplicationDeltaKind.WorldGlobal && e.TargetKey == "GameHour" && Math.Abs(e.NumericValue - 14.5) < 1e-6);
        Assert.Contains(batch.Entries, static e => e.Kind == ReplicationDeltaKind.ActorKilled && e.TargetKey == "npc:01");
        Assert.Contains(batch.Entries, static e => e.Kind == ReplicationDeltaKind.InventoryAdd && e.SecondaryKey == "item:stimpak");
        Assert.Contains(batch.Entries, static e => e.Kind == ReplicationDeltaKind.QuestStage && e.TargetKey == "MQ101" && Math.Abs(e.NumericValue - 30.0) < 1e-6);
        Assert.Contains(batch.Entries, static e => e.Kind == ReplicationDeltaKind.UiNotification && e.StringValue == "Quest Updated");

        Assert.True(replicated.TryGetService(EngineServiceSlot.WorldMutation, out var resolvedWorld));
        Assert.Same(replicated.WorldMutation, resolvedWorld);
    }

    [Fact]
    public async Task AsyncLocalPlayerContextScopeIsolatesConcurrentAsyncFlows()
    {
        var scope = new AsyncLocalPlayerContextScope();
        Assert.Equal(PlayerId.Primary, scope.ActivePlayerId);
        Assert.Equal(AsyncLocalPlayerContextScope.DefaultPrimaryPlayerRefKey, scope.ActivePlayerRefKey);

        using var barrier = new SemaphoreSlim(0, 4);
        var tasks = new Task<bool>[4];
        for (var i = 0; i < 4; i++)
        {
            var id = new PlayerId((uint)(i + 2));
            var refKey = $"player:{id.Value}";
            tasks[i] = Task.Run(async () =>
            {
                using (scope.Push(id, refKey))
                {
                    await Task.Yield();
                    if (scope.ActivePlayerId != id || scope.ActivePlayerRefKey != refKey)
                    {
                        return false;
                    }

                    using (scope.Push(new PlayerId(99u), "player:99"))
                    {
                        await Task.Delay(5);
                        if (scope.ActivePlayerId != new PlayerId(99u) || scope.ActivePlayerRefKey != "player:99")
                        {
                            return false;
                        }
                    }

                    return scope.ActivePlayerId == id && scope.ActivePlayerRefKey == refKey;
                }
            });
        }

        var results = await Task.WhenAll(tasks);
        Assert.All(results, Assert.True);
        Assert.Equal(PlayerId.Primary, scope.ActivePlayerId);

        var outer = scope.Push(new PlayerId(2u), "player:2");
        var inner = scope.Push(new PlayerId(3u), "player:3");
        outer.Dispose();
        outer.Dispose();
        Assert.Equal(new PlayerId(3u), scope.ActivePlayerId);
        inner.Dispose();
        Assert.Equal(PlayerId.Primary, scope.ActivePlayerId);
    }

    [Fact]
    public void ClientInputHistoryBufferReconcilesToleranceReplayAndHardSnap()
    {
        var buffer = new ClientInputHistoryBuffer();

        for (uint seq = 1u; seq <= 5u; seq++)
        {
            buffer.Record(new PredictedInputSample(
                Sequence: seq,
                Tick: seq,
                MoveX: 1.0f,
                MoveY: 0.0f,
                YawRad: 0.0,
                PitchRad: 0.0,
                ButtonsMask: 0u,
                DeltaSeconds: 0.1f,
                PredictedPosition: new EngineVector3(seq * 1.0, 0.0, 0.0),
                PredictedVelocity: new EngineVector3(10.0, 0.0, 0.0)));
        }

        var withinTol = buffer.Reconcile(2u, new EngineVector3(2.05, 0.0, 0.0));
        Assert.False(withinTol.NeedsCorrection);
        Assert.False(withinTol.HardSnap);
        Assert.Equal(3, withinTol.UnacknowledgedInputs.Count);

        var repeatedAck = buffer.Reconcile(2u, new EngineVector3(2.05, 0.0, 0.0));
        Assert.False(repeatedAck.NeedsCorrection);
        Assert.False(repeatedAck.HardSnap);

        var replayResult = buffer.Reconcile(
            3u,
            new EngineVector3(3.5, 0.0, 0.0),
            static (pos, input) => new EngineVector3(pos.X + (input.MoveX * 1.0), pos.Y, pos.Z));
        Assert.True(replayResult.NeedsCorrection);
        Assert.False(replayResult.HardSnap);
        Assert.Equal(2, replayResult.UnacknowledgedInputs.Count);
        Assert.True(Math.Abs(replayResult.CorrectedPosition.X - 5.5) < 1e-6);

        var hardSnap = buffer.Reconcile(4u, new EngineVector3(20.0, 0.0, 0.0));
        Assert.True(hardSnap.NeedsCorrection);
        Assert.True(hardSnap.HardSnap);
        Assert.Equal(20.0, hardSnap.CorrectedPosition.X);
    }

    [Fact]
    public void EntityInterpolationBufferSmoothsTransformsAnglesAndExtrapolation()
    {
        var buffer = new EntityInterpolationBuffer(renderDelaySeconds: 0.100, maxExtrapolationSeconds: 0.250);
        buffer.PushSample(new EntityTransformSample(1.0, new EngineVector3(0, 0, 0), Math.PI - 0.1, 0.0, 1, 2.0f));
        buffer.PushSample(new EntityTransformSample(1.2, new EngineVector3(10, 0, 0), -Math.PI + 0.1, 0.4, 2, 4.0f));

        Assert.True(buffer.TrySample(1.2, out var mid));
        Assert.False(mid.IsExtrapolated);
        Assert.True(Math.Abs(mid.Position.X - 5.0) < 1e-6);
        Assert.True(Math.Abs(mid.SpeedMps - 3.0f) < 1e-4f);
        Assert.True(Math.Abs(Math.Abs(mid.YawRad) - Math.PI) < 0.05);

        Assert.True(buffer.TrySample(1.4, out var extrap));
        Assert.True(extrap.IsExtrapolated);
        Assert.True(extrap.Position.X > 10.0);
    }

    [Fact]
    public async Task AtomicContainerTxGuardPreventsItemDuplicationUnderSameTickRace()
    {
        var guard = new AtomicContainerTxGuard();
        const string containerKey = "chest:sanctuary_01";
        const string itemKey = "item:fusion_core";

        for (var trial = 0; trial < 20; trial++)
        {
            guard.Reset();
            var stock = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                [containerKey] = 1,
                ["player:2"] = 0,
                ["player:3"] = 0,
            };
            var stockGate = new object();

            int GetCount(string container, string item)
            {
                _ = item;
                lock (stockGate)
                {
                    return stock.TryGetValue(container, out var count) ? count : 0;
                }
            }

            bool Transfer(string src, string dst, string item, int count)
            {
                _ = item;
                lock (stockGate)
                {
                    if (!stock.TryGetValue(src, out var avail) || avail < count)
                    {
                        return false;
                    }
                    stock[src] = avail - count;
                    stock[dst] = (stock.TryGetValue(dst, out var existing) ? existing : 0) + count;
                    return true;
                }
            }

            var expectedRev = guard.GetRevision(containerKey);
            var reqA = new ContainerTxRequest(100u + (uint)trial, new PeerId(2u), new PlayerId(2u), containerKey, "player:2", itemKey, 1, expectedRev);
            var reqB = new ContainerTxRequest(200u + (uint)trial, new PeerId(3u), new PlayerId(3u), containerKey, "player:3", itemKey, 1, expectedRev);

            using var startGate = new ManualResetEventSlim(false);
            var taskA = Task.Run(() =>
            {
                startGate.Wait();
                return guard.ExecuteTransfer(reqA, GetCount, Transfer);
            });
            var taskB = Task.Run(() =>
            {
                startGate.Wait();
                return guard.ExecuteTransfer(reqB, GetCount, Transfer);
            });
            startGate.Set();

            var outcomes = await Task.WhenAll(taskA, taskB);
            Assert.Equal(1, outcomes.Count(static o => o.Outcome == ContainerTxOutcome.Succeeded));
            Assert.Equal(1, outcomes.Count(static o => o.Outcome == ContainerTxOutcome.RevisionConflict));
            Assert.Equal(0, stock[containerKey]);
            Assert.Equal(1, stock["player:2"] + stock["player:3"]);
        }
    }

    private sealed class StubEngineServices : IEngineServices
    {
        public IWorldQueryService WorldQuery { get; } = new StubWorldQuery();
        public IWorldMutationService WorldMutation { get; } = new StubWorldMutation();
        public IActorStateService ActorState { get; } = new StubActorState();
        public IActorPresentationService ActorPresentation { get; } = new StubActorPresentation();
        public IFactionService Factions { get; } = new StubFactions();
        public IInputLayerService InputLayers { get; } = new StubInputLayers();
        public IInventoryService Inventory { get; } = new StubInventory();
        public IQuestSceneService QuestScenes { get; } = new StubQuestScenes();
        public IAudioVisualService AudioVisual { get; } = new StubAudioVisual();
        public IUiMenuService UiMenus { get; } = new StubUiMenus();

        public bool TryGetService(EngineServiceSlot slot, out object? service)
        {
            service = slot switch
            {
                EngineServiceSlot.WorldQuery => WorldQuery,
                EngineServiceSlot.WorldMutation => WorldMutation,
                EngineServiceSlot.ActorState => ActorState,
                EngineServiceSlot.ActorPresentation => ActorPresentation,
                EngineServiceSlot.Faction => Factions,
                EngineServiceSlot.InputLayer => InputLayers,
                EngineServiceSlot.Inventory => Inventory,
                EngineServiceSlot.QuestScene => QuestScenes,
                EngineServiceSlot.AudioVisual => AudioVisual,
                EngineServiceSlot.UiMenu => UiMenus,
                _ => null,
            };
            return service is not null;
        }
    }

    private sealed class StubWorldQuery : IWorldQueryService
    {
        public bool CellExists(string cellKey) => true;
        public string? GetCurrentCellKey() => "Sanctuary";
        public string? GetCurrentWorldspaceKey() => "Commonwealth";
        public bool TryGetReferencePosition(string refKey, out EngineVector3 position) { position = EngineVector3.Zero; return true; }
        public bool TryGetReferenceTransform(string refKey, out EngineTransform transform) { transform = EngineTransform.Identity; return true; }
        public bool IsReferenceEnabled(string refKey) => true;
        public bool IsReferenceLoaded(string refKey) => true;
        public bool IsDoorLocked(string doorRefKey) => false;
        public int GetLockLevel(string doorRefKey) => 0;
        public bool HasDirectLineOfSight(string sourceRefKey, string targetRefKey) => true;
        public double GetDistance(string fromRefKey, string toRefKey) => 1.0;
        public bool IsPluginInstalled(string pluginName) => true;
        public double GetGlobalValue(string globalKey) => 0.0;
        public IReadOnlyList<string> FindReferencesInCell(string cellKey, string? baseFilterKey = null) => Array.Empty<string>();
    }

    private sealed class StubWorldMutation : IWorldMutationService
    {
        public bool SetReferenceEnabled(string refKey, bool enabled, bool fadeIn) => true;
        public bool MoveReferenceTo(string refKey, string targetRefKey, EngineVector3 offset, bool matchRotation) => true;
        public bool MoveReferenceToPosition(string refKey, string cellKey, EngineTransform transform) => true;
        public string? PlaceAtReference(string anchorRefKey, string formKey, int count, bool forcePersist, bool initiallyDisabled) => "placed:1";
        public bool DeleteReference(string refKey) => true;
        public bool SetDoorLocked(string doorRefKey, bool locked, bool isLockOperation) => true;
        public bool SetLockLevel(string doorRefKey, int lockLevel) => true;
        public bool SetOpenState(string refKey, bool open, bool immediate) => true;
        public bool SetActivateTextOverride(string refKey, string? text) => true;
        public bool SetGlobalValue(string globalKey, double value) => true;
        public void PreloadTargetArea(string refKey) { }
        public bool ActivateReference(string targetRefKey, string? activatorRefKey, bool defaultProcessingOnly) => true;
    }

    private sealed class StubActorState : IActorStateService
    {
        public bool IsActorAlive(string actorRefKey) => true;
        public bool IsActorDead(string actorRefKey) => false;
        public bool TryGetActorDead(string actorRefKey, out bool dead) { dead = false; return true; }
        public bool IsActorUnconscious(string actorRefKey) => false;
        public bool IsActorBleedingOut(string actorRefKey) => false;
        public bool IsActorInCombat(string actorRefKey) => false;
        public bool IsActorSneaking(string actorRefKey) => false;
        public bool IsActorTalking(string actorRefKey) => false;
        public bool TryGetActorValue(string actorRefKey, string valueName, out ActorValueEntry entry) { entry = default; return false; }
        public bool SetActorValue(string actorRefKey, string valueName, double value) => true;
        public bool ModifyActorValue(string actorRefKey, string valueName, ActorValueModifierKind modifier, double delta) => true;
        public bool DamageActorValue(string actorRefKey, string valueName, double delta) => true;
        public bool RestoreActorValue(string actorRefKey, string valueName, double delta) => true;
        public bool EvaluatePackages(string actorRefKey) => true;
        public bool KillActor(string actorRefKey, string? killerRefKey = null) => true;
        public bool ResurrectActor(string actorRefKey) => true;
        public bool SetPlayerAiDriven(bool aiDriven) => true;
        public int GetDifficulty() => 2;
    }

    private sealed class StubActorPresentation : IActorPresentationService
    {
        public bool PlayIdleAnimation(string actorRefKey, string idleKey) => true;
        public bool PlayGamebryoAnimation(string refKey, string animName, bool backwards = false) => true;
        public bool SendAnimationEvent(string refKey, string eventName) => true;
        public bool SetLookAtTarget(string actorRefKey, string? targetRefKey, bool pathingLookAt) => true;
        public bool ClearLookAtTarget(string actorRefKey) => true;
        public bool SetHeadTrackingEnabled(string actorRefKey, bool enabled) => true;
        public bool SetExpressionOverride(string actorRefKey, int moodIndex, double strength) => true;
        public bool ClearExpressionOverride(string actorRefKey) => true;
        public bool AttachHeadPart(string actorRefKey, string headPartKey) => true;
        public bool UpdateBodyPreset(string actorRefKey, string presetJson) => true;
    }

    private sealed class StubFactions : IFactionService
    {
        public bool IsInFaction(string actorRefKey, string factionKey) => false;
        public int GetFactionRank(string actorRefKey, string factionKey) => -1;
        public bool TryGetFactionRank(string actorRefKey, string factionKey, out int rank) { rank = -1; return false; }
        public bool TryGetCrimeFaction(string actorRefKey, out string? factionKey) { factionKey = null; return false; }
        public bool SetCrimeFaction(string actorRefKey, string? factionKey) => true;
        public bool SetFactionRank(string actorRefKey, string factionKey, int rank) => true;
        public bool AddToFaction(string actorRefKey, string factionKey) => true;
        public bool RemoveFromFaction(string actorRefKey, string factionKey) => true;
        public bool AreFactionsAllies(string factionAKey, string factionBKey) => false;
        public bool AreFactionsEnemies(string factionAKey, string factionBKey) => false;
        public bool SetFactionAlly(string factionAKey, string factionBKey, bool oneWay = false) => true;
        public bool SetFactionEnemy(string factionAKey, string factionBKey, bool oneWay = false) => true;
        public int GetCrimeGold(string factionKey, bool violent = false) => 0;
        public bool ModifyCrimeGold(string factionKey, int delta, bool violent = false) => true;
    }

    private sealed class StubInputLayers : IInputLayerService
    {
        public int CreateLayer(InputLayerFlags disabledFlags, string ownerTag) => 1;
        public bool ReleaseLayer(int layerId) => true;
        public bool SetLayerFlags(int layerId, InputLayerFlags disabledFlags) => true;
        public bool IsControlEnabled(InputLayerFlags control) => true;
        public InputLayerFlags GetEffectiveDisabledFlags() => InputLayerFlags.None;
        public bool SetCameraSwitchEnabled(int layerId, bool enabled) => true;
        public bool SetPlayerMovementEnabled(int layerId, bool enabled) => true;
        public bool SetFastTravelEnabled(bool enabled) => true;
        public bool IsFastTravelEnabled() => true;
        public void ClearAllLayers() { }
    }

    private sealed class StubInventory : IInventoryService
    {
        public int GetItemCount(string containerRefKey, string itemKey) => 0;
        public bool AddItem(string containerRefKey, string itemKey, int count, bool silent = false) => true;
        public bool RemoveItem(string containerRefKey, string itemKey, int count, bool silent = false, string? targetContainerRefKey = null) => true;
        public bool RemoveAllItems(string containerRefKey, string? targetContainerRefKey = null, bool keepOwnership = false) => true;
        public bool EquipItem(string actorRefKey, string itemKey, bool preventRemoval = false, bool silent = false) => true;
        public bool UnequipItem(string actorRefKey, string itemKey, bool preventEquip = false, bool silent = false) => true;
        public bool IsItemEquipped(string actorRefKey, string itemKey) => false;
        public IReadOnlyList<InventoryItemEntry> GetInventoryItems(string containerRefKey) => Array.Empty<InventoryItemEntry>();
        public double GetTotalWeight(string containerRefKey) => 0.0;
        public bool HasKeywordInInventory(string containerRefKey, string keywordKey) => false;
    }

    private sealed class StubQuestScenes : IQuestSceneService
    {
        public bool IsQuestRunning(string questKey) => true;
        public bool IsQuestCompleted(string questKey) => false;
        public bool IsQuestStopped(string questKey) => false;
        public int GetQuestStage(string questKey) => 0;
        public bool IsQuestStageDone(string questKey, int stage) => false;
        public bool StartQuest(string questKey) => true;
        public bool StopQuest(string questKey) => true;
        public bool CompleteQuest(string questKey) => true;
        public bool SetQuestStage(string questKey, int stage) => true;
        public bool SetObjectiveDisplayed(string questKey, int objectiveIndex, bool displayed, bool force = false) => true;
        public bool SetObjectiveCompleted(string questKey, int objectiveIndex, bool completed) => true;
        public bool ForceAliasToReference(string questKey, string aliasName, string refKey) => true;
        public bool ClearAlias(string questKey, string aliasName) => true;
        public bool StartScene(string sceneKey) => true;
        public bool StopScene(string sceneKey) => true;
        public bool IsScenePlaying(string sceneKey) => false;
        public QuestStageStatus GetQuestStatus(string questKey) => new(questKey, 0, true, false, false);
    }

    private sealed class StubAudioVisual : IAudioVisualService
    {
        private long _next = 1L;
        public AudioPlayHandle PlaySound(string soundKey, string? sourceRefKey = null) => new(_next++);
        public bool StopSound(AudioPlayHandle handle) => true;
        public bool SetMusicTypeActive(string musicTypeKey, bool active) => true;
        public bool SetRadioStationActive(string radioRefKey, bool active) => true;
        public bool IsRadioStationActive(string radioRefKey) => false;
        public bool ApplyImageSpaceModifier(string imodKey, double strength = 1.0, double crossFadeSeconds = 0.0) => true;
        public bool PopImageSpaceModifier(string imodKey, string? targetImodKey = null, double crossFadeSeconds = 0.0) => true;
        public bool RemoveImageSpaceModifier(string imodKey) => true;
        public bool RemoveCrossFadeImageSpaceModifiers(double fadeSeconds = 1.0) => true;
        public bool TriggerScreenFade(bool fadeOut, double durationSeconds, uint colorRgba = 0x000000FF) => true;
    }

    private sealed class StubUiMenus : IUiMenuService
    {
        public bool IsInMenuMode() => false;
        public bool IsMenuOpen(string menuName) => false;
        public bool OpenMenu(string menuName) => true;
        public bool CloseMenu(string menuName) => true;
        public MenuModalMode GetActiveModalMode() => MenuModalMode.None;
        public void ShowNotification(string text) { }
        public void ShowMessageBox(string text) { }
        public void ShowInteractiveMessage(string text, Action<int> onAnswered, CancellationToken cancellationToken = default) { }
        public void ShowTerminalText(string text) { }
        public EngineValue GetMenuValue(string menuName, string memberPath) => EngineValue.None;
        public void SetMenuValue(string menuName, string memberPath, EngineValue value) { }
        public EngineValue InvokeMenuMember(string menuName, string memberPath, IReadOnlyList<EngineValue> arguments) => EngineValue.None;
    }
}
