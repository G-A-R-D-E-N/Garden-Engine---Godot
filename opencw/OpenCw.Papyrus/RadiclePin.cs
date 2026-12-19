namespace OpenCommonwealth.Services.Papyrus;

/// <summary>
/// The exact Radicle revision the Papyrus runtime is built against.
/// </summary>
// Invariant: the pin names the revision and C ABI that produced the script cache metadata; Radicle.Interop is referenced through RadicleSourceDir.
public static class RadiclePin
{
    public const string Repository = "G-A-R-D-E-N/GardenTools";
    public const string Branch = "main";
    public const string Commit = "4ace0fd79db374dd209e5d4e63e9334b7e2c59e4";
    public const int AbiVersion = 700781;

    public static string Describe() => $"{Repository}@{Commit[..12]} ABI {AbiVersion}";
}
