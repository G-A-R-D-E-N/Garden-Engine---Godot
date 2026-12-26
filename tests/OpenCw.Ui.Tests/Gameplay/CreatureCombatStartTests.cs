using System.Collections.Generic;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Papyrus.LiveState;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class CreatureCombatStartTests
{
    private static readonly FormKey Aggression = new("Synthetic.esp", 0x801);

    [Theory]
    [InlineData(0, true, false)]
    [InlineData(0, false, null)]
    [InlineData(1, true, null)]
    [InlineData(2, false, null)]
    [InlineData(3, false, true)]
    public void UnaggressiveNeverStartsAFightAndFrenziedAttacksAnyone(int aggression, bool enemy, bool? expected) =>
        Assert.Equal(expected, NpcAggressionRules.Override(aggression, enemy, frenzied: 3));

    [Fact]
    public void AConditionReadsTheCurrentActorValueBeforeThePrimedRecordValue()
    {
        double? current = 2;
        var store = new LiveStateStore { CurrentActorValue = (actor, _) => actor == "npc" ? current : null };
        store.PutActor("npc", new ActorFacts(null, null, null, null, null, null,
            Values: new Dictionary<FormKey, double?> { [Aggression] = 0 }));
        var state = new StoreLiveState(store, _ => "npc");

        Assert.Equal(2, state.ActorValue(default, Aggression));
        current = null;
        Assert.Equal(0, state.ActorValue(default, Aggression));
        Assert.Null(new StoreLiveState(store, _ => null).ActorValue(default, Aggression));
    }

    [Theory]
    [InlineData(99, 0, 0, 100, AggroRadiusStep.Attack)]
    [InlineData(100, 0, 0, 100, AggroRadiusStep.None)]
    [InlineData(150, 300, 200, 100, AggroRadiusStep.Warn)]
    [InlineData(0, 0, 0, 0, AggroRadiusStep.None)]
    public void AnIntruderIsWarnedInsideTheRingsAndAttackedInsideTheAttackRadius(float distance, float warn, float warnAttack, float attack, AggroRadiusStep expected) =>
        Assert.Equal(expected, AggroRadiusRules.Step(distance, warn, warnAttack, attack));

    [Fact]
    public void TheAggroRadiusNeedsThePackageFlagAndSparesNeutralNpcs()
    {
        Assert.True(AggroRadiusRules.PackageAllows(0x41));
        Assert.False(AggroRadiusRules.PackageAllows(0x1));
        Assert.False(AggroRadiusRules.PackageAllows(null));
        Assert.True(AggroRadiusRules.Provokes(playerSide: true, enemy: false, neutral: true));
        Assert.False(AggroRadiusRules.Provokes(playerSide: false, enemy: false, neutral: true));
        Assert.True(AggroRadiusRules.Provokes(playerSide: false, enemy: true, neutral: false));
        Assert.False(AggroRadiusRules.Provokes(playerSide: true, enemy: false, neutral: false));
    }

    [Fact]
    public void AClipIsFoundByItsFileNameInTheInjuredFolders()
    {
        string[] dirs = ["meshes/actors/x/animations/injured/left", "meshes/actors/x/animations"];
        static bool Exists(string entry) => entry is "meshes/actors/x/animations/injured/left/walkforward.hkx" or "meshes/actors/x/animations/idle.hkx";

        Assert.Equal("meshes/actors/x/animations/injured/left/walkforward.hkx", MovementClipDirs.Named("meshes/actors/x/animations/walkforward.hkx", dirs, Exists));
        Assert.Equal("meshes/actors/x/animations/idle.hkx", MovementClipDirs.Named("meshes/actors/x/animations/idle.hkx", dirs, Exists));
        Assert.Null(MovementClipDirs.Named("meshes/actors/x/animations/runforward.hkx", dirs, Exists));
        Assert.Null(MovementClipDirs.Named(null, dirs, Exists));
    }

    [Fact]
    public void ConfidenceSetsTheStrengthRatioBelowWhichAnActorFlees()
    {
        float[] thresholds = [1000, 4, 2, 1, 0];

        Assert.Equal(1.5f, FleeRules.Threshold(FleeRules.Level(2, 0.5f), thresholds));
        Assert.Equal(1000f, FleeRules.Threshold(FleeRules.Level(0, 1f), thresholds));
        Assert.Equal(0f, FleeRules.Threshold(FleeRules.Level(4, -1f), thresholds));
        Assert.True(FleeRules.Flees(2, 2, frenzied: false, attacked: true, own: 1, enemy: 1));
        Assert.False(FleeRules.Flees(2, 2, frenzied: false, attacked: false, own: 1, enemy: 1));
        Assert.False(FleeRules.Flees(2, 2, frenzied: true, attacked: true, own: 1, enemy: 1));
        Assert.False(FleeRules.Flees(2, 2, frenzied: false, attacked: true, own: 1, enemy: 0));
        Assert.True(FleeRules.Flees(0, 1000, frenzied: false, attacked: false, own: 1, enemy: 0));
        Assert.Equal(200, FleeRules.Strength(10, 2, 40));
        Assert.Equal(0, FleeRules.Strength(10, 0, 40));
    }

    [Fact]
    public void TheFurnitureASleeperHoldsIsFoundByOccupant()
    {
        var occupancy = new FurnitureOccupancy();
        Assert.True(occupancy.TryReserve(furniture: 7, slot: 0, occupant: 3));

        Assert.Equal(7UL, occupancy.FurnitureOf(3));
        occupancy.Release(3);
        Assert.Null(occupancy.FurnitureOf(3));
    }
}
