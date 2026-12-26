using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Vats;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class VatsMeleeAwarenessGodModeTests
{
    private static readonly VatsChanceSettings MeleeSettings = new() { MeleeChanceToHit = 0.8f, MeleeMaxDistance = 120f };

    [Fact]
    public void MeleeBlitzDistanceAndTargetStateGateMatchFo4()
    {
        Assert.Equal(0f, VatsChance.MeleeFraction(MeleeSettings, 200f));
        Assert.Equal(0.8f, VatsChance.MeleeFraction(MeleeSettings, 200f, maxDistanceOverride: 300f));
        Assert.Equal(0f, VatsChance.MeleeFraction(MeleeSettings, 50f, targetState: new VatsMeleeTargetState(IsSwimming: true)));
        Assert.Equal(0f, VatsChance.MeleeFraction(MeleeSettings, 50f, targetState: new VatsMeleeTargetState(HasInteraction: true)));
        Assert.Equal(0f, VatsChance.MeleeFraction(MeleeSettings, 50f, targetState: new VatsMeleeTargetState(InteractionFlagSet: true, SitSleepState: 3)));
        Assert.Equal(0.8f, VatsChance.MeleeFraction(MeleeSettings, 50f, targetState: new VatsMeleeTargetState(InteractionFlagSet: true, SitSleepState: 0)));
    }

    [Fact]
    public void VatsHostAppliesBlitzEntryPoint151AndRejectsUnreachableMeleeTarget()
    {
        var blitzPerk = new FormKey("test.esm", 0xF10);
        Assert.Equal(151, PerkEntryPointEvaluator.ModVatsMeleeMaxDistance);
        var effect = new PerkEntryPointEffect(0, 0, PerkEntryPointEvaluator.ModVatsMeleeMaxDistance, PerkEntryPointEvaluator.MultiplyValue, 1, 3f, []);
        var evaluator = new PerkEntryPointEvaluator(
            _ => [new HeldPerk(blitzPerk, 1)],
            k => k == blitzPerk ? new PerkEntryPointsRecord(blitzPerk, [effect]) : null,
            (_, _) => true);

        Assert.Equal(360.0, evaluator.VatsMeleeMaxDistance("Player", 120.0), 6);

        var scene = new MeleeStubScene(distance: 250f, state: default);
        var bodyParts = new SingleTorsoSource();
        Assert.Empty(new VatsHost(scene, bodyParts, MeleeSettings).Snapshot().Targets);

        var blitzHost = new VatsHost(scene, bodyParts, MeleeSettings, meleeMaxDistance: d => evaluator.VatsMeleeMaxDistance("Player", d));
        var target = Assert.Single(blitzHost.Snapshot().Targets);
        Assert.Equal(80, Assert.Single(target.Parts).HitChance);

        var swimmingScene = new MeleeStubScene(distance: 80f, state: new VatsMeleeTargetState(IsSwimming: true));
        Assert.Empty(new VatsHost(swimmingScene, bodyParts, MeleeSettings, meleeMaxDistance: d => evaluator.VatsMeleeMaxDistance("Player", d)).Snapshot().Targets);
    }

    [Fact]
    public void AwarenessPerkGateAndResistanceFormattingPopulateVatsArtVisibility()
    {
        var reader = new FakeRecordReader();
        var dfob = reader.Add("000100:Fallout4.esm", "DFOB", VatsAwareness.PerkDefaultObject);
        dfob.Scalars["DFOB\\Object"] = "000200:Fallout4.esm";

        Assert.False(VatsAwareness.HasPerk(reader, _ => 0));
        Assert.True(VatsAwareness.HasPerk(reader, k => k == "000200:Fallout4.esm" ? 1 : 0));

        var resistances = VatsAwareness.ResistancesOf(new DamageResistanceProfile(Ballistic: 25.7, Energy: 10.2, Radiation: double.PositiveInfinity, Poison: 0));
        Assert.Equal(
            [
                new VatsResistance("DMG", "25"),
                new VatsResistance("ENG", "10"),
                new VatsResistance("RAD", "0", Immune: true),
            ],
            resistances);

        var target = new VatsTarget("t1", "Raider", 12, 1.0, true, resistances, [new VatsPart("0", "Torso", 80, 1.0, false, 15, new VatsPoint(640, 360))]);
        var model = new VatsMenuModel(new StaticTargets(target, actionPoints: 50));
        model.Begin();
        model.Arm();

        var targeting = VatsArt.Build(model, SwfTranslations.Empty, false);
        Assert.Contains(VatsArt.Resistances, targeting.Show);
        Assert.Contains(VatsArt.ResistanceBrackets, targeting.Show);
        Assert.DoesNotContain(VatsArt.Resistances, targeting.Hide);

        model.Handle(VatsCommand.Queue);
        model.Handle(VatsCommand.Accept);
        var playback = VatsArt.Build(model, SwfTranslations.Empty, false);
        Assert.Contains(VatsArt.Resistances, playback.Hide);
        Assert.Contains(VatsArt.ResistanceBrackets, playback.Hide);
    }

    [Fact]
    public void GodModeZeroesVatsShotApCostAndAllowsQueueingAtZeroAp()
    {
        Assert.Equal(0, VatsAssumptions.ApCost(25.0, godMode: true));
        Assert.Equal(25, VatsAssumptions.ApCost(25.0, godMode: false));

        var part = new VatsPart("0", "Torso", 80, 1.0, false, 0, new VatsPoint(640, 360));
        var target = new VatsTarget("t1", "Raider", 5, 1.0, true, [], [part]);
        var model = new VatsMenuModel(new StaticTargets(target, actionPoints: 0, new VatsMagazine(1, 1, 10, 0)));
        model.Begin();
        model.Arm();

        model.Handle(VatsCommand.Queue);
        model.Handle(VatsCommand.Queue);

        Assert.Equal(2, model.Queue.Count);
        Assert.Equal(0, model.QueuedCost);
        Assert.Equal(0, model.ActionPointPreview);
    }

    private sealed class SingleTorsoSource : IBodyPartSource
    {
        public IReadOnlyList<VatsBodyPartData> Parts(string baseKey) =>
            [new VatsBodyPartData("Torso", "Spine", "Torso", 0, 1f, 0, 100, 60)];
    }

    private sealed class MeleeStubScene(float distance, VatsMeleeTargetState state) : IVatsScene
    {
        public string? InitialTargetId => "t1";
        public VatsShooter? Shooter() => new(5f, 0, 100, 100, 0, false, 3, 0f, null, 0f);
        public IReadOnlyList<VatsCandidate> Candidates() =>
            [new VatsCandidate("t1", "Raider", 5, 100, true, "BASE_1", distance, []) { MeleeTargetState = state }];
        public VatsPartState? PartState(VatsCandidate candidate, VatsBodyPart part) =>
            new(1f, 20, 100, false, new VatsPoint(500, 400));
        public bool StillValid() => true;
    }

    private sealed class StaticTargets(VatsTarget target, int actionPoints, VatsMagazine? magazine = null) : IVatsTargets
    {
        public string? InitialTargetId => target.Id;
        public VatsSnapshot Snapshot() => new([target], actionPoints, 100, 0, false, true, 1920, 1080, magazine);
    }
}
