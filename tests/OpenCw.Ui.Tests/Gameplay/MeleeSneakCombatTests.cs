using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests;

[Collection("PlayerHealth")]
public sealed class MeleeSneakCombatTests
{
    private static int _gmstSequence;

    private static (WeaponController Controller, PlayerItems Store, List<WeaponAttack> Hits) Ready(WeaponInfo info, string key = "W1")
    {
        var store = new PlayerItems();
        var controller = new WeaponController(store);
        var hits = new List<WeaponAttack>();
        controller.Attacked += hits.Add;
        Assert.True(controller.Equip(key, info, clip: info.Capacity));
        controller.Draw();
        return (controller, store, hits);
    }

    private static WeaponInfo RecordBat(double actionPointCost, double baseDamage = 12, double reach = 100, double speed = 1, double attackSeconds = 0.6)
    {
        var fields = new Dictionary<string, string>
        {
            ["WEAP\\AnimationType"] = "4",
            ["WEAP\\BaseDamage"] = baseDamage.ToString(CultureInfo.InvariantCulture),
            ["WEAP\\Reach"] = reach.ToString(CultureInfo.InvariantCulture),
            ["WEAP\\Speed"] = speed.ToString(CultureInfo.InvariantCulture),
            ["WEAP\\ActionPointCost"] = actionPointCost.ToString(CultureInfo.InvariantCulture),
            ["WEAP\\AnimationAttackSeconds"] = attackSeconds.ToString(CultureInfo.InvariantCulture),
        };
        return WeaponInfo.Read(p => fields.GetValueOrDefault(p), _ => null);
    }

