using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Core;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Ui.Records;

public sealed record VolumetricColorPaths(string Contribution, string Red, string Green, string Blue);

public sealed record VolumetricScatteringPaths(
    string Intensity,
    string DensityContribution,
    string Density,
    string PhaseFunctionContribution,
    string PhaseFunction,
    string SamplingRepartitionRangeFactor);

public sealed record VolumetricAttenuationPaths(string Sky, string Sunlight, string Horizon);

public sealed record VolumetricLightingSet(
    string FormKey,
    string EditorId,
    string Signature,
    VolumetricColor Color,
    VolumetricScattering Scattering,
    VolumetricAttenuation Attenuation)
{
    public const string SignatureName = "VOLI";

    public static VolumetricLightingSet? Read(IRecordReader reader, string id)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentException.ThrowIfNullOrEmpty(id);
        return Read(reader, id, VolumetricLightingPaths.Discover());
    }

    public static VolumetricLightingSet? Read(IRecordReader reader, string id, VolumetricLightingPaths fields)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentException.ThrowIfNullOrEmpty(id);
        if (reader.Signature(id) != SignatureName || !fields.Ok) return null;
        return new VolumetricLightingSet(
            id,
            reader.EditorId(id) ?? string.Empty,
            SignatureName,
            ReadColor(reader, id, fields.Color),
            ReadScattering(reader, id, fields.Scattering),
            ReadAttenuation(reader, id, fields.Attenuation));
    }

    private static VolumetricColor ReadColor(IRecordReader reader, string id, VolumetricColorPaths paths) =>
        new(
            Number(reader, id, paths.Contribution) ?? 0.0,
            Number(reader, id, paths.Red) ?? 0.0,
            Number(reader, id, paths.Green) ?? 0.0,
            Number(reader, id, paths.Blue) ?? 0.0);

    private static VolumetricScattering ReadScattering(IRecordReader reader, string id, VolumetricScatteringPaths paths) =>
        new(
            Number(reader, id, paths.Intensity) ?? 0.0,
            Number(reader, id, paths.DensityContribution) ?? 0.0,
            Number(reader, id, paths.Density) ?? 0.0,
            Number(reader, id, paths.PhaseFunctionContribution) ?? 0.0,
            Number(reader, id, paths.PhaseFunction) ?? 0.0,
            Number(reader, id, paths.SamplingRepartitionRangeFactor) ?? 0.0);

    private static VolumetricAttenuation ReadAttenuation(IRecordReader reader, string id, VolumetricAttenuationPaths paths) =>
        new(
            Number(reader, id, paths.Sky) ?? 0.0,
            Number(reader, id, paths.Sunlight) ?? 0.0,
            Number(reader, id, paths.Horizon) ?? 0.0);

    public static VolumetricLightingSet? ReadForWeather(IRecordReader reader, string weatherId)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentException.ThrowIfNullOrEmpty(weatherId);
        var fields = VolumetricLightingPaths.Discover();
        var link = VolumetricLightingPaths.WethrLink();
        var set = ReadForWeather(reader, weatherId, fields, link);
        if (set != null || link == "WTHR\\VolumetricLighting") return set;
        return ReadForWeather(reader, weatherId, fields, "WTHR\\VolumetricLighting");
    }

    public static VolumetricLightingSet? ReadForWeather(IRecordReader reader, string weatherId, VolumetricLightingPaths fields, string? linkPath)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentException.ThrowIfNullOrEmpty(weatherId);
        if (reader.Signature(weatherId) != "WTHR" || string.IsNullOrEmpty(linkPath)) return null;
        foreach (var candidate in reader.FormLinks(weatherId, linkPath))
        {
            if (Read(reader, candidate, fields) is { } found) return found;
        }
        return null;
    }

    public IReadOnlyList<string> AllPaths(VolumetricLightingPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return paths.All();
    }

    public static double? Number(IRecordReader reader, string id, string path)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentException.ThrowIfNullOrEmpty(id);
        if (string.IsNullOrEmpty(path)) return null;
        try
        {
            return double.TryParse(reader.Scalar(id, path), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                && double.IsFinite(value)
                ? value
                : null;
        }
        catch (RadicleException)
        {
            return null;
        }
    }
}

public sealed record VolumetricLightingPaths
{
    public VolumetricLightingPaths(
        VolumetricColorPaths color,
        VolumetricScatteringPaths scattering,
        VolumetricAttenuationPaths attenuation)
    {
        Color = color;
        Scattering = scattering;
        Attenuation = attenuation;
    }

    public VolumetricColorPaths Color { get; init; }

    public VolumetricScatteringPaths Scattering { get; init; }

    public VolumetricAttenuationPaths Attenuation { get; init; }

    public bool Ok => Scattering.Intensity.Length > 0;

    public static VolumetricLightingPaths Discover() => VolumetricLightingPathDiscovery.Discover();

