using System.Collections.Generic;
using OpenCommonwealth.Core.Cloth;

namespace OpenCommonwealth.Core;

public readonly record struct ActorValueEntry(
    string ValueName,
    double BaseValue,
    double CurrentValue,
    double DamageDelta,
    double TempDelta,
    double PermDelta)
{
    public double PermanentValue => BaseValue + PermDelta;
}

public enum ActorValueModifierKind
{
    Permanent,
    Temporary,
    Damage,
}

public sealed record NpcStateSnapshot(
    string RefKey,
    string BaseKey,
    EngineVector3 Position,
    double YawRad,
    bool IsDead,
    bool IsUnconscious,
    bool IsBleedingOut,
    bool IsInCombat,
    bool IsTalking,
    bool IsEnabled,
    bool IsHidden,
    string? CurrentPackageKey,
    IReadOnlyDictionary<string, double>? ActorValues = null);

public interface IActorStateService
{
    bool IsActorAlive(string actorRefKey);
    bool IsActorDead(string actorRefKey);
    bool TryGetActorDead(string actorRefKey, out bool dead);
    bool IsActorUnconscious(string actorRefKey);
    bool IsActorBleedingOut(string actorRefKey);
    bool IsActorInCombat(string actorRefKey);
    bool IsActorSneaking(string actorRefKey);
    bool IsActorTalking(string actorRefKey);
    bool TryGetActorValue(string actorRefKey, string valueName, out ActorValueEntry entry);
    bool TryGetLiveActorValue(string actorRefKey, string valueName, out ActorValueEntry entry) => TryGetActorValue(actorRefKey, valueName, out entry);
    bool HasExplicitActorValueBase(string actorRefKey, string valueName) => false;
    bool SetActorValue(string actorRefKey, string valueName, double value);
    bool SetActorValueBase(string actorRefKey, string valueName, double value) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.SetActorValueBase", "the service does not carry the actor value overlay", RefusalReason.MissingService);
    bool ClearActorValueBase(string actorRefKey, string valueName) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.ClearActorValueBase", "the service does not carry the actor value overlay", RefusalReason.MissingService);
    long ActorValueRevision(string actorRefKey, string valueName) => 0;
    bool ModifyActorValue(string actorRefKey, string valueName, ActorValueModifierKind modifier, double delta);
    bool DamageActorValue(string actorRefKey, string valueName, double delta);
    bool RestoreActorValue(string actorRefKey, string valueName, double delta);
    bool EvaluatePackages(string actorRefKey);
    bool EvaluatePackages(string actorRefKey, bool resetAi) => EvaluatePackages(actorRefKey);
    bool MoveToPackageLocation(string actorRefKey) => EvaluatePackages(actorRefKey);
    string? CurrentPackageOf(string actorRefKey) => null;
    bool KillActor(string actorRefKey, string? killerRefKey = null);
    bool ResurrectActor(string actorRefKey);
    bool SetPlayerAiDriven(bool aiDriven);
    int GetDifficulty();
    bool TrySetActorBaseFlag(string baseKey, int flag, bool value) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.TrySetActorBaseFlag", "the service does not carry the NPC records or the live actor nodes", RefusalReason.MissingService);
    bool TryGetActorBaseFlag(string baseKey, int flag, out bool value) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.TryGetActorBaseFlag", "the service does not carry the NPC records or the live actor nodes", RefusalReason.MissingService);
    bool TryGetActorLevel(string actorRefKey, out int level) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.TryGetActorLevel", "the service does not carry the NPC records or the live actor nodes", RefusalReason.MissingService);
    bool TryGetActorBaseSex(string baseKey, out int sex) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.TryGetActorBaseSex", "the service does not carry the NPC records or the live actor nodes", RefusalReason.MissingService);
    bool TryIsActorChild(string actorRefKey, out bool child) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.TryIsActorChild", "the service does not carry the NPC records or the live actor nodes", RefusalReason.MissingService);
    bool TryGetActorMovement(string actorRefKey, int query, out bool value) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.TryGetActorMovement", "the service does not carry the player locomotion mode", RefusalReason.MissingService);
    bool TryKillActor(string actorRefKey, string? killerRefKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.TryKillActor", "the service does not carry the live actor combat state", RefusalReason.MissingService);
    bool TryResurrectActor(string actorRefKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.TryResurrectActor", "the service does not carry the live actor combat state", RefusalReason.MissingService);
    bool TryGetActorInCombat(string actorRefKey, out bool inCombat) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.TryGetActorInCombat", "the service does not carry the live actor combat state", RefusalReason.MissingService);
    bool TryStartActorCombat(string actorRefKey, string targetRefKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.TryStartActorCombat", "the service does not carry the live actor combat state", RefusalReason.MissingService);
    bool TryStopActorCombat(string actorRefKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.TryStopActorCombat", "the service does not carry the live actor combat state", RefusalReason.MissingService);
    bool TryStopCombatAgainstActor(string actorRefKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.TryStopCombatAgainstActor", "the service does not carry the live actor combat state", RefusalReason.MissingService);
    bool TryGetActorUnconscious(string actorRefKey, out bool unconscious) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.TryGetActorUnconscious", "the service does not carry the live actor combat state", RefusalReason.MissingService);
    bool TrySetActorUnconscious(string actorRefKey, bool unconscious, out bool changed) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.TrySetActorUnconscious", "the service does not carry the live actor combat state", RefusalReason.MissingService);
    bool TryGetActorReaction(string actorRefKey, string otherRefKey, out int reaction) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.TryGetActorReaction", "the service does not carry the live relation source", RefusalReason.MissingService);
    void SetPlayerEnemyFaction(string factionKey, bool enemy) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.SetPlayerEnemyFaction", "the service does not carry the player enemy faction set", RefusalReason.MissingService);
    bool IsPlayerEnemyFaction(string factionKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.IsPlayerEnemyFaction", "the service does not carry the player enemy faction set", RefusalReason.MissingService);
    bool TryGetActorRace(string key, out string? race) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.TryGetActorRace", "the service does not carry the NPC records or the live actor nodes", RefusalReason.MissingService);
    bool TryGetActorLeveledBase(string actorRefKey, out string? baseKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.TryGetActorLeveledBase", "the service does not carry the NPC records or the live actor nodes", RefusalReason.MissingService);
    bool TryGetActorCombatTarget(string actorRefKey, out string? target) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.TryGetActorCombatTarget", "the service does not carry the live actor combat state", RefusalReason.MissingService);
    IReadOnlyList<EngineRefHandle> ActorCombatTargets(string actorRefKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.ActorCombatTargets", "the service does not carry the live actor combat state", RefusalReason.MissingService);
    bool TryGetActorKiller(string actorRefKey, out string? killer) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.TryGetActorKiller", "the service does not carry the live actor combat state", RefusalReason.MissingService);
    string? ActorValueFormKey(string editorId) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.ActorValueFormKey", "the service does not carry the actor value records", RefusalReason.MissingService);
    bool AddActorSpell(string actorKey, string spellKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.AddActorSpell", "the service does not carry the runtime actor overlay", RefusalReason.MissingService);
    bool CastSpell(string spellKey, string casterRefKey, string targetRefKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.CastSpell", "the service does not carry the spell records and active effects", RefusalReason.MissingService);
    bool HasActorSpell(string actorKey, string spellKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.HasActorSpell", "the service does not carry the runtime actor overlay", RefusalReason.MissingService);
    bool RemoveActorSpell(string actorKey, string spellKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.RemoveActorSpell", "the service does not carry the runtime actor overlay", RefusalReason.MissingService);
    bool HasActorMagicEffect(string actorKey, string effectKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.HasActorMagicEffect", "the service does not carry the active effects", RefusalReason.MissingService);
    bool DispelActorSpell(string actorKey, string spellKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.DispelActorSpell", "the service does not carry the active effects", RefusalReason.MissingService);
    bool IsActorDoingFavor(string actorKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.IsActorDoingFavor", "the service does not carry the runtime actor overlay", RefusalReason.MissingService);
    void SetActorDoingFavor(string actorKey, bool doingFavor, bool workshopMode) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.SetActorDoingFavor", "the service does not carry the runtime actor overlay", RefusalReason.MissingService);
    void SetActorDontMove(string actorKey, bool dontMove) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.SetActorDontMove", "the service does not carry the runtime actor overlay", RefusalReason.MissingService);
    void SetActorRestrained(string actorKey, bool restrained) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.SetActorRestrained", "the service does not carry the runtime actor overlay", RefusalReason.MissingService);
    void SetActorAiEnabled(string actorKey, bool enabled, bool pauseVoice) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.SetActorAiEnabled", "the service does not carry the runtime actor overlay", RefusalReason.MissingService);
    void SetActorAllowsPcDialogue(string actorKey, bool allow) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.SetActorAllowsPcDialogue", "the service does not carry the runtime actor overlay", RefusalReason.MissingService);
    bool IsActorGhost(string actorKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.IsActorGhost", "the service does not carry the runtime actor overlay", RefusalReason.MissingService);
    void SetActorGhost(string actorKey, bool ghost) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.SetActorGhost", "the service does not carry the runtime actor overlay", RefusalReason.MissingService);
    bool TrySetActorStateFlag(string actorRefKey, int flag, bool value) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.TrySetActorStateFlag", "the service does not carry the live actor state", RefusalReason.MissingService);
    bool TryGetActorStateQuery(string actorRefKey, int query, out bool value) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.TryGetActorStateQuery", "the service does not carry the live actor state", RefusalReason.MissingService);
    bool TryAddActorPerk(string actorRefKey, string perkKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.TryAddActorPerk", "the service does not carry the player perk store", RefusalReason.MissingService);
    bool TryRemoveActorPerk(string actorRefKey, string perkKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.TryRemoveActorPerk", "the service does not carry the player perk store", RefusalReason.MissingService);
    bool HasActorPerk(string actorRefKey, string perkKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.HasActorPerk", "the service does not carry the player perk store", RefusalReason.MissingService);
    void SetActorPlayerTeammate(string actorRefKey, bool teammate, bool givePlayerXp) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.SetActorPlayerTeammate", "the service does not carry the player teammate store", RefusalReason.MissingService);
    bool IsActorPlayerTeammate(string actorRefKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.IsActorPlayerTeammate", "the service does not carry the player teammate store", RefusalReason.MissingService);
    IReadOnlyList<EngineRefHandle> PlayerFollowers() => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.PlayerFollowers", "the service does not carry the player teammate store", RefusalReason.MissingService);
    void RewardPlayerXp(long amount, bool direct) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.RewardPlayerXp", "the service does not carry the player experience store", RefusalReason.MissingService);
    void AddPerkPoints(int points) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.AddPerkPoints", "the service does not carry the player experience store", RefusalReason.MissingService);
    long GetXpForLevel(int level) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IActorStateService.GetXpForLevel", "the service does not carry the player experience store", RefusalReason.MissingService);
}

public interface IActorPresentationService
{
    bool PlayIdleAnimation(string actorRefKey, string idleKey);
    bool PlayIdleAction(string actorRefKey, string actionKey, string? targetKey) => false;
    ClothHairCalibration? ClothHairFor(string actorRefKey, string npcKey, string refKey) => null;
    ClothChain[] ChainsFor(string actorRefKey, string npcKey, string refKey) => [];
    bool PlayGamebryoAnimation(string refKey, string animName, bool backwards = false);
    bool IsPlayingGamebryoAnimation(string refKey, string animName) => false;
    bool SendAnimationEvent(string refKey, string eventName);
    bool SetAnimationVariableFloat(string refKey, string name, double value) => false;
    bool SetAnimationVariableInt(string refKey, string name, int value) => false;
    bool SetAnimationVariableBool(string refKey, string name, bool value) => false;
    bool TryGetAnimationVariable(string refKey, string name, out double value)
    {
        value = 0;
        return false;
    }
    string? ActiveBehaviourClip(string refKey) => null;
    bool SetLookAtTarget(string actorRefKey, string? targetRefKey, bool pathingLookAt);
    bool ClearLookAtTarget(string actorRefKey);
    bool SetHeadTrackingEnabled(string actorRefKey, bool enabled);
    bool SetExpressionOverride(string actorRefKey, int moodIndex, double strength);
    bool ClearExpressionOverride(string actorRefKey);
    bool AttachHeadPart(string actorRefKey, string headPartKey);
    bool HandlesHeadPartReplacement(string actorRefKey, string headPartKey, out bool attached, out string? replacedKey)
    {
        attached = false;
        replacedKey = null;
        return false;
    }
    bool RemoveHeadPart(string actorRefKey, string headPartKey, bool removeExtraParts = false) => false;
    bool UpdateBodyPreset(string actorRefKey, string presetJson);
}

public interface IFactionService
{
    bool IsInFaction(string actorRefKey, string factionKey);
    int GetFactionRank(string actorRefKey, string factionKey);
    bool TryGetFactionRank(string actorRefKey, string factionKey, out int rank);
    bool TryGetCrimeFaction(string actorRefKey, out string? factionKey);
    bool SetCrimeFaction(string actorRefKey, string? factionKey);
    bool SetFactionRank(string actorRefKey, string factionKey, int rank);
    bool AddToFaction(string actorRefKey, string factionKey);
    bool RemoveFromFaction(string actorRefKey, string factionKey);
    bool AreFactionsAllies(string factionAKey, string factionBKey);
    bool AreFactionsEnemies(string factionAKey, string factionBKey);
    bool SetFactionAlly(string factionAKey, string factionBKey, bool oneWay = false);
    bool SetFactionEnemy(string factionAKey, string factionBKey, bool oneWay = false);
    bool ClearFactionRelation(string fromKey, string toKey) => false;
    int GetCrimeGold(string factionKey, bool violent = false);
    bool ModifyCrimeGold(string factionKey, int delta, bool violent = false);
    bool CanPayCrimeGold(string factionKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IFactionService.CanPayCrimeGold", "the service does not carry the player's caps", RefusalReason.MissingService);
    int PayCrimeGold(string factionKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IFactionService.PayCrimeGold", "the service does not carry the player's caps", RefusalReason.MissingService);
    int PayCrimeGold(string factionKey, bool removeStolenItems, bool goToJail) => PayCrimeGold(factionKey);
    bool SendPlayerToJail(string factionKey, bool removeInventory = true, bool realJail = false) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IFactionService.SendPlayerToJail", "the service does not carry the live jail flow", RefusalReason.MissingService);
    int GetStolenItemValue(string factionKey, bool witnessed) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IFactionService.GetStolenItemValue", "the service does not carry the crime ledger", RefusalReason.MissingService);
    bool SendAssaultAlarm(string key, bool isActor) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IFactionService.SendAssaultAlarm", "the service does not carry the live crime alarm", RefusalReason.MissingService);
}

public interface INpcStateSnapshotSource
{
    bool TryGetNpcSnapshot(string refKey, out NpcStateSnapshot? snapshot);
    IReadOnlyList<NpcStateSnapshot> CaptureActiveNpcSnapshots();
    void RestoreNpcSnapshots(IReadOnlyList<NpcStateSnapshot> snapshots);
}
