using System;
using OpenCommonwealth;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Navigation;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class Wave7AiCombatTests
{
    [Fact]
    public void ThreatScorerSwitchesToHigherThreatAttackerAndRespectsHysteresis()
    {
        var scorer = new CombatThreatScorer();
        scorer.Observe(new CombatThreatSnapshot("far", DistanceMeters: 30f, Visible: true, Reachable: true, WeaponThreat: 1f), clock: 0f);
        Assert.Equal("far", scorer.PickBest(null, clock: 0f));

        // Slightly higher threat below hysteresis ratio keeps current target.
        scorer.Observe(new CombatThreatSnapshot("mid", DistanceMeters: 28f, Visible: true, Reachable: true, WeaponThreat: 1f), clock: 0.1f);
        Assert.Equal("far", scorer.PickBest("far", clock: 0.1f));

        // Point-blank attacker dealing damage overrides held target.
        scorer.Observe(new CombatThreatSnapshot("close", DistanceMeters: 3f, Visible: true, Reachable: true, WeaponThreat: 1.5f), clock: 0.2f);
        scorer.RecordDamage("close", 40f, clock: 0.2f, distanceMeters: 3f);
        Assert.Equal("close", scorer.PickBest("far", clock: 0.2f));

        // Dead/invalid entry is pruned and falls back to the next highest threat ("mid" is closer than "far").
        Assert.Equal("mid", scorer.PickBest("close", clock: 0.3f, key => key != "close"));
        Assert.Equal(2, scorer.Count);
    }

    [Fact]
    public void ThreatScorerPenalizesUnseenAndUnreachableTargets()
    {
        var scorer = new CombatThreatScorer();
        scorer.Observe(new CombatThreatSnapshot("unseen", DistanceMeters: 10f, Visible: false, Reachable: true), clock: 1f);
        scorer.Observe(new CombatThreatSnapshot("unreachable", DistanceMeters: 5f, Visible: true, Reachable: false), clock: 1f);
        scorer.Observe(new CombatThreatSnapshot("clear", DistanceMeters: 14f, Visible: true, Reachable: true), clock: 1f);
        Assert.Equal("clear", scorer.PickBest(null, clock: 1f));
    }

    [Fact]
    public void LineOfFireDetectsBlockingAllyAndSuggestsLateralStrafeAwayFromAlly()
    {
        var blocked = CombatLineOfFire.CheckAllyInLane(0f, 1f, 0f, 0f, 1f, -20f, 0.2f, 1f, -8f);
        Assert.True(blocked.Blocked);
        Assert.True(MathF.Abs(blocked.StrafeSignX) > 0.5f);
        // Ally is slightly +X of firing line along -Z, so shooter should strafe -X to clear.
        Assert.True(blocked.StrafeSignX < 0f);

        var clearSide = CombatLineOfFire.CheckAllyInLane(0f, 1f, 0f, 0f, 1f, -20f, 3f, 1f, -8f);
        Assert.False(clearSide.Blocked);

        var behindMuzzle = CombatLineOfFire.CheckAllyInLane(0f, 1f, 0f, 0f, 1f, -20f, 0f, 1f, 3f);
        Assert.False(behindMuzzle.Blocked);

        var pastTarget = CombatLineOfFire.CheckAllyInLane(0f, 1f, 0f, 0f, 1f, -20f, 0f, 1f, -25f);
        Assert.False(pastTarget.Blocked);
    }

    [Fact]
    public void RangedSpreadRespondsToStyleInjuriesSuppressionAndProducesUnitVector()
    {
        float baseRad = CombatLineOfFire.SpreadRadians(new RangedSpreadInput(BaseSpreadDegrees: 2.5f));
        float tightRad = CombatLineOfFire.SpreadRadians(new RangedSpreadInput(BaseSpreadDegrees: 2.5f, StyleAccuracyMult: 2f));
        float badRad = CombatLineOfFire.SpreadRadians(new RangedSpreadInput(
            BaseSpreadDegrees: 2.5f,
            StyleAccuracyMult: 0.7f,
            TargetSpeedMetersPerSec: 4f,
            ShooterArmCrippled: true,
            ShooterHeadCrippled: true,
            Suppressed: true,
            BlindFiring: true,
            DistanceMeters: 40f));

        Assert.True(tightRad < baseRad);
        Assert.True(badRad > baseRad * 3f);

        var (ox, oy, oz) = CombatLineOfFire.ApplySpread(0f, 0f, -1f, badRad, 0.75, 0.35);
        float len = MathF.Sqrt(ox * ox + oy * oy + oz * oz);
        Assert.InRange(len, 0.999f, 1.001f);
        Assert.True(-oz >= MathF.Cos(badRad) - 1e-4f);

        var (exactX, exactY, exactZ) = CombatLineOfFire.ApplySpread(0f, 0f, -1f, 0f, 0.5, 0.5);
        Assert.Equal(0f, exactX, 4);
        Assert.Equal(0f, exactY, 4);
        Assert.Equal(-1f, exactZ, 4);
    }

    [Fact]
    public void CombatTacticsSelectsCowerDodgeLaneStrafeCoverPeekFallbackFlankAndMeleeCircle()
    {
        var baseInput = new CombatTacticInput(
            Ranged: true,
            DistanceMeters: 12f,
            AttackRangeMeters: 20f,
            InCover: false,
            CoverAvailable: false,
            Suppressed: false,
            FriendlyBlockingLane: false,
            LaneStrafeX: 0f,
            LaneStrafeZ: 0f,
            IncomingExplosive: false,
            CorneredFlee: false,
            LegCrippled: false,
            ClockSeconds: 0.2f,
            ActorSeed: 1);

        Assert.Equal(CombatTacticKind.Cower, CombatTactics.Select(baseInput with { CorneredFlee = true }, 0f, -10f).Kind);
        var dodge = CombatTactics.Select(baseInput with { IncomingExplosive = true }, 0f, -10f);
        Assert.Equal(CombatTacticKind.Dodge, dodge.Kind);
        Assert.True(dodge.HoldFire);

        var laneStrafe = CombatTactics.Select(baseInput with { FriendlyBlockingLane = true, LaneStrafeX = -1f, LaneStrafeZ = 0f }, 0f, -10f);
        Assert.True(laneStrafe.HoldFire);
        Assert.Equal(-1f, laneStrafe.MoveX, 3);

        Assert.Equal(CombatTacticKind.Fallback, CombatTactics.Select(baseInput with { DistanceMeters = 2.5f }, 0f, -2.5f).Kind);

        var flank = CombatTactics.Select(baseInput with { DistanceMeters = 18f, AttackRangeMeters = 20f }, 0f, -18f);
        Assert.True(flank.Kind is CombatTacticKind.FlankLeft or CombatTacticKind.FlankRight);

        var strafe = CombatTactics.Select(baseInput, 0f, -12f);
        Assert.True(strafe.Kind is CombatTacticKind.StrafeLeft or CombatTacticKind.StrafeRight);

        var coverPeek = CombatTactics.Select(baseInput with { InCover = true, ClockSeconds = 0f, ActorSeed = 0 }, 0f, -12f);
        Assert.Equal(CombatTacticKind.CoverPeek, coverPeek.Kind);
        Assert.False(coverPeek.HoldFire);

        var blindFire = CombatTactics.Select(baseInput with { InCover = true, Suppressed = true, ClockSeconds = 0f, ActorSeed = 0 }, 0f, -12f);
        Assert.Equal(CombatTacticKind.BlindFire, blindFire.Kind);
        Assert.True(blindFire.Crouch);

        var charge = CombatTactics.Select(baseInput with { Ranged = false, DistanceMeters = 8f, AttackRangeMeters = 2f }, 0f, -8f);
        Assert.Equal(CombatTacticKind.ChargeMelee, charge.Kind);

        var circle = CombatTactics.Select(baseInput with { Ranged = false, DistanceMeters = 2f, AttackRangeMeters = 2f }, 0f, -2f);
        Assert.Equal(CombatTacticKind.CircleMelee, circle.Kind);
    }

    [Fact]
    public void CombatSuppressionAccumulatesAndDecays()
    {
        var sup = new CombatSuppression();
        Assert.False(sup.IsSuppressed);
        sup.AddHit();
        sup.AddNearMiss();
        Assert.True(sup.IsSuppressed);
        sup.Tick(2f);
        Assert.False(sup.IsSuppressed);
    }

    [Fact]
    public void GrenadeAiRespectsSafetyAmmoCooldownAndDangerRegistryFindsThreat()
    {
        var ok = new GrenadeThrowInput(HasGrenadeAmmo: true, CooldownLeftSeconds: 0f, DistanceMeters: 12f, TargetInCover: true, NearbyHostilesCount: 2, ThrowProbability: 0.4f, Roll: 0.1);
        Assert.True(CombatExplosivesAi.ShouldThrowGrenade(ok));
        Assert.False(CombatExplosivesAi.ShouldThrowGrenade(ok with { FriendlyInBlastRadius = true }));
        Assert.False(CombatExplosivesAi.ShouldThrowGrenade(ok with { HasGrenadeAmmo = false }));
        Assert.False(CombatExplosivesAi.ShouldThrowGrenade(ok with { CooldownLeftSeconds = 5f }));
        Assert.False(CombatExplosivesAi.ShouldThrowGrenade(ok with { DistanceMeters = 2f }));

        var registry = new ExplosiveDangerRegistry();
        registry.Register(new ExplosiveDangerZone("g1", 0f, 0f, 0f, 5f, IsMine: false, "raider", ExpiresAtSeconds: 10f));
        registry.Register(new ExplosiveDangerZone("expired", 1f, 0f, 0f, 5f, IsMine: true, "player", ExpiresAtSeconds: 1f));
        Assert.True(registry.TryFindThreat(3f, 0f, 0f, nowSeconds: 2f, out var threat));
        Assert.Equal("g1", threat.Key);
        Assert.False(registry.TryFindThreat(20f, 0f, 0f, nowSeconds: 2f, out _));
        registry.Prune(2f);
        Assert.Equal(1, registry.Count);
    }

    [Fact]
    public void RaceAttacksSupportsBashAndNpcMeleeTacticsSelectsActions()
    {
        var attacks = new[]
        {
            new RaceAttack(DamageMult: 0.8f, Chance: 10f, Bash: true),
            new RaceAttack(DamageMult: 1.5f, Chance: 1f, Bash: false),
        };
        Assert.True(RaceAttacks.HasBash(attacks));
        Assert.Equal(1.5f, RaceAttacks.DamageMult(attacks, 0.0), 4);
        Assert.Equal(0.8f, RaceAttacks.SelectAttack(attacks, 0.0, allowBash: true, out bool isBash), 4);
        Assert.True(isBash);

        var blockOnStagger = NpcMeleeTactics.Choose(new NpcMeleeTacticInput(false, false, false, SelfStaggered: true, false, true, true, true, Roll: 0.1));
        Assert.Equal(NpcMeleeDecision.Block, blockOnStagger);

        var punish = NpcMeleeTactics.Choose(new NpcMeleeTacticInput(false, TargetStaggered: true, false, false, false, true, true, true, Roll: 0.1));
        Assert.Equal(NpcMeleeDecision.StaggerPunish, punish);

        var bashBlock = NpcMeleeTactics.Choose(new NpcMeleeTacticInput(TargetBlocking: true, false, false, false, false, true, true, true, Roll: 0.1));
        Assert.Equal(NpcMeleeDecision.Bash, bashBlock);

        var counter = NpcMeleeTactics.Choose(new NpcMeleeTacticInput(false, false, false, false, CounterWindowActive: true, true, true, true, Roll: 0.9));
        Assert.Equal(NpcMeleeDecision.CounterAttack, counter);
    }

    [Fact]
    public void MovingPlatformCapabilitiesAndTraversalArcsWork()
    {
        Assert.True(NavcutRecords.IsMovingPlatformSignature("MSTT"));
        Assert.False(NavcutRecords.IsMovingPlatformSignature("STAT"));

        var platforms = new MovingPlatformRegistry();
        platforms.Update("elev_1", new NavAabb(-2f, 0f, -2f, 2f, 1f, 2f), deltaX: 0f, deltaY: 0.5f, deltaZ: 0f);
        float ax = 0f, ay = 1.0f, az = 0f;
        Assert.True(platforms.TryApplyRideDelta(ref ax, ref ay, ref az, out var platKey));
        Assert.Equal("elev_1", platKey);
        Assert.Equal(1.5f, ay, 4);

        var humanLayers = NavCapabilities.Human.ToLayerMask();
        var robotLayers = NavCapabilities.Robot.ToLayerMask();
        Assert.True(NavTriangleRules.CanTraverse(NavTriangleRules.WaterFlagMask, humanLayers));
        Assert.False(NavTriangleRules.CanTraverse(NavTriangleRules.WaterFlagMask, robotLayers));
        Assert.False(NavLinkRules.CanTraverseLink(0f, 1.5f, NavCapabilities.PowerArmor));
        Assert.True(NavLinkRules.CanTraverseLink(0f, 1.5f, NavCapabilities.Human));
        Assert.False(NavLinkRules.CanTraverseLink(5f, 1f, NavCapabilities.Robot));
        Assert.True(NavLinkRules.CanTraverseLink(5f, 1f, NavCapabilities.PowerArmor));

        Assert.Equal(NavTraversalMode.Swim, NavTraversal.ClassifySegment(0f, 0f, waterSurfaceY: 2f));
        Assert.Equal(NavTraversalMode.JumpArc, NavTraversal.ClassifySegment(0f, 1.2f));
        Assert.Equal(NavTraversalMode.FallDrop, NavTraversal.ClassifySegment(2f, 0f));

        float jumpMid = NavTraversal.SampleArcY(0f, 1f, 0.5f, NavTraversalMode.JumpArc, apexBonusMeters: 0.5f);
        Assert.True(jumpMid > 0.9f);
        float dropMid = NavTraversal.SampleArcY(4f, 0f, 0.5f, NavTraversalMode.FallDrop);
        Assert.Equal(3f, dropMid, 4);
    }

    [Fact]
    public void GroupAlertHearingLimbCripplesAndVelocityAvoidanceWork()
    {
        Assert.True(NpcGroupAlertRules.Joins(1, allyOfSource: true, friendOfSource: false, allyOrFriendOfTarget: false, inSight: false, withinHearingRadius: true));
        Assert.False(NpcGroupAlertRules.Joins(1, allyOfSource: true, friendOfSource: false, allyOrFriendOfTarget: false, inSight: false, withinHearingRadius: false));

        var robotCripple = LimbCrippleEffects.FromMask((1 << 2) | (1 << 3), headCrippled: true, isRobot: true);
        Assert.True(robotCripple.RobotSelfDestruct);
        Assert.True(robotCripple.HeadCrippled);
        Assert.True(robotCripple.AnyArmCrippled);

        var legCripple = LimbCrippleEffects.FromMask(1 << 0, headCrippled: false, isRobot: false);
        Assert.True(legCripple.AnyLegCrippled);
        Assert.True(legCripple.MoveSpeedScale < 1f);

        var (px, pz) = NavVelocityAvoidance.PredictPush(0f, 0f, 0f, -2f, 0.4f, 0.1f, -1.2f, 0f, 2f, 0.4f);
        Assert.True(px < 0f);
        Assert.True(float.IsFinite(pz));

        var (shouldYield, dirX, _) = NavVelocityAvoidance.DoorwayYield(0.05f, -1f, 0f, 0f, 0f, -2f, 0.8f);
        Assert.True(shouldYield);
        Assert.True(MathF.Abs(dirX) > 0.5f);
    }

    [Fact]
    public void RaceAttacksPreservesHighRollsBelowOne()
    {
        var attacks = new[]
        {
            new RaceAttack(DamageMult: 1.0f, Chance: 1.0f, Bash: false),
            new RaceAttack(DamageMult: 3.0f, Chance: 1e-7f, Bash: false),
        };
        Assert.Equal(3.0f, RaceAttacks.DamageMult(attacks, 0.99999995), 4);
        Assert.Equal(3.0f, RaceAttacks.DamageMult(attacks, 1.0), 4);
        Assert.Equal(1.0f, RaceAttacks.DamageMult(attacks, -0.5), 4);
    }

    [Fact]
    public void RangedSpreadRespectsAuthoredConeBounds()
    {
        float rad = CombatLineOfFire.SpreadRadians(new RangedSpreadInput(
            BaseSpreadDegrees: 0.1f,
            MinSpreadDegrees: 4.0f,
            MaxSpreadDegrees: 6.0f));
        Assert.Equal(4.0f * (MathF.PI / 180f), rad, 5);

        float capped = CombatLineOfFire.SpreadRadians(new RangedSpreadInput(
            BaseSpreadDegrees: 10.0f,
            Suppressed: true,
            BlindFiring: true,
            MinSpreadDegrees: 4.0f,
            MaxSpreadDegrees: 6.0f));
        Assert.Equal(6.0f * (MathF.PI / 180f), capped, 5);
    }

    [Fact]
    public void ThreatScorerContainsTracksKnownTargetsAndCapabilitiesSeparateWaterAndDryLayers()
    {
        var scorer = new CombatThreatScorer();
        Assert.False(scorer.Contains("player"));
        scorer.Observe(new CombatThreatSnapshot("player", 12f, true, true), 0f);
        Assert.True(scorer.Contains("player"));

        var dryLayers = NavTriangleRules.RegionLayers(NavTriangleCostKind.Standard, NavProfile.AllTriangles | NavProfile.LargeAllowed);
        var waterLayers = NavTriangleRules.RegionLayers(NavTriangleCostKind.Water, NavProfile.AllTriangles | NavProfile.LargeAllowed);
        var robot = NavProfile.Biped.WithCapabilities(NavCapabilities.Robot);
        var human = NavProfile.Biped.WithCapabilities(NavCapabilities.Human);

        Assert.NotEqual(0u, dryLayers & robot.Layers);
        Assert.Equal(0u, waterLayers & robot.Layers);
        Assert.NotEqual(0u, waterLayers & human.Layers);
        Assert.NotEqual(0u, waterLayers & NavProfile.Biped.Layers);
        Assert.Equal(NavCapabilities.Robot, robot.Capabilities);
    }
}
