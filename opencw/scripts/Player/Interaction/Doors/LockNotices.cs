using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.UI;

namespace OpenCommonwealth;

internal static class LockNotices
{
    public static bool Stops(Node host, IRecordReader records, ILockFacts facts, string refKey)
    {
        LockActivation activation;
        using (LoadSession.Hold())
            activation = LockGate.Activate(facts, refKey, ContainerLedger.Current, () => HasPick(records), level => PerkAllows(records, level));
        if (activation.Setting is { } setting) Show(host, setting, activation);
        return activation.Stops;
    }

    private static bool HasPick(IRecordReader records) =>
        records.FindEditorId(BobbyPinSessions.EditorId, BobbyPinSessions.Signature) is not { } pin
        || PlayerItems.Current.CountOf(pin) > 0
        || LockpickLauncher.HasMasterKey(records, PlayerItems.Current);

    private static bool PerkAllows(IRecordReader records, LockLevel level)
    {
        var perks = new RadicleBarterPerks(LoadSession.Records, PlayerPerks.Current, string.Empty,
            new PlayerRecipeFacts(PlayerItems.Current, () => PlayerLevelSource.Current, PlayerPerks.Current, records: () => records, keywords: () => EngineLiveState.Store.Keywords));
        var gate = DevicePerkGates.LockpickGate(PlayerIdentity.PlayerRefKey, level, new EntryPointPerkTiers(perks, records));
        return gate.Allowed || gate.Incomplete;
    }

    private static void Show(Node host, string setting, LockActivation activation)
    {
        var opened = activation.Access == LockAccess.KeyUnlock;
        var text = LockMessages.Text(setting, activation.KeyName, opened ? string.Empty : PlacedContainerInventory.LockedText);
        if (text.Length > 0) GameUI.Current?.Hud.Toasts.Post(text, opened ? ToastKind.Info : ToastKind.Warning);
        if (opened && InteractionSoundMap.LockpickEditorId("unlock") is { } sound) MenuSounds.PlayEditorId(host, sound);
    }
}
