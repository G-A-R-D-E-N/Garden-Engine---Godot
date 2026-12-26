using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Net.Replication;

internal sealed class ReplicatedInventoryService : IInventoryService
{
    private readonly IInventoryService _inner;
    private readonly ReplicationJournal _journal;

    public ReplicatedInventoryService(IInventoryService inner, ReplicationJournal journal)
    {
        _inner = inner;
        _journal = journal;
    }

    public int GetItemCount(string containerRefKey, string itemKey) => _inner.GetItemCount(containerRefKey, itemKey);

    public bool AddItem(string containerRefKey, string itemKey, int count, bool silent = false)
    {
        var ok = _inner.AddItem(containerRefKey, itemKey, count, silent);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.InventoryAdd, containerRefKey, itemKey, numericValue: count, boolValue: silent);
        }
        return ok;
    }

    public bool AddReference(string containerRefKey, string itemRefKey, bool silent = false)
    {
        var ok = _inner.AddReference(containerRefKey, itemRefKey, silent);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.InventoryAdd, containerRefKey, itemRefKey, numericValue: 1.0, boolValue: silent, stringValue: "ref");
        }
        return ok;
    }

    public bool HoldsReference(string containerRefKey, string itemRefKey) => _inner.HoldsReference(containerRefKey, itemRefKey);

    public bool RemoveItem(string containerRefKey, string itemKey, int count, bool silent = false, string? targetContainerRefKey = null)
    {
        var before = _inner.GetItemCount(containerRefKey, itemKey);
        var ok = _inner.RemoveItem(containerRefKey, itemKey, count, silent, targetContainerRefKey);
        if (ok)
        {
            var after = _inner.GetItemCount(containerRefKey, itemKey);
            int actualRemoved;
            if (before > 0)
            {
                actualRemoved = Math.Max(0, before - after);
                if (actualRemoved == 0)
                {
                    return ok;
                }
            }
            else
            {
                actualRemoved = count;
            }
            _journal.Record(ReplicationDeltaKind.InventoryRemove, containerRefKey, itemKey, numericValue: actualRemoved, boolValue: silent, stringValue: targetContainerRefKey);
        }
        return ok;
    }

    public bool RemoveAllItems(string containerRefKey, string? targetContainerRefKey = null, bool keepOwnership = false)
    {
        var ok = _inner.RemoveAllItems(containerRefKey, targetContainerRefKey, keepOwnership);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.InventoryRemove, containerRefKey, "*", boolValue: keepOwnership, stringValue: targetContainerRefKey);
        }
        return ok;
    }

    public bool EquipItem(string actorRefKey, string itemKey, bool preventRemoval = false, bool silent = false)
    {
        var ok = _inner.EquipItem(actorRefKey, itemKey, preventRemoval, silent);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.InventoryEquip, actorRefKey, itemKey, boolValue: true, numericValue: preventRemoval ? 1.0 : 0.0);
        }
        return ok;
    }

    public bool UnequipItem(string actorRefKey, string itemKey, bool preventEquip = false, bool silent = false)
    {
        var ok = _inner.UnequipItem(actorRefKey, itemKey, preventEquip, silent);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.InventoryEquip, actorRefKey, itemKey, boolValue: false, numericValue: preventEquip ? 1.0 : 0.0);
        }
        return ok;
    }

    public bool IsItemEquipped(string actorRefKey, string itemKey) => _inner.IsItemEquipped(actorRefKey, itemKey);

    public IReadOnlyList<InventoryItemEntry> GetInventoryItems(string containerRefKey) => _inner.GetInventoryItems(containerRefKey);

    public double GetTotalWeight(string containerRefKey) => _inner.GetTotalWeight(containerRefKey);

    public bool HasKeywordInInventory(string containerRefKey, string keywordKey) => _inner.HasKeywordInInventory(containerRefKey, keywordKey);

    public void UnequipAll(string actorRefKey)
    {
        _inner.UnequipAll(actorRefKey);
        _journal.Record(ReplicationDeltaKind.InventoryEquip, actorRefKey, "*", boolValue: false);
    }

    public void UnequipSlot(string actorRefKey, int slot)
    {
        _inner.UnequipSlot(actorRefKey, slot);
        _journal.Record(ReplicationDeltaKind.InventoryEquip, actorRefKey, "slot", numericValue: slot, boolValue: false);
    }

    public bool WornHasKeyword(string actorRefKey, string keywordKey) => _inner.WornHasKeyword(actorRefKey, keywordKey);

    public bool AttachModToInventoryItem(string holderRefKey, string itemKey, string modKey)
    {
        var ok = _inner.AttachModToInventoryItem(holderRefKey, itemKey, modKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.InventoryEquip, holderRefKey, itemKey, boolValue: true, stringValue: modKey);
        }
        return ok;
    }

    public string? WorkshopKeyOf(string refKey) => _inner.WorkshopKeyOf(refKey);

    public IReadOnlyDictionary<string, int>? ComponentYieldOf(string itemKey) => _inner.ComponentYieldOf(itemKey);

    public IReadOnlyList<string> WorkshopOwnedObjects(string workshopKey, string actorKey) => _inner.WorkshopOwnedObjects(workshopKey, actorKey);
}

