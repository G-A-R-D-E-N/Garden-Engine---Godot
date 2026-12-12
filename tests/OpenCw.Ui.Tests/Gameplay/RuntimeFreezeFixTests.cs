using System;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Navigation;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public class RuntimeFreezeFixTests
{
    [Fact]
    public void TryComputePointsBounds_returns_false_for_empty_span()
    {
        Assert.False(NavShapeMath.TryComputePointsBounds([], out _));
    }

    [Fact]
    public void TryComputePointsBounds_computes_exact_bounds_across_positive_and_negative_points()
    {
        NavPoint3[] pts =
        [
            new(-3f, 2f, -5f),
            new(4f, -1f, 6f),
            new(0f, 8f, 1f),
        ];

        Assert.True(NavShapeMath.TryComputePointsBounds(pts, out var box));
        Assert.Equal(-3f, box.MinX);
        Assert.Equal(-1f, box.MinY);
        Assert.Equal(-5f, box.MinZ);
        Assert.Equal(4f, box.MaxX);
        Assert.Equal(8f, box.MaxY);
        Assert.Equal(6f, box.MaxZ);
    }

    [Fact]
    public void TryComputeHeightMapBounds_rejects_degenerate_dimensions()
    {
        Assert.False(NavShapeMath.TryComputeHeightMapBounds(1, 4, [0f, 1f, 2f, 3f], out _));
        Assert.False(NavShapeMath.TryComputeHeightMapBounds(4, 1, [0.0, 1.0, 2.0, 3.0], out _));
        Assert.False(NavShapeMath.TryComputeHeightMapBounds(4, 4, ReadOnlySpan<float>.Empty, out _));
        Assert.False(NavShapeMath.TryComputeHeightMapBounds(4, 4, ReadOnlySpan<double>.Empty, out _));
    }

    [Fact]
    public void TryComputeHeightMapBounds_centers_xz_and_spans_min_to_max_y()
    {
        float[] heights = [-2.5f, 0f, 4.5f, 1.25f, 3f, -1f];
        Assert.True(NavShapeMath.TryComputeHeightMapBounds(3, 2, heights, out var fBox));
        Assert.Equal(-1f, fBox.MinX, 4);
        Assert.Equal(-2.5f, fBox.MinY, 4);
        Assert.Equal(-0.5f, fBox.MinZ, 4);
        Assert.Equal(1f, fBox.MaxX, 4);
        Assert.Equal(4.5f, fBox.MaxY, 4);
        Assert.Equal(0.5f, fBox.MaxZ, 4);

        double[] dHeights = [-2.5, 0.0, 4.5, 1.25, 3.0, -1.0];
        Assert.True(NavShapeMath.TryComputeHeightMapBounds(3, 2, dHeights, out var dBox));
        Assert.Equal(fBox, dBox);
    }

    [Fact]
    public void BuildBoxTrianglePoints_produces_twelve_triangles_matching_box_extents()
    {
        var pts = NavShapeMath.BuildBoxTrianglePoints(4f, 6f, 2f);

        Assert.Equal(36, pts.Length);
        Assert.True(NavShapeMath.TryComputePointsBounds(pts, out var box));
        Assert.Equal(-2f, box.MinX, 4);
        Assert.Equal(-3f, box.MinY, 4);
        Assert.Equal(-1f, box.MinZ, 4);
        Assert.Equal(2f, box.MaxX, 4);
        Assert.Equal(3f, box.MaxY, 4);
        Assert.Equal(1f, box.MaxZ, 4);
    }

    [Theory]
    [InlineData(false, null, null, false, true)]
    [InlineData(false, "a.wav", "a.wav", true, true)]
    [InlineData(true, null, null, false, false)]
    [InlineData(true, "sound/wind.wav", "SOUND/WIND.WAV", true, false)]
    [InlineData(true, "sound/wind.wav", "sound/wind.wav", false, true)]
    [InlineData(true, "sound/wind.wav", "sound/rain.wav", true, true)]
    [InlineData(true, "sound/wind.wav", null, true, true)]
    [InlineData(true, null, "sound/wind.wav", false, true)]
    public void ShouldSwitchTrack_skips_reload_only_when_started_unchanged_and_playing(
        bool started, string? current, string? next, bool activePlayerValid, bool expected)
    {
        Assert.Equal(expected, CellAudioTransition.ShouldSwitchTrack(started, current, next, activePlayerValid));
    }

    [Theory]
    [InlineData(false, null, null, true)]
    [InlineData(false, "000123:Fallout4.esm", "000123:Fallout4.esm", true)]
    [InlineData(true, null, null, false)]
    [InlineData(true, "000123:Fallout4.esm", "000123:fallout4.esm", false)]
    [InlineData(true, "000123:Fallout4.esm", "000456:Fallout4.esm", true)]
    [InlineData(true, "000123:Fallout4.esm", null, true)]
    [InlineData(true, null, "000123:Fallout4.esm", true)]
    public void ShouldSwitchMusicKey_skips_restart_when_music_type_is_unchanged(
        bool started, string? currentKey, string? nextKey, bool expected)
    {
        Assert.Equal(expected, CellAudioTransition.ShouldSwitchMusicKey(started, currentKey, nextKey));
    }
}

