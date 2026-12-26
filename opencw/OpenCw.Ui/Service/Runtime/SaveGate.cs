namespace OpenCommonwealth.Services;

public static class SaveGate
{
    public static bool SanctuarySave(bool canSave, Func<string, bool> save, string slot) =>
        canSave && save(slot);

    public static bool SanctuaryLoad(bool canSave, Func<string, bool> load, string slot) =>
        canSave && load(slot);

    public static string? SaveRefusal(string? papyrusFailure, bool papyrusLoading) =>
        papyrusFailure is { } failure ? $"papyrus failed: {failure}"
        : papyrusLoading ? "papyrus not ready"
        : null;

    public static string? SurvivalSaveRefusal(bool bedSave) =>
        OpenCommonwealth.Core.SurvivalGate.SaveRefusal(bedSave);

    public static string? SurvivalAutosaveRefusal() =>
        OpenCommonwealth.Core.SurvivalGate.AutosaveRefusal();

    public static bool CarriesSlotQuests(bool hasSession, string? carrySlot, string slot) =>
        !hasSession && string.Equals(carrySlot, slot, StringComparison.Ordinal);

    public static string? OtherSlotQuestSaveRefusal(string? carrySlot, string slot) =>
        carrySlot is not null && !string.Equals(carrySlot, slot, StringComparison.Ordinal)
            ? $"quest progress belongs to slot {carrySlot} and no Papyrus session is running"
            : null;

    public static string? LoadRefusal(string? papyrusFailure, bool papyrusLoading) =>
        papyrusFailure is { } failure ? $"papyrus failed: {failure}"
        : papyrusLoading ? "papyrus is still loading"
        : null;

    public static bool SanctuaryCanSave(bool placed, bool startupPending, string? placementFailure) =>
        placed && !startupPending && placementFailure is null;

    public static string? StrictStaleWorldRefusal(bool refuseStale, bool staleWorldVerdict, string? message) =>
        SanctuaryRouteGuards.StrictStaleWorldRefusal(refuseStale, staleWorldVerdict, message);
}
