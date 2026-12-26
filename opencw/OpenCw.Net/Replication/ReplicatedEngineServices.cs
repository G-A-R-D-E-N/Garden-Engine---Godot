using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Core;
using OpenCommonwealth.Core.Cloth;

namespace OpenCommonwealth.Net.Replication;

public sealed class ReplicatedEngineServices : IEngineServices
{
    private readonly IEngineServices _inner;
    private readonly ReplicatedWorldMutationService _worldMutation;
    private readonly ReplicatedActorStateService _actorState;
    private readonly ReplicatedActorPresentationService _actorPresentation;
    private readonly ReplicatedFactionService _factions;
    private readonly ReplicatedInventoryService _inventory;
    private readonly ReplicatedQuestSceneService _questScenes;
    private readonly ReplicatedAudioVisualService _audioVisual;
    private readonly ReplicatedUiMenuService _uiMenus;

    public ReplicatedEngineServices(IEngineServices inner, ReplicationJournal journal)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(journal);
        _inner = inner;
        Journal = journal;
        _worldMutation = new ReplicatedWorldMutationService(inner.WorldMutation, journal);
        _actorState = new ReplicatedActorStateService(inner.ActorState, journal);
        _actorPresentation = new ReplicatedActorPresentationService(inner.ActorPresentation, journal);
        _factions = new ReplicatedFactionService(inner.Factions, journal);
        _inventory = new ReplicatedInventoryService(inner.Inventory, journal);
        _questScenes = new ReplicatedQuestSceneService(inner.QuestScenes, journal);
        _audioVisual = new ReplicatedAudioVisualService(inner.AudioVisual, journal);
        _uiMenus = new ReplicatedUiMenuService(inner.UiMenus, journal);
    }

    public ReplicationJournal Journal { get; }

    public IEngineServices Inner => _inner;

    public IWorldQueryService WorldQuery => _inner.WorldQuery;

    public IWorldMutationService WorldMutation => _worldMutation;

    public IActorStateService ActorState => _actorState;

    public IActorPresentationService ActorPresentation => _actorPresentation;

    public IFactionService Factions => _factions;

    public IInputLayerService InputLayers => _inner.InputLayers;

    public IInventoryService Inventory => _inventory;

    public IQuestSceneService QuestScenes => _questScenes;

    public IAudioVisualService AudioVisual => _audioVisual;

    public IUiMenuService UiMenus => _uiMenus;

    public ILeveledSpawnService? LeveledSpawns => _inner.LeveledSpawns;

    public IScriptHostStateService ScriptHostState => _inner.ScriptHostState;

    public IVolumetricLightingService VolumetricLighting => _inner.VolumetricLighting;

    public bool TryGetService(EngineServiceSlot slot, out object? service)
    {
        if (slot == EngineServiceSlot.WorldMutation)
        {
            service = _worldMutation;
            return true;
        }
        if (slot == EngineServiceSlot.ActorState)
        {
            service = _actorState;
            return true;
        }
        if (slot == EngineServiceSlot.ActorPresentation)
        {
            service = _actorPresentation;
            return true;
        }
        if (slot == EngineServiceSlot.Faction)
        {
            service = _factions;
            return true;
        }
        if (slot == EngineServiceSlot.Inventory)
        {
            service = _inventory;
            return true;
        }
        if (slot == EngineServiceSlot.QuestScene)
        {
            service = _questScenes;
            return true;
        }
        if (slot == EngineServiceSlot.AudioVisual)
        {
            service = _audioVisual;
            return true;
        }
        if (slot == EngineServiceSlot.UiMenu)
        {
            service = _uiMenus;
            return true;
        }
        return _inner.TryGetService(slot, out service);
    }
}

internal sealed class ReplicatedWorldMutationService : IWorldMutationService
{
    private readonly IWorldMutationService _inner;
    private readonly ReplicationJournal _journal;

    public ReplicatedWorldMutationService(IWorldMutationService inner, ReplicationJournal journal)
    {
        _inner = inner;
        _journal = journal;
    }

