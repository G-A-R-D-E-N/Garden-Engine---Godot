using System;
using OpenCommonwealth.Services.Papyrus.Natives;

namespace OpenCommonwealth;

internal sealed class PapyrusStartupHost(PapyrusWorldHostDependencies deps) : IStartupNativeHost
{
    public void Log(string message) => PapyrusBinderLog.Print(message);
    public bool HasDifficulty => false;
    public int Difficulty() => throw new InvalidOperationException();
    public bool HasIsPluginInstalled => true;
    public bool IsPluginInstalled(string name) => deps.GetSession()?.Services is { } live
        ? live.WorldQuery.IsPluginInstalled(name)
        : PapyrusRecordBinder.IsPluginInstalledFromLoadOrder(name);
    public bool HasSetPlayerAiDriven => false;
    public void SetPlayerAiDriven(bool driven) => throw new InvalidOperationException();
    public bool HasRequestAutoSave => true;
    public void RequestAutoSave() => PapyrusRecordBinder.QueueScriptSave(true);
    public bool HasRequestSave => true;
    public void RequestSave() => PapyrusRecordBinder.QueueScriptSave(false);
    public bool HasIsInMenuMode => true;
    public bool IsInMenuMode() => deps.HostNode.GetTree().Paused;
    public bool HasRealHoursPlayed => true;
    public double? RealHoursPlayed() => GameSaveService.PlayTime?.TotalHours;
    public bool HasStopSoundInstance => true;
    public void StopSoundInstance(int instance) => deps.References.Audio.StopScriptSound(instance);
    public bool HasSetCamSwitch => true;
    public void SetCamSwitch(string layer, bool enabled) => PapyrusRecordBinder.SetCamSwitch(layer, enabled);
    public bool HasSetMusicType => false;
    public void SetMusicType(string music, bool active) => throw new InvalidOperationException();
    public bool HasChangeImageSpace => true;
    public void ChangeImageSpace(string? key, bool apply, double seconds) => PapyrusStartupHookHost.ChangeImageSpace(key, apply, seconds);
    public bool HasPopImageSpace => true;
    public void PopImageSpace(string from, string? to, double strength) => PapyrusStartupHookHost.PopImageSpace(from, to, strength);
    public bool HasPreloadTargetArea => true;
    public void PreloadTargetArea(string reference) => PapyrusStartupHookHost.PreloadTargetArea(deps.HostNode, deps.IsPlayerReference, deps.GetSession, reference);
    public bool HasSetRadioOn => true;
    public void SetRadioOn(string reference, bool on) => PapyrusAudioUiWiring.SetRadioOn(deps.RefLoops, reference, on);
    public bool HasIsRadioOn => true;
    public bool IsRadioOn(string reference) => deps.RefLoops.IsOn(reference);
    public bool HasHasDirectLos => true;
    public bool HasDirectLos(string viewer, string target, string sourceNode, string targetNode) =>
        PapyrusStartupHookHost.HasDirectLos(deps.HostNode, deps.IsPlayerReference, viewer, target, sourceNode, targetNode);
    public bool HasIsTalking => false;
    public bool IsTalking(string reference) => throw new InvalidOperationException();
    public bool HasMergeNamingRules => false;
    public void MergeNamingRules(string target, string source) => throw new InvalidOperationException();
}

internal sealed class PapyrusChargenHost(PapyrusWorldHostDependencies deps, PapyrusFormLookupPort formLookup) : IChargenNativeHost
{
    public IActorPresentationHost? Presentation { get; } = new PapyrusActorPresentationHost(deps);
    public bool HasCharacter => PlayerController.CaptureAppearance() is not null;
    public string? CharacterName => PlayerController.CaptureAppearance()?.PlayerName;
    public bool MoveTo(string mover, string target, double[] offsets) => deps.References.MoveReference(mover, target, offsets);
    public void Log(string message) => PapyrusBinderLog.Print(message);
    public void EnqueueMenuEvent(string menu, bool opening) => deps.GetLooks()?.EnqueueMenuEvent(menu, opening);
    public bool HasActorValueWriter => true;
    public void SetActorValue(string actor, string value, double amount) =>
        deps.ActorValueOverlay.Set(actor, PapyrusRecordBinder.ResolveActorValueKey(value), amount);
    public string? PlayerRefKey() => PapyrusRecordBinder.LoadedPlayerRefKey();
    public bool HasSoundPlayer => true;
    public int? PlaySound(string sound, string? source) => deps.References.Audio.PlayScriptSound(sound, source);
    public bool? PlayIdle(string actor, string idle) => deps.References.Audio.PlayActorIdle(actor, idle);
    public bool? Is3DLoaded(string reference) => deps.GetSession()?.Services is { } live
        ? live.WorldQuery.IsReferenceLoaded(reference)
        : deps.References.IsReference3DLoaded(reference);
    public bool? TranslateTo(string reference, double x, double y, double z, double rx, double ry, double rz, double speed, double maxRotationSpeed) =>
        deps.References.StartReferenceTranslation(reference, x, y, z, rx, ry, rz, speed, maxRotationSpeed);
    public void StopTranslation(string reference) => deps.References.StopReferenceTranslation(reference);
    public string? CreateLayerId() => PapyrusRecordBinder.AllocateInputLayerId();
    public bool? PlayIdleWithTarget(string actor, string idle, string target) => deps.References.Audio.PlayActorIdleWithTarget(actor, idle, target);
    public void SetEquipped(string actor, string? item) => deps.CarriedForms.Set(actor, item);
    public string? BaseObject(string reference) => PapyrusRecordBinder.ReferenceBaseObject(reference);
    public string? PlayerBaseObject() => PapyrusRecordBinder.PlayerBaseObject();
    public string? FormType(string form) => PapyrusRecordBinder.FormType(form, formLookup.Resolve);
    public bool HasAliasResolver => true;
    public string? ResolveAlias(string quest, int aliasId) => deps.GetSession()?.ResolveQuestAlias?.Invoke(quest, aliasId);
}
