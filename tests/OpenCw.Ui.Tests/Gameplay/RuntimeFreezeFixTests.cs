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
        Assert.True(tp.Offset.X > 0f);
        Assert.Equal(3.5f, tp.Offset.Z);
        Assert.True(tp.BodyVisible);

        var tpCombat = OpenCommonwealth.CameraPoseRules.For(
            OpenCommonwealth.CameraMode.ThirdPerson, 3.5f, 0.6f,
            new OpenCommonwealth.CameraThirdPersonProfile(WeaponDrawn: true, ZoomFraction: 0f));
        Assert.True(tpCombat.Offset.X > tp.Offset.X);

        var tpPowerArmor = OpenCommonwealth.CameraPoseRules.For(
            OpenCommonwealth.CameraMode.ThirdPerson, 3.5f, 0.6f,
            new OpenCommonwealth.CameraThirdPersonProfile(PowerArmor: true));
        Assert.True(tpPowerArmor.Offset.Y > tp.Offset.Y);

        var tpCrouch = OpenCommonwealth.CameraPoseRules.For(
            OpenCommonwealth.CameraMode.ThirdPerson, 3.5f, 0.6f,
            new OpenCommonwealth.CameraThirdPersonProfile(Crouching: true));
        Assert.True(tpCrouch.Offset.Y < tp.Offset.Y);

        var tpMelee = OpenCommonwealth.CameraPoseRules.For(
            OpenCommonwealth.CameraMode.ThirdPerson, 3.5f, 0.6f,
            new OpenCommonwealth.CameraThirdPersonProfile(Melee: true, WeaponDrawn: true, ZoomFraction: 0.5f));
        Assert.True(tpMelee.Offset.X > 0f && tpMelee.Offset.X < tpCombat.Offset.X);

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
        Assert.True(dlg.BodyVisible);
        Assert.True(dlg.AllowsMovement);
        Assert.Equal(1f, dlg.LookScale);

        var mount = OpenCommonwealth.CameraPoseRules.For(OpenCommonwealth.CameraMode.Mount, 3f, 0.5f);
        Assert.Equal(new OpenCommonwealth.CameraOffset3(0f, 1.0f, 4.2f), mount.Offset);
        Assert.True(mount.BodyVisible);

        var death = OpenCommonwealth.CameraPoseRules.For(OpenCommonwealth.CameraMode.Death, 3f, 0.5f);
        Assert.Equal(OpenCommonwealth.CameraPoseRules.DeathFov, death.PoseFovDeg);
        Assert.True(death.BodyVisible);
        Assert.False(death.AllowsMovement);
        Assert.True(death.AimsAtFocus);
        Assert.Equal(0f, death.LookScale);
        Assert.True(death.Offset.Z > 0f);
        Assert.False(mount.AllowsMovement);

        var vats = OpenCommonwealth.CameraPoseRules.For(OpenCommonwealth.CameraMode.Vats, 3f, 0.5f);
        Assert.Equal(60f, vats.PoseFovDeg);
        Assert.True(vats.AimsAtFocus);
        Assert.True(vats.BodyVisible);

        var cg = OpenCommonwealth.CameraPoseRules.For(OpenCommonwealth.CameraMode.CharGen, 3f, 0.5f, charGenDistance: 0.9f, charGenFov: 48f);
        Assert.Equal(new OpenCommonwealth.CameraOffset3(0f, 0f, -0.9f), cg.Offset);
        Assert.Equal(48f, cg.PoseFovDeg);
        Assert.True(cg.AimsAtFocus);

        var vanity = OpenCommonwealth.CameraPoseRules.For(OpenCommonwealth.CameraMode.Vanity, 3f, 0.5f);
        Assert.True(vanity.BodyVisible);
        Assert.True(vanity.AllowsMovement);

        var terminal = OpenCommonwealth.CameraPoseRules.For(OpenCommonwealth.CameraMode.Terminal, 3f, 0.5f);
        Assert.True(terminal.AimsAtFocus);
        Assert.False(terminal.AllowsMovement);
        Assert.Equal(OpenCommonwealth.CameraPoseRules.TerminalFov, terminal.PoseFovDeg);

        var workbench = OpenCommonwealth.CameraPoseRules.For(OpenCommonwealth.CameraMode.Workbench, 3f, 0.5f);
        Assert.True(workbench.AimsAtFocus);
        Assert.True(workbench.BodyVisible);
        Assert.False(workbench.AllowsMovement);

        var unknown = OpenCommonwealth.CameraPoseRules.For((OpenCommonwealth.CameraMode)99, 3f, 0.5f);
        Assert.Equal(fp, unknown);
    }

    [Fact]
    public void ReadAutoReloadSeconds_uses_gmst_value_or_default()
    {
        Assert.Equal(
            OpenCommonwealth.Services.Ui.Hud.DeathScreenModel.DefaultAutoReloadSeconds,
            OpenCommonwealth.Services.Ui.Hud.DeathScreenModel.ReadAutoReloadSeconds(null));
        var reader = new FakeRecordReader();
        reader.Add("000010:a.esm", "GMST", OpenCommonwealth.Services.Ui.Hud.DeathScreenModel.AutoReloadSetting, "")
            .Scalars["GMST\\FloatValue"] = "6.5";
        Assert.Equal(6.5, OpenCommonwealth.Services.Ui.Hud.DeathScreenModel.ReadAutoReloadSeconds(reader));
    }

    [Fact]
    public void Zoom_sprint_stabilization_and_vanity_orbit_rules_behave_as_expected()
    {
        Assert.Equal(37.5f, OpenCommonwealth.CameraPoseRules.AimFovFor(75f, 2f), 3);
        Assert.Equal(18.75f, OpenCommonwealth.CameraPoseRules.AimFovFor(75f, 4f), 3);
        Assert.Equal(OpenCommonwealth.CameraPoseRules.AimFov, OpenCommonwealth.CameraPoseRules.AimFovFor(75f, null), 3);
        Assert.Equal(85f, OpenCommonwealth.CameraPoseRules.ResolveTargetFov(75f, isAiming: false, null, isSprinting: true), 3);
        Assert.Equal(37.5f, OpenCommonwealth.CameraPoseRules.ResolveTargetFov(75f, isAiming: true, 2f, isSprinting: true), 3);

        var stab = new OpenCommonwealth.ScopeStabilizationState();
        float drained = stab.Update(true, true, 20f, 0.5f);
        Assert.True(stab.HoldingBreath);
        Assert.True(drained > 0f);
        Assert.True(stab.SwayMultiplier < 0.5f);
        Assert.Equal(0f, stab.Update(true, true, 1f, 0.5f));
        Assert.False(stab.HoldingBreath);

        var vanity = new OpenCommonwealth.VanityOrbitState();
        Assert.False(vanity.Tick(10f, true, false, false, 0f, 0f, idleTimeout: 30f));
        Assert.True(vanity.Tick(25f, true, false, false, 0f, 0f, idleTimeout: 30f));
        Assert.True(vanity.YawOffset > 0f);
        Assert.False(vanity.Tick(0.1f, true, true, false, 0f, 0f, idleTimeout: 30f));
        Assert.True(vanity.Tick(0.1f, true, false, true, 0.4f, 0.1f, idleTimeout: 30f));
        Assert.True(vanity.ManualOrbit);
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
        Assert.Equal(0f, OpenCommonwealth.CameraPoseRules.ComputeExitHandoffWeight(0.4f, 0.4f), 5);
        Assert.Equal(0.5f, OpenCommonwealth.CameraPoseRules.ComputeExitHandoffWeight(0.7f, 0.4f), 5);
        Assert.Equal(1f, OpenCommonwealth.CameraPoseRules.ComputeExitHandoffWeight(1f, 0.4f), 5);
        Assert.Equal(1f, OpenCommonwealth.CameraPoseRules.ComputeExitHandoffWeight(1f, 1f), 5);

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

    [Fact]
    public void ComputeShadowed_respects_shadowDistance_cutoff()
    {
        var puppets = new (double Distance, bool Enabled, bool Alive)[]
        {
            (30.0, true, true),
            (69.5, true, true),
            (70.5, true, true),
            (55.0, true, false),
            (80.0, true, false),
        };

        OpenCommonwealth.NpcCrowdTier[] tiers = OpenCommonwealth.NpcCrowdBudgetRules.AssignTiers(puppets, hideDistance: 150.0, maxAnimated: 32);
        bool[] shadows = OpenCommonwealth.NpcCrowdBudgetRules.ComputeShadowed(puppets, tiers, shadowDistance: 70.0);
        Assert.True(shadows[0]);
        Assert.True(shadows[1]);
        Assert.False(shadows[2]);
        Assert.True(shadows[3]);
        Assert.False(shadows[4]);
    }

    [Theory]
    [InlineData("MaleEyesHumanHazel", 0.05, true)]
    [InlineData("FemaleMouthHumanoid", 0.08, true)]
    [InlineData("EyeWetness", 0.04, true)]
    [InlineData("HeadRear_0", 0.18, true)]
    [InlineData("EyeBotBody_0", 0.65, false)]
    [InlineData("MaleHeadHuman", 0.25, false)]
    [InlineData("GunBarrel_0", 0.12, false)]
    [InlineData("", 0.05, false)]
    public void ShouldSkipSubDetailShadow_matches_only_small_facial_parts(string name, double extent, bool expected)
    {
        Assert.Equal(expected, OpenCommonwealth.NpcCrowdBudgetRules.ShouldSkipSubDetailShadow(name, extent));
    }
}
