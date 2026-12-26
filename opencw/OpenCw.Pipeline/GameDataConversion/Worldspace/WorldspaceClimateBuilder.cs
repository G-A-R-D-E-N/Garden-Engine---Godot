using System.Globalization;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OpenCommonwealth.Services.Lighting.Weather;
using Radicle.Interop;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed class CompiledClimateWeather
{
    public string FormKey { get; set; } = "";
    public string EditorId { get; set; } = "";
    public int Chance { get; set; }
    public string ChanceGlobal { get; set; } = "";
    public byte Flags { get; set; }
    public double WindSpeed { get; set; }
    public double WindDirectionDeg { get; set; }
    public double WindDirectionRangeDeg { get; set; }
    public double WindTurbulence { get; set; }
    public byte TransDelta { get; set; }
    public float TransitionHours { get; set; }
    public float HoldHours { get; set; }
    public byte PrecipitationBeginFadeIn { get; set; }
    public byte PrecipitationEndFadeOut { get; set; }
    public byte ThunderBeginFadeIn { get; set; }
    public byte ThunderEndFadeOut { get; set; }
    public byte ThunderFrequency { get; set; }
    public ClimateRgb LightningColor { get; set; }
    public string Precipitation { get; set; } = "";
    public string ThunderSound { get; set; } = "";
    public string ImageSpace { get; set; } = "";
    public string RadiationSpell { get; set; } = "";
    public ClimateRgb[] Colors { get; set; } = new ClimateRgb[ClimateDataPrep.ColorTypes * ClimateDataPrep.TimeSlots];
    public float[] FogDistances { get; set; } = new float[ClimateDataPrep.FogFloats];
    public float[] CloudAlphas { get; set; } = new float[ClimateDataPrep.CloudLayers * ClimateDataPrep.TimeSlots];
    public ClimateRgb[] CloudColors { get; set; } = new ClimateRgb[ClimateDataPrep.CloudLayers * ClimateDataPrep.TimeSlots];
    public byte[] CloudSpeedX { get; set; } = new byte[ClimateDataPrep.CloudLayers];
    public byte[] CloudSpeedY { get; set; } = new byte[ClimateDataPrep.CloudLayers];
    public string[] CloudTextures { get; set; } = new string[ClimateDataPrep.CloudLayers];
    public int? DisabledCloudLayers { get; set; }
    public ClimateRgb[] DirectionalAmbient { get; set; } = new ClimateRgb[ClimateDataPrep.TimeSlots * ClimateDataPrep.DalcColors];
    public float[] ImageSpaceGrades { get; set; } = new float[ClimateDataPrep.TimeSlots * ClimateDataPrep.ImageSpaceGradeFields];
    public string[] ImageSpaceLuts { get; set; } = new string[ClimateDataPrep.TimeSlots];
}

public sealed class CompiledWorldspaceClimate
{
    public const int CurrentFormat = 4;

    public int Format { get; set; } = CurrentFormat;
    public string Plugins { get; set; } = "";
    public string WorldspaceFormKey { get; set; } = "";
    public string WorldspaceEditorId { get; set; } = "";
    public string ClimateFormKey { get; set; } = "";
    public string ClimateEditorId { get; set; } = "";
    public float SunriseBegin { get; set; }
    public float SunriseEnd { get; set; }
    public float SunsetBegin { get; set; }
    public float SunsetEnd { get; set; }
    public byte Volatility { get; set; }
    public float HoldHours { get; set; }
    public byte MoonsAndPhaseLength { get; set; }
    public List<CompiledClimateWeather> Weathers { get; set; } = [];
}

public sealed record ClimateCompileOutcome(bool Ok, bool HasClimate, string? OutputPath, string Error)
{
    public IReadOnlyList<string> Luts { get; init; } = [];
}

public static class WorldspaceClimateBuilder
{
    public const string JsonExtension = ".climate.json";

    public static string ClimateTresAbsolutePath(string manifestDirAbs, string dirName) =>
        ClimateDataPrep.DataSetAbsolutePath(manifestDirAbs, dirName);

