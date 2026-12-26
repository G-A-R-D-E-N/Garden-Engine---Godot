using OpenCommonwealth.Services.Ui.Menus;
using Xunit;

namespace OpenCw.Ui.Tests.Menus;

public sealed class ButtonHintBarLayoutTests
{
    [Theory]
    [InlineData("Accept", true)]
    [InlineData("Open Map", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("Bad.Name", false)]
    [InlineData("Bad:Name", false)]
    [InlineData("Bad/Name", false)]
    [InlineData("Bad\tName", false)]
    public void IsValidHintName_rejects_blank_forbidden_and_control_characters(string name, bool expected)
    {
        Assert.Equal(expected, ButtonHintBarLayout.IsValidHintName(name));
    }

    [Fact]
    public void Content_multiline_width_size_and_position_clamp_match_layout_rules()
    {
        Assert.Equal("Confirm", ButtonHintBarLayout.FormatButtonContent("", "Confirm"));
        Assert.Equal("Enter\nConfirm", ButtonHintBarLayout.FormatButtonContent("Enter", "Confirm"));

        double maxLine = ButtonHintBarLayout.MeasureMultilineWidth("E\nLongerLabel\nMid", s => s.Length * 10.0);
        Assert.Equal(110.0, maxLine, 4);
        Assert.Equal(0.0, ButtonHintBarLayout.MeasureMultilineWidth("", s => s.Length * 10.0), 4);

        var bounds = new ButtonHintBounds(10.0, 20.0, 300.0, 120.0);
        var metrics = new ButtonHintMetrics(MarginX: 16.0, MarginY: 8.0, ScrollbarWidth: 14.0, HorizontalSeparation: 6.0);

        Assert.Equal(270.0, ButtonHintBarLayout.ComputeAvailableWidth(bounds, metrics), 4);

        var (w1, h1) = ButtonHintBarLayout.ComputeBarSize(100.0, 3, 40.0, bounds, metrics);
        Assert.Equal(142.0, w1, 4);
        Assert.Equal(48.0, h1, 4);

        var (w2, h2) = ButtonHintBarLayout.ComputeBarSize(500.0, 3, 200.0, bounds, metrics);
        Assert.Equal(300.0, w2, 4);
        Assert.Equal(120.0, h2, 4);

        var (x1, y1) = ButtonHintBarLayout.ClampBarPosition(150.0, 50.0, 100.0, 40.0, bounds);
        Assert.Equal(100.0, x1, 4);
        Assert.Equal(50.0, y1, 4);

        var (x2, y2) = ButtonHintBarLayout.ClampBarPosition(0.0, 500.0, 100.0, 40.0, bounds);
        Assert.Equal(10.0, x2, 4);
        Assert.Equal(100.0, y2, 4);
    }
}
