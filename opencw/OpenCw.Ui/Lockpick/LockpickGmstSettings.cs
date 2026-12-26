namespace OpenCommonwealth.Services.Ui.Lockpick
{
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;
using global::OpenCommonwealth.Services.Ui.Records;
using global::OpenCommonwealth.Services.Ui.Trade;

internal static class LockpickGmstRead
{
    public static double Float(IRecordReader reader, string editorId, double fallback) =>
        GmstSettings.Float(reader, editorId, (float)fallback);

    public static int Whole(IRecordReader reader, string editorId, int fallback) =>
        (int)Math.Round(Float(reader, editorId, fallback));

    public static double Bound(double value) => double.IsFinite(value) && value > 0 ? value : 0;
}

public sealed record LockpickSweetSpots
{
    public const string NoviceSetting = "fSweetSpotEasy";
    public const string AdvancedSetting = "fSweetSpotAverage";
    public const string ExpertSetting = "fSweetSpotHard";
    public const string MasterSetting = "fSweetSpotVeryHard";
    public const string LegacyNoviceSetting = "fLockpickSweetSpotNovice";
    public const string LegacyAdvancedSetting = "fLockpickSweetSpotAdvanced";
    public const string LegacyExpertSetting = "fLockpickSweetSpotExpert";
    public const string LegacyMasterSetting = "fLockpickSweetSpotMaster";

    public LockpickSweetSpots(double novice, double advanced, double expert, double master)
    {
        Novice = novice;
        Advanced = advanced;
        Expert = expert;
        Master = master;
    }

    public double Novice { get; }
    public double Advanced { get; }
    public double Expert { get; }
    public double Master { get; }

    public static readonly LockpickSweetSpots Empty = new(0, 0, 0, 0);

    public static LockpickSweetSpots Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var d = Empty;
        return new LockpickSweetSpots(
            ReadSetting(reader, NoviceSetting, LegacyNoviceSetting, d.Novice),
            ReadSetting(reader, AdvancedSetting, LegacyAdvancedSetting, d.Advanced),
            ReadSetting(reader, ExpertSetting, LegacyExpertSetting, d.Expert),
            ReadSetting(reader, MasterSetting, LegacyMasterSetting, d.Master));
    }

    private static double ReadSetting(IRecordReader reader, string primary, string legacy, double fallback)
    {
        var current = GmstSettings.FloatOrNull(reader, primary);
        if (current is { } value && float.IsFinite(value))
            return value;
        return LockpickGmstRead.Float(reader, legacy, fallback);
    }

    public double Window(LockLevel level) => LockpickGmstRead.Bound(new Dictionary<LockLevel, double>
    {
        [LockLevel.Novice] = Novice,
        [LockLevel.Advanced] = Advanced,
        [LockLevel.Expert] = Expert,
        [LockLevel.Master] = Master,
    }.GetValueOrDefault(level, Master));
}

public sealed record LockpickXpValues
{
    public const string NoviceSetting = "fLockpickXPRewardEasy";
    public const string AdvancedSetting = "fLockpickXPRewardAverage";
    public const string ExpertSetting = "fLockpickXPRewardHard";
    public const string MasterSetting = "fLockpickXPRewardVeryHard";

    public LockpickXpValues(int novice, int advanced, int expert, int master)
    {
        Novice = novice;
        Advanced = advanced;
        Expert = expert;
        Master = master;
    }

    public int Novice { get; }
    public int Advanced { get; }
    public int Expert { get; }
    public int Master { get; }

    public static readonly LockpickXpValues Empty = new(0, 0, 0, 0);

    public static LockpickXpValues Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var d = Empty;
        return new LockpickXpValues(
            LockpickGmstRead.Whole(reader, NoviceSetting, d.Novice),
            LockpickGmstRead.Whole(reader, AdvancedSetting, d.Advanced),
            LockpickGmstRead.Whole(reader, ExpertSetting, d.Expert),
            LockpickGmstRead.Whole(reader, MasterSetting, d.Master));
    }

    public int For(LockLevel level) => Math.Max(0, new Dictionary<LockLevel, int>
    {
        [LockLevel.Novice] = Novice,
        [LockLevel.Advanced] = Advanced,
        [LockLevel.Expert] = Expert,
        [LockLevel.Master] = Master,
    }.GetValueOrDefault(level, Master));
}

public sealed record LockpickRewardValues(LockpickSweetSpots SweetSpots, LockpickXpValues Xp);

