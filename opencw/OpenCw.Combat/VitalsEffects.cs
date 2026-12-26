using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Ui.PipBoy;

namespace OpenCommonwealth.Services.Combat;

public enum TrackedActorValue
{
    None,
    Strength,
    Perception,
    Endurance,
    Charisma,
    Intelligence,
    Agility,
    Luck,
    DamageResist,
    EnergyResist,
    CarryWeight,
    Health,
    ActionPoints,
    Rads,
    Fatigue,
    RadResistExposure,
    RadResistIngestion,
    Untracked,
}

public enum MagicEffectKind
{
    Other = -1,
    ValueModifier = 0,
    CureAddiction = 1,
    Stimpak = 2,
    PeakValueModifier = 3,
    Fortify = 4,
    CureDisease = 5,
    Script = 6,
    DualValueModifier = 7,
    Cloak = 8,
    Invisibility = 9,
    Chameleon = 10,
    NightEye = 11,
    DetectLife = 12,
    Paralysis = 13,
    Frenzy = 14,
    Calm = 15,
    Demoralize = 16,
    Rally = 17,
    Stagger = 18,
    Absorb = 19,
    Dispel = 20,
    SpawnHazard = 21,
    Light = 22,
    SummonCreature = 23,
    CommandSummoned = 24,
    Reanimate = 25,
    SlowTime = 26,
}

public sealed record MagicEffectInfo(MagicEffectKind Archetype, uint Flags, TrackedActorValue ActorValue, int Conditions = 0, string? ActorValueEditorId = null, string? ResistActorValue = null, IReadOnlyList<string>? Keywords = null)
{
    public MagicEffectInfo(MagicEffectKind archetype, uint flags, string? actorValue, int conditions = 0, string? resistActorValue = null, IReadOnlyList<string>? keywords = null)
        : this(archetype, flags, ParseTracked(actorValue), conditions, actorValue, resistActorValue, keywords)
    {
    }

    public string? ActorValueKey { get; init; }

    public string? SecondActorValueEditorId { get; init; }

    public float SecondActorValueWeight { get; init; } = 1f;

    public string? AssociatedItemKey { get; init; }

    public string? HitShaderKey { get; init; }

    public string? HitEffectArtKey { get; init; }

    public string? CastingArtKey { get; init; }

    public string? EnchantArtKey { get; init; }

    public string? ImageSpaceModifierKey { get; init; }

    public string? SoundCastKey { get; init; }

    public string? SoundReleaseKey { get; init; }

    public string? SoundHitKey { get; init; }

    public string? SoundLoopKey { get; init; }

    public string? SoundExpireKey { get; init; }

    public string? ActorValueName => ActorValueEditorId ?? (ActorValue is TrackedActorValue.None or TrackedActorValue.Untracked ? null : ActorValue.ToString());

    public bool FixesAddiction => Archetype == MagicEffectKind.CureAddiction;

    public bool FixesDisease => Archetype == MagicEffectKind.CureDisease;

    public bool Equals(MagicEffectInfo? other) =>
        other is not null && Archetype == other.Archetype && Flags == other.Flags && ActorValue == other.ActorValue && Conditions == other.Conditions;

    public override int GetHashCode() => HashCode.Combine(Archetype, Flags, ActorValue, Conditions);

    private static TrackedActorValue ParseTracked(string? actorValue)
    {
        if (string.IsNullOrWhiteSpace(actorValue)) return TrackedActorValue.None;
        if (Enum.TryParse<TrackedActorValue>(actorValue, ignoreCase: true, out var parsed)
            && parsed is not (TrackedActorValue.None or TrackedActorValue.Untracked))
            return parsed;
        return TrackedActorValue.Untracked;
    }
}

public interface IArchetypeSchema
{
    IReadOnlyList<(string Name, uint Value)> Members(string signature, string path);
}

public static class MagicEffectArchetypes
{
    private static readonly Dictionary<string, MagicEffectKind> ByName = new(StringComparer.OrdinalIgnoreCase)
    {
        [nameof(MagicEffectKind.ValueModifier)] = MagicEffectKind.ValueModifier,
        ["Value Modifier"] = MagicEffectKind.ValueModifier,
        [nameof(MagicEffectKind.Fortify)] = MagicEffectKind.Fortify,
        [nameof(MagicEffectKind.CureAddiction)] = MagicEffectKind.CureAddiction,
        ["Cure Addiction"] = MagicEffectKind.CureAddiction,
        [nameof(MagicEffectKind.CureDisease)] = MagicEffectKind.CureDisease,
        ["Cure Disease"] = MagicEffectKind.CureDisease,
        [nameof(MagicEffectKind.Script)] = MagicEffectKind.Script,
        ["Script Effect"] = MagicEffectKind.Script,
        [nameof(MagicEffectKind.Stimpak)] = MagicEffectKind.Stimpak,
        [nameof(MagicEffectKind.PeakValueModifier)] = MagicEffectKind.PeakValueModifier,
        ["Peak Value Modifier"] = MagicEffectKind.PeakValueModifier,
        [nameof(MagicEffectKind.DualValueModifier)] = MagicEffectKind.DualValueModifier,
        ["Dual Value Modifier"] = MagicEffectKind.DualValueModifier,
        ["DualValue"] = MagicEffectKind.DualValueModifier,
        [nameof(MagicEffectKind.Cloak)] = MagicEffectKind.Cloak,
        [nameof(MagicEffectKind.Invisibility)] = MagicEffectKind.Invisibility,
        [nameof(MagicEffectKind.Chameleon)] = MagicEffectKind.Chameleon,
        [nameof(MagicEffectKind.NightEye)] = MagicEffectKind.NightEye,
        ["Night Eye"] = MagicEffectKind.NightEye,
        [nameof(MagicEffectKind.DetectLife)] = MagicEffectKind.DetectLife,
        ["Detect Life"] = MagicEffectKind.DetectLife,
        [nameof(MagicEffectKind.Paralysis)] = MagicEffectKind.Paralysis,
        [nameof(MagicEffectKind.Frenzy)] = MagicEffectKind.Frenzy,
        [nameof(MagicEffectKind.Calm)] = MagicEffectKind.Calm,
        [nameof(MagicEffectKind.Demoralize)] = MagicEffectKind.Demoralize,
        [nameof(MagicEffectKind.Rally)] = MagicEffectKind.Rally,
        [nameof(MagicEffectKind.Stagger)] = MagicEffectKind.Stagger,
        [nameof(MagicEffectKind.Absorb)] = MagicEffectKind.Absorb,
        [nameof(MagicEffectKind.Dispel)] = MagicEffectKind.Dispel,
        [nameof(MagicEffectKind.SpawnHazard)] = MagicEffectKind.SpawnHazard,
        ["Spawn Hazard"] = MagicEffectKind.SpawnHazard,
        [nameof(MagicEffectKind.Light)] = MagicEffectKind.Light,
        [nameof(MagicEffectKind.SummonCreature)] = MagicEffectKind.SummonCreature,
        ["Summon Creature"] = MagicEffectKind.SummonCreature,
        [nameof(MagicEffectKind.CommandSummoned)] = MagicEffectKind.CommandSummoned,
        ["Command Summoned"] = MagicEffectKind.CommandSummoned,
        [nameof(MagicEffectKind.Reanimate)] = MagicEffectKind.Reanimate,
        [nameof(MagicEffectKind.SlowTime)] = MagicEffectKind.SlowTime,
        ["Slow Time"] = MagicEffectKind.SlowTime,
    };