    public static string ClimateLinkWritten(string dirName) =>
        $"../../{ClimateDataPrep.CacheFolder}/{dirName}.tres";

    public static CompiledWorldspaceClimate? Build(
        IWorldspaceRecordDoorway doorway,
        FormKey worldspaceKey,
        out bool allWeathersFailed,
        Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(doorway);
        allWeathersFailed = false;
        if (doorway.ReadEffectiveClimate(worldspaceKey) is not { } row)
            return null;
        var climate = new CompiledWorldspaceClimate
        {
            Format = CompiledWorldspaceClimate.CurrentFormat,
            Plugins = doorway.PluginsHash,
            WorldspaceFormKey = row.WorldspaceFormKey.ToString(),
            WorldspaceEditorId = row.WorldspaceEditorId,
            ClimateFormKey = row.ClimateFormKey.ToString(),
            ClimateEditorId = row.ClimateEditorId,
        };
        ApplyTiming(climate, row.Timing);
        foreach (var entry in row.Weathers)
        {
            if (CompileEntry(doorway, row.Timing, entry, log) is { } weather)
                climate.Weathers.Add(weather);
        }
        allWeathersFailed = ClimateDataPrep.AllWeathersFailed(row.Weathers.Count, climate.Weathers.Count);
        return climate;
    }

    public static ClimateCompileOutcome CompileToDirectory(
        IWorldspaceRecordDoorway doorway,
        FormKey worldspaceKey,
        (string DirName, string ManifestDirAbs) target,
        Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(doorway);
        ArgumentException.ThrowIfNullOrWhiteSpace(target.DirName);
        ArgumentException.ThrowIfNullOrWhiteSpace(target.ManifestDirAbs);
        string tresAbs = ClimateTresAbsolutePath(target.ManifestDirAbs, target.DirName);
        CompiledWorldspaceClimate? climate;
        bool allWeathersFailed;
        try { climate = Build(doorway, worldspaceKey, out allWeathersFailed, log); }
        catch (Exception ex) when (ex is RadicleException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return new ClimateCompileOutcome(false, false, null, $"Could not build climate for {worldspaceKey}: {ex.Message}");
        }
        if (allWeathersFailed)
            return new ClimateCompileOutcome(false, false, null, $"Every weather failed for {worldspaceKey}.");
        if (climate == null)
            return HandleAbsentClimate(tresAbs, target.ManifestDirAbs, target.DirName, log);
        return WriteClimateTresAndLink(climate, tresAbs, target.ManifestDirAbs, target.DirName);
    }

    public static string FormatTres(CompiledWorldspaceClimate climate)
    {
        ArgumentNullException.ThrowIfNull(climate);
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine("[gd_resource type=\"Resource\" script_class=\"WorldspaceClimate\" load_steps=" + (climate.Weathers.Count + 3).ToString(inv) + " format=3]");
        sb.AppendLine();
        sb.AppendLine("[ext_resource type=\"Script\" path=\"res://Services/Worldspace/Weather/Core/WorldspaceClimate.cs\" id=\"1_climate\"]");
        sb.AppendLine("[ext_resource type=\"Script\" path=\"res://Services/Worldspace/Weather/Core/ClimateWeather.cs\" id=\"2_weather\"]");
        sb.AppendLine();
        var subIds = new List<string>(climate.Weathers.Count);
        for (int i = 0; i < climate.Weathers.Count; i++)
        {
            string id = $"weather_{i}";
            subIds.Add($"SubResource(\"{id}\")");
            AppendWeatherSubResource(sb, id, climate.Weathers[i], inv);
        }
        sb.AppendLine("[resource]");
        sb.AppendLine("script = ExtResource(\"1_climate\")");
        sb.AppendLine(string.Create(inv, $"Format = {climate.Format}"));
        sb.AppendLine($"Plugins = \"{Esc(climate.Plugins)}\"");
        sb.AppendLine($"WorldspaceFormKey = \"{Esc(climate.WorldspaceFormKey)}\"");
        sb.AppendLine($"WorldspaceEditorId = \"{Esc(climate.WorldspaceEditorId)}\"");
        sb.AppendLine($"ClimateFormKey = \"{Esc(climate.ClimateFormKey)}\"");
        sb.AppendLine($"ClimateEditorId = \"{Esc(climate.ClimateEditorId)}\"");
        sb.AppendLine(string.Create(inv, $"SunriseBegin = {climate.SunriseBegin:R}"));
        sb.AppendLine(string.Create(inv, $"SunriseEnd = {climate.SunriseEnd:R}"));
        sb.AppendLine(string.Create(inv, $"SunsetBegin = {climate.SunsetBegin:R}"));
        sb.AppendLine(string.Create(inv, $"SunsetEnd = {climate.SunsetEnd:R}"));
        sb.AppendLine(string.Create(inv, $"Volatility = {climate.Volatility}"));
        sb.AppendLine(string.Create(inv, $"HoldHours = {climate.HoldHours:R}"));
        sb.AppendLine(string.Create(inv, $"MoonsAndPhaseLength = {climate.MoonsAndPhaseLength}"));
        sb.AppendLine($"Weathers = Array[Resource]([{string.Join(", ", subIds)}])");
        return sb.ToString();
    }