    public bool SetReferenceEnabled(string refKey, bool enabled, bool fadeIn)
    {
        var ok = _inner.SetReferenceEnabled(refKey, enabled, fadeIn);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.WorldEnabled, refKey, boolValue: enabled, numericValue: fadeIn ? 1.0 : 0.0);
        }
        return ok;
    }

    public bool MoveReferenceTo(string refKey, string targetRefKey, EngineVector3 offset, bool matchRotation)
    {
        var ok = _inner.MoveReferenceTo(refKey, targetRefKey, offset, matchRotation);
        if (ok)
        {
            var transform = new EngineTransform(offset, new EngineVector3(1, 0, 0), new EngineVector3(0, 1, 0), new EngineVector3(0, 0, 1));
            _journal.Record(ReplicationDeltaKind.WorldTransform, refKey, targetRefKey, boolValue: matchRotation, transformValue: transform);
        }
        return ok;
    }

    public bool MoveReferenceToPosition(string refKey, string cellKey, EngineTransform transform)
    {
        var ok = _inner.MoveReferenceToPosition(refKey, cellKey, transform);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.WorldTransform, refKey, cellKey, transformValue: transform);
        }
        return ok;
    }

    public string? PlaceAtReference(string anchorRefKey, string formKey, int count, bool forcePersist, bool initiallyDisabled)
    {
        var placed = _inner.PlaceAtReference(anchorRefKey, formKey, count, forcePersist, initiallyDisabled);
        if (!string.IsNullOrEmpty(placed))
        {
            _journal.Record(ReplicationDeltaKind.WorldPlaced, placed, formKey, numericValue: count, boolValue: !initiallyDisabled, stringValue: anchorRefKey);
        }
        return placed;
    }

    public bool DeleteReference(string refKey)
    {
        var ok = _inner.DeleteReference(refKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.WorldDeleted, refKey);
        }
        return ok;
    }

    public bool SetDoorLocked(string doorRefKey, bool locked, bool isLockOperation)
    {
        var ok = _inner.SetDoorLocked(doorRefKey, locked, isLockOperation);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.DoorLock, doorRefKey, boolValue: locked, numericValue: isLockOperation ? 1.0 : 0.0);
        }
        return ok;
    }

    public bool SetLockLevel(string doorRefKey, int lockLevel)
    {
        var ok = _inner.SetLockLevel(doorRefKey, lockLevel);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.DoorLockLevel, doorRefKey, numericValue: lockLevel);
        }
        return ok;
    }

    public bool MergeNamingRules(string targetKey, string sourceKey) => _inner.MergeNamingRules(targetKey, sourceKey);

    public bool SetOpenState(string refKey, bool open, bool immediate)
    {
        var ok = _inner.SetOpenState(refKey, open, immediate);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.DoorOpenState, refKey, boolValue: open, numericValue: immediate ? 1.0 : 0.0);
        }
        return ok;
    }

    public bool SetActivateTextOverride(string refKey, string? text)
    {
        var ok = _inner.SetActivateTextOverride(refKey, text);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.WorldActivate, refKey, "override", stringValue: text);
        }
        return ok;
    }

    public bool SetGlobalValue(string globalKey, double value)
    {
        var ok = _inner.SetGlobalValue(globalKey, value);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.WorldGlobal, globalKey, numericValue: value);
        }
        return ok;
    }

    public void PreloadTargetArea(string refKey) => _inner.PreloadTargetArea(refKey);

    public bool ActivateReference(string targetRefKey, string? activatorRefKey, bool defaultProcessingOnly)
    {
        var ok = _inner.ActivateReference(targetRefKey, activatorRefKey, defaultProcessingOnly);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.WorldActivate, targetRefKey, activatorRefKey ?? string.Empty, boolValue: defaultProcessingOnly);
        }
        return ok;
    }

    public bool SetActivationBlocked(string refKey, bool blocked, bool hideActivateText)
    {
        var ok = _inner.SetActivationBlocked(refKey, blocked, hideActivateText);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.WorldActivate, refKey, "blocked", boolValue: blocked, numericValue: hideActivateText ? 1.0 : 0.0);
        }
        return ok;
    }

    public bool SetNoFavorAllowed(string refKey, bool noFavorAllowed) => _inner.SetNoFavorAllowed(refKey, noFavorAllowed);

    public bool RequestFastTravel(string destinationRefKey) => _inner.RequestFastTravel(destinationRefKey);

    public bool AddMapMarkerToMap(string markerRefKey, bool allowFastTravel) => _inner.AddMapMarkerToMap(markerRefKey, allowFastTravel);

    public bool SetMapMarkerFastTravel(string markerRefKey, bool enabled) => _inner.SetMapMarkerFastTravel(markerRefKey, enabled);
}