    private static IArchetypeSchema? _schema;

    public static IArchetypeSchema? Schema
    {
        get => _schema;
        set => _schema = value;
    }

    public static MagicEffectKind KindOf(uint code, IArchetypeSchema? schema = null) =>
        TryGetValue(code, out var schemaKind, schema) ? schemaKind : MagicEffectKind.Other;

    public static bool TryGetValue(uint code, out MagicEffectKind kind, IArchetypeSchema? schema = null)
    {
        kind = MagicEffectKind.Other;
        var active = schema ?? _schema;
        if (active is null) return false;
        foreach (var (name, value) in active.Members("MGEF", "MGEF\\Archetype"))
        {
            if (value != code) continue;
            kind = KindOfName(name);
            return kind != MagicEffectKind.Other;
        }
        return false;
    }

    public static MagicEffectKind KindOfName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && ByName.TryGetValue(name, out var kind) ? kind : MagicEffectKind.Other;

    public static bool IsStateArchetype(MagicEffectKind archetype) =>
        archetype is MagicEffectKind.SlowTime or MagicEffectKind.Invisibility or MagicEffectKind.Chameleon
            or MagicEffectKind.NightEye or MagicEffectKind.DetectLife or MagicEffectKind.Paralysis
            or MagicEffectKind.Frenzy or MagicEffectKind.Calm or MagicEffectKind.Demoralize
            or MagicEffectKind.Rally or MagicEffectKind.Light or MagicEffectKind.Cloak;

    public static bool IsActionArchetype(MagicEffectKind archetype) =>
        archetype is MagicEffectKind.Stagger or MagicEffectKind.Absorb or MagicEffectKind.Dispel
            or MagicEffectKind.SpawnHazard or MagicEffectKind.SummonCreature
            or MagicEffectKind.CommandSummoned or MagicEffectKind.Reanimate;

    public static bool AllowsZeroMagnitude(MagicEffectKind archetype) =>
        archetype is MagicEffectKind.CureDisease or MagicEffectKind.CureAddiction or MagicEffectKind.Script
            or MagicEffectKind.Invisibility or MagicEffectKind.NightEye or MagicEffectKind.DetectLife
            or MagicEffectKind.Paralysis or MagicEffectKind.Light or MagicEffectKind.Dispel
            or MagicEffectKind.SpawnHazard or MagicEffectKind.SummonCreature
            or MagicEffectKind.CommandSummoned or MagicEffectKind.Reanimate or MagicEffectKind.Cloak;

    public static bool BreaksOnAttackOrActivate(MagicEffectKind archetype) =>
        archetype == MagicEffectKind.Invisibility;
}

public interface IMagicEffectRecords
{
    MagicEffectInfo? Of(string effectKey);

    string Label(string effectKey) => effectKey;
}

public sealed record StatusEffectRow(string Source, string Effect, string ActorValue, double Magnitude, double RemainingSeconds, bool Hostile);

public sealed record MagicEffectPresentationEvent(
    string Source,
    string Effect,
    string Stage,
    double DurationSeconds,
    string? HitShaderKey,
    string? HitEffectArtKey,
    string? CastingArtKey,
    string? EnchantArtKey,
    string? ImageSpaceModifierKey,
    string? SoundKey,
    bool Persist,
    bool NoHitEffect,
    bool GoryVisuals,
    bool Painless,
    string? TargetRefKey = null);

public sealed record MagicEffectActionEvent(
    string Source,
    string Effect,
    MagicEffectKind Archetype,
    double Magnitude,
    double DurationSeconds,
    bool Hostile,
    bool Painless,
    string? AssociatedItemKey,
    string? ActorValueName);

public interface IMagicEffectPresentation
{
    void OnStage(MagicEffectPresentationEvent ev);
}

public static class DiseaseSystem
{
    public static bool CanContract(double diseaseResistPercent, double roll01)
    {
        if (!double.IsFinite(roll01)) return false;
        var resist = double.IsFinite(diseaseResistPercent) ? Math.Clamp(diseaseResistPercent, 0.0, 100.0) : 0.0;
        if (resist >= 100.0) return false;
        return Math.Clamp(roll01, 0.0, 1.0) >= resist * 0.01;
    }

    public static bool ShouldPersistAcrossRest(bool isDisease) => isDisease;

