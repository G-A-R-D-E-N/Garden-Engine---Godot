using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Net.Session;
using OpenCommonwealth.Services.Session;
using Xunit;

namespace OpenCommonwealth.Net.Tests;

public sealed class SessionManagersTests
{
    [Fact]
    public void DialogueLockManagerEnforcesSingleDriverSpectatorsReleaseAndExpiry()
    {
        var manager = new DialogueLockManager();
        var p1 = new PlayerId(1u);
        var p2 = new PlayerId(2u);
        var p3 = new PlayerId(3u);

        Assert.True(manager.TryAcquire("npc:codsworth", p1, 10.0, out var driver1));
        Assert.Equal(p1, driver1);
        Assert.True(manager.IsLocked("NPC:CODSWORTH"));
        Assert.Equal(1, manager.ActiveLockCount);

        Assert.False(manager.TryAcquire("npc:codsworth", p2, 12.0, out var blocker));
        Assert.Equal(p1, blocker);

        Assert.True(manager.TryAcquire("npc:codsworth", p1, 15.0, out var renewed));
        Assert.Equal(p1, renewed);

        manager.UpdateSpectators("npc:codsworth", new[] { p1, p2, p3, p2, PlayerId.None });
        var spectators = manager.GetSpectators("npc:codsworth");
        Assert.Equal(2, spectators.Count);
        Assert.Contains(p2, spectators);
        Assert.Contains(p3, spectators);
        Assert.DoesNotContain(p1, spectators);

        Assert.False(manager.Release("npc:codsworth", p2));
        Assert.True(manager.Touch("npc:codsworth", p1, 50.0));
        Assert.Empty(manager.ExpireStaleLocks(100.0, timeoutSeconds: 120.0));

        var expired = manager.ExpireStaleLocks(175.0, timeoutSeconds: 120.0);
        Assert.Single(expired);
        Assert.Equal("npc:codsworth", expired[0].NpcRefKey);
        Assert.Equal(p1, expired[0].Driver);
        Assert.Equal(0, manager.ActiveLockCount);

        Assert.True(manager.TryAcquire("npc:preston", p2, 200.0, out _));
        Assert.True(manager.TryAcquire("npc:piper", p2, 200.0, out _));
        var released = manager.ReleaseAllForPlayer(p2);
        Assert.Equal(2, released.Count);
        Assert.Equal(0, manager.ActiveLockCount);
    }

    [Fact]
    public void CombatLagCompensatorRewindsClampsAndValidatesCapsuleRayHits()
    {
        var compensator = new CombatLagCompensator(historyWindowMs: 250.0, maxRewindMs: 200.0);
        compensator.RecordPose("npc:raider", 1000.0, new EngineVector3(0.0, 0.0, 0.0), 0.0, 0.4, 1.8);
        compensator.RecordPose("npc:raider", 1100.0, new EngineVector3(10.0, 0.0, 0.0), 0.5, 0.4, 1.8);
        compensator.RecordPose("npc:raider", 1200.0, new EngineVector3(20.0, 0.0, 0.0), 1.0, 0.4, 1.8);

        Assert.Equal(1, compensator.TrackedActorCount);

        Assert.True(compensator.TryRewindPose("npc:raider", 1150.0, 1200.0, out var midPose));
        Assert.True(Math.Abs(midPose.Position.X - 15.0) < 1e-6);
        Assert.True(Math.Abs(midPose.YawRad - 0.75) < 1e-6);

        Assert.True(compensator.TryRewindPose("npc:raider", 800.0, 1200.0, out var clampedPose));
        Assert.True(Math.Abs(clampedPose.Position.X - 0.0) < 1e-6);

        var centerOrigin = new EngineVector3(15.0, 0.9, -10.0);
        var forwardDir = new EngineVector3(0.0, 0.0, 1.0);
        Assert.True(compensator.ValidateRayHit(centerOrigin, forwardDir, maxRange: 50.0, midPose, out var hitDist));
        Assert.True(Math.Abs(hitDist - 9.6) < 0.01);

        Assert.False(compensator.ValidateRayHit(centerOrigin, forwardDir, maxRange: 5.0, midPose, out _));

        var missOrigin = new EngineVector3(15.0, 3.0, -10.0);
        Assert.False(compensator.ValidateRayHit(missOrigin, forwardDir, maxRange: 50.0, midPose, out _));

        var headCapOrigin = new EngineVector3(15.0, 1.75, -10.0);
        Assert.True(compensator.ValidateRayHit(headCapOrigin, forwardDir, maxRange: 50.0, midPose, out var headDist));
        Assert.True(headDist > 9.0 && headDist < 10.1);

        compensator.PruneOlderThan(1300.0);
        Assert.Equal(0, compensator.TrackedActorCount);
    }