    private static void AppendWeatherSubResource(StringBuilder sb, string id, CompiledClimateWeather w, CultureInfo inv)
    {
        sb.AppendLine($"[sub_resource type=\"Resource\" id=\"{id}\"]");
        sb.AppendLine("script = ExtResource(\"2_weather\")");
        sb.AppendLine($"FormKey = \"{Esc(w.FormKey)}\"");
        sb.AppendLine($"EditorId = \"{Esc(w.EditorId)}\"");
        sb.AppendLine(string.Create(inv, $"Chance = {w.Chance}"));
        sb.AppendLine($"ChanceGlobal = \"{Esc(w.ChanceGlobal)}\"");
        sb.AppendLine(string.Create(inv, $"TransDelta = {w.TransDelta}"));
        sb.AppendLine(string.Create(inv, $"TransitionHours = {w.TransitionHours:R}"));
        sb.AppendLine(string.Create(inv, $"HoldHours = {w.HoldHours:R}"));
        sb.AppendLine(string.Create(inv, $"WindSpeed = {w.WindSpeed:R}"));
        sb.AppendLine(string.Create(inv, $"WindDirectionDeg = {w.WindDirectionDeg:R}"));
        sb.AppendLine(string.Create(inv, $"WindDirectionRangeDeg = {w.WindDirectionRangeDeg:R}"));
        sb.AppendLine(string.Create(inv, $"WindTurbulence = {w.WindTurbulence:R}"));
        sb.AppendLine(string.Create(inv, $"Flags = {w.Flags}"));
        sb.AppendLine(string.Create(inv, $"PrecipitationBeginFadeIn = {w.PrecipitationBeginFadeIn}"));
        sb.AppendLine(string.Create(inv, $"PrecipitationEndFadeOut = {w.PrecipitationEndFadeOut}"));
        sb.AppendLine($"Precipitation = \"{Esc(w.Precipitation)}\"");
        sb.AppendLine(string.Create(inv, $"ThunderBeginFadeIn = {w.ThunderBeginFadeIn}"));
        sb.AppendLine(string.Create(inv, $"ThunderEndFadeOut = {w.ThunderEndFadeOut}"));
        sb.AppendLine(string.Create(inv, $"ThunderFrequency = {w.ThunderFrequency}"));
        sb.AppendLine(string.Create(inv, $"LightningColor = Color({w.LightningColor.Red / 255f:R}, {w.LightningColor.Green / 255f:R}, {w.LightningColor.Blue / 255f:R}, 1)"));
        sb.AppendLine($"ThunderSound = \"{Esc(w.ThunderSound)}\"");
        sb.AppendLine($"ImageSpace = \"{Esc(w.ImageSpace)}\"");
        sb.AppendLine($"RadiationSpell = \"{Esc(w.RadiationSpell)}\"");
        sb.AppendLine(string.Create(inv, $"DisabledCloudLayers = {w.DisabledCloudLayers ?? 0}"));
        AppendWeatherArrays(sb, w, inv);
        sb.AppendLine();
    }

