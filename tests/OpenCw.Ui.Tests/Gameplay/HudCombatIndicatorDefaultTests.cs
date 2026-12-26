using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Swf;
using Xunit;

namespace OpenCw.Ui.Tests;

public class HudCombatIndicatorDefaultTests
{
    [Fact]
    public void A_directional_hit_with_the_default_duration_points_at_the_hit_fades_and_clears()
    {
        var hud = new HudState();
        hud.DirectionalHits.Record(0);

        var sprite = Assert.Single(HudArt.Build(hud).Sprites, x => x.Template == HudCombatIndicatorsArt.DirectionalHitTemplate);
        Assert.Equal(-Math.PI / 2, sprite.Rotation, 6);

        hud.Tick(HudDirectionalHitIndicator.DefaultDurationSeconds / 2);
        Assert.Equal(0.5, HudArt.Build(hud).Sprites.Single(x => x.Template == HudCombatIndicatorsArt.DirectionalHitTemplate).Alpha, 6);

        hud.Tick(HudDirectionalHitIndicator.DefaultDurationSeconds);
        Assert.Contains(HudCombatIndicatorsArt.DirectionalHitBase, HudArt.Build(hud).Hide);
    }
}
