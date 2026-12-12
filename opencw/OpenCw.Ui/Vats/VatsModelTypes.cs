namespace OpenCommonwealth.Services.Ui.Vats
{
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
    double ViewHeight = 1080);

public sealed record VatsQueued(string TargetId, string PartId, int Cost);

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
    byte? GeometrySegmentIndex = null);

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