    public static bool TryContract(PlayerVitals vitals, string source, IReadOnlyList<ConsumableEffect> effects,
        IMagicEffectRecords records, double diseaseResistPercent, double roll01,
        Func<ConsumableEffect, bool, bool>? startScript = null,
        Action<MagicEffectActionEvent>? onAction = null,
        IMagicEffectPresentation? presentation = null)
    {
        ArgumentNullException.ThrowIfNull(vitals);
        ArgumentNullException.ThrowIfNull(effects);
        ArgumentNullException.ThrowIfNull(records);
        if (!CanContract(diseaseResistPercent, roll01)) return false;
        vitals.AddDisease(source, source);
        VitalsEffects.ApplyDiseaseEffects(vitals, source, effects, records, startScript, onAction, presentation);
        return true;
    }
}

public static class VitalsEffects
{
    public const uint HostileFlag = 1u << 0;
    public const uint RecoverFlag = 1u << 1;
    public const uint DetrimentalFlag = 1u << 2;
    public const uint NoHitEventFlag = 1u << 3;
    public const uint NoRefreshFlag = 1u << 4;
    public const uint DispelWithKeywordsFlag = 1u << 8;
    public const uint NoDurationFlag = 1u << 9;
    public const uint NoMagnitudeFlag = 1u << 10;
    public const uint NoAreaFlag = 1u << 11;
    public const uint FXPersistFlag = 1u << 12;
    public const uint GoryVisualsFlag = 1u << 14;
    public const uint HideInUIFlag = 1u << 15;
    public const uint NoRecastFlag = 1u << 17;
    public const uint PowerAffectsMagnitudeFlag = 1u << 19;
    public const uint PowerAffectsDurationFlag = 1u << 20;
    public const uint NoHitEffectFlag = 1u << 26;
    public const uint PainlessFlag = 1u << 27;
    public const uint NoDeathDispelFlag = 1u << 30;

    public static bool IsHiddenInUI(uint flags) => (flags & HideInUIFlag) != 0;
    public static bool IsPainless(uint flags) => (flags & PainlessFlag) != 0;
    public static bool PersistsOnDeath(uint flags) => (flags & NoDeathDispelFlag) != 0;
    public static bool HasNoDuration(uint flags) => (flags & NoDurationFlag) != 0;
    public static bool HasNoMagnitude(uint flags) => (flags & NoMagnitudeFlag) != 0;
    public static bool HasNoArea(uint flags) => (flags & NoAreaFlag) != 0;
    public static bool HasNoRefresh(uint flags) => (flags & (NoRefreshFlag | NoRecastFlag)) != 0;
    public static bool HasFxPersist(uint flags) => (flags & FXPersistFlag) != 0;
    public static bool HasNoHitEffect(uint flags) => (flags & NoHitEffectFlag) != 0;
    public static bool HasGoryVisuals(uint flags) => (flags & GoryVisualsFlag) != 0;

    public static IReadOnlyList<StatusEffectRow> VisibleInUi(IReadOnlyList<StatusEffectRow> rows, IMagicEffectRecords records) =>
        rows.Where(row => records.Of(row.Effect) is not { Flags: var flags } || !IsHiddenInUI(flags)).ToArray();

    public static void EmitPresentation(IMagicEffectPresentation? sink, string source, string effect, MagicEffectInfo info, string stage, double durationSeconds, string? targetRefKey = null)
    {
        if (sink is null) return;
        var sound = string.Equals(stage, "Start", StringComparison.OrdinalIgnoreCase) ? info.SoundHitKey ?? info.SoundCastKey
            : string.Equals(stage, "Tick", StringComparison.OrdinalIgnoreCase) ? info.SoundLoopKey
            : string.Equals(stage, "Expire", StringComparison.OrdinalIgnoreCase) ? info.SoundExpireKey
            : info.SoundReleaseKey;
        sink.OnStage(new MagicEffectPresentationEvent(
            source,
            effect,
            stage,
            durationSeconds,
            HasNoHitEffect(info.Flags) ? null : info.HitShaderKey,
            HasNoHitEffect(info.Flags) ? null : info.HitEffectArtKey,
            info.CastingArtKey,
            info.EnchantArtKey,
            info.ImageSpaceModifierKey,
            sound,
            HasFxPersist(info.Flags),
            HasNoHitEffect(info.Flags),
            HasGoryVisuals(info.Flags),
            IsPainless(info.Flags),
            targetRefKey));
    }

    private static bool Holdable(MagicEffectInfo info) => info.ActorValue is not (TrackedActorValue.Rads or TrackedActorValue.Fatigue) && info.ActorValueName is not null;

    private static bool IsRadResist(TrackedActorValue value) => value is TrackedActorValue.RadResistExposure or TrackedActorValue.RadResistIngestion;

    internal readonly record struct ChemBinding(ChemDefinition Chem, double? Roll, Func<double, double>? Odds = null)
    {
        public string? Group => string.IsNullOrWhiteSpace(Chem.ChemId) ? null : ChemAddictionTracker.GroupOf(Chem);
    }

    internal readonly record struct Options(
        Func<string, double?>? Resist = null,
        ChemBinding Binding = default,
        DamageMitigationSettings? Mitigation = null,
        bool Ingested = false,
        Func<bool>? CureDiseases = null,
        Func<ConsumableEffect, bool, bool>? StartScript = null,
        bool TrackScript = true,
        Action<MagicEffectActionEvent>? OnAction = null,
        IMagicEffectPresentation? Presentation = null);

    internal readonly record struct Context(PlayerVitals Vitals, IReadOnlyList<ConsumableEffect> Effects, IMagicEffectRecords Records, string Source = "", bool? Hostile = null, Options Options = default)
    {
        public static Context For(DeliveryRequest request) =>
            new(request.Vitals, request.Effects, request.Records, request.Source ?? "", request.Hostile,
                new Options(request.Resist, request.Binding, request.Mitigation, request.Ingested, request.CureDiseases, request.StartScript, true, request.OnAction, request.Presentation));
    }

