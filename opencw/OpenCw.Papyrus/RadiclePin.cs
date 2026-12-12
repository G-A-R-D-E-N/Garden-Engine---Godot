namespace OpenCommonwealth.Services.Papyrus;

/// <summary>
/// The exact Radicle revision the Papyrus runtime is built against.
/// </summary>
// Invariant: the pin names the revision and C ABI that produced the script cache metadata; Radicle.Interop is referenced through RadicleSourceDir.
public static class RadiclePin
{
    public const string Repository = "G-A-R-D-E-N/GardenTools";
    public const string Branch = "main";
    public const string Commit = "3639e85baf3e25d0d605c7bbefdc074cbad953b3";
    public const int AbiVersion = 700676;

    public static string Describe() => $"{Repository}@{Commit[..12]} ABI {AbiVersion}";
}