internal sealed class ReplicatedQuestSceneService : IQuestSceneService
{
    private readonly IQuestSceneService _inner;
    private readonly ReplicationJournal _journal;

    public ReplicatedQuestSceneService(IQuestSceneService inner, ReplicationJournal journal)
    {
        _inner = inner;
        _journal = journal;
    }

    public bool IsQuestRunning(string questKey) => _inner.IsQuestRunning(questKey);

    public bool IsQuestCompleted(string questKey) => _inner.IsQuestCompleted(questKey);

    public bool IsQuestStopped(string questKey) => _inner.IsQuestStopped(questKey);

    public bool IsQuestStopping(string questKey) => _inner.IsQuestStopping(questKey);

    public int GetQuestStage(string questKey) => _inner.GetQuestStage(questKey);

    public bool IsQuestStageDone(string questKey, int stage) => _inner.IsQuestStageDone(questKey, stage);

    public IReadOnlyList<string> GetQuestVariableNames(string questKey) => _inner.GetQuestVariableNames(questKey);

    public double? GetQuestVariable(string questKey, string name) => _inner.GetQuestVariable(questKey, name);

    public bool StartQuest(string questKey)
    {
        var ok = _inner.StartQuest(questKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.QuestState, questKey, "start", boolValue: true);
        }
        return ok;
    }

    public bool StopQuest(string questKey)
    {
        var ok = _inner.StopQuest(questKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.QuestState, questKey, "stop", boolValue: false);
        }
        return ok;
    }

    public bool CompleteQuest(string questKey)
    {
        var ok = _inner.CompleteQuest(questKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.QuestState, questKey, "complete", boolValue: true);
        }
        return ok;
    }

    public bool SetQuestStage(string questKey, int stage)
    {
        var ok = _inner.SetQuestStage(questKey, stage);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.QuestStage, questKey, numericValue: stage);
        }
        return ok;
    }

    public bool SetObjectiveDisplayed(string questKey, int objectiveIndex, bool displayed, bool force = false)
    {
        var ok = _inner.SetObjectiveDisplayed(questKey, objectiveIndex, displayed, force);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.QuestObjective, questKey, "displayed", numericValue: objectiveIndex, boolValue: displayed);
        }
        return ok;
    }

    public bool SetObjectiveCompleted(string questKey, int objectiveIndex, bool completed)
    {
        var ok = _inner.SetObjectiveCompleted(questKey, objectiveIndex, completed);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.QuestObjective, questKey, "completed", numericValue: objectiveIndex, boolValue: completed);
        }
        return ok;
    }

    public string? ResolveAlias(string questKey, string aliasName) => _inner.ResolveAlias(questKey, aliasName);

    public bool IsQuestKnown(string questKey) => _inner.IsQuestKnown(questKey);

    public bool ApplyQuestStart(string questKey)
    {
        var ok = _inner.ApplyQuestStart(questKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.QuestState, questKey, "apply_start", boolValue: true);
        }
        return ok;
    }

    public bool IsQuestActive(string questKey) => _inner.IsQuestActive(questKey);

    public bool SetQuestActive(string questKey, bool active)
    {
        var ok = _inner.SetQuestActive(questKey, active);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.QuestState, questKey, "active", boolValue: active);
        }
        return ok;
    }

    public bool ResetQuest(string questKey)
    {
        var ok = _inner.ResetQuest(questKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.QuestState, questKey, "reset", boolValue: false);
        }
        return ok;
    }

    public bool IsObjectiveDisplayed(string questKey, int objectiveIndex) => _inner.IsObjectiveDisplayed(questKey, objectiveIndex);

    public bool IsObjectiveCompleted(string questKey, int objectiveIndex) => _inner.IsObjectiveCompleted(questKey, objectiveIndex);

    public bool IsObjectiveFailed(string questKey, int objectiveIndex) => _inner.IsObjectiveFailed(questKey, objectiveIndex);

    public bool SetObjectiveFailed(string questKey, int objectiveIndex, bool failed)
    {
        var ok = _inner.SetObjectiveFailed(questKey, objectiveIndex, failed);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.QuestObjective, questKey, "failed", numericValue: objectiveIndex, boolValue: failed);
        }
        return ok;
    }

    public bool CompleteAllObjectives(string questKey)
    {
        var ok = _inner.CompleteAllObjectives(questKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.QuestObjective, questKey, "complete_all", boolValue: true);
        }
        return ok;
    }

    public bool FailAllObjectives(string questKey)
    {
        var ok = _inner.FailAllObjectives(questKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.QuestObjective, questKey, "fail_all", boolValue: true);
        }
        return ok;
    }

    public bool ForceAliasToReference(string questKey, string aliasName, string refKey)
    {
        var ok = _inner.ForceAliasToReference(questKey, aliasName, refKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.QuestAlias, questKey, aliasName, boolValue: true, stringValue: refKey);
        }
        return ok;
    }

    public bool ClearAlias(string questKey, string aliasName)
    {
        var ok = _inner.ClearAlias(questKey, aliasName);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.QuestAlias, questKey, aliasName, boolValue: false);
        }
        return ok;
    }

    public bool StartScene(string sceneKey)
    {
        var ok = _inner.StartScene(sceneKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.SceneState, sceneKey, "start", boolValue: true);
        }
        return ok;
    }

    public bool StopScene(string sceneKey)
    {
        var ok = _inner.StopScene(sceneKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.SceneState, sceneKey, "stop", boolValue: false);
        }
        return ok;
    }

    public bool IsScenePlaying(string sceneKey) => _inner.IsScenePlaying(sceneKey);

    public QuestStageStatus GetQuestStatus(string questKey) => _inner.GetQuestStatus(questKey);

    public void ShowBarterMenu(string actorRefKey) => _inner.ShowBarterMenu(actorRefKey);

    public void OpenActorInventory(string actorRefKey, bool force) => _inner.OpenActorInventory(actorRefKey, force);

    public bool IsInDialogueWithPlayer(string refKey) => _inner.IsInDialogueWithPlayer(refKey);

    public void StartDialogueCamera(string? targetRefKey) => _inner.StartDialogueCamera(targetRefKey);

    public void StopDialogueCamera() => _inner.StopDialogueCamera();

    public bool IsActorInScene(string actorRefKey) => _inner.IsActorInScene(actorRefKey);

    public void PauseScene(string sceneKey, bool paused)
    {
        _inner.PauseScene(sceneKey, paused);
        _journal.Record(ReplicationDeltaKind.SceneState, sceneKey, "pause", boolValue: paused);
    }

    public bool QuestHasObjective(string questKey, int objectiveIndex) => _inner.QuestHasObjective(questKey, objectiveIndex);

    public string? OwningQuestOfTopicInfo(string infoKey) => _inner.OwningQuestOfTopicInfo(infoKey);

    public string? DialogueTargetOf(string actorRefKey) => _inner.DialogueTargetOf(actorRefKey);

    public string? CurrentSceneOf(string refKey) => _inner.CurrentSceneOf(refKey);

    public bool TryGetPackageOwningQuest(string packageKey, out string? quest) => _inner.TryGetPackageOwningQuest(packageKey, out quest);

    public string? OwningQuestOfScene(string sceneKey) => _inner.OwningQuestOfScene(sceneKey);

    public EngineRefHandle ResolveAliasReference(string refKey) => _inner.ResolveAliasReference(refKey);

    public bool TryGetAliasLocation(string questKey, int aliasId, out string? location) => _inner.TryGetAliasLocation(questKey, aliasId, out location);

    public IReadOnlyList<string> GetAliasCollectionMembers(string questKey, int aliasId) => _inner.GetAliasCollectionMembers(questKey, aliasId);

    public bool AddAliasCollectionMember(string questKey, int aliasId, string refKey)
    {
        var ok = _inner.AddAliasCollectionMember(questKey, aliasId, refKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.QuestAlias, questKey, "collection_add", numericValue: aliasId, boolValue: true, stringValue: refKey);
        }
        return ok;
    }

    public bool RemoveAliasCollectionMember(string questKey, int aliasId, string refKey)
    {
        var ok = _inner.RemoveAliasCollectionMember(questKey, aliasId, refKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.QuestAlias, questKey, "collection_remove", numericValue: aliasId, boolValue: false, stringValue: refKey);
        }
        return ok;
    }

    public void ClearAliasCollection(string questKey, int aliasId)
    {
        _inner.ClearAliasCollection(questKey, aliasId);
        _journal.Record(ReplicationDeltaKind.QuestAlias, questKey, "collection_clear", numericValue: aliasId);
    }

    public void SpeakTopic(string speakerRefKey, string topicKey, bool inPlayersHead)
    {
        _inner.SpeakTopic(speakerRefKey, topicKey, inPlayersHead);
        _journal.Record(ReplicationDeltaKind.SceneState, speakerRefKey, "speak_topic", boolValue: inPlayersHead, stringValue: topicKey);
    }

    public void SpeakCustom(string speakerRefKey, string keywordKey, bool inPlayersHead)
    {
        _inner.SpeakCustom(speakerRefKey, keywordKey, inPlayersHead);
        _journal.Record(ReplicationDeltaKind.SceneState, speakerRefKey, "speak_custom", boolValue: inPlayersHead, stringValue: keywordKey);
    }
}

