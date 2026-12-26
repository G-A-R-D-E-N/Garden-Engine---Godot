using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Compression;

public enum TextureCompressionMode : byte
{
    BlockCompressedRdo = 0,
    NeuralNtc2 = 1,
}

public enum TextureCompressionPreset : byte
{
    Balanced = 0,
    HighQuality = 1,
    Compact = 2,
    Fast = 3,
    NeuralHq = 4,
    NeuralLite = 5,
}

public readonly record struct TextureCompressionPresetSpec(
    TextureCompressionPreset Preset,
    TextureCompressionMode Mode,
    string DisplayName,
    int RdoQualityLevel,
    bool UsePlanarBcn,
    int ZstdLevel,
    int AlbedoDivisor,
    int NormalDivisor,
    int RmosDivisor,
    int HeightDivisor,
    int CodebookSize);

public static class TextureCompressionPresets
{
    public const TextureCompressionPreset Default = TextureCompressionPreset.Balanced;

    public static TextureCompressionPresetSpec GetSpec(TextureCompressionPreset preset)
    {
        return preset switch
        {
            TextureCompressionPreset.Balanced => new TextureCompressionPresetSpec(
                TextureCompressionPreset.Balanced,
                TextureCompressionMode.BlockCompressedRdo,
                "Balanced",
                RdoQualityLevel: 2,
                UsePlanarBcn: true,
                ZstdLevel: 12,
                AlbedoDivisor: 1,
                NormalDivisor: 1,
                RmosDivisor: 2,
                HeightDivisor: 2,
                CodebookSize: 48),
            TextureCompressionPreset.HighQuality => new TextureCompressionPresetSpec(
                TextureCompressionPreset.HighQuality,
                TextureCompressionMode.BlockCompressedRdo,
                "High Quality",
                RdoQualityLevel: 1,
                UsePlanarBcn: true,
                ZstdLevel: 12,
                AlbedoDivisor: 1,
                NormalDivisor: 1,
                RmosDivisor: 2,
                HeightDivisor: 2,
                CodebookSize: 48),
            TextureCompressionPreset.Compact => new TextureCompressionPresetSpec(
                TextureCompressionPreset.Compact,
                TextureCompressionMode.BlockCompressedRdo,
                "Compact",
                RdoQualityLevel: 3,
                UsePlanarBcn: true,
                ZstdLevel: 12,
                AlbedoDivisor: 1,
                NormalDivisor: 1,
                RmosDivisor: 2,
                HeightDivisor: 2,
                CodebookSize: 48),
            TextureCompressionPreset.Fast => new TextureCompressionPresetSpec(
                TextureCompressionPreset.Fast,
                TextureCompressionMode.BlockCompressedRdo,
                "Fast",
                RdoQualityLevel: 0,
                UsePlanarBcn: true,
                ZstdLevel: 6,
                AlbedoDivisor: 1,
                NormalDivisor: 1,
                RmosDivisor: 2,
                HeightDivisor: 2,
                CodebookSize: 0),
            TextureCompressionPreset.NeuralHq => new TextureCompressionPresetSpec(
                TextureCompressionPreset.NeuralHq,
                TextureCompressionMode.NeuralNtc2,
                "Neural HQ",
                RdoQualityLevel: 0,
                UsePlanarBcn: false,
                ZstdLevel: 19,
                AlbedoDivisor: 1,
                NormalDivisor: 1,
                RmosDivisor: 1,
                HeightDivisor: 1,
                CodebookSize: 0),
            TextureCompressionPreset.NeuralLite => new TextureCompressionPresetSpec(
                TextureCompressionPreset.NeuralLite,
                TextureCompressionMode.NeuralNtc2,
                "Neural Lite",
                RdoQualityLevel: 0,
                UsePlanarBcn: false,
                ZstdLevel: 19,
                AlbedoDivisor: 1,
                NormalDivisor: 1,
                RmosDivisor: 1,
                HeightDivisor: 1,
                CodebookSize: 0),
            _ => throw new ArgumentOutOfRangeException(nameof(preset), preset, "Unsupported texture compression preset."),
        };
    }

    private static readonly Dictionary<string, TextureCompressionPreset> PresetAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["balanced"] = TextureCompressionPreset.Balanced,
        ["default"] = TextureCompressionPreset.Balanced,
        ["high"] = TextureCompressionPreset.HighQuality,
        ["highquality"] = TextureCompressionPreset.HighQuality,
        ["high-quality"] = TextureCompressionPreset.HighQuality,
        ["high_quality"] = TextureCompressionPreset.HighQuality,
        ["compact"] = TextureCompressionPreset.Compact,
        ["fast"] = TextureCompressionPreset.Fast,
        ["baseline"] = TextureCompressionPreset.Fast,
        ["neural-hq"] = TextureCompressionPreset.NeuralHq,
        ["neural_hq"] = TextureCompressionPreset.NeuralHq,
        ["neuralhq"] = TextureCompressionPreset.NeuralHq,
        ["ntc2-hq"] = TextureCompressionPreset.NeuralHq,
        ["neural-lite"] = TextureCompressionPreset.NeuralLite,
        ["neural_lite"] = TextureCompressionPreset.NeuralLite,
        ["neurallite"] = TextureCompressionPreset.NeuralLite,
        ["ntc2-lite"] = TextureCompressionPreset.NeuralLite,
    };

    public static bool TryParse(string? value, out TextureCompressionPreset preset)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            preset = Default;
            return false;
        }

        if (PresetAliases.TryGetValue(value.Trim(), out preset))
            return true;

        preset = Default;
        return false;
    }
}
