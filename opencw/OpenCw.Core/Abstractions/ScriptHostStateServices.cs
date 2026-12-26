using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace OpenCommonwealth.Core;

public interface IScriptHostStateService
{
    long? BeginScriptedPlacement(string refKey) => null;
    private static UnimplementedNativeException Missing([CallerMemberName] string member = "") =>
        StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, "IScriptHostStateService." + member,
            "no script host state is connected", RefusalReason.MissingService);

    bool StartTimer(object script, double interval, int timerId, bool gameTime) => throw Missing();
    bool CancelTimer(object script, int timerId, bool gameTime) => throw Missing();
    bool RegisterSingleUpdate(object script, bool gameTime) => RegisterSingleUpdate(script, 0, gameTime);
    bool RegisterSingleUpdate(object script, double interval, bool gameTime) => throw Missing();
    bool UnregisterSingleUpdate(object script, bool gameTime) => throw Missing();

    string? ActiveEffectTarget(object script) => throw Missing();
    string? ActiveEffectCaster(object script) => throw Missing();

    void AddEventRegistration(object script, string kind, string filter) => throw Missing();
    void RemoveEventRegistration(object script, string kind, string filter) => throw Missing();
    IReadOnlyList<string> EventRegistrationFilters(object script, string kind) => throw Missing();

    void RegisterCustomEvent(object script, string senderKey, string eventName) => throw Missing();
    void UnregisterCustomEvent(object script, string senderKey, string eventName) => throw Missing();

    bool PlayAnimation(string refKey, string animation, string? waitEvent = null, long waitToken = 0) => throw Missing();
    int? AnimationOpenState(string refKey) => throw Missing();
    void UnregisterAnimationEvent(object script, string sourceKey, string eventName) => throw Missing();
    void UnregisterAllAnimationEvents(object script) => throw Missing();

    bool IsFormList(string? listKey) => throw Missing();
    bool FormListAdd(string? listKey, string? form) => throw Missing();
    bool FormListRemoveAdded(string? listKey, string? form) => throw Missing();
    int FormListRevert(string? listKey) => throw Missing();
    int FormListFind(string? listKey, string? form) => throw Missing();
    bool FormListHas(string? listKey, string? form) => throw Missing();
    string? FormListAt(string? listKey, int index) => throw Missing();
    int FormListSize(string? listKey) => throw Missing();

    bool AttachObjectMod(string holder, string item, string mod) => throw Missing();
    bool RemoveObjectMod(string holder, string item, string mod) => throw Missing();
    int RemoveAllObjectMods(string holder, string item) => throw Missing();
    IReadOnlyList<string> ObjectModsOf(string holder, string item) => throw Missing();

    void EnqueueLooksMenuEvent(string menu, bool opening) => throw Missing();

    bool ChargenMoveTo(string mover, string target, double[] offsets) => throw Missing();
    void ChargenLog(string message) => throw Missing();
    void ChargenEnqueueMenuEvent(string menu, bool opening) => throw Missing();
    bool ChargenHasActorValueWriter() => throw Missing();
    void ChargenSetActorValue(string actor, string value, double amount) => throw Missing();
    string? ChargenPlayerRefKey() => throw Missing();
    bool ChargenHasSoundPlayer() => throw Missing();
    int? ChargenPlaySound(string sound, string? source) => throw Missing();
    bool? ChargenPlayIdle(string actor, string idle) => throw Missing();
    bool? ChargenIs3DLoaded(string reference) => throw Missing();
    bool? ChargenTranslateTo(string reference, double x, double y, double z, double rx, double ry, double rz, double speed, double maxRotationSpeed) => throw Missing();
    bool? ChargenTranslateToRef(string reference, string targetReference, double speed, double maxRotationSpeed) => null;
    bool? ChargenSplineTranslateTo(string reference, double x, double y, double z, double rx, double ry, double rz, double tangentMagnitude, double speed, double maxRotationSpeed) => null;
    bool? ChargenSplineTranslateToRef(string reference, string targetReference, double tangentMagnitude, double speed, double maxRotationSpeed) => null;
    void ChargenStopTranslation(string reference) => throw Missing();
    string? ChargenCreateLayerId() => throw Missing();
    bool? ChargenPlayIdleWithTarget(string actor, string idle, string target) => throw Missing();
    void ChargenSetEquipped(string actor, string? item) => throw Missing();
    string? ChargenBaseObject(string reference) => throw Missing();
    string? ChargenFormType(string form) => throw Missing();
    bool ChargenHasAliasResolver() => throw Missing();
    string? ChargenResolveAlias(string quest, int aliasId) => throw Missing();

    void WorldLog(string line) => throw Missing();
    double? WorldGameDays() => throw Missing();
    double? WorldGameSettingFloat(string name) => throw Missing();
    double? WorldRealHoursPlayed() => throw Missing();
    void WorldPassTime(long hours) => throw Missing();
    double? WorldGlobalValue(string key) => throw Missing();
    void WorldSetGlobalValue(string key, double value) => throw Missing();
    void WorldRequestSave(bool auto) => throw Missing();
    bool WorldIsInMenuMode() => throw Missing();
    void WorldPreloadTargetArea(string refKey) => throw Missing();
    bool WorldHasDirectLos(string viewer, string target, string sourceNode, string targetNode) => throw Missing();
    void WorldSetLocked(string refKey, bool locked, bool asOwner) => throw Missing();
    bool WorldIsLocked(string refKey) => throw Missing();
    bool WorldIsLockBroken(string refKey) => throw Missing();
    int WorldLockLevel(string refKey) => throw Missing();
    void WorldSetKeyword(string form, string keyword, bool present) => throw Missing();
    void WorldResetKeyword(string form, string keyword) => throw Missing();
    bool WorldHasKeyword(string form, string keyword) => throw Missing();
    bool WorldHasKeywordInList(string form, string list) => throw Missing();
    void WorldClearFromOldLocations(string refKey) => throw Missing();
    void WorldSetLocRefType(string refKey, string location, string? refType) => throw Missing();
    bool WorldIsWithinBuildableArea(string workshop, string target) => throw Missing();
    string? WorldPlayerRefKey() => throw Missing();
    bool WorldResolveForm(string key, out string? formKey, out string? signature) => throw Missing();

    void ChargenRecordCosmeticNoop(string native) => throw Missing();
    bool TryIncrementStat(string name, int amount) => false;
    long QueryStat(string name) => 0;

    bool ChargenHasPresentationHost() => false;
    bool ChargenChangeAnimArchetype(string actor, string? keyword) => throw Missing();
    bool ChargenChangeAnimFaceArchetype(string actor, string? keyword) => throw Missing();
    bool ChargenChangeAnimFlavor(string actor, string? keyword) => throw Missing();
    bool ChargenSnapIntoInteraction(string actor, string target) => throw Missing();
    bool ChargenSetOutfit(string actor, string? outfit, bool sleepOutfit) => throw Missing();

    string? ReadLinkedRef(string refKey, string? keywordKey) => throw Missing();
    IReadOnlyList<string> ReadLinkedRefChildren(string refKey, string? keywordKey) => throw Missing();
    string? ReadParentCell(string refKey) => throw Missing();
    string? ReadCurrentLocation(string refKey) => throw Missing();
    string? ReadWorldSpace(string refKey) => throw Missing();
    int ReadSitState(string actorKey) => throw Missing();
    bool HasLinkedRefSource => this is not MissingScriptHostState;
    bool HasLinkedRefChildrenSource => false;
    bool SupportsWorldStateNative(string script, string function) => false;
    bool HasFormPlacer() => false;
    bool FormPlacerSupports(string baseFormKey) => throw Missing();
    string? FormPlacerScriptType(string baseFormKey) => throw Missing();
    bool SendCustomEvent(object script, string eventName, EngineValue args) => throw Missing();
    bool QueueScriptCall(object script, string function, EngineValue args) => throw Missing();
    int? FormGoldValue(string key) => throw Missing();
    bool RegisterAnimationEvent(object script, EngineRefHandle sender, string sourceKey, string eventName) => throw Missing();
    bool SendAnimationEvent(string sourceKey, string eventName) => false;
    bool SetAnimationVariableFloat(string refKey, string name, double value) => false;
    bool SetAnimationVariableInt(string refKey, string name, int value) => false;
    bool SetAnimationVariableBool(string refKey, string name, bool value) => false;
    bool TryGetAnimationVariable(string refKey, string name, out double value)
    {
        value = 0;
        return false;
    }
    string? ActiveBehaviourClip(string refKey) => null;
    void SetCharGenSkeleton(string actorKey, bool has) => throw Missing();
    void SendStoryEvent(string keyword, IReadOnlyList<EngineValue> arguments) => throw Missing();

    void SetInCharGen(bool active) => throw Missing();
    void SetCharGenHudMode(int mode) => throw Missing();
    void ShowSpecialMenu() => throw Missing();
    void ShowSpecialMenu(bool hideName, int bonusPoints) => ShowSpecialMenu();
    long? TryBeginSpecialMenuWait() { ShowSpecialMenu(); return null; }
    long? TryBeginSpecialMenuWait(bool hideName, int bonusPoints) => TryBeginSpecialMenuWait();
    bool IsReference3DLoaded(string refKey) => throw Missing();
    void ShowRaceMenu(int mode, string? femaleSpouse = null, string? maleSpouse = null) => throw Missing();
    void ShowRaceMenu(int mode, string? femaleSpouse, string? maleSpouse, string? menuTarget, string? vendor) => ShowRaceMenu(mode, femaleSpouse, maleSpouse);
    long BeginUtilityWait(double seconds) => throw Missing();
    long BeginUtilityWaitMenuMode(double seconds) => BeginUtilityWait(seconds);
    long BeginGameTimeWait(double hours) => throw Missing();
    long? TryBeginPlayBink(string fileName, bool interruptible, bool muteAudio, bool muteMusic, bool letterbox, bool isNewGameBink) => throw Missing();
    bool TryBeginWaitFor3DLoad(string refKey, out long? waitToken) => throw Missing();
    bool TryPlayAnimationAndWait(string refKey, string animation, string? eventName, out long? waitToken) => throw Missing();
    bool TryPlayAnimationAndWait(string refKey, string animation, string? eventName, bool callerIsInitializing, out long? waitToken) => throw Missing();
    bool TryWaitForAnimationEvent(string refKey, string eventName, bool callerIsInitializing, out long? waitToken) => throw Missing();
    bool TryPlaySyncedAnimationAndWait(string refKey, string animation, string eventName, string? otherKey, string otherAnimation, string otherEvent,
        bool callerIsInitializing, out long? waitToken) => throw Missing();
    void CancelAnimationWait(long token) => throw Missing();
    void BindAnimationWait(long token, ulong caller) => throw Missing();
    long BeginStoryEventWait(string keyword, IReadOnlyList<EngineValue> arguments) => throw Missing();
    long? BeginMessageShow(string? receiverIdentity, string? explicitText, IReadOnlyList<double> numbers) => throw Missing();
}

public sealed class MissingScriptHostState : IScriptHostStateService
{
    public static readonly MissingScriptHostState Instance = new();
}
