using System;
using System.Collections.Generic;
using System.IO;

namespace OpenCommonwealth.Services.Dialogue;

/// <summary>
/// Per-morph sparse wrinkle weight span for facial morph geometry blending.
/// </summary>
public sealed record WrinkleWeightData(int StartVertex, float[] Weights)
{
    public int Count => Weights.Length;

    /// <summary>
    /// Extracts the minimal non-zero vertex span (start..last inclusive).
    /// Returns null if all weights are zero or non-finite.
    /// </summary>
    public static WrinkleWeightData? ExtractFromVertexWeights(ReadOnlySpan<float> vertexWeights)
    {
        int firstNonZero = -1;
        int lastNonZero = -1;
        for (int i = 0; i < vertexWeights.Length; i++)
        {
            float w = vertexWeights[i];
            if (!float.IsFinite(w) || w <= 0f) continue;
            if (firstNonZero < 0) firstNonZero = i;
            lastNonZero = i;
        }
        if (firstNonZero < 0) return null;
        int count = lastNonZero - firstNonZero + 1;
        var span = new float[count];
        for (int i = 0; i < count; i++)
        {
            float w = vertexWeights[firstNonZero + i];
            span[i] = float.IsFinite(w) && w > 0f ? w : 0f;
        }
        return new WrinkleWeightData(firstNonZero, span);
    }
}

/// <summary>
/// Runtime FaceGen wrinkle weight loader and evaluator.
/// </summary>
public static class FaceGenWrinkleWeights
{
    private static readonly string[] WrinkleExpressionTokens =
    [
        "Angry", "Disgust", "Fear", "Happy", "Sad", "Surprise",
        "Brow", "Squint", "Frown", "Smile", "Sneer", "Cheek",
        "Nose", "Wrinkle", "Furrow", "Scowl", "Grimace", "JawOpen",
        "Lip", "Mouth", "Blink", "Eyes",
    ];

    /// <summary>
    /// Resolves the per-morph wrinkle NIF path:
    /// uses "&lt;wrinkleMapPath&gt;/&lt;morphName&gt;.nif" if wrinkleMapPath is non-empty,
    /// otherwise "&lt;dir(headOrTriPath)&gt;/Morphs/&lt;morphName&gt;.nif".
    /// </summary>
    public static string ResolveMorphWrinklePath(string? headOrTriPath, string? wrinkleMapPath, string morphName)
    {
        if (string.IsNullOrWhiteSpace(morphName)) return string.Empty;
        string cleanMorph = morphName.Trim();
        if (!string.IsNullOrWhiteSpace(wrinkleMapPath))
        {
            string baseDir = wrinkleMapPath.Replace('\\', '/').TrimEnd('/');
            return $"{baseDir}/{cleanMorph}.nif";
        }
        string normalized = (headOrTriPath ?? string.Empty).Replace('\\', '/').TrimEnd('/');
        int slash = normalized.LastIndexOf('/');
        string dir = slash > 0 ? normalized[..slash] : string.Empty;
        return dir.Length > 0 ? $"{dir}/Morphs/{cleanMorph}.nif" : $"Morphs/{cleanMorph}.nif";
    }

    /// <summary>
    /// Applies a single morph's wrinkle weights to a per-vertex buffer using a clamped max-blend:
    ///   dst[v] = min(max(dst[v], modifierValue * src[v - start]), 1.0f).
    /// </summary>
    public static void ApplyWrinkleWeightsToGeometry(WrinkleWeightData? wrinkleData, float modifierValue, Span<float> vertexWeights)
    {
        if (wrinkleData is null || wrinkleData.Weights.Length == 0 || vertexWeights.Length == 0)
            return;
        if (!float.IsFinite(modifierValue) || modifierValue <= 0f)
            return;

        int start = wrinkleData.StartVertex;
        if (start < 0 || start >= vertexWeights.Length) return;
        int end = Math.Min(start + wrinkleData.Weights.Length, vertexWeights.Length);

        for (int v = start, srcIdx = 0; v < end; v++, srcIdx++)
        {
            float scaled = modifierValue * wrinkleData.Weights[srcIdx];
            if (!float.IsFinite(scaled)) continue;
            float max = vertexWeights[v] > scaled ? vertexWeights[v] : scaled;
            vertexWeights[v] = max > 1.0f ? 1.0f : max;
        }
    }

    /// <summary>
    /// Evaluates active facial morphs into per-vertex wrinkle weights (when wrinkle map data is loaded)
    /// and returns the aggregate peak wrinkle weight in [0, 1] for shader uniform updates.
    /// </summary>
    public static float ApplyMorphs(
        IReadOnlyList<(string MorphName, float Weight)> activeMorphs,
        IReadOnlyDictionary<string, WrinkleWeightData>? wrinkleMap,
        Span<float> vertexWeights)
    {
        if (!vertexWeights.IsEmpty)
            vertexWeights.Clear();
        if (activeMorphs is null || activeMorphs.Count == 0)
            return 0f;

        bool usedVertexData = false;
        if (wrinkleMap is { Count: > 0 } && !vertexWeights.IsEmpty)
        {
            for (int i = 0; i < activeMorphs.Count; i++)
            {
                var (name, weight) = activeMorphs[i];
                if (string.IsNullOrWhiteSpace(name) || !float.IsFinite(weight) || weight <= 0f) continue;
                if (wrinkleMap.TryGetValue(name, out var data) && data is not null)
                {
                    ApplyWrinkleWeightsToGeometry(data, weight, vertexWeights);
                    usedVertexData = true;
                }
            }
        }

        if (usedVertexData)
        {
            float peak = 0f;
            for (int i = 0; i < vertexWeights.Length; i++)
                if (vertexWeights[i] > peak) peak = vertexWeights[i];
            return Math.Clamp(peak, 0f, 1f);
        }

        return ComputeShaderWrinkleWeight(activeMorphs, wrinkleMap);
    }

    /// <summary>
    /// Computes the scalar shader wrinkle blend weight in [0, 1] from active facial morph weights
    /// (and optional per-morph WrinkleWeightData peak scales).
    /// </summary>
    public static float ComputeShaderWrinkleWeight(
        IReadOnlyList<(string MorphName, float Weight)> activeMorphs,
        IReadOnlyDictionary<string, WrinkleWeightData>? wrinkleMap = null)
    {
        if (activeMorphs is null || activeMorphs.Count == 0) return 0f;
        float peak = 0f;
        for (int i = 0; i < activeMorphs.Count; i++)
        {
            var (name, weight) = activeMorphs[i];
            if (string.IsNullOrWhiteSpace(name) || !float.IsFinite(weight)) continue;
            float w = MathF.Abs(weight);
            if (w <= 0f) continue;

            float contribution = 0f;
            if (wrinkleMap is not null && wrinkleMap.TryGetValue(name, out var data) && data is not null)
            {
                float maxData = 0f;
                for (int k = 0; k < data.Weights.Length; k++)
                    if (data.Weights[k] > maxData) maxData = data.Weights[k];
                contribution = w * maxData;
            }
            else if (IsWrinkleDrivingMorph(name))
            {
                contribution = w;
            }

            if (contribution > peak) peak = contribution;
        }
        return Math.Clamp(peak, 0f, 1f);
    }

    public static bool IsWrinkleDrivingMorph(string? morphName)
    {
        if (string.IsNullOrWhiteSpace(morphName)) return false;
        for (int i = 0; i < WrinkleExpressionTokens.Length; i++)
        {
            if (morphName.Contains(WrinkleExpressionTokens[i], StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
