using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Combat;

/// <summary>Inputs for evaluating whether an NPC should throw a secondary explosive during combat.</summary>
public readonly record struct GrenadeThrowInput(
    bool HasGrenadeAmmo,
    float CooldownLeftSeconds,
    float DistanceMeters,
    bool TargetInCover,
    int NearbyHostilesCount,
    float ThrowProbability,
    float MinThrowMeters = 6f,
    float MaxThrowMeters = 26f,
    float BlastRadiusMeters = 5.5f,
    bool FriendlyInBlastRadius = false,
    double Roll = 0.0);

/// <summary>Represents a live grenade or armed mine danger zone broadcast to nearby NPCs.</summary>
public readonly record struct ExplosiveDangerZone(
    string Key,
    float X,
    float Y,
    float Z,
    float BlastRadiusMeters,
    bool IsMine,
    string? ThrowerRefKey,
    float ExpiresAtSeconds);

/// <summary>Evaluates secondary grenade throws (while keeping a primary weapon equipped) and detects active explosives.</summary>
public static class CombatExplosivesAi
{
    public const float DefaultThrowCooldownSeconds = 12f;
    public const float DefaultBlastRadiusMeters = 5.5f;
    public const float DangerPaddingMeters = 2.5f;

    public static bool ShouldThrowGrenade(in GrenadeThrowInput input)
    {
        if (!input.HasGrenadeAmmo) return false;
        if (input.CooldownLeftSeconds > 0f) return false;
        if (input.FriendlyInBlastRadius) return false;
        if (!float.IsFinite(input.DistanceMeters) || input.DistanceMeters < input.MinThrowMeters || input.DistanceMeters > input.MaxThrowMeters)
            return false;
        bool tacticalTrigger = input.TargetInCover || input.NearbyHostilesCount >= 2;
        if (!tacticalTrigger && input.ThrowProbability <= 0f) return false;
        float chance = Math.Clamp(input.ThrowProbability <= 0f ? 0.25f : input.ThrowProbability, 0f, 1f);
        if (input.TargetInCover) chance = Math.Min(1f, chance + 0.3f);
        if (input.NearbyHostilesCount >= 2) chance = Math.Min(1f, chance + 0.25f);
        double roll = double.IsFinite(input.Roll) ? Math.Clamp(input.Roll, 0.0, 0.999999) : 0.999999;
        return roll < chance;
    }

    public static bool IsPointInBlastRadius(
        float pointX, float pointY, float pointZ,
        float blastX, float blastY, float blastZ,
        float blastRadiusMeters,
        float extraPaddingMeters = DangerPaddingMeters)
    {
        float r = Math.Max(0f, blastRadiusMeters) + Math.Max(0f, extraPaddingMeters);
        float dx = pointX - blastX;
        float dy = pointY - blastY;
        float dz = pointZ - blastZ;
        return dx * dx + dy * dy + dz * dz <= r * r;
    }
}

/// <summary>Global registry of live grenade and mine danger zones so NPCs can warn and flee blast radii.</summary>
public sealed class ExplosiveDangerRegistry
{
    private readonly Dictionary<string, ExplosiveDangerZone> _zones = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _zones.Count;

    public void Register(in ExplosiveDangerZone zone)
    {
        if (string.IsNullOrWhiteSpace(zone.Key) || !float.IsFinite(zone.BlastRadiusMeters) || zone.BlastRadiusMeters <= 0f) return;
        _zones[zone.Key] = zone;
    }

    public void Remove(string key)
    {
        if (!string.IsNullOrWhiteSpace(key)) _zones.Remove(key);
    }

    public void Clear() => _zones.Clear();

    public void Prune(float nowSeconds)
    {
        List<string>? expired = null;
        foreach (var kvp in _zones)
        {
            if (kvp.Value.ExpiresAtSeconds <= nowSeconds)
                (expired ??= []).Add(kvp.Key);
        }
        if (expired is null) return;
        for (int i = 0; i < expired.Count; i++)
            _zones.Remove(expired[i]);
    }

    public bool TryFindThreat(
        float actorX, float actorY, float actorZ,
        float nowSeconds,
        out ExplosiveDangerZone threat,
        float paddingMeters = CombatExplosivesAi.DangerPaddingMeters)
    {
        threat = default;
        float closestDistSq = float.PositiveInfinity;
        bool found = false;
        foreach (var zone in _zones.Values)
        {
            if (zone.ExpiresAtSeconds <= nowSeconds) continue;
            if (!CombatExplosivesAi.IsPointInBlastRadius(actorX, actorY, actorZ, zone.X, zone.Y, zone.Z, zone.BlastRadiusMeters, paddingMeters))
                continue;
            float dx = actorX - zone.X;
            float dy = actorY - zone.Y;
            float dz = actorZ - zone.Z;
            float dSq = dx * dx + dy * dy + dz * dz;
            if (dSq < closestDistSq)
            {
                closestDistSq = dSq;
                threat = zone;
                found = true;
            }
        }
        return found;
    }
}
