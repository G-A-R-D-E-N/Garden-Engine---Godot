using System.Runtime.CompilerServices;
using OpenCommonwealth.Services.Ui.Records;
using LockKind = Radicle.Interop.Native.LockKind;

namespace OpenCommonwealth.Services.Ui.Lockpick;

public sealed class LockLevelRules
{
    // Constraint: engine constant with no setting; a leveled lock is never raised above it.
    public const int LeveledCap = 99;

    public const string MaxEasySetting = "iLockLevelMaxEasy";
    public const string MaxAverageSetting = "iLockLevelMaxAverage";
    public const string MaxHardSetting = "iLockLevelMaxHard";
    public const string MaxVeryHardSetting = "iLockLevelMaxVeryHard";
    public const string MaxBarredSetting = "iLockLevelMaxBarred";
    public const string MaxChainedSetting = "iLockLevelMaxChained";
    public const string MaxTerminalSetting = "iLockLevelMaxTerminal";
    public const string MaxInaccessibleSetting = "iLockLevelMaxInaccessible";
    public const string ImpossibleSetting = "iLockLevelMaxImpossible";
    public const string LeveledMultSetting = "fLeveledLockMult";
    public const string HackLevelMultSetting = "fHackLevelMult";

    // Invariant: same order as LockKind.Novice to LockKind.Inaccessible.
    private static readonly string[] Bands =
    [
        MaxEasySetting, MaxAverageSetting, MaxHardSetting, MaxVeryHardSetting,
        MaxBarredSetting, MaxChainedSetting, MaxTerminalSetting, MaxInaccessibleSetting,
    ];

    private static readonly ConditionalWeakTable<IRecordReader, LockLevelRules> Cache = new();

    private readonly int[] _maxima;
    private readonly int? _impossible;
    private readonly float _leveledMult;
    private readonly float _hackMult;

    private LockLevelRules(int[] maxima, int? impossible, float leveledMult, float hackMult)
    {
        _maxima = maxima;
        _impossible = impossible;
        _leveledMult = leveledMult;
        _hackMult = hackMult;
    }

    public static LockLevelRules? Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (Cache.TryGetValue(reader, out var cached)) return cached;
        var maxima = new int[Bands.Length];
        for (var i = 0; i < Bands.Length; i++)
        {
            if (GmstSettings.Int(reader, Bands[i]) is not { } max) return null;
            maxima[i] = max;
        }
        var rules = new LockLevelRules(maxima, GmstSettings.Int(reader, ImpossibleSetting),
            GmstSettings.FloatOrNull(reader, LeveledMultSetting) ?? 0, GmstSettings.FloatOrNull(reader, HackLevelMultSetting) ?? 0);
        Cache.AddOrUpdate(reader, rules);
        return rules;
    }

    public LockKind Kind(int level)
    {
        for (var i = 0; i < _maxima.Length; i++)
            if (level <= _maxima[i])
                return (LockKind)((int)LockKind.Novice + i);
        return LockKind.RequiresKey;
    }

    public int Effective(int level, bool leveled, Func<int> referenceLevel)
    {
        var step = (int)_leveledMult;
        if (!leveled || step <= 0 || _impossible is not { } impossible || level == impossible) return level;
        return (int)Math.Min(LeveledCap, level + (long)step * Math.Max(1, referenceLevel()));
    }

    public int HackBonus(bool leveled, Func<int> referenceLevel) =>
        leveled && _hackMult > 0 ? (int)Math.Min(int.MaxValue / 2, _hackMult * Math.Max(1, referenceLevel())) : 0;
}
