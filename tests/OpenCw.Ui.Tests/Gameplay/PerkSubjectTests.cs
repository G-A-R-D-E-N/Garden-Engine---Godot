namespace OpenCw.Ui.Tests.Gameplay
{
    using System;
    using System.Collections.Generic;
    using OpenCommonwealth.Services.Papyrus.LiveState;
    using OpenCommonwealth.Services.Combat;
    using OpenCommonwealth.Services.Ui.Character;
    using OpenCommonwealth.Services.Ui.Records;
    using OpenCommonwealth.Services.Ui.Trade;
    using Radicle.Interop;
    using Xunit;
    using RadicleConditionFunctions = Radicle.Interop.ConditionFunctions;

    public sealed class PerkSubjectTests
    {
        private static readonly FormKey Perk = new("Synthetic.esp", 0x200);
        private static readonly FormKey Keyword = new("Synthetic.esp", 0x201);
        private static readonly IConditionFacts Tagged = new WeaponConditionFacts(null, [RecordKey.Format(Keyword)]);
        private static readonly IConditionFacts Bare = new WeaponConditionFacts(null, []);

        private static PerkEntryPointEvaluator Evaluator(byte entry, sbyte tab, PerkTabConditionEvaluator? conditions = null)
        {
            var row = new RadicleCondition(0, BitConverter.SingleToUInt32Bits(1f), RadicleConditionFunctions.Id("HasKeyword")!.Value, 0, 0, 0, 0, 0, 0, null, null);
            var effect = new PerkEntryPointEffect(0, 0, entry, PerkEntryPointEvaluator.MultiplyValue, (byte)1, 2f,
                [new PerkEntryPointTab(tab, [new RecipeCondition(row, null, Keyword, null, null)])], ActorValue: null);
            var record = new PerkEntryPointsRecord(Perk, [effect]);
            return new PerkEntryPointEvaluator(_ => [new HeldPerk(Perk, 1)], _ => record, conditions ?? ((_, _) => null));
        }

        [Theory]
        [InlineData(PerkEntryPointEvaluator.ModSneakAttackMult)]
        [InlineData(PerkEntryPointEvaluator.ModWeaponAttackDamage)]
        [InlineData(PerkEntryPointEvaluator.ModExplosionDamage)]
        [InlineData(PerkEntryPointEvaluator.ModWeaponAttackCone)]
        [InlineData(PerkEntryPointEvaluator.ModVatsHeadHitChance)]
        public void TabOneIsTheWeaponEvenWhenATargetIsGiven(byte entry)
        {
            var evaluator = Evaluator(entry, 1, (_, _) => false);
            evaluator.WeaponFacts = () => Tagged;

            Assert.Equal(20, evaluator.Apply(entry, "Player", 10, "target").Value);
        }

        [Fact]
        public void WeaponPerkNeedsTheWeaponKeyword()
        {
            var evaluator = Evaluator(PerkEntryPointEvaluator.ModSneakAttackMult, 1);
            evaluator.WeaponFacts = () => Tagged;

            Assert.Equal(10, evaluator.WithWeapon(Bare).Apply(PerkEntryPointEvaluator.ModSneakAttackMult, "Player", 10).Value);
            Assert.Equal(10, evaluator.WithWeapon(null).Apply(PerkEntryPointEvaluator.ModSneakAttackMult, "Player", 10).Value);
            Assert.Equal(20, evaluator.Apply(PerkEntryPointEvaluator.ModSneakAttackMult, "Player", 10).Value);
        }

        [Fact]
        public void IncomingDamageTabOneIsTheAttacker()
        {
            var asked = new List<string>();
            var evaluator = Evaluator(PerkEntryPointEvaluator.ModIncomingDamage, 1, (subject, _) =>
            {
                asked.Add(subject);
                return true;
            });
            evaluator.WeaponFacts = () => Bare;

            Assert.Equal(20, evaluator.IncomingDamage("Player", 10, "attacker"));
            Assert.Equal("attacker", Assert.Single(asked));
        }

        [Fact]
        public void TargetTabAsksTheTargetFacts()
        {
            var evaluator = Evaluator(PerkEntryPointEvaluator.ModWeaponAttackDamage, PerkEntryPointEvaluator.RunOnAttackTarget);
            evaluator.OtherFacts = key => key == "tagged" ? Tagged : Bare;

            Assert.Equal(20, evaluator.WeaponDamage("Player", 10, "tagged"));
            Assert.Equal(10, evaluator.WeaponDamage("Player", 10, "plain"));
            Assert.Equal(10, evaluator.WeaponDamage("Player", 10));
        }

        [Fact]
        public void BashTakesTheBashPerkButNoWeaponPerk()
        {
            var bash = Evaluator(PerkEntryPointEvaluator.ModBashDamage, 1);
            bash.OtherFacts = _ => Tagged;
            var weapon = Evaluator(PerkEntryPointEvaluator.ModWeaponAttackDamage, 1);
            weapon.WeaponFacts = () => Tagged;

            Assert.Equal(20, bash.BashDamage("Player", 10, "target"));
            Assert.Equal(10, weapon.BashDamage("Player", 10, "target"));

            var controller = new WeaponController(new PlayerItems()) { Perks = bash, BashFactor = () => 0.5 };
            var hits = new List<WeaponAttack>();
            controller.Attacked += hits.Add;
            var info = new WeaponInfo(new WeaponCore(9, "AMMO1", 6, 20, 0, 3000, 1) { SecondaryDamage = 6 }, new WeaponTiming(new WeaponAnimationTiming(0.5, 2, 0), new WeaponPerformance(5, 0, 0), WeaponTimingFlags.None), new WeaponLinks(null, null, null));
            Assert.True(controller.Equip("W1", info, clip: 6));
            controller.Draw();
            Assert.Equal(FireResult.Fired, controller.Bash());

            Assert.Equal(6, controller.Against(Assert.Single(hits), "target").Damage);
        }

        [Fact]
        public void ArmorPerkReshapesTheTargetResistanceForTheHeldWeaponOnly()
        {
            var evaluator = Evaluator(PerkEntryPointEvaluator.ModTargetDamageResistance, 2);
            evaluator.OtherFacts = _ => Tagged;
            var controller = new WeaponController(new PlayerItems()) { Perks = evaluator };
            var info = new WeaponInfo(new WeaponCore(9, "AMMO1", 6, 20, 0, 3000, 1), new WeaponTiming(new WeaponAnimationTiming(0.5, 2, 0), new WeaponPerformance(5, 0, 0), WeaponTimingFlags.None), new WeaponLinks(null, null, null));
            Assert.True(controller.Equip("W1", info, clip: 6));

            Assert.Equal(100, controller.ArmorPerk("W1", "target")!(50));
            Assert.Null(controller.ArmorPerk("other", "target"));
        }

        [Fact]
        public void SneakPerksScaleOnlyTheirOwnPartOfTheSightQuery()
        {
            var evaluator = Evaluator(48, 1);
            evaluator.OtherFacts = _ => Tagged;

            var query = SneakPerks.Apply(evaluator, new SightQuery(), "observer");

            Assert.Equal(2f, query.MovementScale);
            Assert.Equal(1f, query.LightScale);
            Assert.Equal(0f, query.SneakValue);
        }

        [Fact]
        public void BashStrengthInterpolatesTheTwoPlayerSettings()
        {
            var reader = new FakeRecordReader();
            Assert.Null(BashStrength.PlayerFactor(reader, 10));

            reader.EngineDefaults["fWeaponBashPCMin"] = 1;
            reader.EngineDefaults["fWeaponBashPCMax"] = 3;

            Assert.Equal(1.2, BashStrength.PlayerFactor(reader, 10)!.Value, 6);
        }

        [Fact]
        public void FiredAttackIsReaimedAtTheActorItHits()
        {
            var evaluator = Evaluator(PerkEntryPointEvaluator.ModWeaponAttackDamage, PerkEntryPointEvaluator.RunOnAttackTarget);
            evaluator.OtherFacts = key => key == "tagged" ? Tagged : Bare;
            var store = new PlayerItems();
            store.Add("AMMO1", 10);
            var controller = new WeaponController(store) { Perks = evaluator };
            var hits = new List<WeaponAttack>();
            controller.Attacked += hits.Add;
            var info = new WeaponInfo(new WeaponCore(9, "AMMO1", 6, 20, 0, 3000, 1), new WeaponTiming(new WeaponAnimationTiming(0.5, 2, 0), new WeaponPerformance(5, 0, 0), WeaponTimingFlags.None), new WeaponLinks(null, null, null));
            Assert.True(controller.Equip("W1", info, clip: 6));
            controller.Draw();
            Assert.Equal(FireResult.Fired, controller.Fire());
            var open = Assert.Single(hits);

            Assert.Equal(open.TotalDamage * 2, controller.Against(open, "tagged").TotalDamage);
            Assert.Equal(open.TotalDamage, controller.Against(open, "plain").TotalDamage);
        }
    }
}