public class CameraPoseRulesTests
{
    [Fact]
    public void For_returns_expected_specs_for_all_camera_modes()
    {
        var fp = OpenCommonwealth.CameraPoseRules.For(OpenCommonwealth.CameraMode.FirstPerson, 3f, 0.5f);
        Assert.Equal(OpenCommonwealth.CameraOffset3.Zero, fp.Offset);
        Assert.Equal(75f, fp.PoseFovDeg);
        Assert.False(fp.BodyVisible);
        Assert.True(fp.AllowsMovement);

        var tp = OpenCommonwealth.CameraPoseRules.For(OpenCommonwealth.CameraMode.ThirdPerson, 3.5f, 0.6f);
        Assert.Equal(new OpenCommonwealth.CameraOffset3(0f, 0.6f, 3.5f), tp.Offset);
        Assert.True(tp.BodyVisible);

        var ads = OpenCommonwealth.CameraPoseRules.For(OpenCommonwealth.CameraMode.IronSights, 3f, 0.5f);
        Assert.Equal(OpenCommonwealth.CameraPoseRules.AimFov, ads.PoseFovDeg);
        Assert.Equal(0.6f, ads.LookScale);

        var furnFirst = OpenCommonwealth.CameraPoseRules.For(OpenCommonwealth.CameraMode.Furniture, 3f, 0.5f, furnitureThirdPerson: false);
        Assert.Equal(OpenCommonwealth.CameraOffset3.Zero, furnFirst.Offset);
        Assert.False(furnFirst.BodyVisible);
        Assert.False(furnFirst.AllowsMovement);
        Assert.Equal(OpenCommonwealth.CameraPoseRules.FurnitureYawLimitRadians, furnFirst.YawLimit, 4);

        var furnThird = OpenCommonwealth.CameraPoseRules.For(OpenCommonwealth.CameraMode.Furniture, 3f, 0.5f, furnitureThirdPerson: true);
        Assert.Equal(new OpenCommonwealth.CameraOffset3(0f, 0.5f, 3f), furnThird.Offset);
        Assert.True(furnThird.BodyVisible);

        var dlg = OpenCommonwealth.CameraPoseRules.For(OpenCommonwealth.CameraMode.Dialogue, 3f, 0.5f);
        Assert.Equal(65f, dlg.PoseFovDeg);
        Assert.True(dlg.AimsAtFocus);
        Assert.False(dlg.BodyVisible);

        var mount = OpenCommonwealth.CameraPoseRules.For(OpenCommonwealth.CameraMode.Mount, 3f, 0.5f);
        Assert.Equal(new OpenCommonwealth.CameraOffset3(0f, 1.0f, 4.2f), mount.Offset);
        Assert.True(mount.BodyVisible);
        Assert.False(mount.AllowsMovement);

        var vats = OpenCommonwealth.CameraPoseRules.For(OpenCommonwealth.CameraMode.Vats, 3f, 0.5f);
        Assert.Equal(60f, vats.PoseFovDeg);
        Assert.True(vats.AimsAtFocus);
        Assert.True(vats.BodyVisible);

        var cg = OpenCommonwealth.CameraPoseRules.For(OpenCommonwealth.CameraMode.CharGen, 3f, 0.5f, charGenDistance: 0.9f, charGenFov: 48f);
        Assert.Equal(new OpenCommonwealth.CameraOffset3(0f, 0f, -0.9f), cg.Offset);
        Assert.Equal(48f, cg.PoseFovDeg);
        Assert.True(cg.AimsAtFocus);

        var unknown = OpenCommonwealth.CameraPoseRules.For((OpenCommonwealth.CameraMode)99, 3f, 0.5f);
        Assert.Equal(fp, unknown);
    }

    [Theory]
    [InlineData(false, false, false, 2.0f, false)]
    [InlineData(false, false, true, 0.0f, true)]
    [InlineData(true, false, false, 0.2f, false)]
    [InlineData(true, false, false, 0.45f, true)]
    [InlineData(true, true, false, 0.1f, true)]
    public void ShouldShowBody_respects_transition_aim_and_distance_threshold(
        bool bodyVisible, bool aimsAtFocus, bool transitioning, float distance, bool expected)
    {
        Assert.Equal(expected, OpenCommonwealth.CameraPoseRules.ShouldShowBody(bodyVisible, aimsAtFocus, transitioning, distance));
    }

    [Theory]
    [InlineData(1.6f, true, true)]
    [InlineData(0.5f, true, false)]
    [InlineData(2.2f, true, false)]
    [InlineData(0.0f, false, true)]
    [InlineData(-0.01f, false, false)]
    [InlineData(2.4f, false, false)]
    [InlineData(float.NaN, true, false)]
    public void IsValidFocusBoneHeight_enforces_head_and_body_bounds(float relY, bool headFocus, bool expected)
    {
        Assert.Equal(expected, OpenCommonwealth.CameraPoseRules.IsValidFocusBoneHeight(relY, headFocus));
    }

