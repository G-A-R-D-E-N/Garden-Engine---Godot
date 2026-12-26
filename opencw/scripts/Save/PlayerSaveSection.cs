using Godot;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Looks;

namespace OpenCommonwealth;

internal interface IPlayerLoadSnapshot
{
    void Apply(int playerLevel);
}

internal interface IPlayerSaveProvider
{
    void WriteSections(IDictionary<string, byte[]> sections);
    IPlayerLoadSnapshot ParseLoad(IReadOnlyDictionary<string, byte[]> sections);
    bool HasAutosaveContent();
    void ResetForNewGame();
    string CapturePlayerName();
    string CaptureLocationName();
    string DetectHostScene(Node? cellRoot);
}

internal sealed class PlayerSaveSection : IPlayerSaveProvider
{
    private readonly PlayerPlaceTracker _places = new();

    private sealed class SavedPlayerSnapshot(
        PlayerPlaceTracker places,
        PlayerPlace? place,
        VitalsSave? vitals,
        ControllerActionSnapshot? actionState,
        string? bodySex,
        CharGenAppearanceState? appearance,
        PlayerSessionState? session) : IPlayerLoadSnapshot
    {
        public void Apply(int playerLevel)
        {
            places.RestorePlace(place);
            PlayerController.ApplyActionState(actionState);
            PlayerController.ApplyBodySex(bodySex);
            PlayerController.ApplySavedAppearance(appearance);
            PlayerHealth.ApplySnapshot(vitals?.Vitals, playerLevel);
            PlayerVitalsSave.Apply(vitals, null, PlayerLimbs.Current);
            PlayerController.ApplyViewState(session?.View);
            UI.Bootstrap.PipBoyQuestFeed.RestoreTrackedChoice(session?.TrackedQuest);
            PlayerController.ApplyCritMeter(session?.Crit ?? default);
            GameDifficulty.SetSurvivalOptedOut(session?.SurvivalOptedOut ?? false);
        }
    }

    public void WriteSections(IDictionary<string, byte[]> sections)
    {
        Copy(PlayerVitalsSave.Sections(PlayerHealth.Snapshot, PlayerLimbs.Current), sections);
        Copy(ControllerActionSave.Sections(PlayerController.CaptureActionState()), sections);
        Copy(PlayerBodySave.Sections(PlayerController.CaptureBodySex()), sections);
        Copy(PlayerBodySave.AppearanceSections(PlayerController.CaptureAppearance()), sections);
        Copy(PlayerPlaceSave.Sections(_places.CapturePlace()), sections);
        Copy(PlayerSessionSave.Sections(new PlayerSessionState(PlayerController.CaptureViewState(), UI.Bootstrap.PipBoyQuestFeed.TrackedChoice, SpawnService.TokenCounter, PlayerController.CaptureCritMeter(), GameDifficulty.SurvivalOptedOut)), sections);
    }

    public IPlayerLoadSnapshot ParseLoad(IReadOnlyDictionary<string, byte[]> sections)
    {
        var session = PlayerSessionSave.Read(sections);
        // Must run before the load transaction, which can issue new spawn tokens.
        SpawnService.ReserveTokens(session?.SpawnCounter ?? 0);
        return new SavedPlayerSnapshot(
            _places,
            PlayerPlaceSave.Read(sections),
            PlayerVitalsSave.Read(sections),
            ControllerActionSave.Read(sections),
            PlayerBodySave.Read(sections),
            PlayerBodySave.ReadAppearance(sections),
            session);
    }

    public bool HasAutosaveContent() =>
        PlayerController.HasActionStateForAutosave()
        || PlayerHealth.Snapshot is not null
        || PlayerLimbs.Current.All.Count > 0;

    public void ResetForNewGame()
    {
        _places.Reset();
        PlayerLimbs.Current.Clear();
        PlayerHealth.Detach();
        PlayerController.ApplyActionState(null);
        PlayerController.ApplySavedAppearance(null);
        PlayerController.ApplyViewState(new PlayerViewState(false, false, false));
        UI.Bootstrap.PipBoyQuestFeed.RestoreTrackedChoice(null);
        PlayerController.ApplyCritMeter(default);
        GameDifficulty.SetSurvivalOptedOut(false);
    }

    public string CapturePlayerName() => PlayerController.CaptureAppearance()?.PlayerName ?? "";

    public string CaptureLocationName() => PlayerPlaceTracker.CaptureLocationName();

    public string DetectHostScene(Node? cellRoot) => PlayerPlaceTracker.DetectHostScene(cellRoot);

    private static void Copy(IReadOnlyDictionary<string, byte[]> source, IDictionary<string, byte[]> target)
    {
        foreach (var (sectionName, payload) in source) target[sectionName] = payload;
    }
}
