using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Net.Interest;

public enum SplitCellMode : byte
{
    Untethered = 0,
    SoftTetherWarn = 1,
    HardTether = 2,
    GatherPartyAtDoors = 3,
}

public enum FarCellSimulationTier : byte
{
    ActiveFull = 0,
    BackgroundLowRate = 1,
    DormantSaved = 2,
}

public sealed record MultiCellPolicyConfig(
    SplitCellMode Mode = SplitCellMode.Untethered,
    double TetherRadiusMeters = 0.0,
    int MaxActiveExteriorBubbles = 8,
    int MaxConcurrentInteriors = 8,
    double InteriorUnloadGraceSeconds = 30.0)
{
    public static MultiCellPolicyConfig Default { get; } = new();
}

public sealed record TetherEvaluation(
    bool OutOfRange,
    bool RequiresTeleportToHost,
    double DistanceMeters,
    string WarningText);

public sealed class MultiCellSimulationPolicy
{
    private const double BackgroundExteriorMarginCells = 2;

    public MultiCellSimulationPolicy(MultiCellPolicyConfig? config = null)
    {
        var raw = config ?? MultiCellPolicyConfig.Default;
        Config = raw with
        {
            TetherRadiusMeters = raw.TetherRadiusMeters < 0.0 ? 0.0 : raw.TetherRadiusMeters,
            MaxActiveExteriorBubbles = Math.Clamp(raw.MaxActiveExteriorBubbles, 1, 64),
            MaxConcurrentInteriors = Math.Clamp(raw.MaxConcurrentInteriors, 1, 64),
            InteriorUnloadGraceSeconds = raw.InteriorUnloadGraceSeconds < 0.0 ? 0.0 : raw.InteriorUnloadGraceSeconds,
        };
    }

    public MultiCellPolicyConfig Config { get; }

    public TetherEvaluation EvaluateTether(
        EngineVector3 hostPos,
        string? hostInteriorKey,
        EngineVector3 guestPos,
        string? guestInteriorKey)
    {
        var sameInterior = string.Equals(
            NormalizeCellKey(hostInteriorKey),
            NormalizeCellKey(guestInteriorKey),
            StringComparison.OrdinalIgnoreCase);

        double distance = sameInterior
            ? hostPos.DistanceTo(guestPos)
            : double.PositiveInfinity;

        if (Config.Mode == SplitCellMode.Untethered)
        {
            return new TetherEvaluation(false, false, sameInterior ? distance : 0.0, string.Empty);
        }

        if (Config.Mode == SplitCellMode.GatherPartyAtDoors)
        {
            if (!sameInterior)
            {
                return new TetherEvaluation(
                    true,
                    true,
                    0.0,
                    "Party must gather at the same door before changing cells.");
            }
            return new TetherEvaluation(false, false, distance, string.Empty);
        }

        if (!sameInterior)
        {
            if (Config.Mode == SplitCellMode.HardTether)
            {
                return new TetherEvaluation(
                    true,
                    true,
                    0.0,
                    "You moved into a different cell from the host. Returning to host.");
            }
            return new TetherEvaluation(
                true,
                false,
                0.0,
                "Warning: you are in a different cell from the host.");
        }

        if (Config.TetherRadiusMeters <= 0.0 || distance <= Config.TetherRadiusMeters)
        {
            return new TetherEvaluation(false, false, distance, string.Empty);
        }

        if (Config.Mode == SplitCellMode.HardTether)
        {
            return new TetherEvaluation(
                true,
                true,
                distance,
                $"Tether limit exceeded ({distance:F0}m / {Config.TetherRadiusMeters:F0}m). Returning to host.");
        }

        return new TetherEvaluation(
            true,
            false,
            distance,
            $"Warning: {distance:F0}m from host (tether radius {Config.TetherRadiusMeters:F0}m).");
    }

    public FarCellSimulationTier ClassifyExteriorCell(
        int gridX,
        int gridY,
        int activeRadius,
        IReadOnlyList<(int X, int Y)> playerGrids,
        bool recentlyOccupied)
    {
        int clampedRadius = Math.Max(0, activeRadius);
        if (playerGrids is not null && playerGrids.Count > 0)
        {
            int minChebyshev = int.MaxValue;
            for (int i = 0; i < playerGrids.Count; i++)
            {
                var p = playerGrids[i];
                int dx = Math.Abs(gridX - p.X);
                int dy = Math.Abs(gridY - p.Y);
                int dist = dx > dy ? dx : dy;
                if (dist < minChebyshev)
                {
                    minChebyshev = dist;
                }
            }

            if (minChebyshev <= clampedRadius)
            {
                return FarCellSimulationTier.ActiveFull;
            }

            if (minChebyshev <= clampedRadius + (int)BackgroundExteriorMarginCells)
            {
                return FarCellSimulationTier.BackgroundLowRate;
            }
        }

        if (recentlyOccupied)
        {
            return FarCellSimulationTier.BackgroundLowRate;
        }

        return FarCellSimulationTier.DormantSaved;
    }

    public FarCellSimulationTier ClassifyInteriorCell(
        string cellKey,
        int occupantCount,
        double secondsSinceLastOccupant)
    {
        if (string.IsNullOrWhiteSpace(cellKey))
        {
            return FarCellSimulationTier.DormantSaved;
        }

        if (occupantCount > 0)
        {
            return FarCellSimulationTier.ActiveFull;
        }

        if (secondsSinceLastOccupant >= 0.0 && secondsSinceLastOccupant < Config.InteriorUnloadGraceSeconds)
        {
            return FarCellSimulationTier.BackgroundLowRate;
        }

        return FarCellSimulationTier.DormantSaved;
    }

    public bool CanLoadAdditionalInterior(int currentLoadedCount)
    {
        return currentLoadedCount < Config.MaxConcurrentInteriors;
    }

    public IReadOnlyList<EngineVector3> SelectPrioritizedExteriorBubbles(
        IReadOnlyList<EngineVector3> allFocusPoints)
    {
        if (allFocusPoints is null || allFocusPoints.Count == 0)
        {
            return Array.Empty<EngineVector3>();
        }

        int cap = Config.MaxActiveExteriorBubbles;
        if (allFocusPoints.Count <= cap)
        {
            var all = new EngineVector3[allFocusPoints.Count];
            for (int i = 0; i < allFocusPoints.Count; i++)
            {
                all[i] = allFocusPoints[i];
            }
            return all;
        }

        var selected = new EngineVector3[cap];
        for (int i = 0; i < cap; i++)
        {
            selected[i] = allFocusPoints[i];
        }
        return selected;
    }

    private static string NormalizeCellKey(string? key)
    {
        return string.IsNullOrWhiteSpace(key) ? string.Empty : key.Trim();
    }
}