    [Fact]
    public void CoOpQuestProgressLedgerPersistsAndCarriesOverToGuestAndVitalsDeriveFromStats()
    {
        var vitalsLow = PlayerProfileState.CreateVitalsForStats(endurance: 1.0, agility: 1.0, level: 1);
        var vitalsHigh = PlayerProfileState.CreateVitalsForStats(endurance: 8.0, agility: 9.0, level: 10);
        Assert.True(vitalsHigh.MaxHealth > vitalsLow.MaxHealth);
        Assert.True(vitalsHigh.MaxActionPoints > vitalsLow.MaxActionPoints);

        var world = SessionWorldContext.CreateIsolated(SessionRole.ListenHost);
        var host = world.PrimaryPlayer;
        var guest = world.GetOrAddPlayer(new PlayerId(2u), "gog:guest_42", "GuestNora", endurance: 6.0, agility: 7.0, level: 5);

        Assert.True(world.AllowGuestsAdvanceMainQuest);
        Assert.True(world.SyncQuestProgressToGuests);
        var updated = world.RecordSharedQuestProgress("0001CC2A:Fallout4.esm", stage: 40, completedObjective: 10);
        Assert.Equal(2, updated);
        Assert.Equal(40, host.CoOpQuestProgress.HighestStageByQuest["0001CC2A:Fallout4.esm"]);
        Assert.Equal(40, guest.CoOpQuestProgress.HighestStageByQuest["0001CC2A:Fallout4.esm"]);

        var sections = guest.CoOpQuestProgress.Sections();
        Assert.True(sections.ContainsKey(CoOpQuestProgressLedger.SectionName));
        var restored = new CoOpQuestProgressLedger();
        restored.Apply(sections);
        Assert.Equal(40, restored.HighestStageByQuest["0001CC2A:Fallout4.esm"]);

        var fakeQuests = new FakeQuestSceneService();
        var applied = restored.ApplyCatchUpTo(fakeQuests);
        Assert.True(applied >= 2);
        Assert.Equal(40, fakeQuests.GetQuestStage("0001CC2A:Fallout4.esm"));
        Assert.Contains(("0001CC2A:Fallout4.esm", 10), fakeQuests.CompletedObjectives);
    }

    private sealed class FakeQuestSceneService : IQuestSceneService
    {
        private readonly Dictionary<string, int> _stages = new(StringComparer.OrdinalIgnoreCase);

        public HashSet<(string QuestKey, int Objective)> CompletedObjectives { get; } = new();

        public bool IsQuestRunning(string questKey) => _stages.ContainsKey(questKey);
        public bool IsQuestCompleted(string questKey) => false;
        public bool IsQuestStopped(string questKey) => !_stages.ContainsKey(questKey);
        public int GetQuestStage(string questKey) => _stages.TryGetValue(questKey, out var stage) ? stage : 0;
        public bool IsQuestStageDone(string questKey, int stage) => GetQuestStage(questKey) >= stage;
        public bool StartQuest(string questKey) { _stages.TryAdd(questKey, 0); return true; }
        public bool StopQuest(string questKey) => true;
        public bool CompleteQuest(string questKey) => true;
        public bool SetQuestStage(string questKey, int stage) { _stages[questKey] = Math.Max(GetQuestStage(questKey), stage); return true; }
        public bool SetObjectiveDisplayed(string questKey, int objectiveIndex, bool displayed, bool force = false) => true;
        public bool SetObjectiveCompleted(string questKey, int objectiveIndex, bool completed)
        {
            if (completed) CompletedObjectives.Add((questKey, objectiveIndex));
            return true;
        }
        public bool ForceAliasToReference(string questKey, string aliasName, string refKey) => true;
        public bool ClearAlias(string questKey, string aliasName) => true;
        public bool StartScene(string sceneKey) => true;
        public bool StopScene(string sceneKey) => true;
        public bool IsScenePlaying(string sceneKey) => false;
        public QuestStageStatus GetQuestStatus(string questKey) => new(questKey, GetQuestStage(questKey), IsQuestRunning(questKey), false, false);
    }
}