internal sealed class ReplicatedActorStateService : IActorStateService
{
    private readonly IActorStateService _inner;
    private readonly ReplicationJournal _journal;

    public ReplicatedActorStateService(IActorStateService inner, ReplicationJournal journal)
    {
        _inner = inner;
        _journal = journal;
    }

    public bool IsActorAlive(string actorRefKey) => _inner.IsActorAlive(actorRefKey);

    public bool IsActorDead(string actorRefKey) => _inner.IsActorDead(actorRefKey);

    public bool TryGetActorDead(string actorRefKey, out bool dead) => _inner.TryGetActorDead(actorRefKey, out dead);

    public bool IsActorUnconscious(string actorRefKey) => _inner.IsActorUnconscious(actorRefKey);

    public bool IsActorBleedingOut(string actorRefKey) => _inner.IsActorBleedingOut(actorRefKey);

    public bool IsActorInCombat(string actorRefKey) => _inner.IsActorInCombat(actorRefKey);

    public bool IsActorSneaking(string actorRefKey) => _inner.IsActorSneaking(actorRefKey);

    public bool IsActorTalking(string actorRefKey) => _inner.IsActorTalking(actorRefKey);

    public bool TryGetActorValue(string actorRefKey, string valueName, out ActorValueEntry entry) => _inner.TryGetActorValue(actorRefKey, valueName, out entry);

    public bool TryGetLiveActorValue(string actorRefKey, string valueName, out ActorValueEntry entry) => _inner.TryGetLiveActorValue(actorRefKey, valueName, out entry);

