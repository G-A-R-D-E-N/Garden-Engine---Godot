using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Core;

public enum NavDoorVerdictKind
{
    Unknown,
    Passable,
    NeedsOpening,
    Blocked,
}

public readonly record struct InventoryItemEntry(
    string ItemKey,
    string DisplayName,
    int Count,
    double Weight,
    int Value,
    bool IsEquipped,
    bool IsQuestItem,
    bool IsFavorite);

public readonly record struct QuestStageStatus(
    string QuestKey,
    int CurrentStage,
    bool IsRunning,
    bool IsCompleted,
    bool IsFailed);

public sealed record SaveSlotDescriptor(
    string SlotId,
    string DisplayName,
    string CellKey,
    DateTimeOffset SavedAtUtc,
    ulong PlayTimeSeconds,
    bool IsAutoSave,
    bool IsQuickSave,
    int FormatVersion);

public static class SaveSlotNames
{
    public const string QuickSlot = "quicksave";
}

public readonly record struct SaveOperationOutcome(
    bool Succeeded,
    string SlotId,
    string? FailureReason = null,
    string? FilePath = null);

public interface IInventoryService
{
    int GetItemCount(string containerRefKey, string itemKey);
    bool AddItem(string containerRefKey, string itemKey, int count, bool silent = false);
    bool AddReference(string containerRefKey, string itemRefKey, bool silent = false) => false;
    bool HoldsReference(string containerRefKey, string itemRefKey) => false;
    bool RemoveItem(string containerRefKey, string itemKey, int count, bool silent = false, string? targetContainerRefKey = null);
    bool RemoveAllItems(string containerRefKey, string? targetContainerRefKey = null, bool keepOwnership = false);
    bool EquipItem(string actorRefKey, string itemKey, bool preventRemoval = false, bool silent = false);
    bool UnequipItem(string actorRefKey, string itemKey, bool preventEquip = false, bool silent = false);
    bool IsItemEquipped(string actorRefKey, string itemKey);
    IReadOnlyList<InventoryItemEntry> GetInventoryItems(string containerRefKey);
    double GetTotalWeight(string containerRefKey);
    bool HasKeywordInInventory(string containerRefKey, string keywordKey);
    void UnequipAll(string actorRefKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IInventoryService.UnequipAll", "the service does not carry worn equipment", RefusalReason.MissingService);
    void UnequipSlot(string actorRefKey, int slot) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IInventoryService.UnequipSlot", "the service does not carry biped slots", RefusalReason.MissingService);
    bool WornHasKeyword(string actorRefKey, string keywordKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IInventoryService.WornHasKeyword", "the service does not carry worn equipment", RefusalReason.MissingService);
    bool AttachModToInventoryItem(string holderRefKey, string itemKey, string modKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IInventoryService.AttachModToInventoryItem", "the service does not carry the object mod stack", RefusalReason.MissingService);
    string? WorkshopKeyOf(string refKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IInventoryService.WorkshopKeyOf", "the service does not carry the workshop benches", RefusalReason.MissingService);
    IReadOnlyDictionary<string, int>? ComponentYieldOf(string itemKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IInventoryService.ComponentYieldOf", "the service does not carry scrap component lists", RefusalReason.MissingService);
    IReadOnlyList<string> WorkshopOwnedObjects(string workshopKey, string actorKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IInventoryService.WorkshopOwnedObjects", "the service does not carry the workshop benches", RefusalReason.MissingService);
}

public interface IQuestSceneService
{
    bool IsQuestRunning(string questKey);
    bool IsQuestCompleted(string questKey);
    bool IsQuestStopped(string questKey);
    bool IsQuestStopping(string questKey) => false;
    int GetQuestStage(string questKey);
    bool IsQuestStageDone(string questKey, int stage);
    IReadOnlyList<string> GetQuestVariableNames(string questKey) => Array.Empty<string>();
    double? GetQuestVariable(string questKey, string name) => null;
    bool StartQuest(string questKey);
    bool StopQuest(string questKey);
    bool CompleteQuest(string questKey);
    bool SetQuestStage(string questKey, int stage);
    bool SetObjectiveDisplayed(string questKey, int objectiveIndex, bool displayed, bool force = false);
    bool SetObjectiveCompleted(string questKey, int objectiveIndex, bool completed);
    string? ResolveAlias(string questKey, string aliasName) => null;
    bool IsQuestKnown(string questKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.IsQuestKnown", "the service cannot tell which quests the script host owns", RefusalReason.MissingService);
    bool ApplyQuestStart(string questKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.ApplyQuestStart", "the service does not carry the script host quest state", RefusalReason.MissingService);
    bool IsQuestActive(string questKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.IsQuestActive", "the service does not carry the script host quest state", RefusalReason.MissingService);
    bool SetQuestActive(string questKey, bool active) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.SetQuestActive", "the service does not carry the script host quest state", RefusalReason.MissingService);
    bool ResetQuest(string questKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.ResetQuest", "the service does not carry the script host quest state", RefusalReason.MissingService);
    bool IsObjectiveDisplayed(string questKey, int objectiveIndex) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.IsObjectiveDisplayed", "the service does not carry the script host quest state", RefusalReason.MissingService);
    bool IsObjectiveCompleted(string questKey, int objectiveIndex) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.IsObjectiveCompleted", "the service does not carry the script host quest state", RefusalReason.MissingService);
    bool IsObjectiveFailed(string questKey, int objectiveIndex) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.IsObjectiveFailed", "the service does not carry the script host quest state", RefusalReason.MissingService);
    bool SetObjectiveFailed(string questKey, int objectiveIndex, bool failed) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.SetObjectiveFailed", "the service does not carry the script host quest state", RefusalReason.MissingService);
    bool CompleteAllObjectives(string questKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.CompleteAllObjectives", "the service does not carry the script host quest state", RefusalReason.MissingService);
    bool FailAllObjectives(string questKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.FailAllObjectives", "the service does not carry the script host quest state", RefusalReason.MissingService);
    bool ForceAliasToReference(string questKey, string aliasName, string refKey);
    bool ClearAlias(string questKey, string aliasName);
    bool StartScene(string sceneKey);
    bool StopScene(string sceneKey);
    bool IsScenePlaying(string sceneKey);
    QuestStageStatus GetQuestStatus(string questKey);
    void ShowBarterMenu(string actorRefKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.ShowBarterMenu", "the service does not carry the dialogue host", RefusalReason.MissingService);
    void OpenActorInventory(string actorRefKey, bool force) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.OpenActorInventory", "the service does not carry the dialogue host", RefusalReason.MissingService);
    bool IsInDialogueWithPlayer(string refKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.IsInDialogueWithPlayer", "the service does not carry the dialogue host", RefusalReason.MissingService);
    void StartDialogueCamera(string? targetRefKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.StartDialogueCamera", "the service does not carry the dialogue host", RefusalReason.MissingService);
    void StopDialogueCamera() => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.StopDialogueCamera", "the service does not carry the dialogue host", RefusalReason.MissingService);
    bool IsActorInScene(string actorRefKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.IsActorInScene", "the service does not carry the scene runtime", RefusalReason.MissingService);
    void PauseScene(string sceneKey, bool paused) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.PauseScene", "the service does not carry the scene runtime", RefusalReason.MissingService);
    bool QuestHasObjective(string questKey, int objectiveIndex) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.QuestHasObjective", "the service does not carry the quest records", RefusalReason.MissingService);
    string? OwningQuestOfTopicInfo(string infoKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.OwningQuestOfTopicInfo", "the service does not carry the dialogue host", RefusalReason.MissingService);
    string? DialogueTargetOf(string actorRefKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.DialogueTargetOf", "the service does not carry the dialogue host", RefusalReason.MissingService);
    string? CurrentSceneOf(string refKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.CurrentSceneOf", "the service does not carry the scene runtime", RefusalReason.MissingService);
    bool TryGetPackageOwningQuest(string packageKey, out string? quest) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.TryGetPackageOwningQuest", "the service does not carry the quest records", RefusalReason.MissingService);
    string? OwningQuestOfScene(string sceneKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.OwningQuestOfScene", "the service does not carry the scene runtime", RefusalReason.MissingService);
    EngineRefHandle ResolveAliasReference(string refKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.ResolveAliasReference", "the service does not carry the alias reference host", RefusalReason.MissingService);
    bool TryGetAliasLocation(string questKey, int aliasId, out string? location) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.TryGetAliasLocation", "the service does not carry the alias location source", RefusalReason.MissingService);
    IReadOnlyList<string> GetAliasCollectionMembers(string questKey, int aliasId) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.GetAliasCollectionMembers", "the service does not carry quest alias collections", RefusalReason.MissingService);
    bool AddAliasCollectionMember(string questKey, int aliasId, string refKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.AddAliasCollectionMember", "the service does not carry quest alias collections", RefusalReason.MissingService);
    bool RemoveAliasCollectionMember(string questKey, int aliasId, string refKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.RemoveAliasCollectionMember", "the service does not carry quest alias collections", RefusalReason.MissingService);
    void ClearAliasCollection(string questKey, int aliasId) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.ClearAliasCollection", "the service does not carry quest alias collections", RefusalReason.MissingService);
    void SpeakTopic(string speakerRefKey, string topicKey, bool inPlayersHead) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.SpeakTopic", "the service does not carry the scene world", RefusalReason.MissingService);
    void SpeakCustom(string speakerRefKey, string keywordKey, bool inPlayersHead) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IQuestSceneService.SpeakCustom", "the service does not carry the scene world", RefusalReason.MissingService);
}

public interface INavDoorVerdictSink
{
    NavDoorVerdictKind QueryDoorVerdict(string doorFormKey, string? actorRefKey);
    void NotifyDoorStateChanged(string doorFormKey, bool isOpen, bool isLocked);
    void InvalidateNavDoorCache(string? cellKey = null);
}

public interface IActorNavHost
{
    bool TryGetActorPosition(string actorRefKey, out EngineVector3 position);
    bool TryRequestMoveTo(string actorRefKey, EngineVector3 destination, double speedScale, double arrivalRadius);
    bool StopMovement(string actorRefKey);
    bool IsMoving(string actorRefKey);
}

public interface INewGameReset
{
    void ResetWorldForNewGame();
}

public interface ISaveInteractionParticipant
{
    void CaptureInteractionState();
    void RestoreInteractionState();
}

public static class SaveInteractionParticipants
{
    private static readonly List<ISaveInteractionParticipant> Registered = new();

    public static void Register(ISaveInteractionParticipant participant)
    {
        Registered.Remove(participant);
        Registered.Add(participant);
    }

    public static void Unregister(ISaveInteractionParticipant participant) => Registered.Remove(participant);

    public static void CaptureAll()
    {
        foreach (var participant in Registered.ToArray()) participant.CaptureInteractionState();
    }

    public static void RestoreAll()
    {
        foreach (var participant in Registered.ToArray()) participant.RestoreInteractionState();
    }
}

public interface IGameSaveOrchestrator : INewGameReset
{
    SaveOperationOutcome SaveToSlot(string slotId, string? directory = null);
    SaveOperationOutcome LoadFromSlot(string slotId, string? directory = null);
    IReadOnlyList<SaveSlotDescriptor> ListSaveSlots(string? directory = null);
    bool CanSaveCurrently(out string? refusalReason);
}