public sealed record LockpickGmstSettings(LockpickRewardValues Rewards)
{
    public const string SweetSpotNoviceSetting = LockpickSweetSpots.NoviceSetting;
    public const string SweetSpotAdvancedSetting = LockpickSweetSpots.AdvancedSetting;
    public const string SweetSpotExpertSetting = LockpickSweetSpots.ExpertSetting;
    public const string SweetSpotMasterSetting = LockpickSweetSpots.MasterSetting;
    public const string SkillSweetSpotBaseSetting = "fLockpickSkillSweetSpotBase";
    public const string SkillSweetSpotMultSetting = "fLockpickSkillSweetSpotMult";
    public const string BrokenPicksMultSetting = "fLockpickBrokenPicksMult";
    public const string XpNoviceSetting = LockpickXpValues.NoviceSetting;
    public const string XpAdvancedSetting = LockpickXpValues.AdvancedSetting;
    public const string XpExpertSetting = LockpickXpValues.ExpertSetting;
    public const string XpMasterSetting = LockpickXpValues.MasterSetting;

    public LockpickSweetSpots SweetSpots => Rewards.SweetSpots;
    public LockpickXpValues Xp => Rewards.Xp;

    public static readonly LockpickGmstSettings Default = new(new LockpickRewardValues(LockpickSweetSpots.Empty, LockpickXpValues.Empty));

    public static LockpickGmstSettings Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return new LockpickGmstSettings(new LockpickRewardValues(LockpickSweetSpots.Read(reader), LockpickXpValues.Read(reader)));
    }

    public double SweetSpotWindow(LockLevel level) => SweetSpots.Window(level);

    public double SkillSweetSpot(IRecordReader reader, double lockpickSkill)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var skill = double.IsFinite(lockpickSkill) ? Math.Clamp(lockpickSkill, 0, 100) : 0;
        var curve = new LockCurve(
            (float?)LockpickGmstRead.Float(reader, SkillSweetSpotBaseSetting, 0),
            (float?)LockpickGmstRead.Float(reader, SkillSweetSpotMultSetting, 0));
        return curve.Scaled(skill, 1) ?? 0;
    }

    public double BrokenPinSweetSpotBonus(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return LockpickGmstRead.Bound(LockpickGmstRead.Float(reader, BrokenPicksMultSetting, 0));
    }

    public int XpFor(LockLevel level) => Xp.For(level);
}

public interface IPerkTierGate
{
    double LockpickReach(string playerKey);
    double HackingReach(string playerKey);
    bool EvidenceComplete(string playerKey, byte entry) => true;
}

public sealed class UnrestrictedPerkTiers : IPerkTierGate
{
    public static readonly UnrestrictedPerkTiers Instance = new();

    public double LockpickReach(string playerKey) => DevicePerkGates.HighestLevel;

    public double HackingReach(string playerKey) => DevicePerkGates.HighestLevel;
}

internal sealed class ChainExpandedPerks : IBarterPerkSource
{
    private readonly IBarterPerkSource _inner;
    private readonly HeldPerk[] _held;
    private readonly global::OpenCommonwealth.Services.Ui.Workbench.IRecipeFacts? _facts;

    public ChainExpandedPerks(IBarterPerkSource inner, HeldPerk[] held)
    {
        _inner = inner;
        _held = held;
        var keys = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var perk in inner.Held(BarterActor.Player).Concat(held)) keys[RecordKey.Format(perk.Perk)] = perk.Rank;
        _facts = inner.Facts(BarterActor.Player) is { } facts ? new global::OpenCommonwealth.Services.Ui.Workbench.HeldPerkFacts(facts, keys) : null;
    }

    public long ReadFailures => _inner.ReadFailures;

    public IReadOnlyList<HeldPerk> Held(BarterActor actor) => actor == BarterActor.Player ? _held : _inner.Held(actor);

    public global::Radicle.Interop.PerkEntryPointsRecord? EntryPoints(global::Radicle.Interop.FormKey perk) => _inner.EntryPoints(perk);

    public global::OpenCommonwealth.Services.Ui.Workbench.IRecipeFacts? Facts(BarterActor actor) => actor == BarterActor.Player ? _facts : _inner.Facts(actor);
}

public sealed class EntryPointPerkTiers : IPerkTierGate
{
    private static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<IRecordReader, Dictionary<string, string>> LinkCache = new();
    private readonly IBarterPerkSource? _perks;
    private readonly IRecordReader? _chains;
    private readonly long _failures;
    private readonly HashSet<byte> _skipped = new();
    private Dictionary<string, string>? _previous;
    private IBarterPerkSource? _view;
    private bool _chainUnread;

    public EntryPointPerkTiers(IBarterPerkSource? perks, IRecordReader? chains = null)
    {
        _perks = perks;
        _chains = chains;
        _failures = perks?.ReadFailures ?? 0;
    }

    public bool EvidenceComplete(string playerKey, byte entry) => !_skipped.Contains(entry) && !_chainUnread && (_perks?.ReadFailures ?? 0) == _failures;

    public double LockpickReach(string playerKey) => Reach(PlayerPerkValues.PlayerGateLockpick);

