namespace OpenCommonwealth.Services.Papyrus;

/// <summary>
/// The exact Radicle revision the Papyrus runtime is built against.
/// </summary>
// Invariant: the pin names the revision and C ABI that produced the script cache metadata; Radicle.Interop is referenced through RadicleSourceDir.
public static class RadiclePin
{
    public const string Repository = "G-A-R-D-E-N/GardenTools";
    public const string Branch = "main";
    public const string Commit = "b07a50be476c4d4d98b89726f7e5daaaecb61323";
    public const int AbiVersion = 700831;

    public static string Describe() => $"{Repository}@{Commit[..12]} ABI {AbiVersion}";
}