    public static string? WethrLink() => VolumetricLightingPathDiscovery.WethrLink();

    public IReadOnlyList<string> All() =>
    [
        Scattering.Intensity,
        Color.Contribution,
        Color.Red,
        Color.Green,
        Color.Blue,
        Scattering.DensityContribution,
        Scattering.Density,
        Scattering.PhaseFunctionContribution,
        Scattering.PhaseFunction,
        Scattering.SamplingRepartitionRangeFactor,
        Attenuation.Sky,
        Attenuation.Sunlight,
        Attenuation.Horizon,
    ];

    public static IReadOnlyList<string> All(VolumetricLightingPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return paths.All();
    }
}

internal static class VolumetricLightingPathDiscovery
{
    public static VolumetricLightingPaths Discover()
    {
        var entries = SchemaEntries();
        return new VolumetricLightingPaths(DiscoverColor(entries), DiscoverScattering(entries), DiscoverAttenuation(entries));
    }

    private static List<string> SchemaEntries()
    {
        try
        {
            return (RecordFieldSchemaEx.For(VolumetricLightingSet.SignatureName) ?? [])
                .Select(entry => entry.Path).ToList();
        }
        catch (Exception ex) when (ex is RadicleException or RadicleAbiMismatchException or DllNotFoundException or BadImageFormatException or InvalidOperationException)
        {
            return [];
        }
    }

    private static VolumetricColorPaths DiscoverColor(IReadOnlyList<string> entries) =>
        new(
            OrLiteral(PathFor(entries, "Custom", "Color"), "VOLI\\CustomColorContribution"),
            OrLiteral(PathForColor(entries, "Red"), "VOLI\\ColorRed"),
            OrLiteral(PathForColor(entries, "Green"), "VOLI\\ColorGreen"),
            OrLiteral(PathForColor(entries, "Blue"), "VOLI\\ColorBlue"));

    private static VolumetricScatteringPaths DiscoverScattering(IReadOnlyList<string> entries) =>
        new(
            OrLiteral(PathFor(entries, "Intensity"), "VOLI\\Intensity"),
            OrLiteral(PathFor(entries, "Density", "Contribution"), "VOLI\\DensityContribution"),
            OrLiteral(PathForValue(entries, "Density"), "VOLI\\Density"),
            OrLiteral(PathFor(entries, "Phase", "Contribution"), "VOLI\\PhaseFunctionContribution"),
            OrLiteral(PathForValue(entries, "Phase"), "VOLI\\PhaseFunction"),
            OrLiteral(PathFor(entries, "Sampling", "Repartition"), "VOLI\\SamplingRepartitionRangeFactor"));

    private static VolumetricAttenuationPaths DiscoverAttenuation(IReadOnlyList<string> entries) =>
        new(
            OrLiteral(PathFor(entries, "Sky"), "VOLI\\AttenuationSkyContribution"),
            OrLiteral(PathFor(entries, "Sunlight"), "VOLI\\AttenuationSunlightContribution"),
            OrLiteral(PathFor(entries, "Horizon"), "VOLI\\AttenuationHorizonContribution"));

    public static string? WethrLink()
    {
        try
        {
            var entries = (RecordFieldSchemaEx.For("WTHR") ?? []).ToList();
            var entry = entries.FirstOrDefault(e => e.Path.Contains("VOLI", StringComparison.OrdinalIgnoreCase)
                || e.Path.Contains("Volumetric", StringComparison.OrdinalIgnoreCase));
            return entry?.Path ?? "WTHR\\VolumetricLighting";
        }
        catch (Exception ex) when (ex is RadicleException or RadicleAbiMismatchException or DllNotFoundException or BadImageFormatException or InvalidOperationException)
        {
            return "WTHR\\VolumetricLighting";
        }
    }

    private static string OrLiteral(string discovered, string literal) =>
        string.IsNullOrEmpty(discovered) ? literal : discovered;

    private static string PathFor(IReadOnlyList<string> entries, params string[] tokens)
    {
        foreach (var path in entries)
        {
            if (tokens.All(t => path.Contains(t, StringComparison.OrdinalIgnoreCase))) return path;
        }
        return string.Empty;
    }

    private static string PathForColor(IReadOnlyList<string> entries, string channel)
    {
        foreach (var path in entries)
        {
            if (path.Contains("Color", StringComparison.OrdinalIgnoreCase)
                && path.Contains(channel, StringComparison.OrdinalIgnoreCase))
                return path;
        }
        return string.Empty;
    }

    private static string PathForValue(IReadOnlyList<string> entries, string token)
    {
        foreach (var path in entries)
        {
            if (path.Contains(token, StringComparison.OrdinalIgnoreCase)
                && !path.Contains("Contribution", StringComparison.OrdinalIgnoreCase))
                return path;
        }
        return string.Empty;
    }
}