    internal readonly record struct DeliveryRequest(PlayerVitals Vitals, IReadOnlyList<ConsumableEffect> Effects, IMagicEffectRecords Records)
    {
        public string Source { get; init; } = "";
        public bool? Hostile { get; init; }
        public Func<string, double?>? Resist { get; init; }
        public ChemBinding Binding { get; init; }
        public DamageMitigationSettings? Mitigation { get; init; }
        public bool Ingested { get; init; }
        public Func<bool>? CureDiseases { get; init; }
        public Func<ConsumableEffect, bool, bool>? StartScript { get; init; }
        public Action<MagicEffectActionEvent>? OnAction { get; init; }
        public IMagicEffectPresentation? Presentation { get; init; }
    }

    private readonly record struct Delivery(ConsumableEffect Effect, Plan Plan, TrackedActorValue Target);

    public static bool CuresDisease(IReadOnlyList<ConsumableEffect> effects, IMagicEffectRecords records) =>
        effects.Any(effect => !IsUsageMonitor(effect) && Classify(effect, records, null).CuresDisease);

    public static bool CureDiseases(PlayerVitals vitals, Func<bool>? cureActiveSpells = null)
    {
        var vitalsCured = vitals.CureDisease() > 0;
        var spellsCured = cureActiveSpells?.Invoke() == true;
        return vitalsCured || spellsCured;
    }

    public static bool Apply(PlayerVitals vitals, IReadOnlyList<ConsumableEffect> effects, IMagicEffectRecords records) =>
        ApplyCore(new Context(vitals, effects, records));

    public static bool Apply(PlayerVitals vitals, string source, IReadOnlyList<ConsumableEffect> effects, IMagicEffectRecords records,
        Func<bool>? cureDiseases = null, Func<ConsumableEffect, bool, bool>? startScript = null,
        Action<MagicEffectActionEvent>? onAction = null, IMagicEffectPresentation? presentation = null) =>
        ApplyCore(new Context(vitals, effects, records, Source: source ?? "",
            Options: new Options(CureDiseases: cureDiseases, StartScript: startScript, OnAction: onAction, Presentation: presentation)));

    public static bool ApplyHostile(PlayerVitals vitals, string source, IReadOnlyList<ConsumableEffect> effects, IMagicEffectRecords records, Func<string, double?>? resist = null, DamageMitigationSettings? mitigation = null, bool ingested = false,
        Func<bool>? cureDiseases = null, Func<ConsumableEffect, bool, bool>? startScript = null,
        Action<MagicEffectActionEvent>? onAction = null, IMagicEffectPresentation? presentation = null) =>
        ApplyCore(Context.For(new DeliveryRequest(vitals, effects, records) { Source = source, Hostile = true, Resist = resist, Mitigation = mitigation, Ingested = ingested, CureDiseases = cureDiseases, StartScript = startScript, OnAction = onAction, Presentation = presentation }));

    internal static bool ApplyDiseaseEffects(PlayerVitals vitals, string source, IReadOnlyList<ConsumableEffect> effects, IMagicEffectRecords records,
        Func<ConsumableEffect, bool, bool>? startScript = null, Action<MagicEffectActionEvent>? onAction = null, IMagicEffectPresentation? presentation = null) =>
        ApplyCore(new Context(vitals, effects, records, Source: source ?? "",
            Options: new Options(StartScript: startScript ?? ((_, _) => true), OnAction: onAction, Presentation: presentation)));

    public static void ApplyArriving(PlayerVitals vitals, string source, IReadOnlyList<ConsumableEffect> effects, IMagicEffectRecords records, Func<string, double?>? resist = null, DamageMitigationSettings? mitigation = null,
        Func<bool>? cureDiseases = null)
    {
        foreach (var effect in effects)
            if (!ApplyHostile(vitals, source, [effect], records, resist, mitigation, cureDiseases: cureDiseases))
                Apply(vitals, source, [effect], records, cureDiseases: cureDiseases);
    }

    public static bool Apply(PlayerVitals vitals, IReadOnlyList<ConsumableEffect> effects, IMagicEffectRecords records,
        ChemDefinition chem, double? roll = null) =>
        ApplyCore(new Context(vitals, effects, records, Options: new Options(Binding: new ChemBinding(chem, roll))));

    public static bool Apply(PlayerVitals vitals, IReadOnlyList<ConsumableEffect> effects, IMagicEffectRecords records,
        ChemDefinition chem, double? roll, string source, Func<double, double>? odds = null) =>
        ApplyCore(new Context(vitals, effects, records, Source: source ?? "", Options: new Options(Binding: new ChemBinding(chem, roll, odds))));

    internal static bool ApplyWithHooks(PlayerVitals vitals, IReadOnlyList<ConsumableEffect> effects, IMagicEffectRecords records,
        ChemDefinition chem, double? roll, string source, Func<double, double>? odds,
        Func<bool>? cureDiseases, Func<ConsumableEffect, bool, bool>? startScript, bool trackScript = true) =>
        ApplyCore(new Context(vitals, effects, records, Source: source ?? "",
            Options: new Options(Binding: new ChemBinding(chem, roll, odds), CureDiseases: cureDiseases, StartScript: startScript, TrackScript: trackScript)));

    private static bool IsUsageMonitor(ConsumableEffect effect) =>
        ChemAddictionTracker.Same(effect.EffectId, ChemAddictionTracker.UsageMonitorEffect);

    private static double Chance(PlayerVitals vitals, ChemBinding binding, (double Magnitude, int Seconds)? usage)
    {
        var chem = binding.Chem;
        var chance = chem.AddictionChance;
        if (usage is { } use && chance > 0 && !vitals.Addiction.IsAddicted(binding.Group!))
        {
            var threshold = chem.MonitorThreshold ?? 25.0;
            var total = vitals.Addiction.Monitor(chem.ChemId, use.Magnitude, use.Seconds);
            if (total <= threshold) return 0;
            chance = (total - threshold) * 0.01;
        }
        return chance > 0 ? binding.Odds?.Invoke(chance) ?? chance : 0;
    }

