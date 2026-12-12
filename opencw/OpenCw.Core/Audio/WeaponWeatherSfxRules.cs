using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Audio;

public enum WeaponSfxCue
{
    Fire2D,
    Fire3D,
    FireFail,
    FireLoop,
    Equip,
    FastEquip,
    UnEquip,
    Reload,
}

public enum WeatherSfxCue
{
    Ambient,
    Rain,
    Snow,
    Thunder,
    Wind,
}

public static class WeaponWeatherSfxRules
{
    private static readonly string[] SpecificWeatherTokens = ["Thunder", "Rain", "Snow", "Wind"];

    private static readonly Dictionary<WeaponSfxCue, string> KnownWeaponPaths = new()
    {
        [WeaponSfxCue.Fire2D] = @"WEAP\SoundAttack2D",
        [WeaponSfxCue.Fire3D] = @"WEAP\SoundAttack",
        [WeaponSfxCue.FireFail] = @"WEAP\SoundAttackFail",
        [WeaponSfxCue.FireLoop] = @"WEAP\SoundAttackLoop",
        [WeaponSfxCue.Equip] = @"WEAP\SoundEquip",
        [WeaponSfxCue.FastEquip] = @"WEAP\SoundFastEquip",
        [WeaponSfxCue.UnEquip] = @"WEAP\SoundUnEquip",
    };

    public static IReadOnlyList<string> WeaponCuePaths(WeaponSfxCue cue, IEnumerable<string?>? schemaPaths)
    {
        if (cue == WeaponSfxCue.Reload)
            return PickReloadField(schemaPaths) is { } reload ? [reload] : Array.Empty<string>();
        return KnownWeaponPaths.TryGetValue(cue, out var path) ? [path] : Array.Empty<string>();
    }

    public static string? PickReloadField(IEnumerable<string?>? schemaPaths) =>
        PickSoundField(schemaPaths, "WEAP", "Reload");

    public static string? PickWeatherField(IEnumerable<string?>? schemaPaths, WeatherSfxCue cue) => cue switch
    {
        WeatherSfxCue.Thunder => PickSoundField(schemaPaths, "WTHR", "Thunder"),
        WeatherSfxCue.Rain => PickSoundField(schemaPaths, "WTHR", "Rain"),
        WeatherSfxCue.Snow => PickSoundField(schemaPaths, "WTHR", "Snow"),
        WeatherSfxCue.Wind => PickSoundField(schemaPaths, "WTHR", "Wind"),
        _ => PickAmbientField(schemaPaths),
    };

    public static bool IsSoundField(string? path) =>
        !string.IsNullOrWhiteSpace(path) && LeafOf(path).Contains("Sound", StringComparison.OrdinalIgnoreCase);

    private static string? PickSoundField(IEnumerable<string?>? schemaPaths, string signature, string token) =>
        Clean(schemaPaths)
            .Where(path => string.Equals(SignatureOf(path), signature, StringComparison.OrdinalIgnoreCase))
            .Where(path => IsSoundField(path) && LeafOf(path).Contains(token, StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => path.Length)
            .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();

    private static string? PickAmbientField(IEnumerable<string?>? schemaPaths) =>
        Clean(schemaPaths)
            .Where(path => string.Equals(SignatureOf(path), "WTHR", StringComparison.OrdinalIgnoreCase))
            .Where(IsSoundField)
            .OrderBy(path => SpecificWeatherTokens.Any(token => LeafOf(path).Contains(token, StringComparison.OrdinalIgnoreCase)) ? 1 : 0)
            .ThenBy(path => path.Length)
            .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();

    private static IEnumerable<string> Clean(IEnumerable<string?>? schemaPaths)
    {
        if (schemaPaths is null) return Enumerable.Empty<string>();
        return schemaPaths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path!.Trim())
            .Where(path => path.Contains('\\') && LeafOf(path).Length > 0 && SignatureOf(path).Length > 0);
    }

    private static string SignatureOf(string path)
    {
        int cut = path.IndexOf('\\');
        return cut > 0 ? path[..cut] : string.Empty;
    }

    private static string LeafOf(string path)
    {
        int cut = path.LastIndexOf('\\');
        return cut >= 0 && cut + 1 < path.Length ? path[(cut + 1)..] : path;
    }
}
