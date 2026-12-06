namespace OpenCommonwealth.Services.Papyrus;

/// <summary>
/// The exact Radicle revision the Papyrus runtime is built against.
/// </summary>
// Invariant: the pin names the revision and C ABI that produced the script cache metadata; Radicle.Interop is referenced through RadicleSourceDir.
public static class RadiclePin
{
    public const string Repository = "G-A-R-D-E-N/GardenTools";
    public const string Branch = "main";
    public const string Commit = "1009db1e8ce53b68a102aa9829a7d7287bc6e936";
    public const int AbiVersion = 700650;

    public static string Describe() => $"{Repository}@{Commit[..12]} ABI {AbiVersion}";
}