    private static void FinishChem(PlayerVitals vitals, ChemBinding binding, (double Magnitude, int Seconds)? usage)
    {
        var (chem, group, roll) = (binding.Chem, binding.Group!, binding.Roll);
        if (chem.Withdrawal.Count > 0) vitals.SetWithdrawalDebuffs(group, chem.Withdrawal);
        var chance = Chance(vitals, binding, usage);
        if (roll is { } value && vitals.Addiction.RollAddiction(chem with { AddictionChance = chance }, value))
        {
            vitals.Addiction.EndMonitor(chem.ChemId);
            if (!vitals.HasActiveBuffFrom(group))
            {
                vitals.Addiction.BeginWithdrawal(group);
                vitals.SetWithdrawalDebuffs(group, chem.Withdrawal);
            }
        }
        else if (vitals.Addiction.TryGet(group, out var state) && state.Phase == AddictionPhase.Withdrawing
            && vitals.HasActiveBuffFrom(group))
            vitals.Addiction.SuppressWithdrawal(group);
    }

    public static IReadOnlyList<string> Unapplied(IReadOnlyList<ConsumableEffect> effects, IMagicEffectRecords records) =>
        effects.Count == 0
            ? ["no effects"]
            : effects.Where(effect => !IsUsageMonitor(effect)).Select(effect => Classify(effect, records, null).Reason is { } reason ? $"{records.Label(effect.EffectId)}: {reason}" : null).OfType<string>().ToList();

    private static bool ApplyCore(Context request)
    {
        var vitals = request.Vitals;
        var hasChem = !string.IsNullOrWhiteSpace(request.Options.Binding.Chem.ChemId);
        var applied = false;
        var cured = false;
        var curedDisease = false;
        (double Magnitude, int Seconds)? usage = null;
        foreach (var effect in request.Effects)
        {
            if (IsUsageMonitor(effect))
            {
                if (!hasChem || effect.Conditional || !double.IsFinite(effect.Magnitude)) continue;
                usage = ((usage?.Magnitude ?? 0) + effect.Magnitude, effect.Duration);
                applied = true;
                continue;
            }
            var plan = Classify(effect, request.Records, request.Hostile);
            if (plan.CuresAddiction)
            {
                cured = true;
                applied = true;
                continue;
            }
            if (plan.CuresDisease)
            {
                curedDisease = true;
                applied = true;
                continue;
            }
            if (plan.IsScript)
            {
                if (request.Options.StartScript?.Invoke(effect, plan.Hostile) != true) continue;
                if (effect.Duration > 0 && request.Options.TrackScript)
                    vitals.AddScriptEffect(request.Source, effect.EffectId, effect.Magnitude, effect.Duration, plan.Hostile);
                if (request.Records.Of(effect.EffectId) is { } scriptInfo)
                    EmitPresentation(request.Options.Presentation, request.Source, effect.EffectId, scriptInfo, "Start", effect.Duration);
                applied = true;
                continue;
            }
            if (plan.IsAction || plan.IsState)
            {
                if (request.Records.Of(effect.EffectId) is not { } actionInfo) continue;
                var delivered = DeliverSpecial(request, effect, actionInfo, plan);
                if (delivered)
                {
                    EmitPresentation(request.Options.Presentation, request.Source, effect.EffectId, actionInfo, "Start", effect.Duration);
                    applied = true;
                }
                continue;
            }
            if (plan.Target == TrackedActorValue.None) continue;
            var hit = Deliver(request, new Delivery(effect, plan, plan.Target));
            if (hit && request.Records.Of(effect.EffectId) is { } deliveredInfo)
            {
                if (deliveredInfo.Archetype == MagicEffectKind.DualValueModifier && !string.IsNullOrWhiteSpace(deliveredInfo.SecondActorValueEditorId))
                    DeliverSecondary(request, effect, deliveredInfo, plan);
                EmitPresentation(request.Options.Presentation, request.Source, effect.EffectId, deliveredInfo, "Start", effect.Duration);
            }
            applied |= hit;
        }
        if (cured)
        {
            vitals.CureAddiction();
            vitals.Addiction.ClearMonitors();
        }
        if (curedDisease) CureDiseases(vitals, request.Options.CureDiseases);
        if (applied && hasChem && !cured) FinishChem(vitals, request.Options.Binding, usage);
        return applied;
    }

    private static bool Deliver(Context request, Delivery delivery) =>
        DeliverCore(request, delivery);

    private static bool DeliverCore(Context request, Delivery delivery)
    {
        var effect = delivery.Effect;
        var plan = delivery.Plan;
        var target = delivery.Target;
        var vitals = request.Vitals;
        var source = request.Source;
        var total = effect.Magnitude * effect.Duration;
        if (plan.Hostile) return DeliverHostile(request, delivery);
        if (IsRadResist(target))
        {
            if (plan.Timed is Timing.Buff or Timing.Total) AddTimedBuff(request, delivery with { Effect = effect });
            else vitals.ChangeResistance(target, plan.Sign * effect.Magnitude);
            return true;
        }
        if (plan.Timed == Timing.Buff)
        {
            AddTimedBuff(request, delivery);
            return true;
        }
        if (plan.Timed == Timing.Stimpak) { vitals.QueueHeal(total * vitals.PermanentMaxHealth / 100, effect.Duration, source, effect.EffectId); return true; }
        if (plan.Timed == Timing.Total && target == TrackedActorValue.Health && plan.Sign < 0) { vitals.QueueDamage(total, effect.Duration, source, effect.EffectId); return true; }
        if (target == TrackedActorValue.Rads)
        {
            var info = request.Records.Of(effect.EffectId);
            var isExposure = info is not null && DamageResistanceProfile.Same(info.ResistActorValue, DamageResistanceProfile.RadiationExposureValue);
            var factor = plan.Sign > 0
                ? (isExposure ? vitals.ResistanceFactor(TrackedActorValue.RadResistExposure) : vitals.IngestionFactor)
                : 1.0;
            if (plan.Sign > 0 && factor > 0) vitals.NoteRadiation(ingested: !isExposure);
            if (plan.Timed == Timing.Total) vitals.QueueRads(plan.Sign * total * factor, effect.Duration, source, effect.EffectId);
            else vitals.AddRads(plan.Sign * effect.Magnitude * factor);
            return true;
        }
        if (target == TrackedActorValue.Fatigue)
        {
            if (plan.Timed == Timing.Total) vitals.QueueFatigue(plan.Sign * total, effect.Duration, source, effect.EffectId);
            else vitals.AddFatigue(plan.Sign * effect.Magnitude);
            return true;
        }
        if (plan.Timed == Timing.Total && target == TrackedActorValue.Health) { vitals.QueueHeal(total, effect.Duration, source, effect.EffectId); return true; }
        if (plan.Timed == Timing.Total) { vitals.QueueActionPoints(plan.Sign * total, effect.Duration, source, effect.EffectId); return true; }
        if (target == TrackedActorValue.Health)
        {
            var recovers = request.Records.Of(effect.EffectId) is { Flags: var flags } && (flags & RecoverFlag) != 0;
            ApplyInstantHealth(vitals, plan.Sign * effect.Magnitude, recovers);
        }
        else vitals.AddActionPoints(plan.Sign * effect.Magnitude);
        return true;
    }

