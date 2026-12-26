using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RadicleException = Radicle.Interop.RadicleException;
using RadicleFormLink = Radicle.Interop.RecordFormLink;
using RadicleTiming = Radicle.Interop.ClimateTiming;
using RadicleWeatherData = Radicle.Interop.Weather;

namespace OpenCommonwealth.Services.GameDataConversion;

public readonly record struct ClimateRgb(byte Red, byte Green, byte Blue);

public readonly record struct ClimateHoldWindow(byte Volatility, float Multiplier, float MinHours, float MaxHours);

public readonly record struct ClimateCloudColorGrid(IReadOnlyList<byte> Bytes, int Layers, int Times);

public static class ClimateDataPrep
{
    public const double MinTransitionHours = 1.0 / 60.0;
    public const double MaxTransitionHours = 1.0;
    public const float AbsentVolatilityMultiplier = 1f;
    public const float HoldMinHours = 1f;
    public const float HoldMaxHours = 23f;
    public const string TempSuffix = ".tmp.tres";
    public const string CacheFolder = "climates";
    public const string ManifestFileName = "worldspace.json";
    public const string PrecipitationSignature = "MNAM";

    public const int ColorTypes = 19;
    public const int TimeSlots = 8;
    public const int FogFloats = 18;
    public const int CloudLayers = 32;
    public const int DalcSpecularIndex = 6;
    public const int DalcColors = 7;
    public const int ImageSpaceGradeFields = 14;
    public const string ImageSpaceLinkSignature = "IMSP";

    public static readonly float[] NeutralImageSpaceGrade = [1f, 1f, 1f, 0f, 1f, 1f, 1f, float.NaN, float.NaN, float.NaN, float.NaN, float.NaN, float.NaN, float.NaN];

    public static readonly string[] ImageSpaceGradePaths =
    {
        "IMGS\\CinematicSaturation",
        "IMGS\\CinematicBrightness",
        "IMGS\\CinematicContrast",
        "IMGS\\TintAmount",
        "IMGS\\TintColorRed",
        "IMGS\\TintColorGreen",
        "IMGS\\TintColorBlue",
        "IMGS\\HDRBloomThreshold",
        "IMGS\\HDRBloomScale",
        "IMGS\\DOFStrength",
        "IMGS\\DOFDistance",
        "IMGS\\DOFRange",
        "IMGS\\HDREyeAdaptSpeed",
        "IMGS\\HDRTonemapE",
        "IMGS\\LUT",
    };

    public static readonly ClimateRgb MissingRgb = new(0, 0, 0);

    public static void FillNeutralImageSpaceGrades(float[] grades)
    {
        ArgumentNullException.ThrowIfNull(grades);
        for (int slot = 0; slot < TimeSlots; slot++)
            NeutralImageSpaceGrade.CopyTo(grades, slot * ImageSpaceGradeFields);
    }

    public static float TransitionHours(byte transDelta, float minHours, float maxHours) =>
        (float)(transDelta / 255.0 * (maxHours - (double)minHours) + minHours);

    public static float TransitionHours(byte transDelta) =>
        TransitionHours(transDelta, (float)MinTransitionHours, (float)MaxTransitionHours);

    public static float HoldMultiplier(float? volatilityMult) =>
        volatilityMult ?? AbsentVolatilityMultiplier;

    public static float HoldHoursFor(in ClimateHoldWindow window)
    {
        var timing = new RadicleTiming(0, 0, 0, 0, window.Volatility, 0);
        try
        {
            return timing.VolatilityHoldHours(window.Multiplier, window.MinHours, window.MaxHours);
        }
        catch (DllNotFoundException)
        {
            return ManagedVolatilityHoldHours(in window);
        }
    }

    public static float ManagedVolatilityHoldHours(in ClimateHoldWindow window)
    {
        double scaled = Math.Clamp(window.Volatility * (double)window.Multiplier, 0.0, 255.0);
        double hours = (window.MaxHours - (double)window.MinHours) * (255.0 - scaled) / 255.0 + window.MinHours;
        return float.IsFinite((float)hours) ? Math.Max(0.1f, (float)hours) : window.MaxHours;
    }

