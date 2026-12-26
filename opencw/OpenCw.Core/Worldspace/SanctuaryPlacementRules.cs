using System;
using System.Globalization;

namespace OpenCommonwealth.Services.Worldspace;

public enum FallRecoveryTarget
{
    HomeStart,
    AwayAnchor,
    ReturnHome,
}

public enum FallRecoveryOutcome
{
    Wait,
    RecoverAtFloor,
    ReturnHome,
    ReleaseAtTarget,
}

public static class SanctuaryPlacementRules
{
    public const string FallbackScene = "res://scenes/dev/playercontrollertest.tscn";
    public const double GiveUpSeconds = 90.0;
    public const double FallRecoveryGiveUpSeconds = 15.0;
    public const float FloorClearanceMeters = 0.05f;
    public const float ProbeAboveMeters = 1.2f;
    public const float ProbeBelowMeters = 3.0f;
    public const float ColumnProbeMeters = 1000f;

    public static T? SurfaceInColumn<T>(Func<float, float, T?> cast) where T : struct =>
        cast(0f, -ColumnProbeMeters) ?? cast(ColumnProbeMeters, 0f);

    public static double AdvanceWait(double waitedSeconds, double deltaSeconds, bool cellStillLoading)
    {
        double current = double.IsFinite(waitedSeconds) && waitedSeconds > 0.0 ? waitedSeconds : 0.0;
        if (cellStillLoading || !double.IsFinite(deltaSeconds) || deltaSeconds <= 0.0)
            return current;
        return current + deltaSeconds;
    }

    public static bool IsTimedOut(double waitedSeconds) =>
        double.IsFinite(waitedSeconds) && waitedSeconds >= GiveUpSeconds;

    public static bool ShouldProbeFloor(bool startCellResident, bool timedOut) =>
        startCellResident || timedOut;

    public static bool NeedsFallRecovery(
        bool inInterior,
        bool traveling,
        bool previouslyRefused,
        double playerY,
        double startY,
        float fallLimit)
    {
        if (inInterior || traveling)
            return false;
        if (previouslyRefused)
            return true;
        if (!double.IsFinite(playerY) || !double.IsFinite(startY) || !float.IsFinite(fallLimit))
            return false;
        return playerY < startY - fallLimit;
    }

    public static FallRecoveryTarget SelectFallRecoveryTarget(bool awayFromHome, bool hasGroundedAwayAnchor)
    {
        if (!awayFromHome)
            return FallRecoveryTarget.HomeStart;
        return hasGroundedAwayAnchor ? FallRecoveryTarget.AwayAnchor : FallRecoveryTarget.ReturnHome;
    }

    public static double FallReferenceY(FallRecoveryTarget target, double anchorY, double startY, double arrivalY) => target switch
    {
        FallRecoveryTarget.AwayAnchor => anchorY,
        FallRecoveryTarget.ReturnHome => arrivalY,
        _ => startY,
    };

    public static double AdvanceFallRecoveryWait(double waitedSeconds, double deltaSeconds)
    {
        double current = double.IsFinite(waitedSeconds) && waitedSeconds > 0.0 ? waitedSeconds : 0.0;
        if (!double.IsFinite(deltaSeconds) || deltaSeconds <= 0.0)
            return current;
        return current + deltaSeconds;
    }

    public static FallRecoveryOutcome DecideFallRecovery(bool cellResident, bool hasFloor, bool awayFromHome, double waitedSeconds)
    {
        if (cellResident && hasFloor)
            return FallRecoveryOutcome.RecoverAtFloor;
        if (double.IsFinite(waitedSeconds) && waitedSeconds >= FallRecoveryGiveUpSeconds)
            return awayFromHome ? FallRecoveryOutcome.ReturnHome : FallRecoveryOutcome.ReleaseAtTarget;
        return FallRecoveryOutcome.Wait;
    }

    public static string FormatStartupFailure(string reason) =>
        $"{reason} Quit and restart the game to try again.";

    public static string FormatPlacementFailure(
        string reason,
        int residentCells,
        int queuedCount,
        int inflightCount,
        string oldestLoad,
        double wallSeconds)
    {
        double wall = double.IsFinite(wallSeconds) && wallSeconds >= 0.0 ? wallSeconds : 0.0;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{reason} ({residentCells} cells resident, {queuedCount} queued, {inflightCount} in flight, {oldestLoad}, {wall:0}s wall)");
    }
}