    private static void AddTimedBuff(Context request, Delivery delivery)
    {
        var (vitals, source, binding) = (request.Vitals, request.Source, request.Options.Binding);
        var (effect, plan, target) = delivery;
        var name = plan.HeldValue ?? target.ToString();
        var peak = request.Records.Of(effect.EffectId) is { Archetype: MagicEffectKind.PeakValueModifier, Keywords: { Count: > 0 } keywords }
            ? "|" + string.Join('|', keywords) + "|"
            : null;
        if (binding.Group is not null) vitals.AddBuffAsChem(name, plan.Sign * effect.Magnitude, effect.Duration, source, effect.EffectId, binding.Chem.ChemId, binding.Group, peak);
        else vitals.AddBuffFromEffect(name, plan.Sign * effect.Magnitude, effect.Duration, source, effect.EffectId, peak);
    }

    private static bool DeliverHostile(Context request, Delivery delivery)
    {
        var effect = delivery.Effect;
        var target = delivery.Target;
        var vitals = request.Vitals;
        var source = request.Source;
        if (request.Records.Of(effect.EffectId) is not { } info) return false;
        var magnitude = effect.Magnitude;
        var resistValue = info.ResistActorValue ?? (target == TrackedActorValue.Rads
            ? (request.Options.Ingested ? DamageResistanceProfile.RadiationIngestionValue : DamageResistanceProfile.RadiationExposureValue)
            : null);
        if (resistValue is not null)
        {
            var external = request.Options.Resist?.Invoke(resistValue);
            if (external is { } resistAmount)
                magnitude *= DamageResistanceCurve.ShareAgainst(resistValue, magnitude, resistAmount, request.Options.Mitigation);
            else if (FallbackRadResistance(vitals, resistValue) is { } radResist)
                magnitude *= request.Options.Mitigation?.RuleFor(DamageType.Radiation) is not null
                    ? DamageResistanceCurve.ShareAgainst(resistValue, magnitude, radResist, request.Options.Mitigation)
                    : DamageResistanceCurve.FlatShare(radResist);
        }
        if (!double.IsFinite(magnitude)) return false;
        if (magnitude <= 0) return effect.Magnitude > 0;
        if (target == TrackedActorValue.Rads)
            vitals.NoteRadiation(request.Options.Ingested || DamageResistanceProfile.Same(info.ResistActorValue, DamageResistanceProfile.RadiationIngestionValue));
        if (delivery.Plan.Timed == Timing.Buff)
        {
            AddTimedBuff(request, delivery with { Effect = effect with { Magnitude = magnitude } });
            return true;
        }
        if (effect.Duration <= 0)
        {
            if (target == TrackedActorValue.Rads) vitals.AddRads(magnitude);
            else if (target == TrackedActorValue.Fatigue) vitals.AddFatigue(magnitude);
            else if (target == TrackedActorValue.ActionPoints) vitals.AddActionPoints(-magnitude);
            else ApplyInstantHealth(vitals, -magnitude, (info.Flags & RecoverFlag) != 0);
            return true;
        }
        if (target == TrackedActorValue.Rads) vitals.QueueRads(magnitude * effect.Duration, effect.Duration, source, effect.EffectId);
        else if (target == TrackedActorValue.Fatigue) vitals.QueueFatigue(magnitude * effect.Duration, effect.Duration, source, effect.EffectId);
        else if (target == TrackedActorValue.ActionPoints) vitals.QueueActionPoints(-magnitude * effect.Duration, effect.Duration, source, effect.EffectId);
        else vitals.QueueDamage(magnitude * effect.Duration, effect.Duration, source, effect.EffectId);
        return true;
    }

    private static double? FallbackRadResistance(PlayerVitals vitals, string resistValue)
    {
        if (DamageResistanceProfile.Same(resistValue, DamageResistanceProfile.RadiationExposureValue))
            return vitals.ResistancePercent(TrackedActorValue.RadResistExposure);
        if (DamageResistanceProfile.Same(resistValue, DamageResistanceProfile.RadiationIngestionValue))
            return vitals.ResistancePercent(TrackedActorValue.RadResistIngestion);
        return null;
    }

    private static void ApplyInstantHealth(PlayerVitals vitals, double delta, bool recovers)
    {
        if (recovers && delta < 0) vitals.AddRecoverableHealthLoss(delta);
        else vitals.AddHealth(delta);
    }

    private enum Timing
    {
        Instant,
        Stimpak,
        Total,
        Buff,
    }