    public bool SetActorValue(string actorRefKey, string valueName, double value)
    {
        var ok = _inner.SetActorValue(actorRefKey, valueName, value);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorValue, actorRefKey, valueName, numericValue: value, stringValue: "set");
        }
        return ok;
    }

    public bool SetActorValueBase(string actorRefKey, string valueName, double value)
    {
        var ok = _inner.SetActorValueBase(actorRefKey, valueName, value);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorValue, actorRefKey, valueName, numericValue: value, stringValue: "base");
        }
        return ok;
    }

    public bool ClearActorValueBase(string actorRefKey, string valueName)
    {
        var ok = _inner.ClearActorValueBase(actorRefKey, valueName);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorValue, actorRefKey, valueName, stringValue: "clear_base");
        }
        return ok;
    }

    public long ActorValueRevision(string actorRefKey, string valueName) => _inner.ActorValueRevision(actorRefKey, valueName);

    public bool ModifyActorValue(string actorRefKey, string valueName, ActorValueModifierKind modifier, double delta)
    {
        var ok = _inner.ModifyActorValue(actorRefKey, valueName, modifier, delta);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorValue, actorRefKey, valueName, numericValue: delta, stringValue: modifier.ToString());
        }
        return ok;
    }

    public bool DamageActorValue(string actorRefKey, string valueName, double delta)
    {
        var ok = _inner.DamageActorValue(actorRefKey, valueName, delta);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorValue, actorRefKey, valueName, numericValue: -delta, stringValue: "damage");
        }
        return ok;
    }

    public bool RestoreActorValue(string actorRefKey, string valueName, double delta)
    {
        var ok = _inner.RestoreActorValue(actorRefKey, valueName, delta);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorValue, actorRefKey, valueName, numericValue: delta, stringValue: "restore");
        }
        return ok;
    }

    public bool EvaluatePackages(string actorRefKey) => _inner.EvaluatePackages(actorRefKey);

    public bool MoveToPackageLocation(string actorRefKey) => _inner.MoveToPackageLocation(actorRefKey);

    public string? CurrentPackageOf(string actorRefKey) => _inner.CurrentPackageOf(actorRefKey);

    public bool KillActor(string actorRefKey, string? killerRefKey = null)
    {
        var ok = _inner.KillActor(actorRefKey, killerRefKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorKilled, actorRefKey, killerRefKey ?? string.Empty, boolValue: true);
        }
        return ok;
    }

    public bool ResurrectActor(string actorRefKey)
    {
        var ok = _inner.ResurrectActor(actorRefKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorResurrected, actorRefKey, boolValue: true);
        }
        return ok;
    }

    public bool SetPlayerAiDriven(bool aiDriven) => _inner.SetPlayerAiDriven(aiDriven);

    public int GetDifficulty() => _inner.GetDifficulty();

    public bool TrySetActorBaseFlag(string baseKey, int flag, bool value) => _inner.TrySetActorBaseFlag(baseKey, flag, value);

    public bool TryGetActorBaseFlag(string baseKey, int flag, out bool value) => _inner.TryGetActorBaseFlag(baseKey, flag, out value);

    public bool TryGetActorLevel(string actorRefKey, out int level) => _inner.TryGetActorLevel(actorRefKey, out level);

    public bool TryGetActorBaseSex(string baseKey, out int sex) => _inner.TryGetActorBaseSex(baseKey, out sex);

    public bool TryIsActorChild(string actorRefKey, out bool child) => _inner.TryIsActorChild(actorRefKey, out child);

    public bool TryGetActorMovement(string actorRefKey, int query, out bool value) => _inner.TryGetActorMovement(actorRefKey, query, out value);

    public bool TryKillActor(string actorRefKey, string? killerRefKey)
    {
        var ok = _inner.TryKillActor(actorRefKey, killerRefKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorKilled, actorRefKey, killerRefKey ?? string.Empty, boolValue: true);
        }
        return ok;
    }

    public bool TryResurrectActor(string actorRefKey)
    {
        var ok = _inner.TryResurrectActor(actorRefKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorResurrected, actorRefKey, boolValue: true);
        }
        return ok;
    }

    public bool TryGetActorInCombat(string actorRefKey, out bool inCombat) => _inner.TryGetActorInCombat(actorRefKey, out inCombat);

    public bool TryStartActorCombat(string actorRefKey, string targetRefKey)
    {
        var ok = _inner.TryStartActorCombat(actorRefKey, targetRefKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorStateFlag, actorRefKey, "combat", boolValue: true, stringValue: targetRefKey);
        }
        return ok;
    }

    public bool TryStopActorCombat(string actorRefKey)
    {
        var ok = _inner.TryStopActorCombat(actorRefKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorStateFlag, actorRefKey, "combat", boolValue: false);
        }
        return ok;
    }

    public bool TryStopCombatAgainstActor(string actorRefKey) => _inner.TryStopCombatAgainstActor(actorRefKey);

    public bool TryGetActorUnconscious(string actorRefKey, out bool unconscious) => _inner.TryGetActorUnconscious(actorRefKey, out unconscious);

    public bool TrySetActorUnconscious(string actorRefKey, bool unconscious, out bool changed)
    {
        var ok = _inner.TrySetActorUnconscious(actorRefKey, unconscious, out changed);
        if (ok && changed)
        {
            _journal.Record(ReplicationDeltaKind.ActorStateFlag, actorRefKey, "unconscious", boolValue: unconscious);
        }
        return ok;
    }

    public bool TryGetActorReaction(string actorRefKey, string otherRefKey, out int reaction) => _inner.TryGetActorReaction(actorRefKey, otherRefKey, out reaction);

    public void SetPlayerEnemyFaction(string factionKey, bool enemy)
    {
        _inner.SetPlayerEnemyFaction(factionKey, enemy);
        _journal.Record(ReplicationDeltaKind.FactionRelation, factionKey, "player_enemy", boolValue: enemy);
    }

    public bool IsPlayerEnemyFaction(string factionKey) => _inner.IsPlayerEnemyFaction(factionKey);

    public bool TryGetActorRace(string key, out string? race) => _inner.TryGetActorRace(key, out race);

    public bool TryGetActorLeveledBase(string actorRefKey, out string? baseKey) => _inner.TryGetActorLeveledBase(actorRefKey, out baseKey);

    public bool TryGetActorCombatTarget(string actorRefKey, out string? target) => _inner.TryGetActorCombatTarget(actorRefKey, out target);

    public IReadOnlyList<EngineRefHandle> ActorCombatTargets(string actorRefKey) => _inner.ActorCombatTargets(actorRefKey);

    public bool TryGetActorKiller(string actorRefKey, out string? killer) => _inner.TryGetActorKiller(actorRefKey, out killer);

    public string? ActorValueFormKey(string editorId) => _inner.ActorValueFormKey(editorId);

    public bool AddActorSpell(string actorKey, string spellKey)
    {
        var ok = _inner.AddActorSpell(actorKey, spellKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorStateFlag, actorKey, spellKey, boolValue: true, stringValue: "spell");
        }
        return ok;
    }

    public bool CastSpell(string spellKey, string casterRefKey, string targetRefKey)
    {
        var ok = _inner.CastSpell(spellKey, casterRefKey, targetRefKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorStateFlag, casterRefKey, spellKey, boolValue: true, stringValue: targetRefKey);
        }
        return ok;
    }

    public bool HasActorSpell(string actorKey, string spellKey) => _inner.HasActorSpell(actorKey, spellKey);

    public bool RemoveActorSpell(string actorKey, string spellKey)
    {
        var ok = _inner.RemoveActorSpell(actorKey, spellKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorStateFlag, actorKey, spellKey, boolValue: false, stringValue: "spell");
        }
        return ok;
    }

    public bool HasActorMagicEffect(string actorKey, string effectKey) => _inner.HasActorMagicEffect(actorKey, effectKey);

    public bool DispelActorSpell(string actorKey, string spellKey)
    {
        var ok = _inner.DispelActorSpell(actorKey, spellKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorStateFlag, actorKey, spellKey, boolValue: false, stringValue: "dispel");
        }
        return ok;
    }

    public bool IsActorDoingFavor(string actorKey) => _inner.IsActorDoingFavor(actorKey);

    public void SetActorDoingFavor(string actorKey, bool doingFavor, bool workshopMode)
    {
        _inner.SetActorDoingFavor(actorKey, doingFavor, workshopMode);
        _journal.Record(ReplicationDeltaKind.ActorStateFlag, actorKey, "favor", boolValue: doingFavor, numericValue: workshopMode ? 1.0 : 0.0);
    }

    public void SetActorDontMove(string actorKey, bool dontMove)
    {
        _inner.SetActorDontMove(actorKey, dontMove);
        _journal.Record(ReplicationDeltaKind.ActorStateFlag, actorKey, "dont_move", boolValue: dontMove);
    }

    public void SetActorRestrained(string actorKey, bool restrained)
    {
        _inner.SetActorRestrained(actorKey, restrained);
        _journal.Record(ReplicationDeltaKind.ActorStateFlag, actorKey, "restrained", boolValue: restrained);
    }

    public void SetActorAiEnabled(string actorKey, bool enabled, bool pauseVoice)
    {
        _inner.SetActorAiEnabled(actorKey, enabled, pauseVoice);
        _journal.Record(ReplicationDeltaKind.ActorStateFlag, actorKey, "ai_enabled", boolValue: enabled, numericValue: pauseVoice ? 1.0 : 0.0);
    }

    public void SetActorAllowsPcDialogue(string actorKey, bool allow)
    {
        _inner.SetActorAllowsPcDialogue(actorKey, allow);
        _journal.Record(ReplicationDeltaKind.ActorStateFlag, actorKey, "allow_dialogue", boolValue: allow);
    }

    public bool IsActorGhost(string actorKey) => _inner.IsActorGhost(actorKey);

    public void SetActorGhost(string actorKey, bool ghost)
    {
        _inner.SetActorGhost(actorKey, ghost);
        _journal.Record(ReplicationDeltaKind.ActorStateFlag, actorKey, "ghost", boolValue: ghost);
    }

    public bool TrySetActorStateFlag(string actorRefKey, int flag, bool value)
    {
        var ok = _inner.TrySetActorStateFlag(actorRefKey, flag, value);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorStateFlag, actorRefKey, "flag", numericValue: flag, boolValue: value);
        }
        return ok;
    }

    public bool TryGetActorStateQuery(string actorRefKey, int query, out bool value) => _inner.TryGetActorStateQuery(actorRefKey, query, out value);

    public bool TryAddActorPerk(string actorRefKey, string perkKey)
    {
        var ok = _inner.TryAddActorPerk(actorRefKey, perkKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorPerk, actorRefKey, perkKey, boolValue: true);
        }
        return ok;
    }

    public bool TryRemoveActorPerk(string actorRefKey, string perkKey)
    {
        var ok = _inner.TryRemoveActorPerk(actorRefKey, perkKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorPerk, actorRefKey, perkKey, boolValue: false);
        }
        return ok;
    }

    public bool HasActorPerk(string actorRefKey, string perkKey) => _inner.HasActorPerk(actorRefKey, perkKey);

    public void SetActorPlayerTeammate(string actorRefKey, bool teammate, bool givePlayerXp)
    {
        _inner.SetActorPlayerTeammate(actorRefKey, teammate, givePlayerXp);
        _journal.Record(ReplicationDeltaKind.ActorStateFlag, actorRefKey, "teammate", boolValue: teammate, numericValue: givePlayerXp ? 1.0 : 0.0);
    }

    public bool IsActorPlayerTeammate(string actorRefKey) => _inner.IsActorPlayerTeammate(actorRefKey);

    public IReadOnlyList<EngineRefHandle> PlayerFollowers() => _inner.PlayerFollowers();

    public void RewardPlayerXp(long amount, bool direct)
    {
        _inner.RewardPlayerXp(amount, direct);
        _journal.Record(ReplicationDeltaKind.ActorValue, "player", "xp", numericValue: amount, boolValue: direct);
    }

    public void AddPerkPoints(int points)
    {
        _inner.AddPerkPoints(points);
        _journal.Record(ReplicationDeltaKind.ActorValue, "player", "perk_points", numericValue: points);
    }

    public long GetXpForLevel(int level) => _inner.GetXpForLevel(level);
}

