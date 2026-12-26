using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Interaction;

public enum DogmeatSearchKind
{
    Item,
    Container,
    Enemy,
}

public enum DogmeatAlertBarkKind
{
    None,
    Loot,
    Enemy,
}

public sealed record DogmeatSearchCandidate(
    string RefKey,
    DogmeatSearchKind Kind,
    double X,
    double Y,
    double Z);

public static class DogmeatIdentity
{
    private static readonly string[] Markers =
    [
        "Dogmeat",
        "CompanionDog",
        "ActorTypeDogmeat",
    ];

    public static bool IsDogmeat(string? baseEditorId, string? refEditorId = null, string? name = null, IEnumerable<string>? keywords = null)
    {
        if (ContainsMarker(baseEditorId) || ContainsMarker(refEditorId) || ContainsMarker(name))
            return true;
        if (keywords is not null)
        {
            foreach (var keyword in keywords)
                if (ContainsMarker(keyword)) return true;
        }
        return false;
    }

    private static bool ContainsMarker(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        foreach (var marker in Markers)
            if (value.Contains(marker, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}

public static class DogmeatBehaviorRules
{
    public const float PinRangeMeters = 4.0f;
    public const float PinDurationSeconds = 3.0f;
    public const float PinCooldownSeconds = 12.0f;
    public const float AlertDetectRangeMeters = 18.0f;
    public const float AlertBarkCooldownSeconds = 8.0f;

    public static bool CountsTowardLoneWanderer(bool isDogmeat) => !isDogmeat;

    public static bool CanPinTarget(bool targetAlive, bool targetHumanoidOrSmall, float distanceMeters, float cooldownLeftSeconds) =>
        targetAlive
        && targetHumanoidOrSmall
        && float.IsFinite(distanceMeters)
        && distanceMeters >= 0f
        && distanceMeters <= PinRangeMeters
        && (!float.IsFinite(cooldownLeftSeconds) || cooldownLeftSeconds <= 0f);

    public static DogmeatSearchCandidate? PickSearchTarget(
        double originX,
        double originY,
        double originZ,
        IReadOnlyList<DogmeatSearchCandidate> candidates,
        DogmeatSearchKind kind,
        double maxRangeMeters = 40.0)
    {
        if (candidates is null || candidates.Count == 0 || !(maxRangeMeters > 0)) return null;
        DogmeatSearchCandidate? best = null;
        var bestDistSq = maxRangeMeters * maxRangeMeters;
        foreach (var candidate in candidates)
        {
            if (candidate.Kind != kind) continue;
            var dx = candidate.X - originX;
            var dy = candidate.Y - originY;
            var dz = candidate.Z - originZ;
            var distSq = dx * dx + dy * dy + dz * dz;
            if (!double.IsFinite(distSq) || distSq > bestDistSq) continue;
            best = candidate;
            bestDistSq = distSq;
        }
        return best;
    }

    public static DogmeatAlertBarkKind ChooseAlertBark(
        bool hasNearbyEnemy,
        bool hasNearbyLoot,
        double nowSeconds,
        double lastBarkAtSeconds,
        double cooldownSeconds = AlertBarkCooldownSeconds)
    {
        if (!double.IsFinite(nowSeconds)) return DogmeatAlertBarkKind.None;
        if (double.IsFinite(lastBarkAtSeconds) && nowSeconds - lastBarkAtSeconds < cooldownSeconds)
            return DogmeatAlertBarkKind.None;
        if (hasNearbyEnemy) return DogmeatAlertBarkKind.Enemy;
        if (hasNearbyLoot) return DogmeatAlertBarkKind.Loot;
        return DogmeatAlertBarkKind.None;
    }
}

public static class CompanionBleedoutAbandonment
{
    public const double DefaultDistanceMeters = 60.0;
    public const double DefaultTimeoutSeconds = 120.0;

    public static bool ShouldDismissOnAbandon(
        bool isSurvival,
        bool isBleedingOut,
        double distanceMeters,
        double downedSeconds,
        double thresholdMeters = DefaultDistanceMeters,
        double thresholdSeconds = DefaultTimeoutSeconds) =>
        isSurvival
        && isBleedingOut
        && double.IsFinite(distanceMeters)
        && distanceMeters >= thresholdMeters
        && double.IsFinite(downedSeconds)
        && downedSeconds >= thresholdSeconds;
}
