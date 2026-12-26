using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.Services.Worldspace;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class Wave8WiringParityTests
{
    private static readonly FormKey TestPerk = new("Synthetic.esp", 0x900);
    private static readonly FormKey TestSpell = new("Synthetic.esp", 0x901);

    private static PerkEntryPointEffect Row(byte entryPoint, byte function, float? value = null, byte priority = 0, FormKey? form = null) =>
        new(0, priority, entryPoint, function, value is null ? null : (byte)1, value, [], Form: form);

    private static PerkEntryPointEvaluator EvalFor(params PerkEntryPointEffect[] effects) =>
        new(
            _ => [new HeldPerk(TestPerk, 1)],
            fk => fk == TestPerk ? new PerkEntryPointsRecord(TestPerk, effects) : null,
            (_, _) => true);

    [Fact]
    public void HarvestCountEntryPointScalesFloraHarvestYield()
    {
        Assert.Equal((byte)87, PerkEntryPointEvaluator.ModIngredientsHarvested);
        Assert.Equal(PerkEntryPointEvaluator.ModIngredientsHarvested, PerkEntryPointEvaluator.ModHarvestCount);

        var evaluator = EvalFor(Row(PerkEntryPointEvaluator.ModIngredientsHarvested, PerkEntryPointEvaluator.MultiplyValue, 2.0f));
        Assert.Equal(4.0, evaluator.IngredientsHarvested("Player", 2.0));

        const string plant = "000010:Test.esp";
        const string plantRef = "000011:Test.esp";
        const string food = "000012:Test.esp";
        var reader = new FakeRecordReader();
        var plantRec = reader.Add(plant, "FLOR");
        plantRec.Links["PFIG"] = [food];
        reader.Add(food, "ALCH");

        var items = new PlayerItems();
        var handler = new FloraHarvestHandler(
            new HarvestedPlants(),
            items,
            t => FloraProduce.Read(reader, t.BaseKey),
            (_, ingredient) => [new InventoryStack(ingredient, 2)],
            _ => true)
        {
            ScaleHarvestCount = (t, count) => evaluator.IngredientsHarvested("Player", count, t.RefKey),
        };

        var result = handler.ActivateTarget(new ActivationTarget(plantRef, plant, "Flora", new HashSet<string> { "flora" }));
        Assert.Equal(ActivationStatus.Handled, result.Status);
        Assert.Equal(4, items.CountOf(food));
    }

    [Fact]
    public void KeywordMappedSoundHonorsPriorityWhenSpecificityTies()
    {
        var rules = new List<SoundKeywordMappingRule>
        {
            new("kssm:low", ["kw:silenced"], "sndr:low", Priority: 10),
            new("kssm:high", ["kw:silenced"], "sndr:high", Priority: 15),
        };
        Assert.Equal("sndr:high", CombatSoundRules.ResolveSoundOverride(["kw:silenced"], rules, "sndr:base"));
        Assert.Equal("sndr:direct", CombatSoundRules.ResolveSoundOverride(["kw:silenced"], rules, "sndr:base", "sndr:direct"));
    }

    [Fact]
    public void WorldspaceBorderGuardClampsAgainstBorderPolygons()
    {
        var guard = new WorldspaceBorderGuard();
        guard.SetBorderPolygons([[new BorderPoint(0, 0), new BorderPoint(100, 0), new BorderPoint(0, 100)]]);
        Assert.True(guard.HasPolygons);
        Assert.False(guard.CheckAndClamp(20, 20, 1.0, out _, out _, out _));
        Assert.True(guard.CheckAndClamp(80, 80, 2.0, out var cx, out var cy, out var msg));
        Assert.True(msg);
        Assert.Equal(50.0, cx, 3);
        Assert.Equal(50.0, cy, 3);
    }

    [Fact]
    public void VitalsEffectsEmitPresentationHandlesStartTickExpireAndNoHitEffect()
    {
        var seen = new List<MagicEffectPresentationEvent>();
        var sink = new RecordingPresentation(seen.Add);
        var info = new MagicEffectInfo(MagicEffectKind.ValueModifier, 0, TrackedActorValue.Health)
        {
            HitShaderKey = "efsh:1",
            HitEffectArtKey = "arto:hit",
            CastingArtKey = "arto:cast",
            ImageSpaceModifierKey = "imad:1",
            SoundHitKey = "sndr:hit",
            SoundLoopKey = "sndr:loop",
            SoundExpireKey = "sndr:expire",
        };

        VitalsEffects.EmitPresentation(sink, "src", "mgef", info, "Start", 5);
        VitalsEffects.EmitPresentation(sink, "src", "mgef", info, "Tick", 4);
        VitalsEffects.EmitPresentation(sink, "src", "mgef", info, "Expire", 0);

        Assert.Equal(3, seen.Count);
        Assert.Equal(("sndr:hit", "efsh:1", "arto:hit"), (seen[0].SoundKey, seen[0].HitShaderKey, seen[0].HitEffectArtKey));
        Assert.Equal("sndr:loop", seen[1].SoundKey);
        Assert.Equal("sndr:expire", seen[2].SoundKey);

        var hidden = info with { Flags = VitalsEffects.NoHitEffectFlag };
        VitalsEffects.EmitPresentation(sink, "src", "mgef", hidden, "Start", 5);
        Assert.Null(seen[3].HitShaderKey);
        Assert.Null(seen[3].HitEffectArtKey);
    }

    [Fact]
    public void WaterDrinkPromptLabelAndOpenSoundWork()
    {
        Assert.Equal("Drink", WaterDrinkRules.PromptLabel(hasEmptyBottleInSurvival: false));
        Assert.Equal("Fill", WaterDrinkRules.PromptLabel(hasEmptyBottleInSurvival: true));

        var reader = new FakeRecordReader();
        var watr = reader.Add("000020:Test.esp", "WATR");
        watr.Links["WATR\\OpenSound"] = ["000021:Test.esp"];
        Assert.Equal("000021:Test.esp", WaterContactSpell.ReadOpenSound(reader, "000020:Test.esp"));
    }

    [Fact]
    public void BreathMeterAppliesBreathScaleForModBreathTimer()
    {
        var meter = new BreathMeter(new SwimSettings(BreathBase: 10, BreathMult: 0, BreathDamage: 5, SubmergedDepth: 16, MoveSwimMult: 1, MoveSwimRunMult: 1));
        meter.BreathScale = 2.5;
        var tick = meter.Tick(1.0, headSubmerged: true, endurance: 0, inWater: true);
        Assert.Equal(25.0, meter.Capacity, 3);
        Assert.Equal(24.0, tick.Breath, 3);
    }

    [Fact]
    public void PlayerVitalsTargetHonorsIncomingRadiationAndLimbDamagePerks()
    {
        var prevRad = PlayerHealth.IncomingRadiationPerk;
        var prevLimb = PlayerHealth.IncomingLimbDamagePerk;
        try
        {
            PlayerHealth.IncomingRadiationPerk = rads => rads * 0.5;
            PlayerHealth.IncomingLimbDamagePerk = dmg => dmg * 0.25;

            var vitals = new PlayerVitals(100, 100, 100, 100);
            var limbs = new PlayerLimbs();
            var target = new PlayerVitalsTarget(vitals, null, null, null, limbs);

            target.Irradiate(20, 1);
            Assert.Equal(10.0, vitals.Rads, 2);

            vitals.DamageStruckLimb(-40, limbs, LimbKind.Head, DamageSource.Ranged);
            Assert.Equal(0.9, limbs.Get(LimbKind.Head)!.Fraction, 3);
        }
        finally
        {
            PlayerHealth.IncomingRadiationPerk = prevRad;
            PlayerHealth.IncomingLimbDamagePerk = prevLimb;
        }
    }

    [Fact]
    public void CombatAndVatsPerkEntryPointsReturnExpectedValues()
    {
        var evaluator = EvalFor(
            Row(PerkEntryPointEvaluator.ModVatsConcentratedFireHitChance, PerkEntryPointEvaluator.AddValue, 15f),
            Row(PerkEntryPointEvaluator.ModVatsConcentratedFireDamageMult, PerkEntryPointEvaluator.MultiplyValue, 1.2f),
            Row(PerkEntryPointEvaluator.ModVatsGunFu2ndTargetDmgMult, PerkEntryPointEvaluator.MultiplyValue, 1.25f),
            Row(PerkEntryPointEvaluator.SetVatsGunFuNumTargetsForCrits, PerkEntryPointEvaluator.SetValue, 3f),
            Row(PerkEntryPointEvaluator.ModVatsPenetration, PerkEntryPointEvaluator.SetValue, 1f),
            Row(PerkEntryPointEvaluator.ModVatsActionPointRestoreChance, PerkEntryPointEvaluator.SetValue, 0.35f),
            Row(PerkEntryPointEvaluator.SweepAttack, PerkEntryPointEvaluator.SetValue, 1f),
            Row(PerkEntryPointEvaluator.ApplyVatsCriticalHitSpell, PerkEntryPointEvaluator.SelectSpell, form: TestSpell));

        Assert.Equal(65.0, evaluator.VatsConcentratedFireHitChance("Player", 50.0));
        Assert.Equal(1.2, evaluator.VatsConcentratedFireDamageMult("Player", 1.0), 3);
        Assert.Equal(1.25, evaluator.VatsGunFuDamageMult("Player", 1, 1.0), 3);
        Assert.Equal(3, evaluator.VatsGunFuCritsThreshold("Player"));
        Assert.Equal(1.0, evaluator.VatsPenetration("Player"));
        Assert.Equal(0.35, evaluator.VatsActionPointRestoreChance("Player"), 3);
        Assert.True(evaluator.CanSweepAttack("Player"));
        Assert.Equal([TestSpell], evaluator.VatsCriticalHitSpells("Player"));
    }

    private sealed class RecordingPresentation(Action<MagicEffectPresentationEvent> onStage) : IMagicEffectPresentation
    {
        public void OnStage(MagicEffectPresentationEvent ev) => onStage(ev);
    }
}