    private static bool DeliverSpecial(Context request, ConsumableEffect effect, MagicEffectInfo info, Plan plan)
    {
        if (!plan.IsState && request.Options.OnAction is null) return false;
        var vitals = request.Vitals;
        var sign = plan.Sign;
        var duration = HasNoDuration(info.Flags) ? 0 : effect.Duration;
        if (plan.IsState)
        {
            var avName = info.Archetype.ToString();
            var value = info.Archetype == MagicEffectKind.SlowTime
                ? (effect.Magnitude > 0 ? effect.Magnitude : 1.0)
                : (effect.Magnitude > 0 ? sign * effect.Magnitude : sign);
            if (duration > 0)
                vitals.AddBuffFromEffect(avName, value, duration, request.Source, effect.EffectId);
            else
                vitals.AddScriptEffect(request.Source, effect.EffectId, value, 1, plan.Hostile);
        }
        request.Options.OnAction?.Invoke(new MagicEffectActionEvent(
            request.Source,
            effect.EffectId,
            info.Archetype,
            effect.Magnitude,
            duration,
            plan.Hostile,
            IsPainless(info.Flags),
            info.AssociatedItemKey,
            info.ActorValueName));
        return true;
    }

    private static void DeliverSecondary(Context request, ConsumableEffect effect, MagicEffectInfo info, Plan plan)
    {
        var weight = double.IsFinite(info.SecondActorValueWeight) ? info.SecondActorValueWeight : 1.0;
        var secondaryMagnitude = effect.Magnitude * weight;
        if (!double.IsFinite(secondaryMagnitude) || secondaryMagnitude <= 0) return;
        var name = info.SecondActorValueEditorId!;
        if (effect.Duration > 0)
            request.Vitals.AddBuffFromEffect(name, plan.Sign * secondaryMagnitude, effect.Duration, request.Source, effect.EffectId);
        else if (string.Equals(name, nameof(TrackedActorValue.Health), StringComparison.OrdinalIgnoreCase))
            ApplyInstantHealth(request.Vitals, plan.Sign * secondaryMagnitude, (info.Flags & RecoverFlag) != 0);
        else if (string.Equals(name, nameof(TrackedActorValue.ActionPoints), StringComparison.OrdinalIgnoreCase))
            request.Vitals.AddActionPoints(plan.Sign * secondaryMagnitude);
        else if (string.Equals(name, nameof(TrackedActorValue.Rads), StringComparison.OrdinalIgnoreCase))
            request.Vitals.AddRads(-plan.Sign * secondaryMagnitude);
        else if (string.Equals(name, nameof(TrackedActorValue.Fatigue), StringComparison.OrdinalIgnoreCase))
            request.Vitals.AddFatigue(-plan.Sign * secondaryMagnitude);
    }

    private readonly record struct Plan(
        TrackedActorValue Target,
        string? Reason,
        Timing Timed = Timing.Instant,
        double Sign = 1,
        bool CuresAddiction = false,
        bool Hostile = false,
        string? HeldValue = null,
        bool CuresDisease = false,
        bool IsScript = false,
        bool IsState = false,
        bool IsAction = false);

    private static Plan Refuse(string reason) => new(TrackedActorValue.None, reason);

    private static bool HostileOrDetrimental(MagicEffectInfo info) => (info.Flags & (HostileFlag | DetrimentalFlag)) != 0;

    private static Plan Classify(ConsumableEffect effect, IMagicEffectRecords records, bool? hostile = null)
    {
        if (effect.Conditional) return Refuse("conditional effect");
        if (!double.IsFinite(effect.Magnitude) || effect.Magnitude < 0) return Refuse("magnitude is not a positive number");
        if (records.Of(effect.EffectId) is not { } info) return Refuse("magic effect unreadable");
        if (effect.Magnitude <= 0 && !HasNoMagnitude(info.Flags) && !MagicEffectArchetypes.AllowsZeroMagnitude(info.Archetype))
            return Refuse("magnitude is not a positive number");
        if (info.Conditions != 0 && !effect.ConditionsMet) return Refuse("magic effect has its own conditions");
        return ClassifyArchetype(effect, info, hostile);
    }

    private static Plan ClassifyArchetype(ConsumableEffect effect, MagicEffectInfo info, bool? hostile = null)
    {
        if (info.FixesAddiction) return ClassifyCure(info);
        if (info.FixesDisease) return ClassifyCureDisease(info);
        if (info.Archetype == MagicEffectKind.Stimpak) return ClassifyStimpak(effect, info);
        if (effect.Duration < 0) return Refuse("duration is negative");
        if (info.Archetype == MagicEffectKind.Script) return ClassifyScript(effect, info, hostile);
        if (MagicEffectArchetypes.IsStateArchetype(info.Archetype) || MagicEffectArchetypes.IsActionArchetype(info.Archetype))
            return ClassifySpecial(effect, info, hostile);
        if (info.Archetype is not (MagicEffectKind.ValueModifier or MagicEffectKind.PeakValueModifier or MagicEffectKind.Fortify or MagicEffectKind.DualValueModifier))
            return Refuse("archetype not evidenced");
        if (hostile == true) return HostilePlan(info, effect, (info.Flags & HostileFlag) != 0, (info.Flags & DetrimentalFlag) != 0);
        if ((info.Flags & HostileFlag) != 0) return Refuse("hostile or detrimental");
        if (info.Archetype == MagicEffectKind.Fortify) return ClassifyTimed(effect, info, "fortify effect has no duration");
        if (info.Archetype == MagicEffectKind.PeakValueModifier) return ClassifyTimed(effect, info, "peak modifier has no duration");
        return Recovers(effect, info) ? HeldPlan(info) : ClassifyValue(effect, info);
    }

    private static Plan ClassifySpecial(ConsumableEffect effect, MagicEffectInfo info, bool? hostile)
    {
        var isHostile = (info.Flags & HostileFlag) != 0;
        var isDetrimental = (info.Flags & DetrimentalFlag) != 0;
        var isState = MagicEffectArchetypes.IsStateArchetype(info.Archetype);
        var isAction = MagicEffectArchetypes.IsActionArchetype(info.Archetype);
        var timing = effect.Duration > 0 && !HasNoDuration(info.Flags) ? Timing.Buff : Timing.Instant;
        if (hostile == true)
            return isHostile || isDetrimental
                ? new Plan(TrackedActorValue.Untracked, null, timing, -1, Hostile: true, IsState: isState, IsAction: isAction)
                : Refuse("not hostile or detrimental");
        if (isHostile) return Refuse("hostile or detrimental");
        return new Plan(TrackedActorValue.Untracked, null, timing, isDetrimental ? -1 : 1, Hostile: isDetrimental, IsState: isState, IsAction: isAction);
    }