    public static float HoldMultiplierOrAbsent(Func<float?> read, Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(read);
        try
        {
            return HoldMultiplier(read());
        }
        catch (Exception ex) when (IsSkippable(ex))
        {
            log?.Invoke($"  hold multiplier unreadable, using {AbsentVolatilityMultiplier}: {ex.Message}");
            return AbsentVolatilityMultiplier;
        }
    }

    public static bool IsSkippable(Exception ex) =>
        ex is RadicleException or InvalidDataException or EndOfStreamException;

    public static bool AllWeathersFailed(int listed, int kept) => listed > 0 && kept == 0;

    public static int ListedChance(int chance, double? constantGlobal) =>
        constantGlobal is { } value && double.IsFinite(value)
            ? (int)Math.Clamp(Math.Round(value), 0.0, int.MaxValue)
            : chance;

    public static string PrecipitationId(IEnumerable<RadicleFormLink> links)
    {
        ArgumentNullException.ThrowIfNull(links);
        foreach (var link in links)
        {
            if (link is (PrecipitationSignature, 0, 0, var raw, _) && raw != 0)
                return $"{raw:X8}";
        }
        return "";
    }

    public static int FillColors(RadicleWeatherData decoded, ClimateRgb[] target)
    {
        ArgumentNullException.ThrowIfNull(decoded);
        ArgumentNullException.ThrowIfNull(target);
        int missing = 0;
        for (int type = 0; type < ColorTypes; type++)
            missing += FillColorRow(decoded, type, target);
        return missing;
    }

    private static int FillColorRow(RadicleWeatherData decoded, int type, ClimateRgb[] target)
    {
        int missing = 0;
        for (int slot = 0; slot < TimeSlots; slot++)
        {
            int index = type * TimeSlots + slot;
            if (decoded.Color(type, slot) is { } c)
            {
                target[index] = new ClimateRgb(c.Red, c.Green, c.Blue);
                continue;
            }
            target[index] = MissingRgb;
            missing++;
        }
        return missing;
    }

