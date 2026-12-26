namespace OpenCommonwealth.Core.Mods;

/// <summary>
/// Canonical local storage paths shared between the GardenPlay launcher and the in-game runtime.
/// </summary>
public static class SharedModPaths
{
    public const string OverridesEnvVar = "GE_MOD_COMPAT_OVERRIDES";
    public const string ProfilesEnvVar = "GE_PROFILES_FILE";

    public static string AppDataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GardenEngine");

    public static string OverridesFile
    {
        get
        {
            var env = Environment.GetEnvironmentVariable(OverridesEnvVar);
            return !string.IsNullOrWhiteSpace(env) ? env.Trim() : Path.Combine(AppDataDir, "mod_compat_overrides.json");
        }
    }

    public static string ProfilesFile
    {
        get
        {
            var env = Environment.GetEnvironmentVariable(ProfilesEnvVar);
            return !string.IsNullOrWhiteSpace(env) ? env.Trim() : Path.Combine(AppDataDir, "profiles.json");
        }
    }

    public static string VanillaPluginsTxt =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Fallout4", "plugins.txt");

    public static ModCompatibilityOverrideStore LoadOverrides() =>
        ModCompatibilityOverrideStore.Load(OverridesFile);
}
