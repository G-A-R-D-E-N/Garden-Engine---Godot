using System;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.PipBoy;
using Xunit;

namespace OpenCw.Ui.Tests;

public class PipBoyItemPreviewTests
{
    [Theory]
    [InlineData(PipBoyTab.Inventory, true, "0001F669", false, true)]
    [InlineData(PipBoyTab.Stats, true, "0001F669", false, false)]
    [InlineData(PipBoyTab.Inventory, false, "0001F669", false, false)]
    [InlineData(PipBoyTab.Inventory, true, "", false, false)]
    [InlineData(PipBoyTab.Inventory, true, null, false, false)]
    [InlineData(PipBoyTab.Inventory, true, "0001F669", true, false)]
    public void ShouldShowEnablesPreviewOnlyForActiveNonModalInventoryItem(
        PipBoyTab tab, bool usable, string? itemId, bool modalOpen, bool expected) =>
        Assert.Equal(expected, PipBoyItemPreviewLogic.ShouldShow(tab, usable, itemId, modalOpen));

    [Fact]
    public void AdvanceYawRotatesSmoothlyWrapsAndPausesWhenInactive()
    {
        var next = PipBoyItemPreviewLogic.AdvanceYaw(0, 1.0, true);
        Assert.Equal(PipBoyItemPreviewLogic.SpinSpeedRadians, next, 9);
        Assert.Equal(next, PipBoyItemPreviewLogic.AdvanceYaw(next, 1.0, false), 9);
        Assert.Equal(next, PipBoyItemPreviewLogic.AdvanceYaw(next, -0.5, true), 9);
        Assert.Equal(next, PipBoyItemPreviewLogic.AdvanceYaw(next, double.NaN, true), 9);
        var wrapped = PipBoyItemPreviewLogic.AdvanceYaw(Math.PI * 2.0 - 0.1, 1.0, true);
        Assert.InRange(wrapped, 0.0, Math.PI * 2.0);
    }

    [Fact]
    public void FrameBoundsCentersModelComputesDistanceAndRejectsDegenerateBoxes()
    {
        var framed = PipBoyItemPreviewLogic.FrameBounds(new PreviewBox(new PreviewPoint(-1, 2, -3), new PreviewPoint(3, 6, 1)));
        Assert.NotNull(framed);
        Assert.Equal(1.0, framed!.Value.CenterX, 9);
        Assert.Equal(4.0, framed.Value.CenterY, 9);
        Assert.Equal(-1.0, framed.Value.CenterZ, 9);
        Assert.True(framed.Value.Distance > 0);
        Assert.True(framed.Value.Near > 0 && framed.Value.Far > framed.Value.Near);

        Assert.Null(PipBoyItemPreviewLogic.FrameBounds(new PreviewBox(new PreviewPoint(0, 0, 0), new PreviewPoint(0, 0, 0))));
        Assert.Null(PipBoyItemPreviewLogic.FrameBounds(new PreviewBox(new PreviewPoint(2, 0, 0), new PreviewPoint(1, 1, 1))));
        Assert.Null(PipBoyItemPreviewLogic.FrameBounds(new PreviewBox(new PreviewPoint(double.NaN, 0, 0), new PreviewPoint(1, 1, 1))));
    }

    [Fact]
    public void TintColorClampsPipBoyTintWithinSafeBounds()
    {
        var (r, g, b) = PipBoyItemPreviewLogic.TintColor(new HudColor(0.08, 1.0, 0.09));
        Assert.Equal((0.08, 1.0, 0.09), (r, g, b));
        var clamped = PipBoyItemPreviewLogic.TintColor(new HudColor(0.0, 2.0, 0.5));
        Assert.Equal((HudColor.Min, 1.0, 0.5), clamped);
    }

    [Theory]
    [InlineData("Weapons\\10mm\\10mm.nif", "meshes\\Weapons\\10mm\\10mm.nif")]
    [InlineData("meshes/Props/Bottle.nif", "meshes\\Props\\Bottle.nif")]
    [InlineData("/MESHES/Armor/Suit.nif", "MESHES\\Armor\\Suit.nif")]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void NormalizeModelPathPrependsMeshesPrefixAndNormalizesSlashes(string? raw, string? expected) =>
        Assert.Equal(expected, PipBoyItemPreviewLogic.NormalizeModelPath(raw));
}