    private static MeleeCombatSettings GmstMelee(FakeRecordReader reader) =>
        MeleeCombatSettings.Read(name =>
            reader.FindEditorId(name, "GMST") is { } id
            && double.TryParse(reader.Scalar(id, "GMST\\FloatValue"), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
            ? v
            : null);

    private static void GmstFloat(FakeRecordReader reader, string editorId, string value)
    {
        _gmstSequence++;
        var formKey = _gmstSequence.ToString("X8", CultureInfo.InvariantCulture) + ":Fallout4.esm";
        reader.Add(formKey, "GMST", editorId).Scalars["GMST\\FloatValue"] = value;
    }

    private static MeleeBlockTuning Removing(double fraction) => new(ArmorRatingBase: 0, ArmorRatingMax: 0, WeaponBase: fraction, WeaponScaling: 0, MaxResistance: 1);

    [Fact]
    public void MeleeGmstValuesOverrideTheThinDefaults()
    {
        var reader = new FakeRecordReader();
        GmstFloat(reader, "fCombatSneak1HSwordMult", "3.5");
        GmstFloat(reader, "fDamageSneakAttackMult", "1");
        GmstFloat(reader, "fCombatPowerAttackDamageMult", "2.5");
        GmstFloat(reader, "fPowerAttackStaminaPenalty", "7");
        GmstFloat(reader, "fArmorRatingBase", "1");
        GmstFloat(reader, "fArmorRatingMax", "2");
        GmstFloat(reader, "fBlockWeaponBase", "0.2");
        GmstFloat(reader, "fBlockWeaponScaling", "0.05");
        GmstFloat(reader, "fPlayerMaxBlockResistance", "0.75");

        var settings = GmstMelee(reader);

        Assert.Equal(3.5, settings.EffectiveSneakAttackMultiplier);
        Assert.Equal(2.5, settings.EffectivePowerAttackDamageMultiplier);
        Assert.Equal(7, settings.EffectivePowerAttackApCost);
        Assert.Equal(0.7, settings.Block.Fraction(weaponDamage: 10), 6);
        Assert.Equal(0.75, settings.Block.Fraction(weaponDamage: 40), 6);
        Assert.Equal(0.3, MeleeCombat.ResolveBlock(new MeleeBlockInput(1, true, DamageSource.Melee, 10), settings).Damage, 6);
        Assert.Equal(0.6, settings.Block.Fraction(weaponDamage: 10, perk: fraction => fraction - 0.1), 6);
    }

    [Fact]
    public void MeleeGmstMissingKeysKeepThinDefaults()
    {
        var settings = GmstMelee(new FakeRecordReader());
        Assert.Equal(1.0, settings.EffectiveSneakAttackMultiplier);
        Assert.Equal(1.0, settings.EffectivePowerAttackDamageMultiplier);
        Assert.Equal(0, settings.EffectivePowerAttackApCost);
        Assert.False(settings.Block.IsComplete);
        Assert.Equal(0, settings.Block.Fraction(weaponDamage: 10));
        Assert.Null(settings.SneakAttackMultiplier);
        Assert.Null(settings.Attack.ActionPointCost);
    }

    [Fact]
    public void MeleeGmstSneakMultiplierIgnoresTheRemovedAliasKey()
    {
        var aliasOnly = new FakeRecordReader();
        GmstFloat(aliasOnly, "fSneakAttackDamageMult", "3.0");
        Assert.Null(GmstMelee(aliasOnly).SneakAttackMultiplier);
        Assert.Equal(1.0, GmstMelee(aliasOnly).EffectiveSneakAttackMultiplier);

        var canonical = new FakeRecordReader();
        GmstFloat(canonical, "fCombatSneak1HSwordMult", "2.0");
        Assert.Equal(2.0, GmstMelee(canonical).EffectiveSneakAttackMultiplier);
    }

    [Fact]
    public void SneakMultiplierFollowsTheWeaponAnimationType()
    {
        var reader = new FakeRecordReader();
        GmstFloat(reader, "fCombatSneak1HSwordMult", "3.0");
        GmstFloat(reader, "fCombatSneak1HMaceMult", "4.0");
        var settings = GmstMelee(reader);
        var (c, _, hits) = Ready(RecordBat(actionPointCost: 0));
        c.MeleeSettings = settings;
        c.AttackerUndetectedProvider = () => true;

        Assert.Equal(FireResult.Fired, c.Fire());
        var swing = Assert.Single(hits);
        Assert.Equal(48, swing.TotalDamage, 6);
        Assert.Equal(12, swing.ForTarget("npc1", attackerUndetected: false, settings).TotalDamage, 6);
        Assert.Equal(1.0, settings.SneakMultiplier(9, ranged: true));
        Assert.Equal(1.0, settings.SneakMultiplier(99, ranged: false));
    }

    [Fact]
    public void PowerAttackApCostIsTheWeapCostVerbatimNeverFloored()
    {
        Assert.Equal(3, MeleeCombat.PowerAttackApCost(3, new MeleeCombatSettings(new MeleeAttackTuning(ActionPointCost: 15))));
        Assert.Equal(20, MeleeCombat.PowerAttackApCost(20, new MeleeCombatSettings(new MeleeAttackTuning(ActionPointCost: 7))));
        Assert.Equal(7, MeleeCombat.PowerAttackApCost(0, new MeleeCombatSettings(new MeleeAttackTuning(ActionPointCost: 7))));
        Assert.Equal(0, MeleeCombat.PowerAttackApCost(0));
    }

    [Fact]
    public void PowerAttackDamageUsesTheGmstMultiplierNotAHardcodedOne()
    {
        var settings = new MeleeCombatSettings(new MeleeAttackTuning(DamageMultiplier: 2.5), shape: new MeleeShapeTuning(SneakAttackMultiplier: 3.5));
        Assert.Equal(30, MeleeCombat.PowerAttackDamage(12, settings));
        Assert.Equal(42, MeleeCombat.SneakDamage(12, true, settings));
        Assert.Equal(12, MeleeCombat.SneakDamage(12, false, settings));
        Assert.Equal(105, MeleeCombat.AttackDamage(12, true, true, settings));
    }

    [Fact]
    public void PowerAttackFireSpendsExactlyTheWeapActionPointCost()
    {
        var (c, _, hits) = Ready(RecordBat(actionPointCost: 3));
        c.MeleeSettings = new MeleeCombatSettings(new MeleeAttackTuning(ActionPointCost: 15));
        double ap = 100;
        c.ActionPointsProvider = () => ap;
        c.ActionPointsSpender = cost => ap -= cost;

        Assert.Equal(FireResult.Fired, c.Fire(powerAttack: true));
        Assert.Equal(97, ap);
        Assert.True(Assert.Single(hits).PowerAttack);
        Assert.Equal(AttackKind.Swing, hits[0].Kind);

        var (poor, _, poorHits) = Ready(RecordBat(actionPointCost: 3));
        poor.MeleeSettings = c.MeleeSettings;
        poor.ActionPointsProvider = () => 2;
        poor.ActionPointsSpender = _ => Assert.Fail("must not spend");
        Assert.Equal(FireResult.Fired, poor.Fire(powerAttack: true));
        Assert.False(Assert.Single(poorHits).PowerAttack);
    }

    [Fact]
    public void SneakSwingDamagesUndetectedAndForTargetReclassifiesOnce()
    {
        var settings = new MeleeCombatSettings(shape: new MeleeShapeTuning(SneakAttackMultiplier: 3.5));
        var (c, _, hits) = Ready(RecordBat(actionPointCost: 0));
        c.MeleeSettings = settings;
        c.AttackerUndetectedProvider = () => true;

        Assert.Equal(FireResult.Fired, c.Fire());
        var swing = Assert.Single(hits);
        Assert.True(swing.SneakAttack);
        Assert.Equal(42, swing.Damage);

        var detected = swing.ForTarget("npc1", attackerUndetected: false, settings);
        Assert.Equal(12, detected.Damage);
        Assert.False(detected.SneakAttack);

        var (plain, _, plainHits) = Ready(RecordBat(actionPointCost: 0));
        plain.MeleeSettings = settings;
        Assert.Equal(FireResult.Fired, plain.Fire());
        var plainSwing = Assert.Single(plainHits);
        Assert.Equal(12, plainSwing.Damage);
        var sneaked = plainSwing.ForTarget("npc2", attackerUndetected: true, settings);
        Assert.Equal(42, sneaked.Damage);
        Assert.True(sneaked.SneakAttack);
    }

    [Fact]
    public void BlockingResolvesThroughTheBlockSettings()
    {
        var settings = new MeleeCombatSettings(block: Removing(0.8));
        var blocked = MeleeCombat.ResolveBlock(new MeleeBlockInput(100, true, DamageSource.Melee), settings);
        Assert.True(blocked.Blocked);
        Assert.Equal(20, blocked.Damage, 9);
        Assert.Equal(new MeleeBlockOutcome(100, false), MeleeCombat.ResolveBlock(new MeleeBlockInput(100, false, DamageSource.Melee), settings));

        var (c, _, _) = Ready(RecordBat(actionPointCost: 0, attackSeconds: 0.6));
        c.MeleeSettings = settings;
        c.SetBlocking(true);
        Assert.True(c.IsBlocking);
        Assert.Equal(FireResult.Fired, c.Fire());
        c.SetBlocking(false);
        c.SetBlocking(true);
        Assert.False(c.IsBlocking);
        c.Update(10);
        c.SetBlocking(true);
        Assert.True(c.IsBlocking);
        var incoming = c.ResolveIncomingBlock(100, DamageSource.Melee);
        Assert.True(incoming.Blocked);
        Assert.Equal(20, incoming.Damage, 9);
    }

    [Fact]
    public void ABlockedHitIsReducedThroughTheLiveHealthPath()
    {
        var settings = new MeleeCombatSettings(block: Removing(0.8));
        var (c, _, _) = Ready(RecordBat(actionPointCost: 0));
        c.MeleeSettings = settings;
        try
        {
            var unblocked = DamageTaken(c, 100);
            c.SetBlocking(true);
            Assert.True(c.IsBlocking);
            var blocked = DamageTaken(c, 100);

            Assert.Equal(100, unblocked, 6);
            Assert.Equal(20, blocked, 6);
            Assert.True(blocked < unblocked);
        }
        finally
        {
            PlayerHealth.IncomingBlockSource = null;
            PlayerHealth.Detach();
        }
    }

    private static double DamageTaken(WeaponController controller, double rawDamage, DamageSource source = DamageSource.Melee)
    {
        var vitals = PlayerHealth.Attach(1000, 1000, 100, 100);
        Assert.NotNull(vitals);
        PlayerHealth.IncomingBlockSource = controller.ResolveIncomingBlock;
        Assert.True(PlayerHealth.Target is PlayerVitalsTarget target && target.Change(TrackedActorValue.Health, -rawDamage, source));
        var taken = 1000 - vitals!.Health;
        PlayerHealth.Detach();
        return taken;
    }

    [Fact]
    public void ABulletIsNotBlocked()
    {
        var settings = new MeleeCombatSettings(block: Removing(0.8));
        var (c, _, _) = Ready(RecordBat(actionPointCost: 0));
        c.MeleeSettings = settings;
        try
        {
            c.SetBlocking(true);
            Assert.True(c.IsBlocking);

            Assert.Equal(100, DamageTaken(c, 100, DamageSource.Ranged), 6);
            Assert.Equal(100, DamageTaken(c, 100, DamageSource.Explosion), 6);
            Assert.Equal(100, DamageTaken(c, 100, DamageSource.Other), 6);
            Assert.Equal(20, DamageTaken(c, 100, DamageSource.Melee), 6);
        }
        finally
        {
            PlayerHealth.IncomingBlockSource = null;
            PlayerHealth.Detach();
        }
    }

    [Fact]
    public void IncomingDamageKeepsTheBlockOutcome()
    {
        var settings = new MeleeCombatSettings(block: Removing(0.8));
        var (c, _, _) = Ready(RecordBat(actionPointCost: 0));
        c.MeleeSettings = settings;
        try
        {
            PlayerHealth.IncomingBlockSource = c.ResolveIncomingBlock;
            Assert.Equal(new MeleeBlockOutcome(100, false), PlayerHealth.IncomingDamage(100, DamageSource.Ranged));
            c.SetBlocking(true);
            Assert.True(PlayerHealth.IncomingBlockSource is not null);
            var melee = PlayerHealth.IncomingDamage(100, DamageSource.Melee);
            Assert.True(melee.Blocked);
            Assert.Equal(20, melee.Damage, 9);
        }
        finally
        {
            PlayerHealth.IncomingBlockSource = null;
            PlayerHealth.Detach();
        }
    }

    [Fact]
    public void PowerAttackForTargetAppliesThePowerMultiplierOnce()
    {
        var settings = new MeleeCombatSettings(new MeleeAttackTuning(DamageMultiplier: 2.5), shape: new MeleeShapeTuning(SneakAttackMultiplier: 3.5));
        var (c, _, hits) = Ready(RecordBat(actionPointCost: 0));
        c.MeleeSettings = settings;
        c.AttackerUndetectedProvider = () => true;
        Assert.Equal(FireResult.Fired, c.Fire(powerAttack: true));
        var swing = Assert.Single(hits);
        Assert.True(swing.PowerAttack && swing.SneakAttack);
        Assert.Equal(105, swing.Damage);
        var detected = swing.ForTarget("npc1", attackerUndetected: false, settings);
        Assert.Equal(30, detected.Damage);
        Assert.True(detected.PowerAttack);
        Assert.False(detected.SneakAttack);
        var again = detected.ForTarget("npc1", attackerUndetected: false, settings);
        Assert.Equal(30, again.Damage);
    }

    [Fact]
    public void PowerAttackChargeUsesTheWeaponAttackSecondsAndResetsOnRelease()
    {
        var (c, _, hits) = Ready(RecordBat(actionPointCost: 0, attackSeconds: 0.6));
        Assert.Equal(0.6, c.PowerAttackChargeSeconds);
        Assert.False(c.TryPowerAttack());
        c.ChargePowerAttack(0.5);
        Assert.False(c.TryPowerAttack());
        c.ChargePowerAttack(0.2);
        Assert.True(c.TryPowerAttack());
        c.ReleasePowerAttackCharge();
        Assert.False(c.TryPowerAttack());
        Assert.Equal(0, c.PowerAttackHeldSeconds);
        c.ChargePowerAttack(0.7);
        Assert.True(c.TryPowerAttack());
        Assert.Equal(FireResult.Fired, c.Fire(c.TryPowerAttack()));
        Assert.True(Assert.Single(hits).PowerAttack);
    }

    [Fact]
    public void MeleeTriggerSwingsOnPressPowerAttacksOnHoldAndSkipsItWhenLowAp()
    {
        double ap = 50;
        double spent = 0;
        var (c, _, hits) = Ready(RecordBat(actionPointCost: 30, attackSeconds: 0.5));
        c.MeleeSettings = new MeleeCombatSettings(new MeleeAttackTuning(DamageMultiplier: 2.0, ActionPointCost: 30));
        c.ActionPointsProvider = () => ap;
        c.ActionPointsSpender = cost => { ap -= cost; spent += cost; };

        bool held = false;
        Assert.Equal(FireResult.Fired, c.TickMeleeTrigger(true, 0.1, ref held));
        Assert.True(held);
        Assert.Null(c.TickMeleeTrigger(false, 0.1, ref held));
        Assert.False(held);
        Assert.False(Assert.Single(hits).PowerAttack);
        Assert.Equal(0, spent);

        c.Update(2.0);
        Assert.Equal(FireResult.Fired, c.TickMeleeTrigger(true, 0.05, ref held));
        c.Update(2.0);
        Assert.Null(c.TickMeleeTrigger(true, 0.3, ref held));
        Assert.Equal(FireResult.Fired, c.TickMeleeTrigger(true, 0.3, ref held));
        Assert.Equal(3, hits.Count);
        Assert.True(hits[2].PowerAttack);
        Assert.Equal(30, spent);
        Assert.Equal(20, ap);

        c.Update(2.0);
        Assert.Null(c.TickMeleeTrigger(false, 0.05, ref held));
        Assert.Equal(FireResult.Fired, c.TickMeleeTrigger(true, 0.05, ref held));
        c.Update(2.0);
        Assert.Null(c.TickMeleeTrigger(true, 0.3, ref held));
        Assert.Null(c.TickMeleeTrigger(true, 0.3, ref held));
        Assert.Equal(4, hits.Count);
        Assert.False(hits[3].PowerAttack);
        Assert.Equal(30, spent);
    }

    [Fact]
    public void BlockingTargetStillAppliesArmorResistanceMitigation()
    {
        var vitals = new PlayerVitals(100, 100, 100, 100);
        var armor = new DamageResistanceProfile(Ballistic: 50);
        var mitigation = TestResistance.Every(TestResistance.Rule());
        PlayerHealth.IncomingBlockSource = (raw, source) =>
            MeleeCombat.ResolveBlock(new MeleeBlockInput(raw, true, source), new MeleeCombatSettings(block: Removing(0.5)));
        try
        {
            var target = new PlayerVitalsTarget(vitals, () => armor, () => mitigation);
            Assert.True(target.Change(TrackedActorValue.Health, -40, DamageSource.Melee));
            var expectedMitigated = DamageResistanceCurve.Mitigate(40, DamageType.Ballistic, armor, mitigation);
            Assert.Equal(100 - expectedMitigated * 0.5, vitals.Health, 6);
        }
        finally
        {
            PlayerHealth.IncomingBlockSource = null;
        }
    }

    [Fact]
    public void SneakMultiplierPerkBoostsUndetectedMeleeSwingsAndForTargetReclassification()
    {
        var perkKey = new FormKey("Synthetic.esp", 0x100);
        var effect = new PerkEntryPointEffect(0, 0, PerkEntryPointEvaluator.ModSneakAttackMult, PerkEntryPointEvaluator.MultiplyValue, 1, 2.0f, Array.Empty<PerkEntryPointTab>());
        var perks = new PerkEntryPointEvaluator(
            owner => owner == "Player" ? [new HeldPerk(perkKey, 1)] : Array.Empty<HeldPerk>(),
            key => key == perkKey ? new PerkEntryPointsRecord(perkKey, [effect]) : null,
            (_, _) => true);
        var settings = new MeleeCombatSettings(shape: new MeleeShapeTuning(SneakAttackMultiplier: 3.5));

        var (sneaky, _, sneakyHits) = Ready(RecordBat(actionPointCost: 0, baseDamage: 12));
        sneaky.Perks = perks;
        sneaky.MeleeSettings = settings;
        sneaky.AttackerUndetectedProvider = () => true;

        Assert.Equal(FireResult.Fired, sneaky.Fire());
        var swing = Assert.Single(sneakyHits);
        Assert.True(swing.SneakAttack);
        Assert.Equal(42, swing.Damage, 6);
        Assert.Equal(2.0, swing.SneakMult, 6);
        Assert.Equal(84, swing.TotalDamage, 6);

        var detected = swing.ForTarget("npc1", attackerUndetected: false, settings);
        Assert.False(detected.SneakAttack);
        Assert.Equal(1.0, detected.SneakMult, 6);
        Assert.Equal(12, detected.TotalDamage, 6);

        var reclassified = detected.ForTarget("npc2", attackerUndetected: true, settings);
        Assert.True(reclassified.SneakAttack);
        Assert.Equal(2.0, reclassified.SneakMult, 6);
        Assert.Equal(84, reclassified.TotalDamage, 6);

        var repeated = reclassified.ForTarget("npc2", attackerUndetected: true, settings);
        Assert.Equal(84, repeated.TotalDamage, 6);

        var (open, _, openHits) = Ready(RecordBat(actionPointCost: 0, baseDamage: 12));
        open.Perks = perks;
        open.MeleeSettings = settings;
        Assert.Equal(FireResult.Fired, open.Fire());
        var plainSwing = Assert.Single(openHits);
        Assert.Equal(12, plainSwing.TotalDamage, 6);
        var sneakedTarget = plainSwing.ForTarget("npc3", attackerUndetected: true, settings);
        Assert.Equal(2.0, sneakedTarget.SneakMult, 6);
        Assert.Equal(84, sneakedTarget.TotalDamage, 6);
    }

    [Fact]
    public void BlockingRestoresAfterPlayerHealthDetachAndRebind()
    {
        var (weapons, _, _) = Ready(RecordBat(actionPointCost: 0));
        weapons.MeleeSettings = new MeleeCombatSettings(block: Removing(0.5));
        weapons.SetBlocking(true);
        try
        {
            var initial = PlayerHealth.Attach(100, 100, 100, 100);
            Assert.NotNull(initial);
            weapons.BindIncomingBlock();
            Assert.True(new PlayerVitalsTarget(initial!).Change(TrackedActorValue.Health, -40, DamageSource.Melee));
            Assert.Equal(80, initial!.Health, 6);

            PlayerHealth.Detach();
            Assert.Null(PlayerHealth.IncomingBlockSource);

            var restored = PlayerHealth.Attach(100, 100, 100, 100);
            Assert.NotNull(restored);
            weapons.BindIncomingBlock();
            Assert.NotNull(PlayerHealth.IncomingBlockSource);
            Assert.True(new PlayerVitalsTarget(restored!).Change(TrackedActorValue.Health, -40, DamageSource.Melee));
            Assert.Equal(80, restored!.Health, 6);
        }
        finally
        {
            PlayerHealth.Detach();
        }
    }
    [Fact]
    public void ABlockCapAndResultAboveOneAreReadAsPercentages()
    {
        var block = new MeleeBlockTuning(ArmorRatingBase: 1, ArmorRatingMax: 2, WeaponBase: 20, WeaponScaling: 3, MaxResistance: 75);
        Assert.Equal(0.5, block.Fraction(weaponDamage: 10), 9);
        Assert.Equal(0.75, block.Fraction(weaponDamage: 40), 9);
    }

    [Fact]
    public void ABlockResultAtOrBelowOneStaysAPercentageUnderAPercentageCap()
    {
        var block = new MeleeBlockTuning(ArmorRatingBase: 1, ArmorRatingMax: 2, WeaponBase: 0, WeaponScaling: 1, MaxResistance: 75);
        Assert.Equal(0.01, block.Fraction(weaponDamage: 1), 9);
        Assert.Equal(0.02, block.Fraction(weaponDamage: 2), 9);
    }

    [Theory]
    [InlineData("fSneakAttackDamageMult")]
    [InlineData("fCombatSneakAttackMult")]
    [InlineData("fSneakAttackMult")]
    [InlineData("fDamageSneakAttackMult")]
    public void MeleeGmstIgnoresTheRemovedSneakSettings(string removed)
    {
        var reader = new FakeRecordReader();
        GmstFloat(reader, removed, "3.0");
        Assert.Equal(1.0, GmstMelee(reader).EffectiveSneakAttackMultiplier);
    }
}
