using System;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Net.Session;

public sealed record ChemMultiplayerBuff(
    float FireRateMultiplier,
    float ReloadSpeedMultiplier,
    float MoveSpeedMultiplier,
    float ApRegenMultiplier,
    double DurationSeconds);

public static class MultiplayerChemBuffCalculator
{
    public static ChemMultiplayerBuff? ConvertSlowMoChemForMultiplayer(
        string chemId,
        double baseDurationSeconds,
        bool isMultiplayer)
    {
        if (!isMultiplayer || string.IsNullOrWhiteSpace(chemId))
        {
            return null;
        }

        double duration = baseDurationSeconds > 0.0 ? baseDurationSeconds : 10.0;
        string normalized = chemId.Trim().ToLowerInvariant();

        if (normalized.Contains("ultrajet", StringComparison.Ordinal))
        {
            return new ChemMultiplayerBuff(
                FireRateMultiplier: 1.50f,
                ReloadSpeedMultiplier: 1.50f,
                MoveSpeedMultiplier: 1.35f,
                ApRegenMultiplier: 1.75f,
                DurationSeconds: duration);
        }

        if (normalized.Contains("psychojet", StringComparison.Ordinal))
        {
            return new ChemMultiplayerBuff(
                FireRateMultiplier: 1.45f,
                ReloadSpeedMultiplier: 1.40f,
                MoveSpeedMultiplier: 1.30f,
                ApRegenMultiplier: 1.60f,
                DurationSeconds: duration);
        }

        if (normalized.Contains("buffjet", StringComparison.Ordinal))
        {
            return new ChemMultiplayerBuff(
                FireRateMultiplier: 1.35f,
                ReloadSpeedMultiplier: 1.35f,
                MoveSpeedMultiplier: 1.25f,
                ApRegenMultiplier: 1.55f,
                DurationSeconds: duration);
        }

        if (normalized.Contains("jetfuel", StringComparison.Ordinal))
        {
            return new ChemMultiplayerBuff(
                FireRateMultiplier: 1.25f,
                ReloadSpeedMultiplier: 1.25f,
                MoveSpeedMultiplier: 1.20f,
                ApRegenMultiplier: 1.85f,
                DurationSeconds: duration);
        }

        if (normalized.Contains("jet", StringComparison.Ordinal))
        {
            return new ChemMultiplayerBuff(
                FireRateMultiplier: 1.35f,
                ReloadSpeedMultiplier: 1.35f,
                MoveSpeedMultiplier: 1.25f,
                ApRegenMultiplier: 1.50f,
                DurationSeconds: duration);
        }

        return null;
    }
}

public sealed record TeammateTravelResult(
    bool Allowed,
    string Reason,
    string WorldspaceKey,
    string? InteriorCellKey,
    EngineVector3 TargetPosition,
    bool AdvancesServerClock);

public static class FastTravelToTeammateValidator
{
    public static TeammateTravelResult Validate(
        PlayerId requester,
        PlayerId target,
        bool requesterInCombat,
        bool requesterOverencumbered,
        bool targetExists,
        string targetWorldspace,
        string? targetInteriorCell,
        EngineVector3 targetPos)
    {
        if (!requester.IsValid || !target.IsValid)
        {
            return new TeammateTravelResult(
                Allowed: false,
                Reason: "Invalid player identifier.",
                WorldspaceKey: string.Empty,
                InteriorCellKey: null,
                TargetPosition: default,
                AdvancesServerClock: false);
        }

        if (requester == target)
        {
            return new TeammateTravelResult(
                Allowed: false,
                Reason: "Cannot fast travel to yourself.",
                WorldspaceKey: string.Empty,
                InteriorCellKey: null,
                TargetPosition: default,
                AdvancesServerClock: false);
        }

        if (!targetExists)
        {
            return new TeammateTravelResult(
                Allowed: false,
                Reason: "Target teammate is not in the session.",
                WorldspaceKey: string.Empty,
                InteriorCellKey: null,
                TargetPosition: default,
                AdvancesServerClock: false);
        }

        if (requesterInCombat)
        {
            return new TeammateTravelResult(
                Allowed: false,
                Reason: "Cannot fast travel while in combat.",
                WorldspaceKey: string.Empty,
                InteriorCellKey: null,
                TargetPosition: default,
                AdvancesServerClock: false);
        }

        if (requesterOverencumbered)
        {
            return new TeammateTravelResult(
                Allowed: false,
                Reason: "Cannot fast travel while overencumbered.",
                WorldspaceKey: string.Empty,
                InteriorCellKey: null,
                TargetPosition: default,
                AdvancesServerClock: false);
        }

        string worldspace = string.IsNullOrWhiteSpace(targetWorldspace)
            ? string.Empty
            : targetWorldspace.Trim();
        string? interior = string.IsNullOrWhiteSpace(targetInteriorCell)
            ? null
            : targetInteriorCell.Trim();

        return new TeammateTravelResult(
            Allowed: true,
            Reason: string.Empty,
            WorldspaceKey: worldspace,
            InteriorCellKey: interior,
            TargetPosition: targetPos,
            AdvancesServerClock: false);
    }
}
