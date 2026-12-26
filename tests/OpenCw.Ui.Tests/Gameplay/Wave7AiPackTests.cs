using System;
using OpenCommonwealth;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class Wave7AiPackTests
{
    private static WeaponInfo MakeWeapon(int type, double baseDamage = 10, double reach = 1.5, double maxRange = 3000, double fireSeconds = 0.5, double attackSeconds = 0.8) =>
        new(new WeaponCore(type, null, 0, baseDamage, reach, maxRange, 1), new WeaponTiming(new WeaponAnimationTiming(fireSeconds, 0, attackSeconds), new WeaponPerformance(0, 1, 0)), new WeaponLinks(null, null, null));

    [Fact]
    public void FullCombatStyleReadsAllSevenSubrecordsAndFlags()
    {
        var general = new float[] { 1.5f, 2.0f, 0.8f, 1.2f, 0.9f, 1.8f, 0.7f, 1.3f, 0.6f, 0.4f, 0.3f, 0.2f };
        var melee = new float[] { 1.1f, 1.2f, 1.3f, 1.4f, 1.5f, 1.6f, 1.7f, 1.8f, 1.9f, 2.1f };
        var longRange = new float[] { 0.5f, 0.6f, 0.7f, 0.8f, 1.4f };
        var closeVals = new float[] { 1.1f, 1.2f, 1.3f, 2.5f, 12.0f, 0.35f, 0.45f, 0.55f, 0.65f };
        var close = new CombatCloseRange(closeVals, ThrowMaxTargets: 3, FlankVariance: 0.25f);
        var flight = new float[] { 0.1f, 0.2f, 0.3f, 4.0f, 5.0f, 0.6f, 7.0f, 0.8f };
        uint flags = NpcCombatStyle.FlagDueling | NpcCombatStyle.FlagFlanking | NpcCombatStyle.FlagCharge;

        var style = NpcCombatStyle.FromFull(general, melee, longRange, closeVals, 3u, 0.25f, flight, rangedAccuracy: 0.75f, coverSearch: 1.6f, flags: flags);

        Assert.Equal(1.5f, style.OffensiveMult);
        Assert.Equal(2.0f, style.DefensiveMult);
        Assert.Equal(0.8f, style.GroupOffensiveMult);
        Assert.Equal(1.3f, style.UnarmedScoreMult);
        Assert.Equal(0.4f, style.AvoidThreatChance);
        Assert.Equal(0.3f, style.DodgeThreatChance);
        Assert.Equal(0.2f, style.EvadeThreatChance);
        Assert.Equal(1.4f, style.BashMult);
        Assert.Equal(1.9f, style.BlockWhenStaggeredMult);
        Assert.Equal(2.1f, style.AttackStaggeredMult);
        Assert.Equal(0.5f, style.StrafeMult);
        Assert.Equal(0.7f, style.CrouchMult);
        Assert.Equal(1.4f, style.RangeMult);
        Assert.Equal(0.35f, style.ThrowProbability);
        Assert.Equal(3u, style.ThrowMaxTargets);
        Assert.Equal(0.25f, style.FlankVariance);
        Assert.Equal(0.1f, style.HoverChance);
        Assert.Equal(5.0f, style.GroundAttackTime);
        Assert.Equal(0.75f, style.RangedAccuracyMult);
        Assert.Equal(1.6f, style.CoverSearchDistanceMult);
        Assert.True(style.IsDueling);
        Assert.True(style.IsFlanking);
        Assert.True(style.AllowsCharging);
        Assert.False(style.AllowDualWielding);
        Assert.False(style.RetargetAnyTime);
        Assert.True(style.CoverPreference > 0.5f);
        Assert.True(style.ChargeAggression > 1.5f);
    }

    [Fact]
    public void WeaponScoringRespectsAmmoDpsRangeAndStyleMultipliers()
    {
        var rifle = MakeWeapon(8, baseDamage: 30, maxRange: 4000, fireSeconds: 0.5);
        var blade = MakeWeapon(1, baseDamage: 20, reach: 1.5, attackSeconds: 0.6);
        var neutral = new NpcCombatStyle(1, 1, 1, 1, 1);

        var pickedWithAmmo = NpcCombatProfile.PreferredWeapon([blade, rifle], neutral, distanceMeters: 20, hasAmmo: _ => true);
        var pickedNoAmmo = NpcCombatProfile.PreferredWeapon([blade, rifle], neutral, distanceMeters: 20, hasAmmo: w => w.Kind != WeaponKind.Ranged);
        var meleeScoreClose = NpcCombatProfile.ScoreWeapon(blade, new NpcCombatStyle(1, 1, 3, 1, 1), distanceMeters: 1.5);
        var meleeScoreFar = NpcCombatProfile.ScoreWeapon(blade, new NpcCombatStyle(1, 1, 3, 1, 1), distanceMeters: 30);

        Assert.Same(rifle, pickedWithAmmo);
        Assert.Same(blade, pickedNoAmmo);
        Assert.True(meleeScoreClose > meleeScoreFar);
        Assert.Equal(0.0, NpcCombatProfile.ScoreWeapon(rifle, neutral, distanceMeters: 15, hasAmmo: false));
    }

    [Fact]
    public void CrossSpeciesKillMoveAndNonLethalPairedAnimationsWork()
    {
        const string humanFolder = "meshes/actors/character/behaviors";
        const string clawFolder = "meshes/actors/deathclaw/behaviors";
        const string clawGraph = "Actors\\Deathclaw\\Behaviors\\Root.hkx";
        const string humanGraph = "Actors\\Character\\Behaviors\\Root.hkx";
        var killCond = new RecordCondition(new RadicleCondition(0, BitConverter.SingleToUInt32Bits(1f), KillIdles.ShouldAttackKill, 0, 0, 0, 0, 0, 0, null, null), null, null, null, null);
        KillIdle[] idles =
        [
            new("grab", "action", null, humanGraph, "pa_Grab", []),
            new("claw_kill", "action", "grab", clawGraph, "pa_ClawKill", [killCond]),
        ];

        var crossKill = KillIdles.SelectCrossSpecies(idles, "action", humanFolder, clawFolder, requireKillGate: true, _ => 1, _ => null, _ => true);
        Assert.Equal("claw_kill", crossKill?.Key);

        var nonLethal = KillIdles.SelectCrossSpecies(idles, "action", humanFolder, clawFolder, requireKillGate: false, _ => 1, _ => null, _ => true);
        Assert.Equal("grab", nonLethal?.Key);

        var session = new PairedKillMoveSession();
        var idleFacts = new PairedIdleFacts("grab", "anim.hkx", "pa_Grab", true, null, 1.5, true);
        Assert.False(session.TryBegin(KillMovePlan.Create("a", "b", idleFacts, idleFacts, damage: 0, fallbackDurationSeconds: 1.5, isLethal: true)));
        Assert.True(session.TryBegin(KillMovePlan.Create("a", "b", idleFacts, idleFacts, damage: 0, fallbackDurationSeconds: 1.5, isLethal: false)));
        Assert.True(session.Active);
        Assert.False(session.IsLethal);
    }
}
