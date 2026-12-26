namespace OpenCommonwealth.Services.Ui.Character
{
    using global::System;
    using global::System.Collections.Generic;
    using global::System.Linq;
    using global::OpenCommonwealth.Services.Papyrus.LiveState;
    using global::OpenCommonwealth.Services.Ui.Records;
    using global::OpenCommonwealth.Services.Ui.Trade;
    using global::OpenCommonwealth.Services.Ui.Workbench;
    using global::Radicle.Interop;

    public sealed record PerkEntryPointEvaluation(double Value, int Applied, int Undecided, int Unsupported);

    public sealed record PerkEntryPointPayload(byte Function, byte Priority, FormKey? Form, string? Text);

    public sealed record PerkActivateChoice(string Label, FormKey? Spell, byte Priority);

    public delegate bool? PerkTabConditionEvaluator(string subject, IReadOnlyList<RecipeCondition> conditions);

    public sealed class PerkEntryPointEvaluator
    {
        public static PerkEntryPointEvaluator ForSource(IBarterPerkSource source, Func<string, string, double?>? actorValue = null) =>
            new PerkEntryPointEvaluator(
                owner => owner == "Player" ? source.Held(BarterActor.Player)
                    : owner == "Vendor" ? source.Held(BarterActor.Vendor)
                    : Array.Empty<HeldPerk>(),
                perk => source.EntryPoints(perk),
                (subject, conditions) =>
                {
                    var actor = subject == "Player" ? BarterActor.Player
                        : subject == "Vendor" ? BarterActor.Vendor
                        : (BarterActor?)null;
                    if (actor is not { } side || source.Facts(side) is not { } facts) return null;
                    return Guarded(conditions, facts);
                },
                actorValue);

        public static PerkEntryPointEvaluator ForPlayer(IBarterPerkSource source, Func<string, string, double?>? actorValue = null, IReadOnlyList<HeldPerk>? held = null) =>
            new PerkEntryPointEvaluator(_ => held ?? source.Held(BarterActor.Player), perk => source.EntryPoints(perk), (subject, conditions) =>
            {
                if (subject != "Player" || source.Facts(BarterActor.Player) is not { } facts) return null;
                return Guarded(conditions, facts);
            }, actorValue);

        public static PerkEntryPointEvaluator ForOwner(string owner, IReadOnlyList<HeldPerk> held, Func<FormKey, PerkEntryPointsRecord?> entries, IConditionFacts facts, Func<string, string, double?>? actorValue = null) =>
            new PerkEntryPointEvaluator(_ => held, entries, (subject, conditions) => subject == owner ? Guarded(conditions, facts) : null, actorValue);

        public static Func<double> OwnerRangeFactor(string owner, IReadOnlyList<HeldPerk> held, Func<FormKey, PerkEntryPointsRecord?> entries, Func<IConditionFacts> facts, Func<string, string, double?>? actorValue = null) =>
            () => ForOwner(owner, held, entries, facts(), actorValue).ApplyOr(ModWeaponRange, owner, 1.0);

        public static Func<double> RereadUntilComplete(Func<(Func<double> Factor, bool Complete)?> read)
        {
            var held = read();
            return () =>
            {
                if (held is not { Complete: true }) held = read() ?? held;
                return held?.Factor() ?? 1.0;
            };
        }

        private static bool? Guarded(IReadOnlyList<RecipeCondition> conditions, IConditionFacts facts)
        {
            try
            {
                return Holds(conditions, facts);
            }
            catch (RadicleException)
            {
                return null;
            }
        }

        public static bool? Holds(IReadOnlyList<RecipeCondition> conditions, IConditionFacts? facts, uint runOn = 0)
        {
            var verdict = ConditionFunctionProvider.Verdict(conditions, facts, runOn);
            if (verdict == global::OpenCommonwealth.Services.Conditions.CtdaVerdict.True) return true;
            if (verdict == global::OpenCommonwealth.Services.Conditions.CtdaVerdict.False) return false;
            return null;
        }

        // Entry point slot indices matching the loaded plugin schema.
        public const byte ModBreathTimer = 0;
        public const byte ModCriticalChance = 1;
        public const byte ModCriticalDamageMult = 2;
        public const byte ModIgnoreTraps = 3;
        public const byte ModIncomingLimbDamage = 4;
        public const byte ModBookActorValueBonus = 0x05;
        public const byte ModBuyPrices = 0x08;
        public const byte ModAddLeveledListOnDeath = 9;
        public const byte ModAddictionChance = 0x0B;
        public const byte Activate = 14;
        public const byte IgnoreRunningDuringStealth = 15;
        public const byte ModSneakAttackMult = 0x12;
        public const byte ModExperience = 0x16;
        public const byte ModBashDamage = 0x1A;
        public const byte ModPowerAttackActionPoints = 0x1B;
        public const byte ModSpellMagnitude = 29;
        public const byte ModSpellDuration = 30;
        public const byte ModArmorWeight = 0x20;
        public const byte ModIncomingStagger = 33;
        public const byte ModWeaponAttackDamage = 0x23;
        public const byte ModIncomingDamage = 0x24;
        public const byte ModTargetDamageResistance = 37;
        public const byte ModPercentBlocked = 0x27;
        public const byte ModIncomingSpellMagnitude = 41;
        public const byte ModIncomingSpellDuration = 42;
        public const byte ModRicochetChance = 44;
        public const byte ModRicochetDamage = 45;
        public const byte SweepAttack = 50;
        public const byte ApplyCombatHitSpell = 51;
        public const byte ModPickpocketChance = 0x38;
        public const byte ModFallingDamage = 58;
        public const byte ModLockpickingSweetSpot = 59;
        public const byte ModSellPrices = 0x3C;
        public const byte CanPickpocketEquippedItem = 0x3D;
        public const byte ApplySneakingSpell = 69;
        public const byte ModVatsAttackActionPoints = 79;
        public const byte ModReflectDamagePercent = 0x50;
        public const byte ModKillExperience = 82;
        public const byte ModIngredientsHarvested = 87;
        public const byte ModHarvestCount = ModIngredientsHarvested;
        public const byte ModLockpickingSkill = 91;
        public const byte ModHackingSkill = 92;
        public const byte ModTypedAttackDamage = 93;
        public const byte ModSpeechChallenge = 0x5F;
        public const byte ModSprintActionPoints = 96;
        public const byte ModExplosionDamage = 99;
        public const byte ModExplosionRadius = 100;
        public const byte ModRadiationHealthGain = 101;
        public const byte ModAimStability = 102;
        public const byte ModVatsPenetration = 105;
        public const byte ModRadiationMaxHealth = 106;
        public const byte ModVatsActionPointRestoreChance = 107;
        public const byte ModVatsCriticalFillChance = 108;
        public const byte ModVatsConcentratedFireHitChance = 109;
        public const byte ModBankedCriticals = 110;
        public const byte ModVatsTargetDamageMult = 111;
        public const byte ModTypedIncomingDamage = 112;
        public const byte ModIncomingRadiation = 113;
        public const byte SetVatsGunFuNumTargetsForCrits = 114;
        public const byte ModifyOutgoingLimbDamage = 115;
        public const byte ModArmorRating = 116;
        public const byte ModVatsReloadActionPoints = 0x75;
        public const byte ModPowerArmorBatteryDamageRate = 118;
        public const byte ModSpeechExperience = 121;
        public const byte ModVatsHeadHitChance = 0x7A;
        public const byte ModVatsHitChance = 0x7B;
        public const byte ModIncomingExplosionDamage = 124;
        public const byte ModFusionCoreDuration = 125;
        public const byte ModHackingGuesses = 126;
        public const byte ModSubmergedInvisible = 128;
        public const byte ModVendorCaps = 129;
        public const byte ModStagger = 130;
        public const byte RunWhileOverEncumbered = 131;
        public const byte ScrapCount = 132;
        public const byte ModWeaponAttackCone = 0x86;
        public const byte ModVatsConcentratedFireDamageMult = 135;
        public const byte ApplyExplosionDeathSpell = 136;
        public const byte ModWeaponRange = 141;
        public const byte ModScopeHoldBreath = 142;
        public const byte ModExplosionLimbDamage = 144;
        public const byte ModScroungerExtraAmmo = 145;
        public const byte CanPlantExplosive = 0x92;
        public const byte ModVatsGunFu2ndTargetDmgMult = 148;
        public const byte ModVatsGunFu3rdTargetDmgMult = 149;
        public const byte ModVatsMeleeMaxDistance = 151;
        public const byte ModBashCriticalChance = 154;
        public const byte ApplyVatsCriticalHitSpell = 155;

        public const byte SetValue = 1;
        public const byte AddValue = 2;
        public const byte MultiplyValue = 3;
        public const byte AddRangeToValue = 4;
        public const byte AddActorValueMult = 5;
        public const byte AbsoluteValue = 6;
        public const byte NegativeAbsoluteValue = 7;
        public const byte AddLeveledList = 8;
        public const byte AddActivateChoice = 9;
        public const byte SelectSpell = 10;
        public const byte SelectText = 11;
        public const byte SetToActorValueMult = 12;
        public const byte MultiplyActorValueMult = 13;
        public const byte MultiplyOnePlusActorValueMult = 14;
        public const byte SetText = 15;

        public const sbyte RunOnOwner = 0;
        public const sbyte RunOnTarget = 1;
        public const sbyte RunOnAttackTarget = 2;

        public Func<IConditionFacts?>? WeaponFacts { get; set; }
        public Func<IConditionFacts?>? SpellFacts { get; set; }
        public Func<IConditionFacts?>? ItemFacts { get; set; }

        // Constraint: answers for the actor passed as target; null falls back to the condition delegate.
        public Func<string, IConditionFacts?>? OtherFacts { get; set; }

        public Func<double>? NextUnit { get; set; }

        private readonly Func<string, IReadOnlyList<HeldPerk>> _held;
        private readonly Func<FormKey, PerkEntryPointsRecord?> _entries;
        private readonly PerkTabConditionEvaluator _conditions;
        private readonly Func<string, string, double?>? _actorValue;

        public PerkEntryPointEvaluator(
            Func<string, IReadOnlyList<HeldPerk>> held,
            Func<FormKey, PerkEntryPointsRecord?> entries,
            PerkTabConditionEvaluator conditions,
            Func<string, string, double?>? actorValue = null)
        {
            _held = held ?? throw new ArgumentNullException(nameof(held));
            _entries = entries ?? throw new ArgumentNullException(nameof(entries));
            _conditions = conditions ?? throw new ArgumentNullException(nameof(conditions));
            _actorValue = actorValue;
        }

        public PerkEntryPointEvaluator WithWeapon(IConditionFacts? weapon) =>
            new(_held, _entries, _conditions, _actorValue)
            {
                WeaponFacts = () => weapon,
                SpellFacts = SpellFacts,
                ItemFacts = ItemFacts,
                OtherFacts = OtherFacts,
                NextUnit = NextUnit,
            };

        public PerkEntryPointEvaluator WithSpell(IConditionFacts? spell) =>
            new(_held, _entries, _conditions, _actorValue)
            {
                WeaponFacts = WeaponFacts,
                SpellFacts = () => spell,
                ItemFacts = ItemFacts,
                OtherFacts = OtherFacts,
                NextUnit = NextUnit,
            };

        public PerkEntryPointEvaluator WithItem(IConditionFacts? item) =>
            new(_held, _entries, _conditions, _actorValue)
            {
                WeaponFacts = WeaponFacts,
                SpellFacts = SpellFacts,
                ItemFacts = () => item,
                OtherFacts = OtherFacts,
                NextUnit = NextUnit,
            };

        public PerkEntryPointEvaluation Apply(byte entryPoint, string owner, double value, string? target = null)
        {
            var matched = new List<PerkEntryPointEffect>();
            var undecided = 0;
            foreach (var perk in _held(owner) ?? Array.Empty<HeldPerk>())
            {
                if (perk.Rank <= 0) continue;
                if (_entries(perk.Perk) is not { } record) continue;
                Collect(record, perk.Rank - 1, entryPoint, owner, target, matched, ref undecided);
            }
            var applied = 0;
            var unsupported = 0;
            foreach (var effect in Ordered(matched))
            {
                if (Function(effect, owner, value) is { } next && double.IsFinite(next))
                {
                    value = next;
                    applied++;
                }
                else unsupported++;
            }
            return new PerkEntryPointEvaluation(value, applied, undecided, unsupported);
        }

        public IReadOnlyList<PerkEntryPointPayload> EvaluatePayloads(byte entryPoint, string owner, string? target = null)
        {
            var matched = new List<PerkEntryPointEffect>();
            var undecided = 0;
            foreach (var perk in _held(owner) ?? Array.Empty<HeldPerk>())
            {
                if (perk.Rank <= 0) continue;
                if (_entries(perk.Perk) is not { } record) continue;
                Collect(record, perk.Rank - 1, entryPoint, owner, target, matched, ref undecided);
            }
            var payloads = new List<PerkEntryPointPayload>();
            foreach (var effect in Ordered(matched))
            {
                if (IsNonNumeric(effect.Function))
                    payloads.Add(new PerkEntryPointPayload(effect.Function, effect.Priority, effect.Form, effect.Text));
            }
            return payloads;
        }

        public IReadOnlyList<FormKey> CollectLeveledLists(byte entryPoint, string owner, string? target = null) =>
            EvaluatePayloads(entryPoint, owner, target)
                .Where(p => p.Function == AddLeveledList && p.Form is not null)
                .Select(p => p.Form!.Value)
                .ToArray();

        public IReadOnlyList<PerkActivateChoice> CollectActivateChoices(string owner, string? target = null) =>
            EvaluatePayloads(Activate, owner, target)
                .Where(p => p.Function == AddActivateChoice && (p.Form is not null || !string.IsNullOrWhiteSpace(p.Text)))
                .Select(p => new PerkActivateChoice(p.Text ?? string.Empty, p.Form, p.Priority))
                .ToArray();

        public IReadOnlyList<FormKey> SelectSpells(byte entryPoint, string owner, string? target = null) =>
            EvaluatePayloads(entryPoint, owner, target)
                .Where(p => p.Function == SelectSpell && p.Form is not null)
                .Select(p => p.Form!.Value)
                .ToArray();

        public string? ResolveText(byte entryPoint, string owner, string? fallback = null, string? target = null)
        {
            var current = fallback;
            foreach (var payload in EvaluatePayloads(entryPoint, owner, target))
            {
                if ((payload.Function == SetText || payload.Function == SelectText) && payload.Text is not null)
                    current = payload.Text;
            }
            return current;
        }

        public static bool IsNonNumeric(byte function) =>
            function is AddLeveledList or AddActivateChoice or SelectSpell or SelectText or SetText;

        public double ApplyOr(byte entryPoint, string owner, double fallback, string? target = null)
        {
            var result = Apply(entryPoint, owner, fallback, target).Value;
            return double.IsFinite(result) ? result : fallback;
        }

        public bool TryApply(byte entryPoint, string owner, double fallback, out double result)
        {
            var evaluation = Apply(entryPoint, owner, fallback);
            result = double.IsFinite(evaluation.Value) ? evaluation.Value : fallback;
            return evaluation.Undecided == 0;
        }

        public double WeaponDamage(string owner, double baseDamage, string? target = null) =>
            ApplyOr(ModWeaponAttackDamage, owner, baseDamage, target);

        // Constraint: a bash has no weapon object, so weapon tab conditions never pass.
        public double BashDamage(string owner, double damage, string? target = null) =>
            WithWeapon(null).WeaponDamage(owner, ApplyOr(ModBashDamage, owner, damage, target), target);

        public double IncomingDamage(string owner, double damage, string? attacker = null) =>
            ApplyOr(ModIncomingDamage, owner, damage, attacker);

        public double SneakMultiplier(string owner, double fallback = 1.0, string? target = null) =>
            ApplyOr(ModSneakAttackMult, owner, fallback, target);

        public double ArmorWeight(string owner, double weight, string? target = null) =>
            ApplyOr(ModArmorWeight, owner, weight, target);

        public double ArmorRating(string owner, double rating, string? target = null) =>
            ApplyOr(ModArmorRating, owner, rating, target);

        public double VatsHeadChance(string owner, double chance, string? target = null) =>
            ApplyOr(ModVatsHeadHitChance, owner, chance, target);

        public double VatsChance(string owner, double chance, string? target = null) =>
            ApplyOr(ModVatsHitChance, owner, chance, target);

        public double VatsAttackActionPoints(string owner, double cost, string? target = null) =>
            ApplyOr(ModVatsAttackActionPoints, owner, cost, target);

        public double VatsConcentratedFireHitChance(string owner, double chance, string? target = null) =>
            ApplyOr(ModVatsConcentratedFireHitChance, owner, chance, target);

        public double VatsConcentratedFireDamageMult(string owner, double mult = 1.0, string? target = null) =>
            ApplyOr(ModVatsConcentratedFireDamageMult, owner, mult, target);

        public double VatsGunFuDamageMult(string owner, int targetIndex, double mult = 1.0, string? target = null)
        {
            if (targetIndex <= 0) return mult;
            if (targetIndex == 1) return ApplyOr(ModVatsGunFu2ndTargetDmgMult, owner, mult, target);
            return ApplyOr(ModVatsGunFu3rdTargetDmgMult, owner, mult, target);
        }

        public int VatsGunFuCritsThreshold(string owner, int fallback = 0, string? target = null) =>
            (int)Math.Round(ApplyOr(SetVatsGunFuNumTargetsForCrits, owner, fallback, target), MidpointRounding.AwayFromZero);

        public double VatsPenetration(string owner, double fallback = 0.0, string? target = null) =>
            ApplyOr(ModVatsPenetration, owner, fallback, target);

        public double VatsActionPointRestoreChance(string owner, double chance = 0.0, string? target = null) =>
            ApplyOr(ModVatsActionPointRestoreChance, owner, chance, target);

        public double VatsMeleeMaxDistance(string owner, double distance, string? target = null) =>
            ApplyOr(ModVatsMeleeMaxDistance, owner, distance, target);

        public double PowerAttackActionPoints(string owner, double cost) =>
            ApplyOr(ModPowerAttackActionPoints, owner, cost);

        public double SprintActionPoints(string owner, double cost) =>
            ApplyOr(ModSprintActionPoints, owner, cost);

        public double VatsReloadActionPoints(string owner, double factor = 1.0) =>
            ApplyOr(ModVatsReloadActionPoints, owner, factor);

        public double ReflectDamagePercent(string owner, double percent, string? target = null) =>
            ApplyOr(ModReflectDamagePercent, owner, percent, target);

        public double OutgoingLimbDamage(string owner, double damage, string? target = null) =>
            ApplyOr(ModifyOutgoingLimbDamage, owner, damage, target);

        public double IncomingLimbDamage(string owner, double damage, string? attacker = null) =>
            ApplyOr(ModIncomingLimbDamage, owner, damage, attacker);

        public double ExplosionLimbDamage(string owner, double damage, string? target = null) =>
            ApplyOr(ModExplosionLimbDamage, owner, damage, target);

        public double IncomingStagger(string owner, double stagger, string? attacker = null) =>
            ApplyOr(ModIncomingStagger, owner, stagger, attacker);

        public double OutgoingStagger(string owner, double stagger, string? target = null) =>
            ApplyOr(ModStagger, owner, stagger, target);

        public double RicochetChance(string owner, double chance = 0.0, string? attacker = null) =>
            ApplyOr(ModRicochetChance, owner, chance, attacker);

        public double RicochetDamage(string owner, double damage, string? attacker = null) =>
            ApplyOr(ModRicochetDamage, owner, damage, attacker);

        public bool IgnoreTraps(string owner) => ApplyOr(ModIgnoreTraps, owner, 0.0) > 0.0;

        public bool CanSweepAttack(string owner, string? target = null) => ApplyOr(SweepAttack, owner, 0.0, target) > 0.0;

        public IReadOnlyList<FormKey> CombatHitSpells(string owner, string? target = null) =>
            SelectSpells(ApplyCombatHitSpell, owner, target);

        public IReadOnlyList<FormKey> SneakingSpells(string owner, string? target = null) =>
            SelectSpells(ApplySneakingSpell, owner, target);

        public IReadOnlyList<FormKey> ExplosionDeathSpells(string owner, string? target = null) =>
            SelectSpells(ApplyExplosionDeathSpell, owner, target);

        public IReadOnlyList<FormKey> VatsCriticalHitSpells(string owner, string? target = null) =>
            SelectSpells(ApplyVatsCriticalHitSpell, owner, target);

        public double ScroungerExtraAmmo(string owner, double fallback = 0.0) =>
            ApplyOr(ModScroungerExtraAmmo, owner, fallback);

        public double IngredientsHarvested(string owner, double count, string? target = null) =>
            ApplyOr(ModIngredientsHarvested, owner, count, target);

        public double SpellMagnitude(string owner, double magnitude, string? target = null) =>
            ApplyOr(ModSpellMagnitude, owner, magnitude, target);

        public double SpellDuration(string owner, double duration, string? target = null) =>
            ApplyOr(ModSpellDuration, owner, duration, target);

        public double IncomingSpellMagnitude(string owner, double magnitude, string? caster = null) =>
            ApplyOr(ModIncomingSpellMagnitude, owner, magnitude, caster);

        public double IncomingSpellDuration(string owner, double duration, string? caster = null) =>
            ApplyOr(ModIncomingSpellDuration, owner, duration, caster);

        public double BreathTimer(string owner, double seconds) =>
            ApplyOr(ModBreathTimer, owner, seconds);

        public double FusionCoreDuration(string owner, double duration) =>
            ApplyOr(ModFusionCoreDuration, owner, duration);

        public double PowerArmorBatteryDamageRate(string owner, double rate) =>
            ApplyOr(ModPowerArmorBatteryDamageRate, owner, rate);

        public double ScopeHoldBreath(string owner, double seconds) =>
            ApplyOr(ModScopeHoldBreath, owner, seconds);

        public bool SubmergedInvisible(string owner) => ApplyOr(ModSubmergedInvisible, owner, 0.0) > 0.0;

        private void Collect(PerkEntryPointsRecord record, int rank, byte entryPoint, string owner, string? target, List<PerkEntryPointEffect> matched, ref int undecided)
        {
            if (record.Effects is null) return;
            foreach (var effect in record.Effects)
            {
                if (effect.EntryPoint != entryPoint || effect.Rank != rank) continue;
                var allowed = TabsAllow(effect, owner, target);
                if (allowed is null) undecided++;
                else if (allowed == true) matched.Add(effect);
            }
        }

        private static IEnumerable<PerkEntryPointEffect> Ordered(List<PerkEntryPointEffect> matched) =>
            matched.Select((effect, order) => (effect, order))
                .OrderBy(pair => pair.effect.Priority)
                .ThenBy(pair => pair.order)
                .Select(pair => pair.effect);

        private bool? TabsAllow(PerkEntryPointEffect effect, string owner, string? target)
        {
            var unknown = false;
            if (effect.Tabs is null) return true;
            foreach (var tab in effect.Tabs)
            {
                if (tab.Conditions is null || tab.Conditions.Count == 0) continue;
                var subject = PerkEntryPointSubjects.Of(effect.EntryPoint, tab.RunOn);
                bool? verdict;
                if (subject == PerkSubject.Owner) verdict = _conditions(owner, tab.Conditions);
                else if (subject == PerkSubject.Weapon) verdict = FactsVerdict(WeaponFacts, tab.Conditions);
                else if (subject == PerkSubject.Spell) verdict = FactsVerdict(SpellFacts, tab.Conditions);
                else if (subject == PerkSubject.Item) verdict = FactsVerdict(ItemFacts, tab.Conditions);
                else if (subject == PerkSubject.Other && target is not null) verdict = OtherVerdict(target, tab.Conditions);
                else verdict = null;
                if (verdict == false) return false;
                if (verdict is null) unknown = true;
            }
            return unknown ? null : true;
        }

        private static bool? FactsVerdict(Func<IConditionFacts?>? source, IReadOnlyList<RecipeCondition> conditions) =>
            source?.Invoke() is { } facts ? Guarded(conditions, facts) : null;

        private bool? OtherVerdict(string target, IReadOnlyList<RecipeCondition> conditions) =>
            OtherFacts?.Invoke(target) is { } facts ? Guarded(conditions, facts) : _conditions(target, conditions);

        private double? Function(PerkEntryPointEffect effect, string owner, double value)
        {
            var fn = effect.Function;
            if (fn == SetValue) return Finite(effect.Value);
            if (fn == AddValue) return effect.Value is { } add && float.IsFinite(add) ? value + add : null;
            if (fn == MultiplyValue) return effect.Value is { } mult && float.IsFinite(mult) ? value * mult : null;
            if (fn == AddRangeToValue) return RangeDelta(effect) is { } delta ? value + delta : null;
            if (fn == AbsoluteValue) return Math.Abs(value);
            if (fn == NegativeAbsoluteValue) return -Math.Abs(value);
            if (fn == AddActorValueMult) return Scaled(effect, owner) is { } scaled ? value + scaled : null;
            if (fn == SetToActorValueMult) return Scaled(effect, owner);
            if (fn == MultiplyActorValueMult) return Scaled(effect, owner) is { } byMult ? value * byMult : null;
            if (fn == MultiplyOnePlusActorValueMult) return Scaled(effect, owner) is { } onePlus ? value * (1 + onePlus) : null;
            return null;
        }

        private double? RangeDelta(PerkEntryPointEffect effect)
        {
            if (effect.ValuePair is not { } pair || !float.IsFinite(pair.First) || !float.IsFinite(pair.Second)) return null;
            var low = Math.Min(pair.First, pair.Second);
            var high = Math.Max(pair.First, pair.Second);
            var sample = (NextUnit ?? Random.Shared.NextDouble)();
            var t = double.IsFinite(sample) ? Math.Clamp(sample, 0.0, 1.0) : 0.0;
            return low + (high - low) * t;
        }

        private double? Scaled(PerkEntryPointEffect effect, string owner)
        {
            if (effect.ActorValue is not { } pair || pair.ActorValue is not { } form) return null;
            if (_actorValue?.Invoke(owner, form.ToString()) is not { } current) return null;
            var amount = pair.Amount;
            return double.IsFinite(current) && float.IsFinite(amount) ? current * amount : null;
        }

        private static double? Finite(float? value) =>
            value is { } current && float.IsFinite(current) ? current : null;
    }
}
