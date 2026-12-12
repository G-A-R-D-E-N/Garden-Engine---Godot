using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace OpenCommonwealth.Services.Graphics;

public enum ShaderWarmupKind
{
    Sky,
    Spatial,
}

public sealed record ShaderWarmupEntry(string ResourcePath, ShaderWarmupKind Kind);

public static class ShaderWarmupPlan
{
    public const string WorkerProgressPrefix = "WARMUP_PROGRESS ";
    public const string WorkerDonePrefix = "WARMUP_DONE ";

    public static readonly ShaderWarmupEntry[] Candidates =
    {
        new("res://shaders/fo4_terrain.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/fo4_terrain_maps.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/hlod.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/hlod_billboard.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/fo4_lit.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/fo4_effect.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/water.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/water/water_surface.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_alpha_clip.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_alpha_blend.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_double_sided.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_foliage_double_sided_wind.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/lighting/interior_portal.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_layered.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/lighting/atmosphere_sky.gdshader", ShaderWarmupKind.Sky),
    };

    public static IReadOnlyList<ShaderWarmupEntry> FilterExisting(Func<string, bool> exists)
    {
        ArgumentNullException.ThrowIfNull(exists);
        var list = new List<ShaderWarmupEntry>(Candidates.Length);
        foreach (var entry in Candidates)
        {
            if (exists(entry.ResourcePath))
                list.Add(entry);
        }
        return list;
    }

    public static string ComputeStamp(string? engineVersion, string? gpuName, string? renderingMethod, int lightingTier, int shaderCount)
    {
        var payload = string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{engineVersion ?? ""}\n{gpuName ?? ""}\n{renderingMethod ?? ""}\n{lightingTier}\n{shaderCount}\n");
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(Encoding.UTF8.GetBytes(payload), hash);
        return Convert.ToHexStringLower(hash);
    }

    public static bool NeedsWarmup(string? savedStamp, string currentStamp, bool force) =>
        force || string.IsNullOrWhiteSpace(savedStamp) || !savedStamp.AsSpan().Trim().SequenceEqual(currentStamp);

    public static string FormatWorkerProgress(int done, int total, string shaderName, long elapsedMs) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{WorkerProgressPrefix}{done} {total} {elapsedMs} {shaderName}");

    public static string FormatWorkerDone(int total, long totalMs) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{WorkerDonePrefix}{total} {totalMs}");

    public static bool TryParseWorkerProgress(string? line, out int done, out int total, out long elapsedMs, out string shaderName)
    {
        done = 0;
        total = 0;
        elapsedMs = 0;
        shaderName = string.Empty;
        if (string.IsNullOrWhiteSpace(line) || !line.StartsWith(WorkerProgressPrefix, StringComparison.Ordinal))
            return false;

        var rest = line.AsSpan(WorkerProgressPrefix.Length);
        if (!TryNextSpaceToken(ref rest, out var doneTok)
            || !TryNextSpaceToken(ref rest, out var totalTok)
            || !TryNextSpaceToken(ref rest, out var elapsedTok))
            return false;
        rest = rest.TrimStart(' ');
        if (rest.IsEmpty)
            return false;
        if (!int.TryParse(doneTok, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out done)
            || !int.TryParse(totalTok, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out total)
            || !long.TryParse(elapsedTok, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out elapsedMs))
            return false;

        shaderName = rest.Trim().ToString();
        return true;
    }

    public static bool TryParseWorkerDone(string? line, out int total, out long totalMs)
    {
        total = 0;
        totalMs = 0;
        if (string.IsNullOrWhiteSpace(line) || !line.StartsWith(WorkerDonePrefix, StringComparison.Ordinal))
            return false;

        var rest = line.AsSpan(WorkerDonePrefix.Length);
        if (!TryNextSpaceToken(ref rest, out var totalTok)
            || !TryNextSpaceToken(ref rest, out var totalMsTok))
            return false;
        return int.TryParse(totalTok, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out total)
            && long.TryParse(totalMsTok, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out totalMs);
    }

    private static bool TryNextSpaceToken(ref ReadOnlySpan<char> rest, out ReadOnlySpan<char> token)
    {
        rest = rest.TrimStart(' ');
        if (rest.IsEmpty)
        {
            token = default;
            return false;
        }
        int sep = rest.IndexOf(' ');
        if (sep < 0)
        {
            token = rest;
            rest = ReadOnlySpan<char>.Empty;
            return true;
        }
        token = rest.Slice(0, sep);
        rest = rest.Slice(sep + 1);
        return true;
    }
}
