using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Menus;
using Xunit;

namespace OpenCw.Ui.Tests
{
    public sealed class MenuThemePaletteTests
    {
        [Fact]
        public void Accent_updates_dynamically_from_hud_color_and_falls_back_to_brushed_brass()
        {
            MenuThemePalette.ResetToDefault();
            try
            {
                Assert.False(MenuThemePalette.IsCustomized);
                Assert.Equal(MenuThemePalette.DefaultBrass, MenuThemePalette.Accent);
                Assert.False(MenuThemePalette.IsHudColorCustomized(0.0706, 1.0, 0.0824));
                Assert.True(MenuThemePalette.IsHudColorCustomized(0.20, 0.75, 1.0));

                int notifications = 0;
                void Handler() => notifications++;
                MenuThemePalette.Changed += Handler;
                try
                {
                    var beforeVersion = MenuThemePalette.Version;
                    MenuThemePalette.ApplyHudColor(new HudColor(0.20, 0.75, 1.0), customized: true);

                    Assert.True(MenuThemePalette.IsCustomized);
                    Assert.Equal(beforeVersion + 1, MenuThemePalette.Version);
                    Assert.Equal(1, notifications);
                    Assert.Equal(0.20f, MenuThemePalette.Accent.R, 3);
                    Assert.Equal(0.75f, MenuThemePalette.Accent.G, 3);
                    Assert.Equal(1.0f, MenuThemePalette.Accent.B, 3);

                    MenuThemePalette.ApplyHudColor(new HudColor(0.01, 0.01, 0.01), customized: true);
                    var luma = 0.2126f * MenuThemePalette.Accent.R + 0.7152f * MenuThemePalette.Accent.G + 0.0722f * MenuThemePalette.Accent.B;
                    Assert.True(luma >= 0.23f);
                    Assert.Equal(2, notifications);

                    MenuThemePalette.ApplyHudColor(HudColor.Default, customized: false);
                    Assert.False(MenuThemePalette.IsCustomized);
                    Assert.Equal(MenuThemePalette.DefaultBrass, MenuThemePalette.Accent);
                    Assert.Equal(3, notifications);
                }
                finally
                {
                    MenuThemePalette.Changed -= Handler;
                }
            }
            finally
            {
                MenuThemePalette.ResetToDefault();
            }
        }
    }
}
