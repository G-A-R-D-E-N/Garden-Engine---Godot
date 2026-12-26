using System;
using System.Collections.Generic;
using System.Text;

namespace OpenCommonwealth.Services.Ui.Vats;

public static class VatsCanvasFormatter
{
    public const float MarkerRadius = 24f;
    public const float SelectedMarkerScale = 1.25f;
    public const int MaxRecentShots = 6;

    public static string? FindHitPart(IReadOnlyDictionary<string, (float X, float Y)> positions, float x, float y, float radius)
    {
        if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(radius) || radius < 0f)
        {
            return null;
        }
        float radiusSq = radius * radius;
        string? bestId = null;
        float bestDistSq = radiusSq;
        foreach (var (id, point) in positions)
        {
            if (!float.IsFinite(point.X) || !float.IsFinite(point.Y))
                continue;
            float dx = point.X - x;
            float dy = point.Y - y;
            float distSq = dx * dx + dy * dy;
            if (distSq <= radiusSq && (bestId is null || distSq < bestDistSq))
            {
                bestId = id;
                bestDistSq = distSq;
            }
        }
        return bestId;
    }

    public static float ComputeMarkerRadius(bool selected) =>
        selected ? MarkerRadius * SelectedMarkerScale : MarkerRadius;

    public static string FormatResistances(IReadOnlyList<VatsResistance> resistances)
    {
        if (resistances.Count == 0)
        {
            return string.Empty;
        }
        var builder = new StringBuilder();
        for (int i = 0; i < resistances.Count; i++)
        {
            if (i > 0)
            {
                builder.Append("   ");
            }
            var r = resistances[i];
            builder.Append(r.Label);
            builder.Append(' ');
            builder.Append(r.Immune ? "IMMUNE" : r.Value);
        }
        return builder.ToString();
    }

    public static string FormatQueuedBrackets(int brackets, int queued, int maxBrackets)
    {
        int count = Math.Max(0, brackets);
        string prefix = new string('[', count);
        return queued > maxBrackets ? prefix + $" x{queued}" : prefix;
    }

    public static int RecentShotsStartIndex(int totalShots) =>
        Math.Max(0, totalShots - MaxRecentShots);

    public static string ResolveShotPartName(VatsShot shot, IReadOnlyList<VatsTarget> targets)
    {
        for (int i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            if (target.Id != shot.Action.TargetId)
            {
                continue;
            }
            var parts = target.Parts;
            for (int j = 0; j < parts.Count; j++)
            {
                if (parts[j].Id == shot.Action.PartId)
                {
                    return parts[j].Name;
                }
            }
            break;
        }
        return shot.Action.PartId;
    }

    public static string FormatShotLine(VatsShot shot, IReadOnlyList<VatsTarget> targets)
    {
        string upper = ResolveShotPartName(shot, targets).ToUpperInvariant();
        if (shot.Result == VatsShotResult.Hit)
        {
            return $"HIT  {upper}  {shot.Chance}%";
        }
        if (shot.Result == VatsShotResult.Miss)
        {
            return $"MISS  {upper}  {shot.Chance}%";
        }
        return $"NO SHOT  {upper}";
    }
}
