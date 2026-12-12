using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Vats;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class VatsCanvasFormatterTests
{
    [Fact]
    public void FindHitPart_marker_radius_resistances_and_brackets_work_deterministically()
    {
        var positions = new Dictionary<string, (float X, float Y)>
        {
            ["head"] = (100f, 50f),
            ["torso"] = (100f, 120f),
        };

        Assert.Equal("head", VatsCanvasFormatter.FindHitPart(positions, 110f, 50f, VatsCanvasFormatter.MarkerRadius));
        Assert.Null(VatsCanvasFormatter.FindHitPart(positions, 200f, 200f, VatsCanvasFormatter.MarkerRadius));
        Assert.Null(VatsCanvasFormatter.FindHitPart(positions, float.NaN, 50f, VatsCanvasFormatter.MarkerRadius));
        Assert.Null(VatsCanvasFormatter.FindHitPart(positions, 100f, 50f, -1f));

        Assert.Equal(24f, VatsCanvasFormatter.ComputeMarkerRadius(selected: false), 3);
        Assert.Equal(30f, VatsCanvasFormatter.ComputeMarkerRadius(selected: true), 3);

        Assert.Equal(string.Empty, VatsCanvasFormatter.FormatResistances(new VatsResistance[0]));
        Assert.Equal(
            "DMG 15   RAD IMMUNE",
            VatsCanvasFormatter.FormatResistances(new[]
            {
                new VatsResistance("DMG", "15"),
                new VatsResistance("RAD", "0", Immune: true),
            }));

        Assert.Equal("[[[", VatsCanvasFormatter.FormatQueuedBrackets(3, 3, VatsMenuModel.MaxBrackets));
        Assert.Equal("[[[[ x6", VatsCanvasFormatter.FormatQueuedBrackets(4, 6, VatsMenuModel.MaxBrackets));
        Assert.Equal(0, VatsCanvasFormatter.RecentShotsStartIndex(4));
        Assert.Equal(4, VatsCanvasFormatter.RecentShotsStartIndex(10));
    }

    [Fact]
    public void Shot_part_lookup_and_line_formatting_cover_hit_miss_skipped_and_fallback()
    {
        var targets = new[]
        {
            new VatsTarget(
                "raider",
                "Raider",
                5,
                1.0,
                true,
                new VatsResistance[0],
                new[] { new VatsPart("head", "Head", 85, 1.0, false, 20) }),
        };

        var hit = new VatsShot(new VatsQueued("raider", "head", 20), 85, VatsShotResult.Hit);
        var miss = new VatsShot(new VatsQueued("raider", "head", 20), 40, VatsShotResult.Miss);
        var skipped = new VatsShot(new VatsQueued("raider", "missing_part", 20), 0, VatsShotResult.Skipped);

        Assert.Equal("Head", VatsCanvasFormatter.ResolveShotPartName(hit, targets));
        Assert.Equal("missing_part", VatsCanvasFormatter.ResolveShotPartName(skipped, targets));
        Assert.Equal("HIT  HEAD  85%", VatsCanvasFormatter.FormatShotLine(hit, targets));
        Assert.Equal("MISS  HEAD  40%", VatsCanvasFormatter.FormatShotLine(miss, targets));
        Assert.Equal("NO SHOT  MISSING_PART", VatsCanvasFormatter.FormatShotLine(skipped, targets));
    }
}
