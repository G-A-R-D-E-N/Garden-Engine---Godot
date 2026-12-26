using Godot;
using OpenCommonwealth.Services.Dialogue;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;

namespace OpenCommonwealth;

internal sealed class PapyrusSaveSection : IPapyrusSaveProvider
{
    [ModuleInitializer]
    internal static void Install() => PapyrusSaveProviders.Current = new PapyrusSaveSection();

    public string? SaveRefusal(Node? cellRoot, bool bedSave = false) => PapyrusSaveCoordinator.SaveRefusal(cellRoot, bedSave);

    public string? LoadRefusal(Node cellRoot) => PapyrusSaveCoordinator.LoadRefusal(cellRoot);

    public bool HasLiveSession(Node? cellRoot) => PapyrusSaveCoordinator.HasLiveSession(cellRoot);

    public string? ValidateSaveSession(Node? cellRoot, string? carrySlot, string slot, string filePath) =>
        PapyrusSaveCoordinator.ValidateSaveSession(cellRoot, carrySlot, slot, filePath);

    public bool SettleBeforeSave(Node? cellRoot) => PapyrusRuntime.Of(cellRoot)?.Session?.SettleBeforeSave() ?? true;

    public void WriteQuestSections(Node? cellRoot, string? carrySlot, string slot, string filePath, IDictionary<string, byte[]> sections) =>
        PapyrusSaveCoordinator.WriteQuestSections(cellRoot, carrySlot, slot, filePath, sections);

    public void WriteRuntimeSections(Node? cellRoot, IDictionary<string, byte[]> sections) =>
        PapyrusRuntimeSaveCodec.WriteRuntimeSections(cellRoot, sections);

    public IPapyrusRuntimeSnapshot ParseRuntimeSections(IReadOnlyDictionary<string, byte[]> sections) =>
        PapyrusRuntimeSaveCodec.ParseRuntimeSections(sections);

    public bool TryBuildLoadPlan(Node cellRoot, string slot, IReadOnlyDictionary<string, byte[]> sections, IPapyrusRuntimeSnapshot runtimeSnapshot, out IPapyrusLoadPlan? plan, out string? error) =>
        PapyrusSaveCoordinator.TryBuildLoadPlan(cellRoot, slot, sections, runtimeSnapshot, out plan, out error);

    public bool HasAutosaveContent(Node cellRoot) => PapyrusRuntimeSaveCodec.HasAutosaveContent(cellRoot);

    public void ResetForNewGame()
    {
        EngineLiveState.Store.Reset();
        ActorEnableState.ClearAll();
        ActorMountState.Current.Clear();
        SquadRuntime.Clear();
        PlayerControlLock.Current.Clear();
        PlayImageSpaceHost.Modifiers.Clear();
        Services.Audio.SoundSnapshotStack.Shared.Restore(System.Array.Empty<string>());
        ReferenceOverrides.Current.Clear();
        PapyrusRuntime.Retire();
    }

    public void InspectCoSave(Node? cellRoot, string filePath) => PapyrusSaveCoordinator.InspectCoSave(cellRoot, filePath);
    public void ResetLiveStateAfterLoad(Node? cellRoot)
    {
        EngineLiveState.Store.Reset(clearTalkedToPc: false);
        VoiceFiles.LivePlayerFemale = null;
        CompanionPackDriver.ClearSession();
        if (cellRoot is null || PapyrusRuntime.Find(cellRoot) is not { } runtime) return;
        CompanionPackDriver.WatchSession(runtime);
        runtime.CellHost.PlayerLoadedGame();
    }
}
