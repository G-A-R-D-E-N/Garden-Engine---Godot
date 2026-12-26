namespace OpenCommonwealth.Services.Ui.Vats
{
using global::System.Globalization;
using global::OpenCommonwealth.Core;
using global::OpenCommonwealth.Services.Combat;
using global::OpenCommonwealth.Services.Ui.Records;

public readonly record struct VatsPoint(double X, double Y);

public sealed record VatsPart(
    string Id,
    string Name,
    int HitChance,
    double Health,
    bool Crippled,
    int ApCost,
    VatsPoint? Screen = null);

public sealed record VatsResistance(string Label, string Value, bool Immune = false);

public sealed record VatsTarget(
    string Id,
    string Name,
    int Level,
    double Health,
    bool Alive,
    IReadOnlyList<VatsResistance> Resistances,
    IReadOnlyList<VatsPart> Parts);

public sealed record VatsSnapshot(
    IReadOnlyList<VatsTarget> Targets,
    int ActionPoints,
    int MaxActionPoints,
    double Critical,
    bool CriticalReady,
    bool StillValid,
    double ViewWidth = 1920,
    double ViewHeight = 1080,
    VatsMagazine? Magazine = null,
    int MaxChance = VatsMenuModel.DefaultMaxChance);

public sealed record VatsBurstSettings(int AutoShots = 1, int AutoMeleeHits = 1)
{
    public const string Section = "VATS";
    public const string AutoShotsSetting = "uVATSNumAutoShots";
    public const string AutoMeleeHitsSetting = "uVATSNumAutoMeleeHits";

    public static VatsBurstSettings Read(Fo4IniDocument ini, Func<string, double?> engineDefault) =>
        new(Count(ini, engineDefault, AutoShotsSetting), Count(ini, engineDefault, AutoMeleeHitsSetting));

    public int Rounds(WeaponInfo weapon) => !weapon.Automatic ? 1 : weapon.Kind == WeaponKind.Melee ? AutoMeleeHits : AutoShots;

    private static int Count(Fo4IniDocument ini, Func<string, double?> engineDefault, string key) =>
        (ini.TryGetDouble(Section, key, out var user) ? user : engineDefault(key + ":" + Section)) is >= 1 and <= int.MaxValue and { } value ? (int)value : 1;
}

public sealed record VatsPlayerDamage(double Menu = 1, double Playback = 1)
{
    public const string MenuSetting = "fVATSPlayerMenuDamageMult";
    public const string PlaybackSetting = "fVATSPlayerDamageMult";

    public static VatsPlayerDamage Read(IRecordReader reader, Func<string, double?> engineDefault) =>
        new(Multiplier(reader, engineDefault, MenuSetting), Multiplier(reader, engineDefault, PlaybackSetting));

    private static double Multiplier(IRecordReader reader, Func<string, double?> engineDefault, string name)
    {
        double value = GmstSettings.Float(reader, name, (float)(engineDefault(name) ?? 1));
        return double.IsFinite(value) && value >= 0 ? value : 1;
    }
}

public sealed record VatsMagazine(int Clip, int Capacity, int Reserve, int ReloadActionPoints, int RoundsPerShot = 1)
{
    private const string ReloadCostSetting = "fActionPointsReload";

    public int ShotCost(int cost, int queuedBefore)
    {
        var rounds = Math.Min((long)Clip + Reserve - (long)queuedBefore * RoundsPerShot, RoundsPerShot);
        return rounds > 0 && rounds < RoundsPerShot ? (int)Math.Round(cost * (double)rounds / RoundsPerShot, MidpointRounding.AwayFromZero) : cost;
    }

    public int ReloadCost(int shots)
    {
        var beyondClip = (int)Math.Min((long)shots * RoundsPerShot - Clip, Reserve);
        return beyondClip > 0 && Capacity > 0 ? (beyondClip + Capacity - 1) / Capacity * ReloadActionPoints : 0;
    }

    public static int? ReadReloadActionPoints(IRecordReader reader, Func<string, double?> engineDefault)
    {
        var id = reader.FindEditorId(ReloadCostSetting, GmstSettings.Signature);
        var recorded = id is not null && double.TryParse(reader.Scalar(id, GmstSettings.FloatPath), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : (double?)null;
        return (recorded ?? engineDefault(ReloadCostSetting)) is { } cost && double.IsFinite(cost) && cost >= 0 ? (int)cost : null;
    }
}

public sealed record VatsQueued(string TargetId, string PartId, int Cost, int? Chance = null);

public readonly record struct VatsPick(string Id, bool Alive)
{
    internal static string? Pick(string? preferredId, IEnumerable<VatsPick> candidates)
    {
        if (preferredId is null) return null;
        foreach (var c in candidates)
            if (c.Alive && c.Id == preferredId) return c.Id;
        return null;
    }
}

[Flags]
public enum VatsPartFlags : byte
{
    None = 0,
    Severable = 1 << 0,
    HitReaction = 1 << 1,
    HitReactionDefault = 1 << 2,
    Explodable = 1 << 3,
    CutMeatCapSever = 1 << 4,
    OnCripple = 1 << 5,
    ExplodableAbsoluteChance = 1 << 6,
    ShowCrippleGeometry = 1 << 7,
}

/* Constraint: GeometrySegmentIndex is the BPTD BPND byte naming the NIF top-level segment this part owns; null when the source did not read it. */
public sealed record VatsBodyPartData(string? Name, string? Node, string? Target, byte PartType, float DamageMult, byte Flags, byte HealthPercent, byte ToHitChance,
    byte? GeometrySegmentIndex = null, byte ExplodableChance = 0, byte DismemberChance = 0, string? ActorValue = null,
    byte NonLethalDismembermentChance = 0, OpenCommonwealth.Services.Combat.BodyPartGoreData? Gore = null);

public sealed record VatsBodyPart(string Name, string Target, string? Node, byte PartType, int BaseHitChance, float DamageMult, int HealthPercent, VatsPartFlags Flags,
    byte? GeometrySegmentIndex = null)
{
    public bool Severable => Flags.HasFlag(VatsPartFlags.Severable);

    public bool Explodable => Flags.HasFlag(VatsPartFlags.Explodable);

    public bool ExplodableAbsoluteChance => Flags.HasFlag(VatsPartFlags.ExplodableAbsoluteChance);

    public bool OnCripple => Flags.HasFlag(VatsPartFlags.OnCripple);
}

public enum VatsPhase
{
    Targeting,
    Playback,
    Closed,
}

public enum VatsOutcome
{
    Cancelled,
    Executed,
    Aborted,
    Interrupted,
}

public enum VatsCommand
{
    PartUp,
    PartDown,
    Queue,
    CycleNext,
    CyclePrevious,
    Return,
    Accept,
    Critical,
}
}