    public static bool FillCloudAlphas(IReadOnlyList<float> source, float[] target)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        int times = source.Count / CloudLayers;
        int copyTimes = Math.Min(times, TimeSlots);
        for (int layer = 0; layer < CloudLayers; layer++)
            CopyFloatRow(source, target, layer, times, copyTimes);
        return times >= TimeSlots;
    }

    private static void CopyFloatRow(IReadOnlyList<float> source, float[] target, int layer, int times, int copyTimes)
    {
        for (int slot = 0; slot < copyTimes; slot++)
            target[layer * TimeSlots + slot] = source[layer * times + slot];
    }

    public static bool FillCloudColors(in ClimateCloudColorGrid grid, ClimateRgb[] target, bool[]? filled = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        int copyLayers = Math.Min(grid.Layers, CloudLayers);
        int copyTimes = Math.Min(grid.Times, TimeSlots);
        for (int layer = 0; layer < copyLayers; layer++)
            CopyColorRow(in grid, layer, copyTimes, (target, filled));
        return grid.Layers >= CloudLayers
            && grid.Times >= TimeSlots
            && grid.Bytes.Count >= grid.Layers * grid.Times * 4;
    }

    private static void CopyColorRow(in ClimateCloudColorGrid grid, int layer, int copyTimes, (ClimateRgb[] Target, bool[]? Filled) output)
    {
        for (int slot = 0; slot < copyTimes; slot++)
        {
            int offset = (layer * grid.Times + slot) * 4;
            if (offset + 2 >= grid.Bytes.Count)
                continue;
            int index = layer * TimeSlots + slot;
            output.Target[index] = new ClimateRgb(grid.Bytes[offset], grid.Bytes[offset + 1], grid.Bytes[offset + 2]);
            if (output.Filled is not null) output.Filled[index] = true;
        }
    }

    public static void FillCloudLayers(RadicleWeatherData decoded, byte[] speedX, byte[] speedY, string[] textures)
    {
        ArgumentNullException.ThrowIfNull(decoded);
        for (int layer = 0; layer < CloudLayers; layer++)
        {
            speedX[layer] = decoded.CloudSpeedX is { } x && layer < x.Length ? x[layer] : (byte)0;
            speedY[layer] = decoded.CloudSpeedY is { } y && layer < y.Length ? y[layer] : (byte)0;
            textures[layer] = layer < decoded.CloudTextures.Count ? decoded.CloudTextures[layer] ?? "" : "";
        }
    }

    public static int? DisabledLayers(RadicleWeatherData decoded) =>
        decoded.DisabledCloudLayers is { } mask ? unchecked((int)mask) : null;

    public static int FillDirectionalAmbient(RadicleWeatherData decoded, ClimateRgb[] target, bool[]? filled = null)
    {
        ArgumentNullException.ThrowIfNull(decoded);
        ArgumentNullException.ThrowIfNull(target);
        int rows = Math.Min(decoded.Ambient.Count, TimeSlots);
        for (int slot = 0; slot < rows; slot++)
            CopyAmbientRow(decoded.Ambient[slot], slot, target, filled);
        return rows;
    }

    private static void CopyAmbientRow(Radicle.Interop.WeatherAmbient row, int slot, ClimateRgb[] target, bool[]? filled)
    {
        int count = Math.Min(row.Directional.Length, DalcSpecularIndex);
        for (int c = 0; c < count; c++)
        {
            var d = row.Directional[c];
            int index = slot * DalcColors + c;
            target[index] = new ClimateRgb(d.Red, d.Green, d.Blue);
            if (filled is not null) filled[index] = true;
        }
        if (row.Specular is { } specular)
        {
            int specIndex = slot * DalcColors + DalcSpecularIndex;
            target[specIndex] = new ClimateRgb(specular.Red, specular.Green, specular.Blue);
            if (filled is not null) filled[specIndex] = true;
        }
    }

    public static string DataSetAbsolutePath(string manifestDirAbs, string dirName) =>
        Path.GetFullPath(Path.Combine(manifestDirAbs, "..", "..", CacheFolder, dirName + ".tres"));

    public static string CacheRootAbsolutePath(string manifestDirAbs) =>
        Path.GetFullPath(Path.Combine(manifestDirAbs, "..", ".."));

    public static JObject? ReadManifest(string manifestDirAbs)
    {
        string manifest = Path.Combine(manifestDirAbs, ManifestFileName);
        return File.Exists(manifest) ? JObject.Parse(File.ReadAllText(manifest)) : null;
    }

    public static bool UnlinkManifest(string manifestDirAbs, string climateAbs)
    {
        if (ReadManifest(manifestDirAbs) is not { } json)
            return false;
        string link = Path.GetRelativePath(manifestDirAbs, climateAbs).Replace('\\', '/');
        if (json["climate"] is not JValue { Type: JTokenType.String } value || (string?)value != link)
            return false;
        json.Remove("climate");
        WriteManifestAtomic(manifestDirAbs, json);
        return true;
    }

    public static void WriteManifestAtomic(string manifestDirAbs, JObject json)
    {
        ArgumentNullException.ThrowIfNull(json);
        string manifest = Path.Combine(manifestDirAbs, ManifestFileName);
        Directory.CreateDirectory(manifestDirAbs);
        ProcessTemp.SweepDead(manifest);
        string tmp = ProcessTemp.PathFor(manifest);
        try
        {
            File.WriteAllText(tmp, json.ToString(Formatting.Indented));
            File.Move(tmp, manifest, overwrite: true);
        }
        finally
        {
            TryDeleteTemp(tmp);
        }
    }

    private static void TryDeleteTemp(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning($"Could not remove temporary manifest file '{path}': {ex.Message}");
        }
    }
}
