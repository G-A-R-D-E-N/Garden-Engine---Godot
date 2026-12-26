using System;

namespace OpenCommonwealth.Net.Session;

/// <summary>
/// Controls whether interior cells are instanced per party/player or shared persistently.
/// </summary>
public enum InteriorInstanceMode
{
    Instanced = 0,
    Persistent = 1,
}

/// <summary>
/// Controls how container and corpse loot is distributed across players.
/// </summary>
public enum LootDistributionMode
{
    Instanced = 0,
    Shared = 1,
}

/// <summary>
/// Controls how many active companions are allowed in a co-op session.
/// </summary>
public enum CompanionPolicy
{
    HostOnly = 0,
    OnePerPlayer = 1,
    Disabled = 2,
}

/// <summary>
/// Controls whether bounty and faction crime state is tracked per player or shared.
/// </summary>
public enum CrimePolicy
{
    PerPlayer = 0,
    Shared = 1,
}

/// <summary>
/// Controls who is permitted to build, scrap, or modify workshop settlements.
/// </summary>
public enum WorkshopPermissionMode
{
    HostOnly = 0,
    TrustedFriends = 1,
    Everyone = 2,
}

/// <summary>
/// Session-wide policy settings governing co-op interiors, loot, companions, crime,
/// workshops, enemy scaling, and empty interior reset timing.
/// </summary>
public sealed record CoOpWorldRulesConfig(
    InteriorInstanceMode InteriorMode = InteriorInstanceMode.Instanced,
    LootDistributionMode LootMode = LootDistributionMode.Instanced,
    CompanionPolicy CompanionMode = CompanionPolicy.OnePerPlayer,
    CrimePolicy CrimeMode = CrimePolicy.PerPlayer,
    WorkshopPermissionMode WorkshopPermissions = WorkshopPermissionMode.TrustedFriends,
    bool CoOpEnemyScalingEnabled = true,
    float EnemyHpScalePerExtraPlayer = 0.35f,
    float EnemyDamageScalePerExtraPlayer = 0.15f,
    double EmptyInteriorResetSeconds = 120.0);

/// <summary>
/// Computes co-op enemy health and damage multipliers based on nearby player count.
/// </summary>
public static class CoOpDifficultyScaler
{
    public const int MinPlayers = 1;
    public const int MaxPlayers = 8;

    public static float ComputeHpMultiplier(int nearbyPlayers, CoOpWorldRulesConfig cfg)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        if (!cfg.CoOpEnemyScalingEnabled)
        {
            return 1.0f;
        }

        int clampedPlayers = Math.Clamp(nearbyPlayers, MinPlayers, MaxPlayers);
        float perExtra = float.IsFinite(cfg.EnemyHpScalePerExtraPlayer) && cfg.EnemyHpScalePerExtraPlayer > 0f
            ? cfg.EnemyHpScalePerExtraPlayer
            : 0f;
        return 1.0f + (clampedPlayers - 1) * perExtra;
    }

    public static float ComputeDamageMultiplier(int nearbyPlayers, CoOpWorldRulesConfig cfg)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        if (!cfg.CoOpEnemyScalingEnabled)
        {
            return 1.0f;
        }

        int clampedPlayers = Math.Clamp(nearbyPlayers, MinPlayers, MaxPlayers);
        float perExtra = float.IsFinite(cfg.EnemyDamageScalePerExtraPlayer) && cfg.EnemyDamageScalePerExtraPlayer > 0f
            ? cfg.EnemyDamageScalePerExtraPlayer
            : 0f;
        return 1.0f + (clampedPlayers - 1) * perExtra;
    }
}

/// <summary>
/// Determines whether exterior weather hazards such as radstorms should affect a player.
/// </summary>
public static class RadstormShieldingPolicy
{
    public static bool ShouldApplyExteriorWeatherHazard(string? interiorCellKey)
        => string.IsNullOrWhiteSpace(interiorCellKey);
}
