using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.Character;

public enum PerkChartKind { Attribute, Perk }

public enum UnmetKind { Level, Attribute, Perk, Other }

public enum ChooseResult { Ok, NoPoints, Locked, AlreadyMax, Unknown }

public sealed record UnmetRequirement(UnmetKind Kind, int Needed, int Have, string Name);

public sealed record PerkRankInfo(string Description, int RequiredLevel = 0, (int Column, int Amount)? RequiredAttribute = null,
                                  IReadOnlyList<UnmetRequirement>? Unmet = null, int Cost = 1)
{
    public IReadOnlyList<UnmetRequirement> UnmetOrEmpty => Unmet ?? Array.Empty<UnmetRequirement>();
}

public sealed record PerkChartEntry(string Id, string Name, PerkChartKind Kind, int? Column, int CurrentRank, int MaxRank,
                                    IReadOnlyList<PerkRankInfo> Ranks, bool Available);

public sealed record PerkChartSnapshot(int Revision, int Level, int PerkPoints, IReadOnlyList<int> Attributes,
                                       IReadOnlyList<PerkChartEntry> Entries);

public sealed record ProgressionSnapshot(PerkChartSnapshot Chart, double XpIntoLevel, double XpForNextLevel, int? LevelCap = null)
{
    public int Revision => Chart.Revision;

    public int Level => Chart.Level;

    public int PerkPoints => Chart.PerkPoints;

    public bool IsValid => Chart.Level >= 0 && Chart.PerkPoints is >= 0 and <= ProgressionCurve.MaxPerkPoints && Chart.Attributes.Count == 7;
}

public interface IProgressionService
{
    ProgressionSnapshot Snapshot { get; }

    event Action? Changed;

    ChooseResult TryChoose(string entryId, int rank);
}

public static class ProgressionCurve
{
    public const int MaxPerkPoints = 255;

    public static int UnspentPerkPoints(int level, IReadOnlyList<int> spentByAttribute) =>
        UnspentPerkPoints(level, spentByAttribute, 0);

    public static int UnspentPerkPoints(int level, IReadOnlyList<int> spentByAttribute, int spentOnPerks)
    {
        var earned = Math.Min(MaxPerkPoints, Math.Max(1, level) - 1L);
        return (int)Math.Max(0, earned - spentByAttribute.Sum() - Math.Max(0, spentOnPerks));
    }
}

public sealed record XpCurve(int Base, int Bump, double Exponent = 1.0, double ReminderSeconds = 300.0)
{
    public const string BaseSetting = "iXPBase";
    public const string BumpSetting = "iXPBumpBase";
    public const string ExponentSetting = "fXPBumpExponent";
    public const string ReminderSetting = "iLevelUpReminderDelay";
    public const int MaxLevel = ushort.MaxValue;
    public const int KillXpPerLevel = 5;

    public static readonly XpCurve Default = new(200, 75);

    public static XpCurve Read(IRecordReader reader) => Read(reader, out _);

    public static XpCurve Read(IRecordReader reader, out bool invalidDeclared) => XpCurveReader.Read(reader, out invalidDeclared);

    public long TotalFor(int level)
    {
        var steps = Math.Clamp(level, 1, MaxLevel) - 1L;
        var exponent = double.IsFinite(Exponent) && Exponent > 0 ? Exponent : 1.0;
        if (exponent == 1.0) return Base * steps + Bump * steps * (steps - 1) / 2;
        double sum = 0;
        for (long k = 1; k < steps; k++) sum += Math.Pow(k, exponent);
        var total = Base * (double)steps + Bump * sum;
        return total >= long.MaxValue ? long.MaxValue : Math.Max(0, (long)Math.Round(total));
    }

    public int LevelAt(long xp)
    {
        int lo = 1, hi = MaxLevel;
        while (lo < hi)
        {
            var mid = lo + (hi - lo + 1) / 2;
            if (TotalFor(mid) <= xp) lo = mid;
            else hi = mid - 1;
        }
        return lo;
    }

    public double Progress(long xp, int level)
    {
        if (level >= MaxLevel) return 0;
        var from = TotalFor(level);
        var to = TotalFor(level + 1);
        return Math.Clamp((xp - from) / (double)(to - from), 0, 1);
    }

    public static long KillXp(int victimLevel) => Math.Max(victimLevel, 1) * (long)KillXpPerLevel;

    public static long? KillXpOf(int victimLevel, string? levelUnresolved) => levelUnresolved is null ? KillXp(victimLevel) : null;
}
