namespace OpenCw.Ui.Tests.Gameplay
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using OpenCommonwealth.Services.Combat;
    using OpenCommonwealth.Services.Ui.Character;
    using OpenCommonwealth.Services.Ui.Records;
    using OpenCommonwealth.Services.Ui.Trade;
    using OpenCommonwealth.Services.Ui.Vats;
    using OpenCommonwealth.Services.Ui.Workbench;
    using Radicle.Interop;
    using Xunit;
    using RadicleConditionFunctions = Radicle.Interop.ConditionFunctions;

    public sealed class PerkEntryPointEvaluatorTests
    {
        private static readonly FormKey PerkA = new("Synthetic.esp", 0x100);
        private static readonly FormKey PerkB = new("Synthetic.esp", 0x101);
        private static readonly FormKey Gate = new("Synthetic.esp", 0x102);
        private static readonly FormKey Stat = new("Synthetic.esp", 0x103);

        private sealed class Source : IBarterPerkSource
        {
            public List<HeldPerk> Player { get; } = new();
            public List<HeldPerk> Vendor { get; } = new();
            public Dictionary<FormKey, PerkEntryPointsRecord> Records { get; } = new();
            public FakeFacts? PlayerFacts { get; set; }
            public FakeFacts? VendorFacts { get; set; }

            public IReadOnlyList<HeldPerk> Held(BarterActor actor) => actor == BarterActor.Player ? Player : Vendor;

            public PerkEntryPointsRecord? EntryPoints(FormKey perk) => Records.GetValueOrDefault(perk);

            public IRecipeFacts? Facts(BarterActor actor) => actor == BarterActor.Player ? PlayerFacts : VendorFacts;
        }

        private sealed class FakeFacts : IRecipeFacts
        {
            public HashSet<FormKey> Perks { get; } = new();
            public double? Level => null;
            public bool? HasPerk(FormKey perk) => Perks.Contains(perk);
            public bool? HasKeyword(FormKey keyword) => null;
            public double? Global(FormKey global) => null;
            public int ItemCount(FormKey item) => 0;
        }

        private static PerkEntryPointEffect Row(byte entry, byte function, float? value, byte rank = 0, byte priority = 0, PerkActorValue? actorValue = null, params PerkEntryPointTab[] tabs) =>
            new(rank, priority, entry, function, value is null ? null : (byte)1, value, tabs, ActorValue: actorValue);

        private static PerkEntryPointTab Tab(sbyte runOn, params RecipeCondition[] conditions) => new(runOn, conditions);

        private static RecipeCondition HasPerkCondition(FormKey perk, float expected = 1f, ushort runOn = 0) =>
            new(new RadicleCondition(0, BitConverter.SingleToUInt32Bits(expected), RadicleConditionFunctions.Id("HasPerk")!.Value, runOn, 0, 0, 0, 0, 0, null, null), null, perk, null, null);

        private static Source Hold(Source source, FormKey perk, int rank, params PerkEntryPointEffect[] effects)
        {
            source.Player.Add(new HeldPerk(perk, rank));
            source.Records[perk] = new PerkEntryPointsRecord(perk, effects);
            return source;
        }

        private static PerkEntryPointEvaluator Evaluator(Source source, Func<string, string, double?>? actorValue = null) =>
            PerkEntryPointEvaluator.ForPlayer(source, actorValue);

        private static PerkEntryPointEvaluator Direct(IReadOnlyList<HeldPerk> held, Dictionary<FormKey, PerkEntryPointsRecord> records, PerkTabConditionEvaluator? conditions = null, Func<string, string, double?>? actorValue = null) =>
            new(_ => held, perk => records.GetValueOrDefault(perk), conditions ?? ((_, _) => true), actorValue);

        [Fact]
        public void AnOwnerEvaluatorDecidesOwnerConditionsAndLeavesWeaponConditionsUndecided()
        {
            var facts = new OpenCommonwealth.Services.Papyrus.LiveState.ActorConditionFacts(
                new OpenCommonwealth.Services.Papyrus.LiveState.ActorFacts(null, null, null, null, null, null, Perks: new HashSet<FormKey> { Gate }));
            var records = new Dictionary<FormKey, PerkEntryPointsRecord>
            {
                [PerkA] = new(PerkA, [Row(PerkEntryPointEvaluator.ModWeaponRange, PerkEntryPointEvaluator.MultiplyValue, 2, 0, 0, null, Tab(PerkEntryPointEvaluator.RunOnOwner, HasPerkCondition(Gate)))]),
                [PerkB] = new(PerkB, [Row(PerkEntryPointEvaluator.ModWeaponRange, PerkEntryPointEvaluator.MultiplyValue, 3, 0, 0, null, Tab(PerkEntryPointEvaluator.RunOnTarget, HasPerkCondition(Gate)))]),
            };
            var evaluator = PerkEntryPointEvaluator.ForOwner("npc", [new HeldPerk(PerkA, 1), new HeldPerk(PerkB, 1)], perk => records.GetValueOrDefault(perk), facts);

            var result = evaluator.Apply(PerkEntryPointEvaluator.ModWeaponRange, "npc", 1.0);

            Assert.Equal((2.0, 1, 1), (result.Value, result.Applied, result.Undecided));
        }

        [Fact]
        public void AnIncompletePerkReadIsReadAgainUntilItCompletes()
        {
            var reads = 0;
            (Func<double> Factor, bool Complete)? Read() => ++reads switch
            {
                1 => (() => 1.5, false),
                2 => null,
                _ => (() => 2.0, true),
            };
            var factor = PerkEntryPointEvaluator.RereadUntilComplete(Read);

            Assert.Equal(1.5, factor());
            Assert.Equal(2, factor());
            Assert.Equal(2, factor());
            Assert.Equal(3, reads);
        }

        [Fact]
        public void AnOwnersRangeFactorFollowsItsStateAtEachCall()
        {
            var fighting = new RecipeCondition(new RadicleCondition(0, BitConverter.SingleToUInt32Bits(1f), RadicleConditionFunctions.Id("GetCombatState")!.Value, 0, 0, 0, 0, 0, 0, null, null), null, null, null, null);
            var record = new PerkEntryPointsRecord(PerkA, [Row(PerkEntryPointEvaluator.ModWeaponRange, PerkEntryPointEvaluator.MultiplyValue, 2, 0, 0, null, Tab(PerkEntryPointEvaluator.RunOnOwner, fighting))]);
            var state = 0;
            var factor = PerkEntryPointEvaluator.OwnerRangeFactor("npc", [new HeldPerk(PerkA, 1)], _ => record,
                () => new OpenCommonwealth.Services.Papyrus.LiveState.ActorConditionFacts(
                    new OpenCommonwealth.Services.Papyrus.LiveState.ActorFacts(null, null, null, null, null, null, CombatState: state)));
            Assert.Equal(1, factor());

            state = 1;

            Assert.Equal(2, factor());
        }

        [Fact]
        public void PriorityOrderingAppliesMultiplyBeforeAdd()
        {
            var records = new Dictionary<FormKey, PerkEntryPointsRecord>
            {
                [PerkA] = new(PerkA, [Row(PerkEntryPointEvaluator.ModWeaponAttackDamage, PerkEntryPointEvaluator.AddValue, 5, priority: 2), Row(PerkEntryPointEvaluator.ModWeaponAttackDamage, PerkEntryPointEvaluator.MultiplyValue, 2, priority: 1)]),
            };
            var ev = Direct([new HeldPerk(PerkA, 1)], records);

            var result = ev.Apply(PerkEntryPointEvaluator.ModWeaponAttackDamage, "Player", 10);

            Assert.Equal(new PerkEntryPointEvaluation(25, 2, 0, 0), result);
        }

        [Fact]
        public void DamagePerkRowsUseTheGameEntryPointNumbers()
        {
            var records = new Dictionary<FormKey, PerkEntryPointsRecord>
            {
                [PerkA] = new(PerkA, [Row(0x23, PerkEntryPointEvaluator.MultiplyValue, 1.5f), Row(0x24, PerkEntryPointEvaluator.MultiplyValue, 0.5f)]),
            };
            var ev = Direct([new HeldPerk(PerkA, 1)], records);

            Assert.Equal(15, ev.WeaponDamage("Player", 10));
            Assert.Equal(5, ev.IncomingDamage("Player", 10));
        }

        [Fact]
        public void RankStackingAppliesOnlyHeldRankRow()
        {
            var records = new Dictionary<FormKey, PerkEntryPointsRecord>
            {
                [PerkA] = new(PerkA, [Row(PerkEntryPointEvaluator.ModWeaponAttackDamage, PerkEntryPointEvaluator.AddValue, 100, rank: 0), Row(PerkEntryPointEvaluator.ModWeaponAttackDamage, PerkEntryPointEvaluator.AddValue, 7, rank: 1), Row(PerkEntryPointEvaluator.ModWeaponAttackDamage, PerkEntryPointEvaluator.AddValue, 1000, rank: 2)]),
            };
            var ev = Direct([new HeldPerk(PerkA, 2)], records);

            Assert.Equal(17, ev.Apply(PerkEntryPointEvaluator.ModWeaponAttackDamage, "Player", 10).Value);
        }

        [Fact]
        public void SetThenAbsoluteReplacesValue()
        {
            var records = new Dictionary<FormKey, PerkEntryPointsRecord>
            {
                [PerkA] = new(PerkA, [Row(PerkEntryPointEvaluator.ModWeaponAttackDamage, PerkEntryPointEvaluator.SetValue, -12, priority: 0), Row(PerkEntryPointEvaluator.ModWeaponAttackDamage, PerkEntryPointEvaluator.AbsoluteValue, null, priority: 1)]),
            };
            var ev = Direct([new HeldPerk(PerkA, 1)], records);

            Assert.Equal(12, ev.Apply(PerkEntryPointEvaluator.ModWeaponAttackDamage, "Player", 3).Value);
        }

        [Fact]
        public void ActorValueFunctionsScaleFromOwnerStat()
        {
            var mult = new PerkActorValue(Stat, 0.5f);
            var records = new Dictionary<FormKey, PerkEntryPointsRecord>
            {
                [PerkA] = new(PerkA, [Row(PerkEntryPointEvaluator.ModWeaponAttackDamage, PerkEntryPointEvaluator.MultiplyOnePlusActorValueMult, null, priority: 0, actorValue: mult), Row(PerkEntryPointEvaluator.ModWeaponAttackDamage, PerkEntryPointEvaluator.AddActorValueMult, null, priority: 1, actorValue: mult)]),
                [PerkB] = new(PerkB, [Row(PerkEntryPointEvaluator.ModWeaponAttackDamage, PerkEntryPointEvaluator.MultiplyActorValueMult, null, priority: 2, actorValue: mult)]),
            };
            var ev = Direct([new HeldPerk(PerkA, 1), new HeldPerk(PerkB, 1)], records, actorValue: (_, _) => 4);

            Assert.Equal(new PerkEntryPointEvaluation(64, 3, 0, 0), ev.Apply(PerkEntryPointEvaluator.ModWeaponAttackDamage, "Player", 10));
        }

        [Fact]
        public void UnsupportedAndMissingValuesAreCountedAndLeaveValue()
        {
            var records = new Dictionary<FormKey, PerkEntryPointsRecord>
            {
                [PerkA] = new(PerkA, [Row(PerkEntryPointEvaluator.ModWeaponAttackDamage, 4, 3), Row(PerkEntryPointEvaluator.ModWeaponAttackDamage, PerkEntryPointEvaluator.AddValue, null), Row(PerkEntryPointEvaluator.ModWeaponAttackDamage, PerkEntryPointEvaluator.MultiplyValue, float.NaN)]),
            };
            var ev = Direct([new HeldPerk(PerkA, 1)], records);

            Assert.Equal(new PerkEntryPointEvaluation(7, 0, 0, 3), ev.Apply(PerkEntryPointEvaluator.ModWeaponAttackDamage, "Player", 7));
        }

        [Fact]
        public void MissingDataDegradesToUnchanged()
        {
            var ev = Direct([], new Dictionary<FormKey, PerkEntryPointsRecord>());

            Assert.Equal(new PerkEntryPointEvaluation(42, 0, 0, 0), ev.Apply(PerkEntryPointEvaluator.ModWeaponAttackDamage, "Player", 42));
            Assert.Equal(42, ev.WeaponDamage("Player", 42));
            Assert.Equal(1.0, ev.SneakMultiplier("Player", 1.0));
        }

        [Fact]
        public void UndecidedTargetTabBlocksAndCounts()
        {
            var records = new Dictionary<FormKey, PerkEntryPointsRecord>
            {
                [PerkA] = new(PerkA, [Row(PerkEntryPointEvaluator.ModWeaponAttackDamage, PerkEntryPointEvaluator.AddValue, 10, tabs: Tab(PerkEntryPointEvaluator.RunOnTarget, HasPerkCondition(Gate)))]),
            };
            var ev = Direct([new HeldPerk(PerkA, 1)], records, conditions: (_, _) => null);

            var result = ev.Apply(PerkEntryPointEvaluator.ModWeaponAttackDamage, "Player", 5, "Target");

            Assert.Equal(new PerkEntryPointEvaluation(5, 0, 1, 0), result);
            Assert.False(ev.TryApply(PerkEntryPointEvaluator.ModWeaponAttackDamage, "Player", 5, out var held));
            Assert.Equal(5, held);
            Assert.True(ev.TryApply(PerkEntryPointEvaluator.ModSneakAttackMult, "Player", 3, out _));
        }

        [Fact]
        public void NamedEntryPointsApplyThroughHelpers()
        {
            var source = Hold(new Source(), PerkA, 1,
                Row(PerkEntryPointEvaluator.ModWeaponAttackDamage, PerkEntryPointEvaluator.MultiplyValue, 1.5f),
                Row(PerkEntryPointEvaluator.ModSneakAttackMult, PerkEntryPointEvaluator.MultiplyValue, 2f),
                Row(PerkEntryPointEvaluator.ModIncomingDamage, PerkEntryPointEvaluator.MultiplyValue, 0.8f),
                Row(PerkEntryPointEvaluator.ModArmorWeight, PerkEntryPointEvaluator.AddValue, -2f),
                Row(PerkEntryPointEvaluator.ModVatsHitChance, PerkEntryPointEvaluator.AddValue, 0.25f));
            var ev = Evaluator(source);

            Assert.Equal(150, ev.WeaponDamage("Player", 100));
            Assert.Equal(2.0, ev.SneakMultiplier("Player", 1.0));
            Assert.Equal(80, ev.IncomingDamage("Player", 100), 4);
            Assert.Equal(8, ev.ArmorWeight("Player", 10));
            Assert.Equal(0.75, ev.VatsChance("Player", 0.5));
        }

        [Fact]
        public void VatsChanceReadsTheVatsEntryPointNotTheRicochetOne()
        {
            var source = Hold(new Source(), PerkA, 1,
                Row(EnginePerkPoints.RicochetDamage, PerkEntryPointEvaluator.MultiplyValue, 0.1f),
                Row(EnginePerkPoints.VatsHitChance, PerkEntryPointEvaluator.AddValue, 0.25f));

            Assert.Equal(0.75, Evaluator(source).VatsChance("Player", 0.5));
        }

        [Fact]
        public void NamedHelpersReadTheEngineEntryPointNumbers()
        {
            var source = Hold(new Source(), PerkA, 1,
                Row(EnginePerkPoints.IgnoreBrokenLock, PerkEntryPointEvaluator.AddValue, 1000f),
                Row(EnginePerkPoints.ModifyEnemyCriticalHitChance, PerkEntryPointEvaluator.AddValue, 100f),
                Row(EnginePerkPoints.RicochetChance, PerkEntryPointEvaluator.MultiplyValue, 0.1f),
                Row(EnginePerkPoints.AttackDamage, PerkEntryPointEvaluator.MultiplyValue, 1.5f),
                Row(EnginePerkPoints.SneakAttackMult, PerkEntryPointEvaluator.MultiplyValue, 2f),
                Row(EnginePerkPoints.IncomingDamage, PerkEntryPointEvaluator.MultiplyValue, 0.8f),
                Row(EnginePerkPoints.ArmorWeight, PerkEntryPointEvaluator.AddValue, -2f));
            var ev = Evaluator(source);

            Assert.Equal(
                (150.0, 2.0, 80.0, 8.0),
                (ev.WeaponDamage("Player", 100), ev.SneakMultiplier("Player", 1.0), Math.Round(ev.IncomingDamage("Player", 100), 4), ev.ArmorWeight("Player", 10)));
        }

        [Fact]
        public void BarterModifierStillUsesBuyAndSellEntries()
        {
            var source = new Source();
            source.Player.Add(new HeldPerk(PerkA, 1));
            source.Records[PerkA] = new PerkEntryPointsRecord(PerkA, [
                Row(BarterPerks.ModBuyPrices, BarterPerks.MultiplyValue, 0.75f),
                Row(BarterPerks.ModSellPrices, BarterPerks.MultiplyValue, 1.25f),
            ]);

            Assert.Equal(0.75f, BarterPerks.Modifier(source, false));
            Assert.Equal(1.25f, BarterPerks.Modifier(source, true));
        }

        [Fact]
        public void PlayerPerkValuesApplyLockpickAndHacking()
        {
            var source = Hold(new Source(), PerkA, 1,
                Row(PlayerPerkValues.LockpickSweetSpot, PerkEntryPointEvaluator.AddValue, 3),
                Row(PlayerPerkValues.HackingGuesses, PerkEntryPointEvaluator.AddValue, 1));

            Assert.Equal(7, PlayerPerkValues.Apply(source, PlayerPerkValues.LockpickSweetSpot, 4));
            Assert.Equal(5, PlayerPerkValues.Apply(source, PlayerPerkValues.HackingGuesses, 4));
        }

        [Fact]
        public void PickpocketModifierStacksAddValuePerPerk()
        {
            var source = Hold(new Source(), PerkA, 1, Row(PickpocketPerks.ModPickpocketChance, PickpocketPerks.AddValue, 25));
            Hold(source, PerkB, 1, Row(PickpocketPerks.ModPickpocketChance, PickpocketPerks.AddValue, 50));

            var perk = PickpocketPerks.Modifier(source);

            Assert.NotNull(perk);
            Assert.Equal(114, perk!(39));
        }

        [Fact]
        public void WeaponControllerAppliesPerkDamageAndSneak()
        {
            var source = Hold(new Source(), PerkA, 1,
                Row(PerkEntryPointEvaluator.ModWeaponAttackDamage, PerkEntryPointEvaluator.MultiplyValue, 2f),
                Row(PerkEntryPointEvaluator.ModSneakAttackMult, PerkEntryPointEvaluator.MultiplyValue, 3f));
            var ev = Evaluator(source);
            var store = new PlayerItems();
            store.Add("AMMO1", 10);
            var controller = new WeaponController(store) { Perks = ev };
            var hits = new List<WeaponAttack>();
            controller.Attacked += hits.Add;
            var info = new WeaponInfo(new WeaponCore(9, "AMMO1", 6, 20, 0, 3000, 1), new WeaponTiming(new WeaponAnimationTiming(0.5, 2, 0), new WeaponPerformance(5, 0, 0), WeaponTimingFlags.None), new WeaponLinks(null, null, null));
            Assert.True(controller.Equip("W1", info, clip: 6));
            controller.Draw();

            Assert.Equal(FireResult.Fired, controller.Fire());
            var open = Assert.Single(hits);
            Assert.Equal(40, open.Damage);
            Assert.Equal(50, open.TotalDamage);

            hits.Clear();
            controller.Update(1.0);
            controller.IsSneaking = true;
            Assert.Equal(WeaponState.Ready, controller.State);
            Assert.Equal(FireResult.Fired, controller.Fire());
            var sneak = Assert.Single(hits);
            Assert.Equal(3.0, sneak.SneakMult);
            Assert.Equal(150, sneak.TotalDamage);
        }

        [Fact]
        public void VatsChanceWithPerkFactorClamps()
        {
            var settings = VatsTestSettings.Exe;
            var input = new VatsChanceInput(500, 9, 1000, null, 0.5f, 6, 0, 0.8f, 60);

            var plain = VatsChance.Fraction(settings, input);
            var boosted = VatsChance.FractionWithPerk(settings, input, 2.0);

            Assert.NotNull(plain);
            Assert.NotNull(boosted);
            Assert.True(boosted > plain);
            Assert.True(boosted <= 1f);
        }

        [Fact]
        public void ConditionGateViaFactsAllowsMatchingPerkTab()
        {
            var facts = new FakeFacts();
            facts.Perks.Add(Gate);
            var source = new Source { PlayerFacts = facts };
            source.Player.Add(new HeldPerk(PerkA, 1));
            source.Records[PerkA] = new PerkEntryPointsRecord(PerkA, [
                Row(PerkEntryPointEvaluator.ModWeaponAttackDamage, PerkEntryPointEvaluator.AddValue, 10, tabs: Tab(PerkEntryPointEvaluator.RunOnOwner, HasPerkCondition(Gate))),
            ]);
            var ev = Evaluator(source);

            Assert.Equal(15, ev.Apply(PerkEntryPointEvaluator.ModWeaponAttackDamage, "Player", 5).Value);
        }

        [Fact]
        public void ConditionGateViaFactsBlocksMissingPerkTab()
        {
            var source = new Source { PlayerFacts = new FakeFacts() };
            source.Player.Add(new HeldPerk(PerkA, 1));
            source.Records[PerkA] = new PerkEntryPointsRecord(PerkA, [
                Row(PerkEntryPointEvaluator.ModWeaponAttackDamage, PerkEntryPointEvaluator.AddValue, 10, tabs: Tab(PerkEntryPointEvaluator.RunOnOwner, HasPerkCondition(Gate))),
            ]);
            var ev = Evaluator(source);

            Assert.Equal(5, ev.Apply(PerkEntryPointEvaluator.ModWeaponAttackDamage, "Player", 5).Value);
            Assert.Equal(0, ev.Apply(PerkEntryPointEvaluator.ModWeaponAttackDamage, "Player", 5).Applied);
        }
    }
}
