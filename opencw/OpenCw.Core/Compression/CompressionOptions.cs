namespace OpenCommonwealth.Services.Compression;

public enum CompressionTier
{
    Low,
    Medium,
    High,
    Ultra,
    Reference,
}

public enum CompressionQualityPreset
{
    Fast,
    Balanced,
    Archival,
    LosslessRdoOff,
}

public readonly record struct CompressionTierBudget(
    CompressionTier Tier,
    int TextureVramBudgetMb,
    int GeometryVramBudgetMb,
    int MipTailMaxDimension,
    int StreamingUploadBudgetMbPerFrame,
    float BcnRdoLambda,
    int ZstdLevel,
    bool EnableNeuralMaterialPacks);

public static class CompressionOptions
{
    public const string SettingCompressionTier = "compression/tier";
    public const string SettingBcnRdoLambda = "compression/bcn_rdo_lambda";
    public const string SettingZstdLevel = "compression/zstd_level";
    public const string SettingTextureVramBudgetMb = "compression/texture_vram_budget_mb";
    public const string SettingMipTailMaxDimension = "compression/mip_tail_max_dimension";
    public const string SettingUploadBudgetMbPerFrame = "compression/upload_budget_mb_per_frame";
    public const string SettingNeuralMaterialPacks = "compression/neural_material_packs";

    public const float MinRdoLambda = 0.0f;
    public const float MaxRdoLambda = 4.0f;
    public const float DefaultRdoLambda = 0.35f;

    public const int MinZstdLevel = 1;
    public const int MaxZstdLevel = 19;
    public const int DefaultZstdLevel = 6;
    public const uint PinnedMipLod = 1u;

    public static CompressionTierBudget BudgetFor(CompressionTier tier) => tier switch
    {
        CompressionTier.Low => new(
            Tier: CompressionTier.Low,
            TextureVramBudgetMb: 2048,
            GeometryVramBudgetMb: 512,
            MipTailMaxDimension: 128,
            StreamingUploadBudgetMbPerFrame: 4,
            BcnRdoLambda: 0.45f,
            ZstdLevel: 6,
            EnableNeuralMaterialPacks: false),
        CompressionTier.Medium => new(
            Tier: CompressionTier.Medium,
            TextureVramBudgetMb: 4096,
            GeometryVramBudgetMb: 768,
            MipTailMaxDimension: 128,
            StreamingUploadBudgetMbPerFrame: 6,
            BcnRdoLambda: 0.40f,
            ZstdLevel: 6,
            EnableNeuralMaterialPacks: false),
        CompressionTier.High => new(
            Tier: CompressionTier.High,
            TextureVramBudgetMb: 5120,
            GeometryVramBudgetMb: 1024,
            MipTailMaxDimension: 256,
            StreamingUploadBudgetMbPerFrame: 8,
            BcnRdoLambda: 0.35f,
            ZstdLevel: 6,
            EnableNeuralMaterialPacks: true),
        CompressionTier.Ultra => new(
            Tier: CompressionTier.Ultra,
            TextureVramBudgetMb: 7168,
            GeometryVramBudgetMb: 1536,
            MipTailMaxDimension: 256,
            StreamingUploadBudgetMbPerFrame: 12,
            BcnRdoLambda: 0.30f,
            ZstdLevel: 9,
            EnableNeuralMaterialPacks: true),
        _ => new(
            Tier: CompressionTier.Reference,
            TextureVramBudgetMb: 8704,
            GeometryVramBudgetMb: 1536,
            MipTailMaxDimension: 256,
            StreamingUploadBudgetMbPerFrame: 16,
            BcnRdoLambda: 0.25f,
            ZstdLevel: 9,
            EnableNeuralMaterialPacks: true),
    };

    public static float LambdaFor(CompressionQualityPreset preset) => preset switch
    {
        CompressionQualityPreset.Fast => 0.40f,
        CompressionQualityPreset.Balanced => DefaultRdoLambda,
        CompressionQualityPreset.Archival => 0.30f,
        _ => 0.0f,
    };

    public static float ClampRdoLambda(float lambda) =>
        float.IsFinite(lambda) ? Math.Clamp(lambda, MinRdoLambda, MaxRdoLambda) : DefaultRdoLambda;

    public static int ClampZstdLevel(int level) =>
        Math.Clamp(level, MinZstdLevel, MaxZstdLevel);

    public static bool TryParseTier(string? name, out CompressionTier tier)
    {
        if (!string.IsNullOrWhiteSpace(name) && Enum.TryParse(name.Trim(), ignoreCase: true, out tier))
            return true;
        tier = CompressionTier.High;
        return false;
    }

    public static float ResolveRdoLambda(double? explicitLambda, string? tierName)
    {
        if (explicitLambda.HasValue)
            return ClampRdoLambda((float)explicitLambda.Value);
        if (TryParseTier(tierName, out var tier))
            return BudgetFor(tier).BcnRdoLambda;
        return 0.0f;
    }

    public static float ResolveRdoLambdaForPath(double? explicitLambda, string? tierName, string? pathOrKey) =>
        IsUiTexturePath(pathOrKey) ? 0.0f : ResolveRdoLambda(explicitLambda, tierName);

    public static bool IsUiTexturePath(string? pathOrKey)
    {
        if (string.IsNullOrWhiteSpace(pathOrKey))
            return false;
        string norm = pathOrKey.Trim().Replace('\\', '/').ToLowerInvariant();
        if (norm.StartsWith("interface/", StringComparison.Ordinal)
            || norm.StartsWith("ui/", StringComparison.Ordinal)
            || norm.StartsWith("fonts/", StringComparison.Ordinal)
            || norm.StartsWith("hud/", StringComparison.Ordinal)
            || norm.StartsWith("pipboy/", StringComparison.Ordinal)
            || norm.StartsWith("swf/", StringComparison.Ordinal)
            || norm.StartsWith("swf_", StringComparison.Ordinal))
            return true;
        return norm.Contains("/interface/", StringComparison.Ordinal)
            || norm.Contains("/ui/", StringComparison.Ordinal)
            || norm.Contains("/fonts/", StringComparison.Ordinal)
            || norm.Contains("/hud/", StringComparison.Ordinal)
            || norm.Contains("/pipboy/", StringComparison.Ordinal)
            || norm.Contains("/swf/", StringComparison.Ordinal);
    }

    public static (uint StreamingMin, uint StreamingMax) StreamingBoundsForPath(string? pathOrKey) =>
        IsUiTexturePath(pathOrKey) ? (PinnedMipLod, PinnedMipLod) : (0u, 0u);
}
