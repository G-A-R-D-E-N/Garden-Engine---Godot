using System;
using System.Globalization;
using OpenCommonwealth.Services;

namespace OpenCommonwealth;

public static class RaceMovementSpeedPairs
{
    public static (float Walk, float Run)? Pair(string? walkText, string? runText)
    {
        float? walk = Meters(walkText);
        float? run = Meters(runText);
        if (walk is null || run is null || run.Value <= walk.Value) return null;
        return (walk.Value, run.Value);
    }

    public static (float Walk, float Run, float? Sprint)? All(string? walkText, string? runText, string? sprintText)
    {
        if (Pair(walkText, runText) is not { } pair) return null;
        float? sprint = Meters(sprintText);
        return (pair.Walk, pair.Run, sprint is { } value && value > pair.Run ? value : null);
    }

    public static bool IsNpcSprinting(float speed, float runSpeed, float? sprintSpeed) =>
        float.IsFinite(speed) && speed > 0f && sprintSpeed is { } sprint
        && float.IsFinite(sprint) && float.IsFinite(runSpeed) && sprint > runSpeed
        && speed >= (runSpeed + sprint) * 0.5f;

    public static bool IsNpcRunning(float speed, float walkSpeed, float runSpeed, float? sprintSpeed) =>
        !IsNpcSprinting(speed, runSpeed, sprintSpeed)
        && float.IsFinite(speed) && float.IsFinite(walkSpeed) && float.IsFinite(runSpeed)
        && runSpeed > walkSpeed && speed > (walkSpeed + runSpeed) * 0.5f;

    private static float? Meters(string? text) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var units) && float.IsFinite(units) && units > 0f
            ? units / WorldScale.Fo4UnitsPerMeter
            : null;
}
