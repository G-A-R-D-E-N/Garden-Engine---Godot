using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Swf;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class PlayerMenuHudFixTests
{
    private const string Ticks = HudArt.CrosshairBase + "/CrosshairTicks_mc";

    private static WeaponInfo Weapon(int animationType) =>
        new(new WeaponCore(animationType, null, 6, 20, 0, 3000, 1), new WeaponTiming(new WeaponAnimationTiming(0.5, 0, 0), new WeaponPerformance(0, 0, 0), new WeaponTimingFlags(hasScope: false)), new WeaponLinks(null, null, null));

    [Fact]
    public void Fast_travel_names_the_location_not_the_record_id()
    {
        var map = new MapModel(new MapBounds(0, 0, 1000, 1000), 800, 500, [new MapMarker("0001:Game.esm", "Far Town", "location", 800, 800)]);

        Assert.Equal("Far Town", map.TravelName("0001:Game.esm"));
        Assert.Equal("missing", map.TravelName("missing"));
    }

    [Fact]
    public void Only_a_box_with_a_cancel_button_can_be_dismissed()
    {
        Assert.False(MessageBoxDismissal.Allowed(null));
        Assert.True(MessageBoxDismissal.Allowed(ConfirmationPrompt.Cancel));

        var chosen = new List<int>();
        var answer = MessageBoxDismissal.Leavable(chosen.Add);
        answer(MessageBoxDismissal.Leave);
        answer(0);

        Assert.Equal(new[] { 0 }, chosen);
    }

    [Theory]
    [InlineData(9, true)]
    [InlineData(1, false)]
    public void Iron_sights_hide_the_crosshair_for_a_ranged_weapon_only(int animationType, bool hidden)
    {
        var aiming = false;
        var source = new WeaponScopeSource(() => aiming, () => Weapon(animationType), _ => null);
        var state = new HudState();
        state.Scope.Sync(source);
        Assert.Contains(Ticks, HudArt.Build(state).Show);

        aiming = true;
        state.Scope.Sync(source);

        Assert.Equal(!hidden, HudArt.Build(state).Show.Contains(Ticks));
        Assert.Equal(hidden, HudArt.Build(state).Hide.Contains(HudStagePlacement.Elements[HudElement.Crosshair].Path));
    }

    [Fact]
    public void Wait_menu_hint_indices_match_the_drawn_hints()
    {
        var hints = SleepWaitArt.Hints(SwfTranslations.Empty, false);

        Assert.Equal(SleepWaitArt.AcceptKeyLabel, hints[SleepWaitArt.OkHint].Key);
        Assert.Equal(SleepWaitArt.CancelKeyLabel, hints[SleepWaitArt.CancelHint].Key);
    }
}
