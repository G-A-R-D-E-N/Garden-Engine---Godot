using System;
using System.Globalization;

namespace OpenCommonwealth.Services.Worldspace;

public static class SanctuaryPlacementRules
{
    public const string FallbackScene = "res://scenes/dev/playercontrollertest.tscn";
    public const double GiveUpSeconds = 90.0;
    public const float FloorClearanceMeters = 0.05f;
    public const float ProbeAboveMeters = 1.2f;
    public const float ProbeBelowMeters = 3.0f;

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
