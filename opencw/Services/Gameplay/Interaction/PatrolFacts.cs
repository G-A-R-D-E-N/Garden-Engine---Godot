using System.Linq;
using Godot;

namespace OpenCommonwealth.Services;

public static class PatrolFacts
{
    public static float WaitSeconds(string? pointRefKey, float floorSeconds) =>
        pointRefKey is not null && PlayRecordAccess.TryParseFormKey(pointRefKey, out var point)
        && PlayRecordAccess.TryReadRecords(records =>
            records.Winner(point) is { } placed && records.Info(placed).Signature == "REFR"
                ? records.Environment.PlacedReference(placed).Patrols.FirstOrDefault()?.IdleTime ?? 0f
                : 0f,
            out var idle, ex => GD.PushWarning($"PatrolFacts read failed: {ex.Message}"))
            ? (idle > 0f && float.IsFinite(idle) ? idle : floorSeconds)
            : floorSeconds;
}
