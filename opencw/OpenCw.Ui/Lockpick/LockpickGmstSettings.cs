namespace OpenCommonwealth.Services.Ui.Lockpick
{
using global::System;
using global::System.Collections.Generic;
using global::OpenCommonwealth.Services.Ui.Records;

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
    public const string NoviceSetting = "fLockpickSweetSpotNovice";
    public const string AdvancedSetting = "fLockpickSweetSpotAdvanced";
    public const string ExpertSetting = "fLockpickSweetSpotExpert";
    public const string MasterSetting = "fLockpickSweetSpotMaster";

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
            LockpickGmstRead.Float(reader, NoviceSetting, d.Novice),
            LockpickGmstRead.Float(reader, AdvancedSetting, d.Advanced),
            LockpickGmstRead.Float(reader, ExpertSetting, d.Expert),
            LockpickGmstRead.Float(reader, MasterSetting, d.Master));
    }

    public double Window(LockLevel level) => LockpickGmstRead.Bound(new Dictionary<LockLevel, double>
    {
        [LockLevel.Novice] = Novice,
        [LockLevel.Advanced] = Advanced,
        [LockLevel.Expert] = Expert,
        [LockLevel.Master] = Master,
    }.GetValueOrDefault(level, Master));
}

public sealed record LockpickBreakDamageValues
{
    public const string NoviceSetting = "fLockpickBreakDamageNovice";
    public const string AdvancedSetting = "fLockpickBreakDamageAdvanced";
    public const string ExpertSetting = "fLockpickBreakDamageExpert";
    public const string MasterSetting = "fLockpickBreakDamageMaster";

    public LockpickBreakDamageValues(double novice, double advanced, double expert, double master)
    {
        Novice = LockpickGmstRead.Bound(novice);
        Advanced = LockpickGmstRead.Bound(advanced);
        Expert = LockpickGmstRead.Bound(expert);
        Master = LockpickGmstRead.Bound(master);
    }

    public double Novice { get; }
    public double Advanced { get; }
    public double Expert { get; }
    public double Master { get; }

    public static readonly LockpickBreakDamageValues Empty = new(0, 0, 0, 0);

    public static LockpickBreakDamageValues Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var d = Empty;
        return new LockpickBreakDamageValues(
            LockpickGmstRead.Float(reader, NoviceSetting, d.Novice),
            LockpickGmstRead.Float(reader, AdvancedSetting, d.Advanced),
            LockpickGmstRead.Float(reader, ExpertSetting, d.Expert),
            LockpickGmstRead.Float(reader, MasterSetting, d.Master));
    }

    public double For(LockLevel level) => LockpickGmstRead.Bound(new Dictionary<LockLevel, double>
    {
        [LockLevel.Novice] = Novice,
        [LockLevel.Advanced] = Advanced,
        [LockLevel.Expert] = Expert,
        [LockLevel.Master] = Master,
    }.GetValueOrDefault(level, Master));
}

public sealed record LockpickBreakRates
{
    public const string ChanceSetting = "fLockpickBreakChance";

    public LockpickBreakRates(double chancePerSecond, LockpickBreakDamageValues? damage = null)
    {
        ChancePerSecond = double.IsFinite(chancePerSecond) && chancePerSecond > 0 ? chancePerSecond : 0;
        Damage = damage ?? LockpickBreakDamageValues.Empty;
    }

    public double ChancePerSecond { get; }
    public LockpickBreakDamageValues Damage { get; }

    public static readonly LockpickBreakRates Empty = new(0);

    public static LockpickBreakRates Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return new LockpickBreakRates(LockpickGmstRead.Float(reader, ChanceSetting, Empty.ChancePerSecond), LockpickBreakDamageValues.Read(reader));
    }

    public double DamageFor(LockLevel level) => Damage.For(level);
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

