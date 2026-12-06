namespace OpenCommonwealth.Services.Worldspace;

// Invariant: bits are the xEdit FO4 WRLD PNAM table (bit 5 is unnamed); the same names exist as Radicle.Interop.WorldspaceParentFlags.
[Flags]
public enum WorldspaceParentFlags : ushort
{
    None = 0,
    UseLandData = 0x01,
    UseLodData = 0x02,
    UseMapData = 0x04,
    UseWaterData = 0x08,
    UseClimateData = 0x10,
    UseSkyCell = 0x40,
}

public static class WorldspaceParentFlagNames
{
    private static readonly (WorldspaceParentFlags Flag, string Name)[] Table =
    {
        (WorldspaceParentFlags.UseLandData, "Use Land Data"),
        (WorldspaceParentFlags.UseLodData, "Use LOD Data"),
        (WorldspaceParentFlags.UseMapData, "Use Map Data"),
        (WorldspaceParentFlags.UseWaterData, "Use Water Data"),
        (WorldspaceParentFlags.UseClimateData, "Use Climate Data"),
        (WorldspaceParentFlags.UseSkyCell, "Use Sky Cell"),
    };

    public static string[] Names(ushort flags) =>
        Table.Where(entry => ((WorldspaceParentFlags)flags & entry.Flag) != 0).Select(entry => entry.Name).ToArray();

    public static bool Has(ushort? flags, WorldspaceParentFlags flag) => ((WorldspaceParentFlags)(flags ?? 0) & flag) != 0;

    public static bool Has(IEnumerable<string>? names, WorldspaceParentFlags flag) =>
        names != null && Table.First(entry => entry.Flag == flag).Name is var expected
        && names.Any(name => name.Replace(" ", "").Equals(expected.Replace(" ", ""), StringComparison.OrdinalIgnoreCase));
}
