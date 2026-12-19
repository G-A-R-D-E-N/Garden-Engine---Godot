namespace OpenCommonwealth.Services.Ui.Terminals
{
using global::System;
using global::System.Collections.Generic;
using global::OpenCommonwealth.Core;
using global::OpenCommonwealth.Services.Ui.Records;

public sealed record TerminalWordBounds(int MaxWords, int MinWords);

public sealed record TerminalXpValues(int XpNovice, int XpAdvanced, int XpExpert, int XpMaster);

public sealed record TerminalGmstSettings(TerminalWordBounds Words, double LockoutSeconds, TerminalXpValues Xp)
{
    public TerminalGmstSettings(int maxWords, int minWords, double lockoutSeconds, int xpNovice, int xpAdvanced, int xpExpert, int xpMaster)
        : this(new TerminalWordBounds(maxWords, minWords), lockoutSeconds, new TerminalXpValues(xpNovice, xpAdvanced, xpExpert, xpMaster))
    {
    }

    public int MaxWords => Words.MaxWords;
    public int MinWords => Words.MinWords;
    public int XpNovice => Xp.XpNovice;
    public int XpAdvanced => Xp.XpAdvanced;
    public int XpExpert => Xp.XpExpert;
    public int XpMaster => Xp.XpMaster;

    public const string MaxWordsSetting = "iHackingMaxWords";
    public const string MinWordsSetting = "iHackingMinWords";
    public const string LockoutSetting = "iTerminalLockoutTime";
    public const string LockoutSection = "Gameplay";
    public const string LockoutExeSetting = LockoutSetting + ":" + LockoutSection;
    public const string XpBaseSetting = "fHackingExperienceBase";
    public const string XpNoviceMultSetting = "fDiffMultXPE";
    public const string XpAdvancedMultSetting = "fDiffMultXPN";
    public const string XpExpertMultSetting = "fDiffMultXPH";
    public const string XpMasterMultSetting = "fDiffMultXPVH";

    public static readonly TerminalGmstSettings Default = new(new TerminalWordBounds(0, 0), 0, new TerminalXpValues(0, 0, 0, 0));

    public static TerminalGmstSettings Read(IRecordReader reader, Fo4IniDocument? ini = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var d = Default;
        var words = new TerminalWordBounds(Int(reader, MaxWordsSetting, d.MaxWords), Int(reader, MinWordsSetting, d.MinWords));
        var xpBase = Float(reader, XpBaseSetting, 0);
        int Xp(string multiplier) => (int)Math.Clamp(Math.Round(xpBase * Float(reader, multiplier, 1)), 0, int.MaxValue);
        var xp = new TerminalXpValues(Xp(XpNoviceMultSetting), Xp(XpAdvancedMultSetting), Xp(XpExpertMultSetting), Xp(XpMasterMultSetting));
        return new TerminalGmstSettings(words, Lockout(reader, ini), xp);
    }

    private static double Lockout(IRecordReader reader, Fo4IniDocument? ini)
    {
        var seconds = ini is not null && ini.TryGetDouble(LockoutSection, LockoutSetting, out var user)
            ? user : reader.EngineDefault(LockoutExeSetting) ?? 0;
        return double.IsFinite(seconds) && seconds > 0 ? seconds : 0;
    }

    public int XpForLevel(int hackLevel) => Math.Max(0, new Dictionary<int, int>
    {
        [0] = XpNovice,
        [1] = XpAdvanced,
        [2] = XpExpert,
        [3] = XpMaster,
    }.GetValueOrDefault(Math.Clamp(hackLevel, 0, 3), XpMaster));

    public (int Min, int Max) WordBounds()
    {
        var max = MaxWords > 0 ? MaxWords : HackingRules.MaxWords;
        var min = MinWords > 0 ? Math.Min(MinWords, max) : Math.Min(HackingRules.MinWords, max);
        return (min, max);
    }

    private static double Float(IRecordReader reader, string editorId, double fallback) =>
        GmstSettings.Float(reader, editorId, (float)fallback);

    private static int Int(IRecordReader reader, string editorId, int fallback) =>
        GmstSettings.Int(reader, editorId) ?? fallback;
}
}