    public double HackingReach(string playerKey) => Reach(PlayerPerkValues.PlayerGateHacking);

    public int LockpickRanks()
    {
        if (_perks is null) return 0;
        var carriers = 0;
        var rank = 0;
        foreach (var held in View()!.Held(BarterActor.Player))
        {
            if (held.Rank <= 0 || !CarriesLockpickGate(held)) continue;
            carriers++;
            rank = Math.Max(rank, Math.Max(held.Rank, ChainPosition(held.Perk)));
        }
        return Math.Max(rank, carriers);
    }

    private double Reach(byte entry)
    {
        var evaluation = PlayerPerkValues.Evaluate(View(), entry, DevicePerkGates.NoReach);
        if (evaluation.Undecided + evaluation.Unsupported > 0) _skipped.Add(entry);
        else _skipped.Remove(entry);
        return evaluation.Value;
    }

    private IBarterPerkSource? View()
    {
        if (_view is not null || _perks is null || _chains is null) return _view ??= _perks;
        var failures = _chains.FailureCount;
        _view = new ChainExpandedPerks(_perks, BarterPerks.ChainHeld(_perks, _chains));
        _chainUnread = _chains.FailureCount != failures;
        return _view;
    }

    private bool CarriesLockpickGate(HeldPerk held) =>
        _perks!.EntryPoints(held.Perk)?.Effects?.Any(effect =>
            effect.EntryPoint == PlayerPerkValues.PlayerGateLockpick && effect.Rank == held.Rank - 1) == true;

    private int ChainPosition(global::Radicle.Interop.FormKey perk)
    {
        if (_chains is null) return 0;
        var previous = _previous ??= PreviousLinks(_chains);
        var key = RecordKey.Format(perk);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { key };
        var position = 1;
        while (position < global::OpenCommonwealth.Services.Ui.PipBoy.RecordPlayerStatusSource.MaxPerkRanks && previous.TryGetValue(key, out var before) && seen.Add(before))
        {
            key = before;
            position++;
        }
        return position;
    }

    private static Dictionary<string, string> PreviousLinks(IRecordReader reader)
    {
        if (LinkCache.TryGetValue(reader, out var cached)) return cached;
        var failures = reader.FailureCount;
        var links = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in reader.Winners("PERK"))
            if (RecordKey.TryParse(reader.Scalar(id, global::OpenCommonwealth.Services.Ui.Character.RadiclePerkCatalog.NextPerkPath), out var plugin, out var local) && local != 0)
                links.TryAdd(RecordKey.Format(plugin, local), id);
        if (reader.FailureCount == failures) LinkCache.AddOrUpdate(reader, links);
        return links;
    }
}

public sealed record LockpickGateDecision
{
    public LockpickGateDecision(bool allowed, int failRank, int requiredRank)
    {
        Allowed = allowed;
        FailRank = failRank;
        RequiredRank = requiredRank;
    }

    public bool Allowed { get; }
    public int FailRank { get; }
    public int RequiredRank { get; }
    public bool Incomplete { get; init; }
}

public static class DevicePerkGates
{
    // Constraint: the engine starts the player-gate entry point at -1 (180-lockpicking.md claim 9) and allows a level when level <= result; the lowest level is never gated here because the player-base perk that supplies it is not in the held set.
    public const double NoReach = -1;
    public const int LowestLevel = 0;
    public const int HighestLevel = 3;

    public static int Held(double reach) =>
        double.IsFinite(reach) ? (int)Math.Clamp(Math.Floor(reach), LowestLevel, HighestLevel) : LowestLevel;

    public static LockpickGateDecision LockpickGate(string playerKey, LockLevel level, IPerkTierGate perks)
    {
        ArgumentNullException.ThrowIfNull(perks);
        return Decide(RequiredFor(level), perks.LockpickReach(playerKey), perks, playerKey, PlayerPerkValues.PlayerGateLockpick);
    }

    public static LockpickGateDecision HackingGate(string playerKey, int hackLevel, IPerkTierGate perks)
    {
        ArgumentNullException.ThrowIfNull(perks);
        return Decide(Math.Clamp(hackLevel, LowestLevel, HighestLevel), perks.HackingReach(playerKey), perks, playerKey, PlayerPerkValues.PlayerGateHacking);
    }

    public static int RequiredFor(LockLevel level) => Math.Clamp((int)level, LowestLevel, HighestLevel);

    private static LockpickGateDecision Decide(int required, double reach, IPerkTierGate perks, string playerKey, byte entry)
    {
        var held = Held(reach);
        if (required <= LowestLevel) return new LockpickGateDecision(true, held, required);
        var complete = perks.EvidenceComplete(playerKey, entry);
        return new LockpickGateDecision(complete && held >= required, held, required) { Incomplete = !complete };
    }
}
}
