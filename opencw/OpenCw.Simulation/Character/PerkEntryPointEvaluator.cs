namespace OpenCommonwealth.Services.Ui.Character
{
    using global::System;
    using global::System.Collections.Generic;
    using global::System.Linq;
    using global::OpenCommonwealth.Services.Ui.Records;
    using global::OpenCommonwealth.Services.Ui.Trade;
    using global::OpenCommonwealth.Services.Ui.Workbench;
    using global::Radicle.Interop;

    public sealed record PerkEntryPointEvaluation(double Value, int Applied, int Undecided, int Unsupported);

    public delegate bool? PerkTabConditionEvaluator(string subject, IReadOnlyList<RecipeCondition> conditions);

    public sealed class PerkEntryPointEvaluator
    {
        public static PerkEntryPointEvaluator ForSource(IBarterPerkSource source, Func<string, string, double?>? actorValue = null) =>
            new PerkEntryPointEvaluator(
                owner => owner switch
                {
                    "Player" => source.Held(BarterActor.Player),
                    "Vendor" => source.Held(BarterActor.Vendor),
                    _ => Array.Empty<HeldPerk>(),
                },
                perk => source.EntryPoints(perk),
                (subject, conditions) =>
                {
                    var actor = subject switch { "Player" => BarterActor.Player, "Vendor" => BarterActor.Vendor, _ => (BarterActor?)null };
                    if (actor is not { } side || source.Facts(side) is not { } facts) return null;
                    return Verdict(conditions, facts, 0);
                },
                actorValue);

        public static PerkEntryPointEvaluator ForPlayer(IBarterPerkSource source, Func<string, string, double?>? actorValue = null, IReadOnlyList<HeldPerk>? held = null) =>
            new PerkEntryPointEvaluator(_ => held ?? source.Held(BarterActor.Player), perk => source.EntryPoints(perk), (subject, conditions) =>
            {
                if (subject != "Player" || source.Facts(BarterActor.Player) is not { } facts) return null;
                return Verdict(conditions, facts, 0);
            }, actorValue);

        private static bool? Verdict(IReadOnlyList<RecipeCondition> conditions, IRecipeFacts facts, uint playerRunOn)
        {
            var rows = conditions.Select(RecordCondition.From).ToArray();
            if (rows.Length == 0) return true;
            var rules = rows.Select(c => new global::OpenCommonwealth.Services.Conditions.CtdaRule(c.Row.FlagsByte, c.Row.ComparisonRaw, c.Row.Function, c.Row.RunOn, c.Row.Reference)).ToArray();
            var inputs = rows.Select(c => Input(c, facts, playerRunOn)).ToArray();
            try
            {
                return global::OpenCommonwealth.Services.Conditions.CtdaEvaluator.Evaluate(rules, inputs).Verdict switch
                {
                    global::OpenCommonwealth.Services.Conditions.CtdaVerdict.True => true,
                    global::OpenCommonwealth.Services.Conditions.CtdaVerdict.False => false,
                    _ => null,
                };
            }
            catch (RadicleException)
            {
                return null;
            }
        }

        private static global::OpenCommonwealth.Services.Conditions.CtdaInput Input(RecordCondition c, IRecipeFacts facts, uint playerRunOn)
        {
            var rule = new global::OpenCommonwealth.Services.Conditions.CtdaRule(c.Row.FlagsByte, c.Row.ComparisonRaw, c.Row.Function, c.Row.RunOn, c.Row.Reference);
            if (c.Row.RunOn != playerRunOn) return global::OpenCommonwealth.Services.Conditions.CtdaEvaluator.Unknown;
            double? value = null;
            if (c.Row.Function == Radicle.Interop.ConditionFunctions.Id("GetLevel")) value = facts.Level;
            else if (c.Row.Function == Radicle.Interop.ConditionFunctions.Id("HasPerk")) value = c.Param1 is { } perk ? Bool(facts.HasPerk(perk)) : null;
            else if (c.Row.Function == Radicle.Interop.ConditionFunctions.Id("HasKeyword")) value = c.Param1 is { } keyword ? Bool(facts.HasKeyword(keyword)) : null;
            else if (c.Row.Function == Radicle.Interop.ConditionFunctions.Id("GetItemCount")) value = c.Param1 is { } item ? facts.ItemCount(item) : null;
            else if (c.Row.Function == Radicle.Interop.ConditionFunctions.Id("GetGlobalValue")) value = c.Param1 is { } global ? facts.Global(global) : null;
            return global::OpenCommonwealth.Services.Conditions.CtdaEvaluator.Input(rule, value, () => c.Global is { } g ? facts.Global(g) : null);
        }

        private static double? Bool(bool? value) => value is { } v ? (v ? 1.0 : 0.0) : null;

        // Constraint: ENTRY_POINT numbers are the engine enum (commonlibf4-nomad include/RE/B/BGSEntryPoint.h); Radicle exposes the raw byte only.
        public const byte ModBuyPrices = 0x08;
        public const byte ModWeaponAttackDamage = 0x23;
        public const byte ModArmorWeight = 0x20;
        public const byte ModIncomingDamage = 0x24;
        public const byte ModSneakAttackMult = 0x12;
        public const byte ModVatsHitChance = 0x7B;
        public const byte ModExperience = 0x16;
        public const byte ModPickpocketChance = 0x38;
        public const byte ModLockpickingSweetSpot = 59;
        public const byte ModSellPrices = 0x3C;
        public const byte ModSpeechChallenge = 0x5F;
        public const byte ModHackingGuesses = 126;

        public const byte SetValue = 1;
        public const byte AddValue = 2;
        public const byte MultiplyValue = 3;
        public const byte AddActorValueMult = 5;
        public const byte AbsoluteValue = 6;
        public const byte NegativeAbsoluteValue = 7;
        public const byte SetToActorValueMult = 12;
        public const byte MultiplyActorValueMult = 13;
        public const byte MultiplyOnePlusActorValueMult = 14;

        public const sbyte RunOnOwner = 0;
        public const sbyte RunOnTarget = 1;
        public const sbyte RunOnAttackTarget = 2;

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

        public double ApplyOr(byte entryPoint, string owner, double fallback, string? target = null)
        {
            var result = Apply(entryPoint, owner, fallback, target).Value;
            return double.IsFinite(result) ? result : fallback;
        }

        public double WeaponDamage(string owner, double baseDamage, string? target = null) =>
            ApplyOr(ModWeaponAttackDamage, owner, baseDamage, target);

        public double IncomingDamage(string owner, double damage, string? attacker = null) =>
            ApplyOr(ModIncomingDamage, owner, damage, attacker);

        public double SneakMultiplier(string owner, double fallback = 1.0, string? target = null) =>
            ApplyOr(ModSneakAttackMult, owner, fallback, target);

        public double ArmorWeight(string owner, double weight, string? target = null) =>
            ApplyOr(ModArmorWeight, owner, weight, target);

        public double VatsChance(string owner, double chance, string? target = null) =>
            ApplyOr(ModVatsHitChance, owner, chance, target);

        private void Collect(PerkEntryPointsRecord record, int rank, byte entryPoint, string owner, string? target, List<PerkEntryPointEffect> matched, ref int undecided)
        {
            if (record.Effects is null) return;
            foreach (var effect in record.Effects)
            {
                if (effect.EntryPoint != entryPoint || effect.Rank != rank) continue;
                switch (TabsAllow(effect, owner, target))
                {
                    case null: undecided++; break;
                    case true: matched.Add(effect); break;
                }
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
                var targetTab = effect.EntryPoint == ModWeaponAttackDamage ? RunOnAttackTarget : RunOnTarget;
                var subject = tab.RunOn == RunOnOwner ? owner : tab.RunOn == targetTab ? target : null;
                var verdict = subject is null ? null : _conditions(subject, tab.Conditions);
                if (verdict == false) return false;
                if (verdict is null) unknown = true;
            }
            return unknown ? null : true;
        }

        private double? Function(PerkEntryPointEffect effect, string owner, double value) => effect.Function switch
        {
            SetValue => Finite(effect.Value),
            AddValue => effect.Value is { } add && float.IsFinite(add) ? value + add : null,
            MultiplyValue => effect.Value is { } mult && float.IsFinite(mult) ? value * mult : null,
            AbsoluteValue => Math.Abs(value),
            NegativeAbsoluteValue => -Math.Abs(value),
            AddActorValueMult => Scaled(effect, owner) is { } scaled ? value + scaled : null,
            SetToActorValueMult => Scaled(effect, owner),
            MultiplyActorValueMult => Scaled(effect, owner) is { } byMult ? value * byMult : null,
            MultiplyOnePlusActorValueMult => Scaled(effect, owner) is { } onePlus ? value * (1 + onePlus) : null,
            _ => null,
        };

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