    [Fact]
    public void ComputeExitHandoffWeight_and_ComputeAttenuatedLightEnergy_clamp_and_handle_non_finite()
    {
        Assert.Equal(0f, OpenCommonwealth.CameraPoseRules.ComputeExitHandoffWeight(-1f), 5);
        Assert.Equal(0.5f, OpenCommonwealth.CameraPoseRules.ComputeExitHandoffWeight(0.5f), 5);
        Assert.Equal(1f, OpenCommonwealth.CameraPoseRules.ComputeExitHandoffWeight(2f), 5);
        Assert.Equal(0f, OpenCommonwealth.CameraPoseRules.ComputeExitHandoffWeight(float.NaN), 5);

        Assert.Equal(1.6f, OpenCommonwealth.CameraPoseRules.ComputeAttenuatedLightEnergy(3.2, 2.0, 1.0, 1.0, 1.0f), 4);
        Assert.Equal(0.8f, OpenCommonwealth.CameraPoseRules.ComputeAttenuatedLightEnergy(3.2, 2.0, 1.0, 1.0, 0.5f), 4);
        Assert.Equal(3.2f, OpenCommonwealth.CameraPoseRules.ComputeAttenuatedLightEnergy(3.2, 0.005, 0.005, 1.0, 1.0f), 4);
        Assert.Equal(0f, OpenCommonwealth.CameraPoseRules.ComputeAttenuatedLightEnergy(double.NaN, 2.0, 1.0, 1.0, 1.0f), 4);
    }
}

public class NpcCrowdBudgetRulesTests
{
    [Fact]
    public void DivisorForTier_and_ShouldBeginTurn_map_and_clamp_tiers()
    {
        Assert.Equal(1, OpenCommonwealth.NpcCrowdBudgetRules.DivisorForTier(OpenCommonwealth.NpcCrowdTier.Animated));
        Assert.Equal(4, OpenCommonwealth.NpcCrowdBudgetRules.DivisorForTier(OpenCommonwealth.NpcCrowdTier.Frozen));
        Assert.Equal(16, OpenCommonwealth.NpcCrowdBudgetRules.DivisorForTier(OpenCommonwealth.NpcCrowdTier.Hidden));

        Assert.True(OpenCommonwealth.NpcCrowdBudgetRules.ShouldBeginTurn(OpenCommonwealth.NpcCrowdTier.Animated));
        Assert.False(OpenCommonwealth.NpcCrowdBudgetRules.ShouldBeginTurn(OpenCommonwealth.NpcCrowdTier.Frozen));
        Assert.True(OpenCommonwealth.NpcCrowdBudgetRules.ShouldBeginTurn(OpenCommonwealth.NpcCrowdTier.Hidden));
    }

    [Fact]
    public void AssignTiers_and_ComputeShadowed_rank_nearest_living_and_shadow_corpses_within_reach()
    {
        var puppets = new (double Distance, bool Enabled, bool Alive)[]
        {
            (40.0, true, true),
            (10.0, true, true),
            (20.0, true, false),
            (5.0, false, true),
            (200.0, true, true),
            (12.0, true, false),
        };

        OpenCommonwealth.NpcCrowdTier[] tiers = OpenCommonwealth.NpcCrowdBudgetRules.AssignTiers(puppets, hideDistance: 150.0, maxAnimated: 1);
        Assert.Equal(OpenCommonwealth.NpcCrowdTier.Frozen, tiers[0]);
        Assert.Equal(OpenCommonwealth.NpcCrowdTier.Animated, tiers[1]);
        Assert.Equal(OpenCommonwealth.NpcCrowdTier.Frozen, tiers[2]);
        Assert.Equal(OpenCommonwealth.NpcCrowdTier.Hidden, tiers[3]);
        Assert.Equal(OpenCommonwealth.NpcCrowdTier.Hidden, tiers[4]);
        Assert.Equal(OpenCommonwealth.NpcCrowdTier.Frozen, tiers[5]);

        bool[] shadows = OpenCommonwealth.NpcCrowdBudgetRules.ComputeShadowed(puppets, tiers);
        Assert.False(shadows[0]);
        Assert.True(shadows[1]);
        Assert.False(shadows[2]);
        Assert.False(shadows[3]);
        Assert.False(shadows[4]);
        Assert.False(shadows[5]);

        OpenCommonwealth.NpcCrowdTier[] uncapped = OpenCommonwealth.NpcCrowdBudgetRules.AssignTiers(puppets, hideDistance: 150.0, maxAnimated: 2);
        bool[] uncappedShadows = OpenCommonwealth.NpcCrowdBudgetRules.ComputeShadowed(puppets, uncapped);
        Assert.True(uncappedShadows[0]);
        Assert.True(uncappedShadows[2]);
        Assert.True(uncappedShadows[5]);
    }
}
