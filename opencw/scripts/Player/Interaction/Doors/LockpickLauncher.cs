using System;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.UI;
using OpenCommonwealth.UI.Lockpick;

namespace OpenCommonwealth;

public static class LockpickLauncher
{
    private sealed class PerkLockpickSweetSpot(RadicleBarterPerks perks) : ILockpickSweetSpot
    {
        public double Adjust(string lockId, double value) => PlayerPerkValues.Apply(perks, PlayerPerkValues.LockpickSweetSpot, value);
    }

    // Requires: main thread only. False means nothing was shown; otherwise finished runs once with whether the lock came open.
    public static bool Start(string refKey, Action<bool> finished)
    {
        var ui = GameUI.Current;
        var sources = UiRecordSources.Current();
        if (ui is null || sources is null) return false;
        LockpickMenuModel? model;
        string reason;
        using (LoadSession.Hold())
        {
            var pinKey = sources.Records.FindEditorId(BobbyPinSessions.EditorId, BobbyPinSessions.Signature);
            IPinStock? pins = pinKey is null ? null : new PlayerPinStock(PlayerItems.Current, pinKey);
            var perks = new RadicleBarterPerks(LoadSession.Records, PlayerPerks.Current, string.Empty,
                new PlayerRecipeFacts(PlayerItems.Current, () => PlayerLevelSource.Current, PlayerPerks.Current));
            model = LockpickMenuModel.TryOpen(sources.Lockpicking(new BobbyPinSessions(pins,
                new PerkLockpickSweetSpot(perks))), refKey, out reason);
        }
        if (model is null) return ui.OpenMessage(reason, new[] { ("OK", 0) }, _ => { });
        var menu = new LockpickMenu(model);
        menu.Finished += (outcome, _) =>
        {
            if (outcome == LockpickOutcome.Unlocked) Services.Ui.Character.PlayerStats.Current.Add(Services.Ui.Character.PlayerStats.LocksPicked);
            finished(outcome == LockpickOutcome.Unlocked);
        };
        return ui.OpenMenu(menu);
    }
}
