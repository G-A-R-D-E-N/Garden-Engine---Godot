using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class FaceArchetypeMorphs
{
    public static IReadOnlyList<(string Token, float Weight)> Weights(string label)
    {
        if (label.Contains("Happy", StringComparison.OrdinalIgnoreCase)
            || label.Contains("Amused", StringComparison.OrdinalIgnoreCase)
            || label.Contains("Friendly", StringComparison.OrdinalIgnoreCase)
            || label.Contains("Impressed", StringComparison.OrdinalIgnoreCase)
            || label.Contains("Grateful", StringComparison.OrdinalIgnoreCase))
            return [("Smile", 0.55f), ("Cheek", 0.25f)];
        if (label.Contains("Sad", StringComparison.OrdinalIgnoreCase)
            || label.Contains("Depressed", StringComparison.OrdinalIgnoreCase)
            || label.Contains("Somber", StringComparison.OrdinalIgnoreCase))
            return [("Frown", 0.5f), ("BrowDown", 0.35f)];
        if (label.Contains("Angry", StringComparison.OrdinalIgnoreCase)
            || label.Contains("Stern", StringComparison.OrdinalIgnoreCase)
            || label.Contains("Irritated", StringComparison.OrdinalIgnoreCase))
            return [("BrowDown", 0.6f), ("Squint", 0.35f), ("Frown", 0.35f)];
        if (label.Contains("Nervous", StringComparison.OrdinalIgnoreCase)
            || label.Contains("Worried", StringComparison.OrdinalIgnoreCase)
            || label.Contains("Afraid", StringComparison.OrdinalIgnoreCase)
            || label.Contains("Concerned", StringComparison.OrdinalIgnoreCase))
            return [("BrowUp", 0.45f), ("Frown", 0.25f)];
        if (label.Contains("Surprised", StringComparison.OrdinalIgnoreCase)
            || label.Contains("Awed", StringComparison.OrdinalIgnoreCase)
            || label.Contains("Question", StringComparison.OrdinalIgnoreCase))
            return [("BrowUp", 0.6f), ("Wide", 0.35f)];
        return Array.Empty<(string, float)>();
    }

    public static float? ShapeWeight(string shapeName, IReadOnlyList<(string Token, float Weight)> weights)
    {
        if (!IsExpressionShape(shapeName)) return null;
        foreach (var (token, weight) in weights)
        {
            if (shapeName.Contains(token, StringComparison.OrdinalIgnoreCase))
                return weight;
        }
        return 0f;
    }

    private static bool IsExpressionShape(string shapeName) =>
        shapeName.Contains("Smile", StringComparison.OrdinalIgnoreCase)
        || shapeName.Contains("Frown", StringComparison.OrdinalIgnoreCase)
        || shapeName.Contains("Brow", StringComparison.OrdinalIgnoreCase)
        || shapeName.Contains("Squint", StringComparison.OrdinalIgnoreCase)
        || shapeName.Contains("Cheek", StringComparison.OrdinalIgnoreCase)
        || shapeName.Contains("Wide", StringComparison.OrdinalIgnoreCase);
}
