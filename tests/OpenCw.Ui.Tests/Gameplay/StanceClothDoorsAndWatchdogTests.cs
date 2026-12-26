using System;
using OpenCommonwealth;
using OpenCommonwealth.Core;
using OpenCommonwealth.Core.Cloth;
using OpenCommonwealth.Core.Diagnostics;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Physics;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class StanceClothDoorsAndWatchdogTests
{
    [Fact]
    public void PickBodyStanceBoneCyclesAndCrowdRulesGuardNaNAndCycles()
    {
        Assert.Equal(NpcPickBodyRules.DefaultStandingCapsule(), NpcPickBodyRules.ComputeStandingCapsule(1f, float.NaN, 1f, 0f, 0.9f, 0f));
        var shortNpc = NpcPickBodyRules.ComputeStandingCapsule(1.0f, 0.65f, 1.0f, 0f, 0.325f, 0f);
        Assert.True(shortNpc.Height >= 2f * shortNpc.Radius);
        var corpse = NpcPickBodyRules.ComputeCorpseBoxSize(float.NaN, float.PositiveInfinity, 0.2f);
        Assert.Equal(NpcPickBodyRules.MinCorpseExtent, corpse.X, 4);

        var (wx, wy) = PlayerStanceActionPointsState.ResolveWish(float.NaN, float.PositiveInfinity, true, false);
        Assert.Equal((0f, 0f), (wx, wy));
        var stance = new PlayerStanceActionPointsState();
        stance.Initialize(1.6f, 100f);
        var heights = new PlayerCrouchHeights(1.0f, 1.8f, 0.9f, 1.6f, 4f);
        Assert.Equal(1.8f, stance.StepCrouch(float.NaN, true, 1.8f, heights));
        Assert.False(stance.UpdateActionPoints(0.5f, true, 100f, float.NaN, 5f, float.NaN));
        Assert.True(float.IsFinite(stance.ActionPoints));

        var resolved = UpperBodyBoneMaskRules.ResolveUpperBodyBones(["Root", "Pelvis", "SpineA", "SpineB"], [-1, 3, 1, 2]);
        Assert.Contains("SpineB", resolved);
        var anim = new PlayerUpperBodyState();
        anim.TriggerRecoil(float.NaN);
        Assert.Equal(0f, anim.RecoilAdd);

        var puppets = new (double Distance, bool Enabled, bool Alive)[] { (double.NaN, true, true), (-2.0, true, true), (5.0, true, true), (10.0, true, false) };
        var tiers = NpcCrowdBudgetRules.AssignTiers(puppets, hideDistance: 50.0, maxAnimated: 1);
        Assert.Equal(NpcCrowdTier.Hidden, tiers[0]);
        Assert.Equal(NpcCrowdTier.Animated, tiers[2]);
        Assert.Equal(NpcCrowdTier.Frozen, tiers[3]);
    }

    [Fact]
    public void ClothSolversLocomotionFacingAndMirrorChoreographyGuardNaNAndCycles()
    {
        var chains = ClothChainSolver.BuildChains(["BoneA", "BoneB", "BoneC"], [2, 0, 1], [("BoneA", 1f), ("BoneB", 1f), ("BoneC", 1f)], [0.2f, 0.2f, 0.2f], 0.1f, 0.1f, 1.0f, 0.1f, 6);
        Assert.NotEmpty(chains);
        var pos = new ClothVec3[chains[0].BoneNames.Length];
        for (int i = 0; i < pos.Length; i++) pos[i] = new ClothVec3(0f, -i * 0.2f, 0f);
        var chainState = new ClothChainState(chains[0], pos);
        chainState.Step(pos, new ClothVec3[pos.Length], ClothVec3.Gravity, default, Array.Empty<ClothCapsule>(), 1f / 60f, float.NaN);
        Assert.All(chainState.Positions, p => Assert.True(float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z)));

        ClothVec3[] verts = [new(0f, 1f, 0f), new(1f, 1f, 0f), new(0f, 0f, 0f), new(1f, 0f, 0f)];
        var preset = ClothPresets.FlagRipstopCotton;
        var topo = ClothTopologyBuilder.Build(verts, [0, 2, 1, 1, 2, 3], ClothPinMode.TopEdge, preset.ArealDensityKgM2, preset.MaxStretchRatio);
        var xpbd = new ClothXpbdState(topo);
        ClothXpbdSolver.Step(topo, xpbd, preset with { VelocityDamping = float.NaN }, default, ReadOnlySpan<ClothCapsule>.Empty, 1f / 60f, ClothLodTier.Full);
        Assert.All(xpbd.Positions, p => Assert.True(float.IsFinite(p.X) && float.IsFinite(p.Y)));

        var blend = new PlayerLocomotionBlendState();
        Assert.False(blend.Step(float.NaN, 10f, 0.2f, 0.3f, new PlayerLocomotionInput(float.NaN, float.PositiveInfinity, float.NaN, true, false, false, float.NaN)));
        Assert.True(float.IsFinite(blend.BlendX) && float.IsFinite(blend.BlendY) && float.IsFinite(blend.Gait) && float.IsFinite(blend.Sneak));
        var facing = new PlayerFacingTracker();
        facing.Initialize(0.0);
        facing.BeginTurn(float.NaN);
        Assert.Equal(PlayerFacingAction.Hold, facing.Step(new PlayerFacingInput(double.NaN, -1f, true, 0f, "ThirdPerson", false), new PlayerFacingConfig(0.5, 8f)).Action);
        Assert.True(double.IsFinite(facing.Lag));

        var mirror = new CharGenMirrorChoreographyState();
        mirror.BeginMirrorHold();
        Assert.False(mirror.AdvanceMirrorClock(float.PositiveInfinity, false));
        mirror.BeginMirrorExit();
        mirror.SetExitDuration(0f, true);
        Assert.False(mirror.AdvanceExit(float.NaN));
        mirror.PlayerClipPlaying = true;
        mirror.StandbyPlacedByClip = true;
        mirror.Release();
        Assert.False(mirror.PlayerClipPlaying);
        Assert.True(mirror.StandbyPlacedByClip);
    }

    [Fact]
    public void SpeechDoorsAndWatchdogGuardNonFiniteAndClockRewinds()
    {
        var odds = new SpeechOdds(new SpeechCurve(35, 15), new SpeechCurve(20, 15), new SpeechCurve(5, 15), 15, 100);
        Assert.Equal(35, odds.Chance(1, double.NaN), 6);
        var challenges = new SpeechChallenges();
        Assert.Null(challenges.Choose("line1", ["line1"], 5, 10.0, () => double.NaN, () => 0));
        Assert.Equal(true, challenges.Choose("line2", ["line2"], 5, double.NaN, () => 100.0, () => 0));

        var swing = new DoorSwing(new DoorSwingPlan(-1f, float.NaN, DoorSwingStyle.Hinge, false), open: false);
        swing.Command(true);
        Assert.True(swing.Advance(float.PositiveInfinity));
        Assert.Equal(0f, swing.Progress);
        swing.Advance(DoorSwingPlan.FallbackSeconds);
        Assert.Equal(DoorSwingPhase.Open, swing.Phase);

        var watchdog = new StuckActorWatchdog();
        var pos = new DiagVector3(0, 0, 0);
        var target = new DiagVector3(10, 0, 0);
        Assert.Null(watchdog.UpdateActor("npc1", new DiagVector3(double.NaN, 0, 0), target, 1.0));
        Assert.Equal(0, watchdog.TrackedActorCount);
        Assert.Null(watchdog.UpdateActor("npc1", pos, target, 100.0));
        Assert.NotNull(watchdog.UpdateActor("npc1", pos, target, 100.0 + StuckActorWatchdog.DefaultStuckDurationSeconds + 1.0));
        Assert.Null(watchdog.UpdateActor("npc1", pos, target, 5.0));
        Assert.NotNull(watchdog.UpdateActor("npc1", pos, target, 5.0 + StuckActorWatchdog.DefaultStuckDurationSeconds + 1.0));
    }
}