internal sealed class ReplicatedAudioVisualService : IAudioVisualService
{
    private readonly IAudioVisualService _inner;
    private readonly ReplicationJournal _journal;

    public ReplicatedAudioVisualService(IAudioVisualService inner, ReplicationJournal journal)
    {
        _inner = inner;
        _journal = journal;
    }

    public AudioPlayHandle PlaySound(string soundKey, string? sourceRefKey = null)
    {
        var handle = _inner.PlaySound(soundKey, sourceRefKey);
        if (handle.IsValid)
        {
            _journal.Record(ReplicationDeltaKind.AudioPlay, soundKey, sourceRefKey ?? string.Empty, numericValue: handle.InstanceId);
        }
        return handle;
    }

    public bool StopSound(AudioPlayHandle handle)
    {
        var ok = _inner.StopSound(handle);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.AudioStop, string.Empty, numericValue: handle.InstanceId);
        }
        return ok;
    }

    public bool SetSoundVolume(AudioPlayHandle handle, float volume)
    {
        var ok = _inner.SetSoundVolume(handle, volume);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.AudioEnvironment, "volume", numericValue: volume, stringValue: handle.InstanceId.ToString(CultureInfo.InvariantCulture));
        }
        return ok;
    }

    public OpenCommonwealth.Services.Audio.RadioBroadcaster PlayerRadio => _inner.PlayerRadio;

    public double? ListenerDistanceTo(string refKey) => _inner.ListenerDistanceTo(refKey);

    public void LoadRadioStations() => _inner.LoadRadioStations();

    public bool SetMusicTypeActive(string musicTypeKey, bool active)
    {
        var ok = _inner.SetMusicTypeActive(musicTypeKey, active);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.AudioEnvironment, musicTypeKey, "music", boolValue: active);
        }
        return ok;
    }

    public bool SetRadioStationActive(string radioRefKey, bool active)
    {
        var ok = _inner.SetRadioStationActive(radioRefKey, active);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.AudioEnvironment, radioRefKey, "radio", boolValue: active);
        }
        return ok;
    }

    public bool IsRadioStationActive(string radioRefKey) => _inner.IsRadioStationActive(radioRefKey);

    public bool ApplyImageSpaceModifier(string imodKey, double strength = 1.0, double crossFadeSeconds = 0.0)
    {
        var ok = _inner.ApplyImageSpaceModifier(imodKey, strength, crossFadeSeconds);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.AudioEnvironment, imodKey, "imod_apply", numericValue: strength);
        }
        return ok;
    }

    public bool CrossFadeImageSpaceModifier(string imodKey, double fadeSeconds)
    {
        var ok = _inner.CrossFadeImageSpaceModifier(imodKey, fadeSeconds);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.AudioEnvironment, imodKey, "imod_crossfade", numericValue: fadeSeconds);
        }
        return ok;
    }

    public bool PopImageSpaceModifier(string imodKey, string? targetImodKey = null, double crossFadeSeconds = 0.0)
    {
        var ok = _inner.PopImageSpaceModifier(imodKey, targetImodKey, crossFadeSeconds);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.AudioEnvironment, imodKey, "imod_pop", numericValue: crossFadeSeconds, stringValue: targetImodKey);
        }
        return ok;
    }

    public bool RemoveImageSpaceModifier(string imodKey)
    {
        var ok = _inner.RemoveImageSpaceModifier(imodKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.AudioEnvironment, imodKey, "imod_remove");
        }
        return ok;
    }

    public bool RemoveCrossFadeImageSpaceModifiers(double fadeSeconds = 1.0)
    {
        var ok = _inner.RemoveCrossFadeImageSpaceModifiers(fadeSeconds);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.AudioEnvironment, "imod_remove_crossfade", numericValue: fadeSeconds);
        }
        return ok;
    }

    public bool TriggerScreenFade(bool fadeOut, double durationSeconds, uint colorRgba = 0x000000FF)
    {
        var ok = _inner.TriggerScreenFade(fadeOut, durationSeconds, colorRgba);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.AudioEnvironment, "screen_fade", numericValue: durationSeconds, boolValue: fadeOut);
        }
        return ok;
    }

    public bool TriggerScreenFade(bool fadeOut, bool blackFade, double delaySeconds, double durationSeconds, bool stayFaded)
    {
        var ok = _inner.TriggerScreenFade(fadeOut, blackFade, delaySeconds, durationSeconds, stayFaded);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.AudioEnvironment, "screen_fade_held", numericValue: durationSeconds, boolValue: fadeOut);
        }
        return ok;
    }

    public bool SetSoundSnapshotActive(string snapshotKey, bool active)
    {
        var ok = _inner.SetSoundSnapshotActive(snapshotKey, active);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.AudioEnvironment, snapshotKey, "sound_snapshot", boolValue: active);
        }
        return ok;
    }

    public EffectShaderPlan? PlanEffectShader(string effectShaderKey, double durationSeconds) => _inner.PlanEffectShader(effectShaderKey, durationSeconds);

    public bool ApplyEffectShader(string targetRefKey, EffectShaderPlan plan)
    {
        var ok = _inner.ApplyEffectShader(targetRefKey, plan);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.AudioEnvironment, targetRefKey, "effect_shader_apply", numericValue: plan.DurationSeconds, stringValue: plan.EffectShaderKey);
        }
        return ok;
    }

    public bool RemoveEffectShader(string targetRefKey, string effectShaderKey)
    {
        var ok = _inner.RemoveEffectShader(targetRefKey, effectShaderKey);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.AudioEnvironment, targetRefKey, "effect_shader_remove", stringValue: effectShaderKey);
        }
        return ok;
    }

    public bool DispatchMagicEffectArt(MagicEffectDispatchEvent dispatch)
    {
        var ok = _inner.DispatchMagicEffectArt(dispatch);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.AudioEnvironment, dispatch.MagicEffectKey, "magic_effect_art", numericValue: dispatch.Magnitude, stringValue: dispatch.TargetRefKey);
        }
        return ok;
    }

    public bool PlayParticleEffect(ParticleEffectEvent playback)
    {
        var ok = _inner.PlayParticleEffect(playback);
        if (ok)
        {
            _journal.Record(ReplicationDeltaKind.AudioEnvironment, playback.SourceRecordKey, "particle_effect", numericValue: playback.DurationSeconds, stringValue: playback.ModelPath);
        }
        return ok;
    }

    public void AdvanceVisualEffects(double deltaSeconds) => _inner.AdvanceVisualEffects(deltaSeconds);

    public int ActiveEffectShaders => _inner.ActiveEffectShaders;

    public int ActiveParticleEffects => _inner.ActiveParticleEffects;
}