    private static bool Recovers(ConsumableEffect effect, MagicEffectInfo info) =>
        (info.Flags & RecoverFlag) != 0 && effect.Duration > 0 && !HasNoDuration(info.Flags) && Holdable(info);

    private static Plan HeldPlan(MagicEffectInfo info, bool hostile = false) =>
        new(info.ActorValue, null, Timing.Buff, (info.Flags & DetrimentalFlag) != 0 ? -1 : 1, Hostile: hostile,
            HeldValue: info.ActorValue == TrackedActorValue.Untracked ? info.ActorValueName : info.ActorValue.ToString());

    private static Plan ClassifyCure(MagicEffectInfo info) =>
        HostileOrDetrimental(info) ? Refuse("hostile or detrimental") : new Plan(TrackedActorValue.None, null, CuresAddiction: true);

    private static Plan ClassifyCureDisease(MagicEffectInfo info) =>
        HostileOrDetrimental(info) ? Refuse("hostile or detrimental") : new Plan(TrackedActorValue.None, null, CuresDisease: true);

    private static Plan ClassifyScript(ConsumableEffect effect, MagicEffectInfo info, bool? hostile)
    {
        var isHostile = (info.Flags & HostileFlag) != 0;
        var isDetrimental = (info.Flags & DetrimentalFlag) != 0;
        var timing = effect.Duration > 0 && !HasNoDuration(info.Flags) ? Timing.Buff : Timing.Instant;
        if (hostile == true)
            return isHostile || isDetrimental
                ? new Plan(TrackedActorValue.Untracked, null, timing, -1, Hostile: true, IsScript: true)
                : Refuse("not hostile or detrimental");
        if (isHostile) return Refuse("hostile or detrimental");
        return new Plan(TrackedActorValue.Untracked, null, timing, isDetrimental ? -1 : 1, Hostile: isDetrimental, IsScript: true);
    }

    private static Plan ClassifyStimpak(ConsumableEffect effect, MagicEffectInfo info)
    {
        if (HostileOrDetrimental(info)) return Refuse("hostile or detrimental");
        if (HasNoDuration(info.Flags)) return new Plan(TrackedActorValue.Health, null, Timing.Instant);
        return effect.Duration > 0 ? new Plan(TrackedActorValue.Health, null, Timing.Stimpak) : Refuse("stimpak effect has no duration");
    }

    private static Plan ClassifyTimed(ConsumableEffect effect, MagicEffectInfo info, string noDuration)
    {
        if (effect.Duration <= 0) return Refuse(noDuration);
        return Holdable(info) ? HeldPlan(info) : Refuse(Untracked(info.ActorValue));
    }

    private static Plan ClassifyValue(ConsumableEffect effect, MagicEffectInfo info)
    {
        var detrimental = (info.Flags & DetrimentalFlag) != 0;
        var timing = effect.Duration > 0 && !HasNoDuration(info.Flags) ? Timing.Total : Timing.Instant;
        if (info.ActorValue == TrackedActorValue.Rads) return new Plan(TrackedActorValue.Rads, null, timing, detrimental ? 1 : -1);
        if (info.ActorValue == TrackedActorValue.Fatigue) return new Plan(TrackedActorValue.Fatigue, null, timing, detrimental ? 1 : -1);
        if (IsRadResist(info.ActorValue)) return new Plan(info.ActorValue, null, timing, detrimental ? -1 : 1);
        if (info.ActorValue is TrackedActorValue.Health or TrackedActorValue.ActionPoints) return new Plan(info.ActorValue, null, timing, detrimental ? -1 : 1);
        if (info.ActorValue == TrackedActorValue.Untracked && info.ActorValueName is not null && timing == Timing.Total)
            return HeldPlan(info);
        return Refuse(Untracked(info.ActorValue));
    }

    private static Plan HostilePlan(MagicEffectInfo info, ConsumableEffect effect, bool isHostile, bool detrimental)
    {
        if (!isHostile && !detrimental) return Refuse("not hostile or detrimental");
        var hasDuration = effect.Duration > 0 && !HasNoDuration(info.Flags);
        if (info.ActorValue == TrackedActorValue.Rads) return new Plan(TrackedActorValue.Rads, null, hasDuration ? Timing.Total : Timing.Instant, 1, Hostile: true);
        if (info.ActorValue == TrackedActorValue.Fatigue) return new Plan(TrackedActorValue.Fatigue, null, hasDuration ? Timing.Total : Timing.Instant, 1, Hostile: true);
        if (info.Archetype is MagicEffectKind.PeakValueModifier or MagicEffectKind.Fortify)
            return hasDuration && Holdable(info) ? HeldPlan(info, hostile: true) : Refuse(Untracked(info.ActorValue));
        if (Recovers(effect, info)) return HeldPlan(info, hostile: true);
        if (info.ActorValue == TrackedActorValue.Health) return new Plan(TrackedActorValue.Health, null, hasDuration ? Timing.Total : Timing.Instant, -1, Hostile: true);
        if (info.ActorValue == TrackedActorValue.ActionPoints) return new Plan(TrackedActorValue.ActionPoints, null, hasDuration ? Timing.Total : Timing.Instant, -1, Hostile: true);
        if (info.ActorValue == TrackedActorValue.Untracked && info.ActorValueName is not null && hasDuration)
            return HeldPlan(info, hostile: true);
        return Refuse(Untracked(info.ActorValue));
    }

    private static string Untracked(TrackedActorValue value) =>
        value == TrackedActorValue.None ? "no actor value" : "actor value not tracked";
}
