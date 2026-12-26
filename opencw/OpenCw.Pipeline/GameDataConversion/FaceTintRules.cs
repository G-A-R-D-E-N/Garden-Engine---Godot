using System.Globalization;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Materials;

public sealed record FaceTintLayer(string MaskTexture, float R, float G, float B, float Opacity, uint BlendOp, bool UseTextureColor = false, bool AlphaMask = false);

public static class FaceTintRules
{
    public const ushort SlotSkinTone = 12;
    public const ushort SlotBrows = 23;
    public const ushort SlotBeards = 25;
    private static readonly float[] DefaultBrowTint = [0.22f, 0.16f, 0.12f];

    public static float ComputeTintAlpha(byte tintingValue) => Math.Clamp(tintingValue * 0.01f, 0f, 1f);

    public static IReadOnlyList<FaceTintLayer> FromNpcFaceGen(
        IReadOnlyList<NpcTintLayer>? layers,
        bool skipSkinTone = false,
        float[]? hairTint = null,
        float[]? facialHairTint = null)
    {
        if (layers is not { Count: > 0 }) return Array.Empty<FaceTintLayer>();
        var result = new List<FaceTintLayer>(layers.Count);
        foreach (var layer in layers)
        {
            if (layer.Value == 0 || string.IsNullOrWhiteSpace(layer.MaskTexture)) continue;
            if (skipSkinTone && layer.Slot == SlotSkinTone) continue;
            float opacity = ComputeTintAlpha(layer.Value);
            if (opacity <= 0f) continue;
            if (layer.Slot is SlotBrows or SlotBeards)
            {
                var tint = ResolveFacialHairTint(layer.Color, facialHairTint, hairTint);
                result.Add(new FaceTintLayer(
                    layer.MaskTexture,
                    Math.Clamp(tint[0], 0f, 1f),
                    Math.Clamp(tint[1], 0f, 1f),
                    Math.Clamp(tint[2], 0f, 1f),
                    opacity,
                    layer.BlendOp,
                    AlphaMask: true));
            }
            else if (layer.Color is { Length: >= 3 } color)
            {
                float r = color[0] / 255f;
                float g = color[1] / 255f;
                float b = color[2] / 255f;
                if (IsPureWhiteNonPaintTint(layer.MaskTexture, layer.GroupName, r, g, b, layer.BlendOp))
                    continue;
                result.Add(new FaceTintLayer(layer.MaskTexture, r, g, b, opacity, layer.BlendOp));
            }
            else if (!IsLipMask(layer.MaskTexture))
            {
                result.Add(new FaceTintLayer(layer.MaskTexture, 1f, 1f, 1f, opacity, layer.BlendOp, UseTextureColor: true));
            }
        }
        return result;
    }

    private static float[] ResolveFacialHairTint(byte[]? layerColor, float[]? facialHairTint, float[]? hairTint)
    {
        if (facialHairTint is { Length: >= 3 })
            return facialHairTint;
        if (layerColor is { Length: >= 3 } c)
        {
            float r = c[0] / 255f, g = c[1] / 255f, b = c[2] / 255f;
            if (!IsNearWhite(r, g, b))
                return [r, g, b];
        }
        return hairTint is { Length: >= 3 } ? hairTint : DefaultBrowTint;
    }

    public static string LayersKey(IReadOnlyList<FaceTintLayer> layers)
    {
        ulong hash = 14695981039346656037UL;
        foreach (var layer in layers)
        {
            foreach (char c in layer.MaskTexture.ToLowerInvariant())
                hash = (hash ^ c) * 1099511628211UL;
            hash = (hash ^ (uint)MathF.Round(Math.Clamp(layer.R, 0f, 1f) * 255f)) * 1099511628211UL;
            hash = (hash ^ (uint)MathF.Round(Math.Clamp(layer.G, 0f, 1f) * 255f)) * 1099511628211UL;
            hash = (hash ^ (uint)MathF.Round(Math.Clamp(layer.B, 0f, 1f) * 255f)) * 1099511628211UL;
            hash = (hash ^ (uint)MathF.Round(Math.Clamp(layer.Opacity, 0f, 1f) * 255f)) * 1099511628211UL;
            hash = (hash ^ layer.BlendOp) * 1099511628211UL;
            hash = (hash ^ (layer.UseTextureColor ? 1u : 0u)) * 1099511628211UL;
            hash = (hash ^ (layer.AlphaMask ? 2u : 0u)) * 1099511628211UL;
        }
        hash = (hash ^ 0x534B4E35u) * 1099511628211UL;
        return hash.ToString("x16", CultureInfo.InvariantCulture);
    }

    public static string Key(float[] tint) =>
        string.Concat(tint.Take(4).Select(c => ((int)MathF.Round(Math.Clamp(c, 0f, 1f) * 255f)).ToString("x2", CultureInfo.InvariantCulture)));

    public static bool IsPureWhiteNonPaintTint(string? maskTexture, string? label, float r, float g, float b, uint blendOp)
    {
        if (!IsNearWhite(r, g, b)) return false;
        if (IsLipMask(maskTexture) || IsLipMask(label)) return true;
        if (IsPaintOrDecal(maskTexture) || IsPaintOrDecal(label)) return false;
        return blendOp != 1;
    }

    public static bool IsNearWhite(float r, float g, float b) => r >= 0.94f && g >= 0.94f && b >= 0.94f;

    public static bool IsLipMask(string? text) =>
        !string.IsNullOrWhiteSpace(text) && text.Contains("lip", StringComparison.OrdinalIgnoreCase);

    private static bool IsPaintOrDecal(string? text) =>
        !string.IsNullOrWhiteSpace(text)
        && (text.Contains("paint", StringComparison.OrdinalIgnoreCase)
            || text.Contains("tattoo", StringComparison.OrdinalIgnoreCase)
            || text.Contains("clown", StringComparison.OrdinalIgnoreCase)
            || text.Contains("chalk", StringComparison.OrdinalIgnoreCase)
            || text.Contains("war", StringComparison.OrdinalIgnoreCase));
}