internal sealed class ReplicatedUiMenuService : IUiMenuService
{
    private readonly IUiMenuService _inner;
    private readonly ReplicationJournal _journal;

    public ReplicatedUiMenuService(IUiMenuService inner, ReplicationJournal journal)
    {
        _inner = inner;
        _journal = journal;
    }

    public bool IsInMenuMode() => _inner.IsInMenuMode();

    public bool IsMenuOpen(string menuName) => _inner.IsMenuOpen(menuName);

    public bool OpenMenu(string menuName) => _inner.OpenMenu(menuName);

    public bool CloseMenu(string menuName) => _inner.CloseMenu(menuName);

    public MenuModalMode GetActiveModalMode() => _inner.GetActiveModalMode();

    public void ShowNotification(string text)
    {
        _inner.ShowNotification(text);
        _journal.Record(ReplicationDeltaKind.UiNotification, "notification", stringValue: text);
    }

    public void ShowMessageBox(string text)
    {
        _inner.ShowMessageBox(text);
        _journal.Record(ReplicationDeltaKind.UiNotification, "message_box", stringValue: text);
    }

    public void ShowInteractiveMessage(string text, Action<int> onAnswered, CancellationToken cancellationToken = default) =>
        _inner.ShowInteractiveMessage(text, onAnswered, cancellationToken);

    public void ShowTerminalText(string text)
    {
        _inner.ShowTerminalText(text);
        _journal.Record(ReplicationDeltaKind.UiNotification, "terminal", stringValue: text);
    }

    public EngineValue GetMenuValue(string menuName, string memberPath) => _inner.GetMenuValue(menuName, memberPath);

    public void SetMenuValue(string menuName, string memberPath, EngineValue value) => _inner.SetMenuValue(menuName, memberPath, value);

    public EngineValue InvokeMenuMember(string menuName, string memberPath, IReadOnlyList<EngineValue> arguments) =>
        _inner.InvokeMenuMember(menuName, memberPath, arguments);
}
