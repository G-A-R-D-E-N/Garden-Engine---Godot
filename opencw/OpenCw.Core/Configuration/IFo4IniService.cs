using System;

namespace OpenCommonwealth.Core;

public interface IFo4IniService
{
    Fo4IniDocument LoadLayered(string directory);
    Fo4IniDocument LoadLayered(string directory, string? gardenPrefsPath);
    bool TryLoadLayered(string directory, out Fo4IniDocument document);
    bool TryLoadLayered(string directory, string? gardenPrefsPath, out Fo4IniDocument document);
    Fo4IniDocument Load(string path);
    bool TryLoad(string path, out Fo4IniDocument document);
    void Save(string path, Fo4IniDocument document);
    Fo4IniDocument SaveSetting(string prefsPath, string section, string key, string value);
    (string Ini, string Custom, string Prefs) ResolveLayerPaths(string directory);
}

public sealed class Fo4IniPaths
{
    public const string IniFileName = "Fallout4.ini";
    public const string CustomFileName = "Fallout4Custom.ini";
    public const string PrefsFileName = "Fallout4Prefs.ini";
    public const string DirectoryVariable = "GE_FO4_INI_DIR";
    public const string PrefsVariable = "GE_FO4_PREFS";
    public const string GardenPrefsVariable = "GE_GARDEN_PREFS";
    public const string GardenPrefsFileName = "GardenEnginePrefs.ini";

    private Fo4IniPaths(string ini, string custom, string prefs) => (Ini, Custom, Prefs) = (ini, custom, prefs);

    public string Ini { get; }
    public string Custom { get; }
    public string Prefs { get; }

    public string[] OrderedLowToHigh => OrderedLowToHighFor(ResolveWritePrefsPath(null));

    public string WriteTarget => ResolveWritePrefsPath(null) ?? Prefs;

    // Invariant: the engine's main setting collection reads these two, low to high; it never reads Fallout4Prefs.ini.
    public string[] MainCollection => new[] { Ini, Custom };

    public string[] OrderedLowToHighFor(string? gardenPrefsPath)
    {
        var garden = string.IsNullOrWhiteSpace(gardenPrefsPath) ? null : gardenPrefsPath;
        return garden is not null && !string.Equals(garden, Prefs, StringComparison.OrdinalIgnoreCase) ? new[] { Ini, Custom, Prefs, garden } : new[] { Ini, Custom, Prefs };
    }

    public static Fo4IniPaths InDirectory(string directory)
    {
        ArgumentNullException.ThrowIfNull(directory);
        return new Fo4IniPaths(
            Join(directory, IniFileName),
            Join(directory, CustomFileName),
            Join(directory, PrefsFileName));
    }

    public static string DefaultDirectory() => UserDirectory() ?? ".";

    public static string? UserDirectory()
    {
        var overridden = Environment.GetEnvironmentVariable(DirectoryVariable);
        if (!string.IsNullOrWhiteSpace(overridden)) return overridden;
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return string.IsNullOrEmpty(documents) ? null : System.IO.Path.Combine(documents, "My Games", "Fallout4");
    }

    public static string? DefaultPrefsPath()
    {
        var overridden = Environment.GetEnvironmentVariable(PrefsVariable);
        if (!string.IsNullOrWhiteSpace(overridden)) return overridden;
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return string.IsNullOrEmpty(documents) ? null : InDirectory(System.IO.Path.Combine(documents, "My Games", "Fallout4")).Prefs;
    }

    public static string? GardenPrefsPath()
    {
        var overridden = Environment.GetEnvironmentVariable(GardenPrefsVariable);
        if (!string.IsNullOrWhiteSpace(overridden)) return overridden;
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(appData)) return null;
        return System.IO.Path.Combine(appData, "GardenEngine", GardenPrefsFileName);
    }

    public static string? ResolveWritePrefsPath(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath)) return explicitPath;
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PrefsVariable))) return DefaultPrefsPath();
        return GardenPrefsPath();
    }

    public static bool IsExplicitPrefsPath(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath)) return true;
        return !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PrefsVariable));
    }

    private static string Join(string left, string right) => System.IO.Path.Combine(left, right);
}