internal sealed class ReplicatedActorPresentationService : IActorPresentationService
{
    private readonly IActorPresentationService _inner;
    private readonly ReplicationJournal _journal;

    public ReplicatedActorPresentationService(IActorPresentationService inner, ReplicationJournal journal)
    {
        _inner = inner;
        _journal = journal;
    }

    public bool PlayIdleAnimation(string actorRefKey, string idleKey)
    {
        var ok = _inner.PlayIdleAnimation(actorRefKey, idleKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorPresentation, actorRefKey, "idle", stringValue: idleKey);
        }
        return ok;
    }

    public bool PlayIdleAction(string actorRefKey, string actionKey, string? targetKey)
    {
        var ok = _inner.PlayIdleAction(actorRefKey, actionKey, targetKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorPresentation, actorRefKey, actionKey, stringValue: targetKey);
        }
        return ok;
    }

    public ClothHairCalibration? ClothHairFor(string actorRefKey, string npcKey, string refKey) => _inner.ClothHairFor(actorRefKey, npcKey, refKey);

    public ClothChain[] ChainsFor(string actorRefKey, string npcKey, string refKey) => _inner.ChainsFor(actorRefKey, npcKey, refKey);

    public bool PlayGamebryoAnimation(string refKey, string animName, bool backwards = false)
    {
        var ok = _inner.PlayGamebryoAnimation(refKey, animName, backwards);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorPresentation, refKey, "gamebryo_anim", boolValue: backwards, stringValue: animName);
        }
        return ok;
    }

    public bool IsPlayingGamebryoAnimation(string refKey, string animName) => _inner.IsPlayingGamebryoAnimation(refKey, animName);

    public bool SendAnimationEvent(string refKey, string eventName)
    {
        var ok = _inner.SendAnimationEvent(refKey, eventName);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorPresentation, refKey, "anim_event", stringValue: eventName);
        }
        return ok;
    }

    public bool SetAnimationVariableFloat(string refKey, string name, double value)
    {
        var ok = _inner.SetAnimationVariableFloat(refKey, name, value);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorPresentation, refKey, name, numericValue: value, stringValue: "var_float");
        }
        return ok;
    }

    public bool SetAnimationVariableInt(string refKey, string name, int value)
    {
        var ok = _inner.SetAnimationVariableInt(refKey, name, value);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorPresentation, refKey, name, numericValue: value, stringValue: "var_int");
        }
        return ok;
    }

    public bool SetAnimationVariableBool(string refKey, string name, bool value)
    {
        var ok = _inner.SetAnimationVariableBool(refKey, name, value);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorPresentation, refKey, name, boolValue: value, stringValue: "var_bool");
        }
        return ok;
    }

    public bool TryGetAnimationVariable(string refKey, string name, out double value) => _inner.TryGetAnimationVariable(refKey, name, out value);

    public string? ActiveBehaviourClip(string refKey) => _inner.ActiveBehaviourClip(refKey);

    public bool SetLookAtTarget(string actorRefKey, string? targetRefKey, bool pathingLookAt)
    {
        var ok = _inner.SetLookAtTarget(actorRefKey, targetRefKey, pathingLookAt);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorPresentation, actorRefKey, "look_at", boolValue: pathingLookAt, stringValue: targetRefKey);
        }
        return ok;
    }

    public bool ClearLookAtTarget(string actorRefKey)
    {
        var ok = _inner.ClearLookAtTarget(actorRefKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorPresentation, actorRefKey, "look_at_clear");
        }
        return ok;
    }

    public bool SetHeadTrackingEnabled(string actorRefKey, bool enabled)
    {
        var ok = _inner.SetHeadTrackingEnabled(actorRefKey, enabled);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorPresentation, actorRefKey, "head_tracking", boolValue: enabled);
        }
        return ok;
    }

    public bool SetExpressionOverride(string actorRefKey, int moodIndex, double strength)
    {
        var ok = _inner.SetExpressionOverride(actorRefKey, moodIndex, strength);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorPresentation, actorRefKey, "expression", numericValue: strength, stringValue: moodIndex.ToString(CultureInfo.InvariantCulture));
        }
        return ok;
    }

    public bool ClearExpressionOverride(string actorRefKey)
    {
        var ok = _inner.ClearExpressionOverride(actorRefKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorPresentation, actorRefKey, "expression_clear");
        }
        return ok;
    }

    public bool AttachHeadPart(string actorRefKey, string headPartKey)
    {
        var ok = _inner.AttachHeadPart(actorRefKey, headPartKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorPresentation, actorRefKey, "head_part", stringValue: headPartKey);
        }
        return ok;
    }

    public bool UpdateBodyPreset(string actorRefKey, string presetJson)
    {
        var ok = _inner.UpdateBodyPreset(actorRefKey, presetJson);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.ActorPresentation, actorRefKey, "body_preset", stringValue: presetJson);
        }
        return ok;
    }
}

