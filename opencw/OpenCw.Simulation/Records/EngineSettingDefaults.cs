namespace OpenCommonwealth.Services.Ui.Records
{
    using global::System;
    using global::System.Collections.Generic;
    using global::System.Globalization;
    using global::System.IO;
    using global::System.Linq;
    using global::OpenCommonwealth.Core;

public static class EngineSettingDefaults
{
    private const string ExeName = "Fallout4.exe";

    // Invariant: null until the game host sets it, so tests and tools read records only. Plugin records always win over it.
    // Values are long (bool and integer settings), double (float settings) or string.
    public static Func<string, object?>? Source { get; set; }

    private static Lazy<string> _language = new(ReadLanguage);

    public static string Language => _language.Value;

    private static string ReadLanguage()
    {
        try { return Fo4IniService.Instance.Language(Fo4IniPaths.UserDirectory()); }
        catch (IOException error)
        {
            GardenLog.Warn($"[EngineSettingDefaults] {error.Message}; game text loads in English");
            return "en";
        }
    }

    public static double? Number(string name) => Source?.Invoke(name) switch
    {
        long whole => whole,
        double real when double.IsFinite(real) => real,
        _ => null,
    };

    public static int? Whole(string name) =>
        Source?.Invoke(name) is long and >= int.MinValue and <= int.MaxValue and var whole ? (int)whole : null;

    public static string? Text(string name) =>
        Source?.Invoke(name) is string { Length: > 0 } text ? text : null;

    public static void UseGame(IEnumerable<string> dataRoots, Func<string, Func<string, object?>> openExe)
    {
        var exe = dataRoots.Select(root => Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))))
            .Where(game => !string.IsNullOrEmpty(game))
            .Select(game => Path.Combine(game!, ExeName))
            .FirstOrDefault(File.Exists);
        Source = exe is null ? null : Reader(exe, openExe(exe));
        _language = new(ReadLanguage);
    }

    private static Func<string, object?> Reader(string exe, Func<string, object?> exeDefaults)
    {
        var ini = new Lazy<Fo4IniDocument>(() =>
        {
            var shippedRead = Fo4IniService.Instance.TryLoad(Path.Combine(Path.GetDirectoryName(exe)!, "Fallout4_Default.ini"), out var shipped);
            var userRead = Fo4IniService.Instance.TryLoadLayered(Fo4IniPaths.DefaultDirectory(), out var user);
            if (!shippedRead || !userRead) GardenLog.Warn("[EngineSettingDefaults] an INI file could not be read; lower-priority settings are used");
            return Fo4IniDocument.Merge(new[] { shipped, user });
        });
        return name => FromIni(ini, name) ?? exeDefaults(name);
    }

    // Invariant: only "key:Section" names are INI settings; the value type follows the name prefix.
    private static object? FromIni(Lazy<Fo4IniDocument> ini, string name)
    {
        var split = name.IndexOf(':');
        if (split <= 0 || !ini.Value.TryGetString(name[(split + 1)..], name[..split], out var raw)) return null;
        if (name[0] == 's') return raw.Trim();
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number)) return null;
        return name[0] is 'b' or 'i' or 'u' ? (object)(long)number : number;
    }
}
}
