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

    // Optional Radicle fallback consulted only when Source is unset (e.g. tools/headless hosts with a loaded RadicleEnvironment).
    public static Func<string, object?>? RadicleFallback { get; set; }

    private static Func<string, object?>? _loaded;
    private static Func<string, object?>? _fallback;

    public static bool NeedsGame =>
        (Source is null && RadicleFallback is null)
        || (Source is not null && ReferenceEquals(Source, _fallback));

    private static int _incompleteIniReads;

    public static int IncompleteIniReads => Volatile.Read(ref _incompleteIniReads);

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

    private static object? Lookup(string name) => (Source ?? RadicleFallback)?.Invoke(name);

    public static double? Number(string name) => Lookup(name) switch
    {
        long whole => whole,
        double real when double.IsFinite(real) => real,
        _ => null,
    };

    public static int? Whole(string name) =>
        Lookup(name) is long and >= int.MinValue and <= int.MaxValue and var whole ? (int)whole : null;

    public static string? Text(string name) =>
        Lookup(name) is string { Length: > 0 } text ? text : null;

    public static void UseRadicleFallback(Radicle.Interop.RadicleEnvironment? env)
    {
        RadicleFallback = env is null ? null : name => ReadRadicleSetting(env, name);
    }

    private static object? ReadRadicleSetting(Radicle.Interop.RadicleEnvironment env, string name)
    {
        try
        {
            var setting = env.GameSettingOrEngineDefault(name);
            if (setting is null || !setting.HasData) return null;
            return setting.Kind switch
            {
                Radicle.Interop.Native.GameSettingKind.Int => (long)setting.IntValue,
                Radicle.Interop.Native.GameSettingKind.Bool => setting.BoolValue ? 1L : 0L,
                Radicle.Interop.Native.GameSettingKind.Float => double.IsFinite(setting.FloatValue) ? setting.FloatValue : null,
                Radicle.Interop.Native.GameSettingKind.String => setting.StringValue.Text,
                _ => null,
            };
        }
        catch (Radicle.Interop.RadicleException)
        {
            return null;
        }
    }

    public static void UseGame(IEnumerable<string> dataRoots, Func<string, Func<string, object?>?> openExe)
    {
        string? first = null, unreadable = null;
        Func<string, object?>? loaded = null;
        foreach (var game in dataRoots.Select(GameFolder))
        {
            if (string.IsNullOrEmpty(game)) continue;
            first ??= game;
            var exe = Path.Combine(game, ExeName);
            if (!File.Exists(exe)) continue;
            if (openExe(exe) is { } defaults)
            {
                loaded = Reader(game, defaults);
                break;
            }
            unreadable ??= game;
        }
        if (loaded is not null)
            Source = _loaded = loaded;
        else if (unreadable is null || Source is null || !ReferenceEquals(Source, _loaded))
            Source = _fallback = Reader(unreadable ?? first, _ => null);
        _language = new(ReadLanguage);
    }

    private static string? GameFolder(string dataRoot)
    {
        try { return Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataRoot))); }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException)
        {
            GardenLog.Warn($"[EngineSettingDefaults] data folder '{dataRoot}' is skipped: {error.Message}");
            return null;
        }
    }

    private static Func<string, object?> Reader(string? game, Func<string, object?> exeDefaults)
    {
        Fo4IniDocument? complete = null;
        var warned = false;
        Fo4IniDocument Ini()
        {
            if (complete is not null) return complete;
            var shipped = Fo4IniDocument.Empty;
            var shippedRead = game is null || Fo4IniService.Instance.TryLoad(Path.Combine(game, "Fallout4_Default.ini"), out shipped);
            var userRead = Fo4IniService.Instance.TryLoadLayered(Fo4IniPaths.DefaultDirectory(), out var user);
            var merged = Fo4IniDocument.Merge(new[] { shipped, user });
            if (shippedRead && userRead) return complete = merged;
            Interlocked.Increment(ref _incompleteIniReads);
            if (!warned) GardenLog.Warn("[EngineSettingDefaults] an INI file could not be read; lower-priority settings are used");
            warned = true;
            return merged;
        }
        return name => FromIni(Ini, name) ?? exeDefaults(name);
    }

    // Invariant: only "key:Section" names are INI settings; the value type follows the name prefix.
    private static object? FromIni(Func<Fo4IniDocument> ini, string name)
    {
        var split = name.IndexOf(':');
        if (split <= 0 || !ini().TryGetString(name[(split + 1)..], name[..split], out var raw)) return null;
        if (name[0] == 's') return raw.Trim();
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number)) return null;
        return name[0] is 'b' or 'i' or 'u' ? (object)(long)number : number;
    }
}
}