internal sealed class ReplicatedFactionService : IFactionService
{
    private readonly IFactionService _inner;
    private readonly ReplicationJournal _journal;

    public ReplicatedFactionService(IFactionService inner, ReplicationJournal journal)
    {
        _inner = inner;
        _journal = journal;
    }

    public bool IsInFaction(string actorRefKey, string factionKey) => _inner.IsInFaction(actorRefKey, factionKey);

    public int GetFactionRank(string actorRefKey, string factionKey) => _inner.GetFactionRank(actorRefKey, factionKey);

    public bool TryGetFactionRank(string actorRefKey, string factionKey, out int rank) => _inner.TryGetFactionRank(actorRefKey, factionKey, out rank);

    public bool TryGetCrimeFaction(string actorRefKey, out string? factionKey) => _inner.TryGetCrimeFaction(actorRefKey, out factionKey);

    public bool SetCrimeFaction(string actorRefKey, string? factionKey)
    {
        var ok = _inner.SetCrimeFaction(actorRefKey, factionKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.FactionMembership, actorRefKey, "crime_faction", stringValue: factionKey);
        }
        return ok;
    }

    public bool SetFactionRank(string actorRefKey, string factionKey, int rank)
    {
        var ok = _inner.SetFactionRank(actorRefKey, factionKey, rank);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.FactionMembership, actorRefKey, factionKey, numericValue: rank, boolValue: true);
        }
        return ok;
    }

    public bool AddToFaction(string actorRefKey, string factionKey)
    {
        var ok = _inner.AddToFaction(actorRefKey, factionKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.FactionMembership, actorRefKey, factionKey, boolValue: true);
        }
        return ok;
    }

    public bool RemoveFromFaction(string actorRefKey, string factionKey)
    {
        var ok = _inner.RemoveFromFaction(actorRefKey, factionKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.FactionMembership, actorRefKey, factionKey, boolValue: false);
        }
        return ok;
    }

    public bool AreFactionsAllies(string factionAKey, string factionBKey) => _inner.AreFactionsAllies(factionAKey, factionBKey);

    public bool AreFactionsEnemies(string factionAKey, string factionBKey) => _inner.AreFactionsEnemies(factionAKey, factionBKey);

    public bool SetFactionAlly(string factionAKey, string factionBKey, bool oneWay = false)
    {
        var ok = _inner.SetFactionAlly(factionAKey, factionBKey, oneWay);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.FactionRelation, factionAKey, factionBKey, boolValue: oneWay, stringValue: "ally");
        }
        return ok;
    }

    public bool SetFactionEnemy(string factionAKey, string factionBKey, bool oneWay = false)
    {
        var ok = _inner.SetFactionEnemy(factionAKey, factionBKey, oneWay);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.FactionRelation, factionAKey, factionBKey, boolValue: oneWay, stringValue: "enemy");
        }
        return ok;
    }

    public bool ClearFactionRelation(string fromKey, string toKey)
    {
        var ok = _inner.ClearFactionRelation(fromKey, toKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.FactionRelation, fromKey, toKey, stringValue: "clear");
        }
        return ok;
    }

    public int GetCrimeGold(string factionKey, bool violent = false) => _inner.GetCrimeGold(factionKey, violent);

    public bool ModifyCrimeGold(string factionKey, int delta, bool violent = false)
    {
        var ok = _inner.ModifyCrimeGold(factionKey, delta, violent);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.CrimeGold, factionKey, numericValue: delta, boolValue: violent);
        }
        return ok;
    }

    public bool CanPayCrimeGold(string factionKey) => _inner.CanPayCrimeGold(factionKey);

    public int PayCrimeGold(string factionKey)
    {
        var paid = _inner.PayCrimeGold(factionKey);
        if (paid > 0)
        {
            _journal.Record(ReplicationDeltaKind.CrimeGold, factionKey, "pay", numericValue: -paid);
        }
        return paid;
    }

    public int GetStolenItemValue(string factionKey, bool witnessed) => _inner.GetStolenItemValue(factionKey, witnessed);

    public bool SendAssaultAlarm(string key, bool isActor) => _inner.SendAssaultAlarm(key, isActor);
}