    private static void AppendWeatherArrays(StringBuilder sb, CompiledClimateWeather w, CultureInfo inv)
    {
        sb.AppendLine($"Colors = Array[Color]([{FormatColors(w.Colors, inv)}])");
        sb.AppendLine($"FogDistances = PackedFloat32Array({string.Join(", ", w.FogDistances.Select(v => v.ToString("R", inv)))})");
        sb.AppendLine($"DirectionalAmbient = Array[Color]([{FormatColors(w.DirectionalAmbient, inv)}])");
        sb.AppendLine($"CloudTextures = PackedStringArray({string.Join(", ", w.CloudTextures.Select(t => $"\"{Esc(t ?? "")}\""))})");
        sb.AppendLine($"CloudSpeedX = PackedByteArray({string.Join(", ", w.CloudSpeedX)})");
        sb.AppendLine($"CloudSpeedY = PackedByteArray({string.Join(", ", w.CloudSpeedY)})");
        sb.AppendLine($"CloudAlphas = PackedFloat32Array({string.Join(", ", w.CloudAlphas.Select(v => v.ToString("R", inv)))})");
        sb.AppendLine($"CloudColors = Array[Color]([{FormatColors(w.CloudColors, inv)}])");
        sb.AppendLine($"ImageSpaceGrades = PackedFloat32Array({string.Join(", ", w.ImageSpaceGrades.Select(v => FormatFloat(v, inv)))})");
        sb.AppendLine($"ImageSpaceLuts = PackedStringArray({string.Join(", ", w.ImageSpaceLuts.Select(t => $"\"{Esc(t ?? "")}\""))})");
    }

    private static string FormatFloat(float value, CultureInfo inv) =>
        float.IsFinite(value) ? value.ToString("R", inv) : "nan";

    private static string FormatColors(ClimateRgb[] colors, CultureInfo inv) =>
        string.Join(", ", colors.Select(c => string.Create(inv, $"Color({c.Red / 255f:R}, {c.Green / 255f:R}, {c.Blue / 255f:R}, 1)")));

    private static string Esc(string value) => value.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private static void ApplyTiming(CompiledWorldspaceClimate climate, ClimateTiming? timing)
    {
        if (timing is null) return;
        climate.SunriseBegin = timing.SunriseBeginHours;
        climate.SunriseEnd = timing.SunriseEndHours;
        climate.SunsetBegin = timing.SunsetBeginHours;
        climate.SunsetEnd = timing.SunsetEndHours;
        climate.Volatility = timing.Volatility;
        var window = new ClimateHoldWindow(timing.Volatility, ClimateDataPrep.AbsentVolatilityMultiplier, ClimateDataPrep.HoldMinHours, ClimateDataPrep.HoldMaxHours);
        climate.HoldHours = ClimateDataPrep.HoldHoursFor(in window);
        climate.MoonsAndPhaseLength = timing.MoonsPhaseLength;
    }

    private static CompiledClimateWeather? CompileEntry(
        IWorldspaceRecordDoorway doorway,
        ClimateTiming? timing,
        (FormKey? Weather, int Chance, FormKey? Global) entry,
        Action<string>? log)
    {
        if (entry.Weather is not { } weatherKey) return null;
        try
        {
            if (doorway.ReadWeather(weatherKey) is not { } row) return null;
            var weather = BuildWeather(row, log);
            if (timing is not null)
            {
                float mult = ClimateDataPrep.HoldMultiplierOrAbsent(row.ReadVolatility, log);
                var window = new ClimateHoldWindow(timing.Volatility, mult, ClimateDataPrep.HoldMinHours, ClimateDataPrep.HoldMaxHours);
                weather.HoldHours = ClimateDataPrep.HoldHoursFor(in window);
            }
            double? constant = entry.Global is { } g ? doorway.ReadConstantGlobal(g) : null;
            weather.Chance = ClimateDataPrep.ListedChance(entry.Chance, constant);
            weather.ChanceGlobal = entry.Global?.ToString() ?? "";
            return weather;
        }
        catch (Exception ex) when (ClimateDataPrep.IsSkippable(ex))
        {
            log?.Invoke($"  skipped weather {entry.Weather}: {ex.Message}");
            return null;
        }
    }

    private static CompiledClimateWeather BuildWeather(WorldspaceWeatherRow row, Action<string>? log)
    {
        var decoded = row.Data;
        var weather = new CompiledClimateWeather { FormKey = row.FormKey.ToString(), EditorId = row.EditorId };
        int missingColors = ClimateDataPrep.FillColors(decoded, weather.Colors);
        for (int i = 0; i < Math.Min(ClimateDataPrep.FogFloats, decoded.FogDistances.Count); i++)
            weather.FogDistances[i] = decoded.FogDistances[i];
        if (decoded.Parameters is { } p) ApplyParameters(weather, p);
        weather.TransitionHours = ClimateDataPrep.TransitionHours(weather.TransDelta);
        weather.Precipitation = row.Precipitation;
        var hazards = RadstormWeatherHazard.LinksFrom(row.ThunderSoundLinks, row.ImageSpaceLinks, row.RadiationSpellLinks);
        weather.ThunderSound = hazards.ThunderSound ?? "";
        weather.ImageSpace = hazards.ImageSpace ?? "";
        weather.RadiationSpell = hazards.RadiationSpell ?? "";
        weather.ImageSpaceGrades = row.ImageSpaceGrades;
        weather.ImageSpaceLuts = row.ImageSpaceLuts;
        bool alphaOk = ClimateDataPrep.FillCloudAlphas(decoded.CloudAlphas, weather.CloudAlphas);
        var grid = new ClimateCloudColorGrid(decoded.CloudColors, decoded.CloudColorLayers, decoded.CloudColorTimes);
        bool colorOk = ClimateDataPrep.FillCloudColors(in grid, weather.CloudColors);
        ClimateDataPrep.FillCloudLayers(decoded, weather.CloudSpeedX, weather.CloudSpeedY, weather.CloudTextures);
        weather.DisabledCloudLayers = ClimateDataPrep.DisabledLayers(decoded);
        int dalcRows = ClimateDataPrep.FillDirectionalAmbient(decoded, weather.DirectionalAmbient);
        if (missingColors > 0 || dalcRows < ClimateDataPrep.TimeSlots || !alphaOk || !colorOk)
            log?.Invoke($"  weather {weather.FormKey} {weather.EditorId}: missing {missingColors} color(s), {ClimateDataPrep.TimeSlots - dalcRows} DALC row(s).");
        return weather;
    }

    private static void ApplyParameters(CompiledClimateWeather weather, WeatherParameters p)
    {
        weather.WindSpeed = p.WindSpeed / 255.0;
        weather.TransDelta = p.TransitionDelta;
        weather.PrecipitationBeginFadeIn = p.PrecipitationBegin;
        weather.PrecipitationEndFadeOut = p.PrecipitationEnd;
        weather.ThunderBeginFadeIn = p.LightningBegin;
        weather.ThunderEndFadeOut = p.LightningEnd;
        weather.ThunderFrequency = p.LightningFrequency;
        weather.Flags = p.Flags;
        weather.LightningColor = new ClimateRgb(p.LightningColor.Red, p.LightningColor.Green, p.LightningColor.Blue);
        weather.WindDirectionDeg = p.WindDirection * 360.0 / 256.0;
        weather.WindDirectionRangeDeg = p.WindDirectionRange * 180.0 / 256.0;
        if (p.WindTurbulence is { } turbulence) weather.WindTurbulence = turbulence / 255.0;
    }

    private static ClimateCompileOutcome HandleAbsentClimate(string tresAbs, string manifestDirAbs, string dirName, Action<string>? log)
    {
        try
        {
            if (File.Exists(tresAbs)) File.Delete(tresAbs);
            ClimateDataPrep.UnlinkManifest(manifestDirAbs, tresAbs);
            log?.Invoke($"No climate resolves for worldspace '{dirName}'.");
            return new ClimateCompileOutcome(true, false, null, "");
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new ClimateCompileOutcome(false, false, null, ex.Message);
        }
    }

    private static ClimateCompileOutcome WriteClimateTresAndLink(CompiledWorldspaceClimate climate, string tresAbs, string manifestDirAbs, string dirName)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(tresAbs)!);
            ProcessTemp.WriteThenMove(tresAbs, tmp => File.WriteAllText(tmp, FormatTres(climate)));
            if (ClimateDataPrep.ReadManifest(manifestDirAbs) is { } manifest)
            {
                manifest["climate"] = ClimateLinkWritten(dirName);
                ClimateDataPrep.WriteManifestAtomic(manifestDirAbs, manifest);
            }
            return new ClimateCompileOutcome(true, true, tresAbs, "")
            {
                Luts = climate.Weathers.SelectMany(w => w.ImageSpaceLuts).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            };
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new ClimateCompileOutcome(false, true, null, ex.Message);
        }
    }

    public static int BakeLuts(IReadOnlyList<string> gamePaths, string cacheRootAbs, Func<string, byte[]?>? read, Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(gamePaths);
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheRootAbs);
        if (read == null) return 0;
        int baked = 0;
        foreach (string path in gamePaths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (BakedLutRelativePath(path) is not { } rel) continue;
            string target = Path.GetFullPath(Path.Combine(cacheRootAbs, rel));
            if (!PathContainment.IsInside(cacheRootAbs, target)) continue;
            try
            {
                string key = path.Replace('\\', '/').TrimStart('/');
                if (!key.StartsWith("textures/", StringComparison.OrdinalIgnoreCase)) key = "textures/" + key;
                byte[]? bytes = BakeLutBytes(read(key));
                if (bytes == null) { log?.Invoke($"  colour LUT {path}: unreadable or not a LUT strip"); continue; }
                if (File.Exists(target) && File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                ProcessTemp.WriteThenMove(target, tmp => File.WriteAllBytes(tmp, bytes));
                baked++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or RadicleException)
            {
                log?.Invoke($"  colour LUT {path}: {ex.Message}");
            }
        }
        if (baked > 0) log?.Invoke($"  baked {baked} colour LUTs into luts/");
        return baked;
    }

    private static string? BakedLutRelativePath(string gamePath)
    {
        string rel = gamePath.Trim().Replace('\\', '/').TrimStart('/').ToLowerInvariant();
        if (rel.StartsWith("textures/", StringComparison.Ordinal)) rel = rel["textures/".Length..];
        if (rel.EndsWith(".dds", StringComparison.Ordinal)) rel = rel[..^4];
        if (rel.Length == 0 || rel.Contains("..", StringComparison.Ordinal) || rel.Contains(':')) return null;
        return $"luts/{rel}.oclut";
    }

    private static byte[]? BakeLutBytes(byte[]? dds)
    {
        if (dds == null || dds.Length == 0) return null;
        try
        {
            var door = Radicle.Interop.DdsImage.FromBytes(dds);
            int size = door.Height, width = door.Width;
            if (door.Format is not (28 or 87 or 88 or 0xF0 or 0xF1) || door.IsCubeMap || door.FaceCount != 1) return null;
            if (size < 2 || size > 255 || width != size * size) return null;
            var rgba = door.DecodePixels().Rgba;
            var bytes = new byte[7 + size * size * size * 3];
            "OCLUT1"u8.CopyTo(bytes);
            bytes[6] = (byte)size;
            for (int g = 0; g < size; g++)
                for (int x = 0; x < width; x++)
                {
                    int p = (g * width + x) * 4;
                    int i = 7 + ((x / size * size + g) * size + x % size) * 3;
                    bytes[i] = rgba[p];
                    bytes[i + 1] = rgba[p + 1];
                    bytes[i + 2] = rgba[p + 2];
                }
            return bytes;
        }
        catch (RadicleException) { return null; }
    }
}
