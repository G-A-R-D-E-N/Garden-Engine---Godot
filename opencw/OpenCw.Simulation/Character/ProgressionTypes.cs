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

    public static int UnspentPerkPoints(int level, IReadOnlyList<int> spentByAttribute)
    {
        var earned = Math.Min(MaxPerkPoints, Math.Max(1, level) - 1L);
        return (int)Math.Max(0, earned - spentByAttribute.Sum());
    }
}

public sealed record XpCurve(int Base, int Bump)
{
    public const string BaseSetting = "iXPBase";
    public const string BumpSetting = "iXPBumpBase";
    public const int MaxLevel = ushort.MaxValue;
    public const int KillXpPerLevel = 5;

    public static readonly XpCurve Default = new(200, 75);

    public static XpCurve Read(IRecordReader reader)
    {
        try
        {
            var xpBase = GmstSettings.Int(reader, BaseSetting);
            var bump = GmstSettings.Int(reader, BumpSetting);
            return xpBase is > 0 && bump is >= 0 ? new XpCurve(xpBase.Value, bump.Value) : Default;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return Default; }
    }

    public long TotalFor(int level)
    {
        var steps = Math.Clamp(level, 1, MaxLevel) - 1L;
        return Base * steps + Bump * steps * (steps - 1) / 2;
    }

    public int LevelAt(long xp)
    {
        var level = 1;
        while (level < MaxLevel && TotalFor(level + 1) <= xp) level++;
        return level;
    }

    public double Progress(long xp, int level)
    {
        if (level >= MaxLevel) return 0;
        var from = TotalFor(level);
        return Math.Clamp((xp - from) / (double)(TotalFor(level + 1) - from), 0, 1);
    }

    public static long KillXp(int victimLevel) => Math.Max(victimLevel, 1) * (long)KillXpPerLevel;

    public static long? KillXpOf(int victimLevel, string? levelUnresolved) => levelUnresolved is null ? KillXp(victimLevel) : null;
}
