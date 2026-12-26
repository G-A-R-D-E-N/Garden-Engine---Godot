using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.UI;
using OpenCommonwealth.UI.Bootstrap;

namespace OpenCommonwealth;

internal sealed class PlayerRunBurden
{
    private const float RefreshSeconds = 0.5f;
    private readonly CarryWeightReading _carry = new(() => PlayerItems.Current.Entries, () => UiRecordSources.Current()?.Items, PlayerWeaponRecords.ModRecords());
    private float _wait;
    private bool _blocked;

    public bool Overloaded { get; private set; }

    public bool Blocked(float dt)
    {
        _wait -= dt;
        if (_wait > 0f) return _blocked;
        _wait = RefreshSeconds;
        var weight = _carry.Weight;
        var capacity = PipBoyMapRadioFeed.CarryCapacity();
        Overloaded = OverEncumbrance.Overloaded(weight, capacity);
        var was = _blocked;
        _blocked = OverEncumbrance.BlocksRunning(weight, capacity, Perks);
        if (_blocked && !was && UiRecordSources.Current()?.Records is { } records && OverEncumbrance.Notice(records) is { } text)
            GameUI.Current?.Hud?.Toasts.Post(text, ToastKind.Warning);
        return _blocked;
    }

    private static IBarterPerkSource? Perks()
    {
        using (LoadSession.Hold())
            return GameLoader.HasLoadOrder ? new RadicleBarterPerks(LoadSession.Records, PlayerPerks.Current, string.Empty, null) : null;
    }
}