public sealed record LockpickGmstSettings(LockpickRewardValues Rewards, LockpickBreakRates BreakRates)
{
    public LockpickGmstSettings(LockpickSweetSpots sweetSpots, LockpickBreakRates breakRates, LockpickXpValues xp)
        : this(new LockpickRewardValues(sweetSpots, xp), breakRates)
    {
    }
    public const string SweetSpotNoviceSetting = LockpickSweetSpots.NoviceSetting;
    public const string SweetSpotAdvancedSetting = LockpickSweetSpots.AdvancedSetting;
    public const string SweetSpotExpertSetting = LockpickSweetSpots.ExpertSetting;
    public const string SweetSpotMasterSetting = LockpickSweetSpots.MasterSetting;
    public const string BreakChanceSetting = LockpickBreakRates.ChanceSetting;
    public const string BreakDamageNoviceSetting = LockpickBreakDamageValues.NoviceSetting;
    public const string BreakDamageAdvancedSetting = LockpickBreakDamageValues.AdvancedSetting;
    public const string BreakDamageExpertSetting = LockpickBreakDamageValues.ExpertSetting;
    public const string BreakDamageMasterSetting = LockpickBreakDamageValues.MasterSetting;
    public const string SkillSweetSpotBaseSetting = "fLockpickSkillSweetSpotBase";
    public const string SkillSweetSpotMultSetting = "fLockpickSkillSweetSpotMult";
    public const string XpNoviceSetting = LockpickXpValues.NoviceSetting;
    public const string XpAdvancedSetting = LockpickXpValues.AdvancedSetting;
    public const string XpExpertSetting = LockpickXpValues.ExpertSetting;
    public const string XpMasterSetting = LockpickXpValues.MasterSetting;

    public LockpickSweetSpots SweetSpots => Rewards.SweetSpots;
    public LockpickXpValues Xp => Rewards.Xp;
    public double BreakChancePerSecond => BreakRates.ChancePerSecond;

    public static readonly LockpickGmstSettings Default = new(LockpickSweetSpots.Empty, LockpickBreakRates.Empty, LockpickXpValues.Empty);

    public static LockpickGmstSettings Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var rewards = new LockpickRewardValues(LockpickSweetSpots.Read(reader), LockpickXpValues.Read(reader));
        return new LockpickGmstSettings(rewards, LockpickBreakRates.Read(reader));
    }

    public double SweetSpotWindow(LockLevel level) => SweetSpots.Window(level);

    public double BreakDamageFor(LockLevel level) => BreakRates.DamageFor(level);

    public double SkillSweetSpot(IRecordReader reader, double lockpickSkill)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var skill = double.IsFinite(lockpickSkill) ? Math.Clamp(lockpickSkill, 0, 100) : 0;
        var curve = new LockCurve(
            (float?)LockpickGmstRead.Float(reader, SkillSweetSpotBaseSetting, 0),
            (float?)LockpickGmstRead.Float(reader, SkillSweetSpotMultSetting, 0));
        return curve.Scaled(skill, 1) ?? 0;
    }

    public int XpFor(LockLevel level) => Xp.For(level);
}

public interface IPerkTierGate
{
    int LocksmithRank(string playerKey);
    int HackerRank(string playerKey);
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
}

public static class DevicePerkGates
{
    public static readonly string[] LocksmithPerks = ["Locksmith01", "Locksmith02", "Locksmith03", "Locksmith04"];
    public static readonly string[] HackerPerks = ["Hacker01", "Hacker02", "Hacker03", "Hacker04"];
    public const string LocksmithPerk = "Locksmith01";
    public const string HackerPerk = "Hacker01";

    public static int RankOf(IRecordReader reader, string[] editorIds, Func<string, int> rankOf)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(editorIds);
        ArgumentNullException.ThrowIfNull(rankOf);
        var best = 0;
        for (var i = 0; i < editorIds.Length; i++)
        {
            var key = reader.FindEditorId(editorIds[i], "PERK");
            if (key is null) continue;
            var held = rankOf(key);
            if (held > 0) best = Math.Max(best, Math.Max(i + 1, held));
        }
        return best;
    }

    public static LockpickGateDecision LockpickGate(string playerKey, LockLevel level, IRecordReader reader, IPerkTierGate perks)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(perks);
        var required = RequiredFor(level);
        var held = perks.LocksmithRank(playerKey);
        return new LockpickGateDecision(held >= required, held, required);
    }

    public static LockpickGateDecision HackingGate(string playerKey, int hackLevel, IPerkTierGate perks)
    {
        ArgumentNullException.ThrowIfNull(perks);
        var required = Math.Clamp(hackLevel, 0, 3);
        var held = perks.HackerRank(playerKey);
        return new LockpickGateDecision(held >= required, held, required);
    }

    public static int RequiredFor(LockLevel level) => new Dictionary<LockLevel, int>
    {
        [LockLevel.Novice] = 0,
        [LockLevel.Advanced] = 1,
        [LockLevel.Expert] = 2,
        [LockLevel.Master] = 3,
    }.GetValueOrDefault(level, 3);
}
}
