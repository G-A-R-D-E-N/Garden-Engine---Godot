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
    // Requires: the Locksmith PERK editor IDs in Fallout4.esm; rank 1..4 maps to the four tiers.
    private static readonly string[] LocksmithEditorIds = ["Locksmith01", "Locksmith02", "Locksmith03", "Locksmith04"];

    private sealed class PerkLockpickSweetSpot(RadicleBarterPerks perks) : ILockpickSweetSpot
    {
        public double Adjust(string lockId, double value) => PlayerPerkValues.Apply(perks, PlayerPerkValues.LockpickSweetSpot, value);
    }

    // Invariant: the skill fed to the GMST curve is the highest held Locksmith rank read from the PERK records themselves (rank 1..4), never a literal tier-to-number mapping; no key or no held rank means no skill.
    private static double LockpickSkill(IRecordReader reader)
    {
        double skill = 0;
        foreach (var editorId in LocksmithEditorIds)
        {
            if (reader.FindEditorId(editorId, "PERK") is not { } key) continue;
            var held = PlayerPerks.Current.RankOf(key);
            if (held > 0) skill = Math.Max(skill, held);
        }
        return skill;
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
                new PlayerRecipeFacts(PlayerItems.Current, () => PlayerLevelSource.Current, PlayerPerks.Current, records: () => sources.Records));
            var tuning = sources.LockpickTuning();
            model = LockpickMenuModel.TryOpen(sources.Lockpicking(new BobbyPinSessions(pins,
                new PerkLockpickSweetSpot(perks), tuning, _ => LockpickSkill(sources.Records))), refKey, out reason);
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
