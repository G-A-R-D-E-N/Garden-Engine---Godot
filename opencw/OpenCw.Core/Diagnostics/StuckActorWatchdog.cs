using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Core.Diagnostics;

public sealed record StuckActorReport(
    string ActorId,
    DiagVector3 Position,
    DiagVector3 TargetPosition,
    double DistanceToTargetMeters,
    double DisplacementMeters,
    double StuckSeconds,
    string? State,
    bool BlockedByDoor);

public sealed class StuckActorWatchdog
{
    public const double DefaultMinTargetDistanceMeters = 0.5;
    public const double DefaultMinDisplacementMeters = 0.05;
    public const double DefaultStuckDurationSeconds = 2.0;
    public const double DefaultReportCooldownSeconds = 5.0;

    private sealed class ActorTrack
    {
        public DiagVector3 AnchorPosition { get; set; }
        public double AnchorTimeSeconds { get; set; }
        public double? LastReportTimeSeconds { get; set; }
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, ActorTrack> _tracks = new(StringComparer.OrdinalIgnoreCase);

    public StuckActorWatchdog(
        double minTargetDistanceMeters = DefaultMinTargetDistanceMeters,
        double minDisplacementMeters = DefaultMinDisplacementMeters,
        double stuckDurationSeconds = DefaultStuckDurationSeconds,
        double reportCooldownSeconds = DefaultReportCooldownSeconds)
    {
        if (minTargetDistanceMeters < 0.0 || double.IsNaN(minTargetDistanceMeters))
            throw new ArgumentOutOfRangeException(nameof(minTargetDistanceMeters));
        if (minDisplacementMeters < 0.0 || double.IsNaN(minDisplacementMeters))
            throw new ArgumentOutOfRangeException(nameof(minDisplacementMeters));
        if (stuckDurationSeconds <= 0.0 || double.IsNaN(stuckDurationSeconds))
            throw new ArgumentOutOfRangeException(nameof(stuckDurationSeconds));
        if (reportCooldownSeconds < 0.0 || double.IsNaN(reportCooldownSeconds))
            throw new ArgumentOutOfRangeException(nameof(reportCooldownSeconds));

        MinTargetDistanceMeters = minTargetDistanceMeters;
        MinDisplacementMeters = minDisplacementMeters;
        StuckDurationSeconds = stuckDurationSeconds;
        ReportCooldownSeconds = reportCooldownSeconds;
    }

    public double MinTargetDistanceMeters { get; }
    public double MinDisplacementMeters { get; }
    public double StuckDurationSeconds { get; }
    public double ReportCooldownSeconds { get; }

    public int TrackedActorCount
    {
        get
        {
            lock (_gate)
                return _tracks.Count;
        }
    }

    public StuckActorReport? UpdateActor(
        string actorId,
        DiagVector3 position,
        DiagVector3? targetPosition,
        double elapsedSeconds,
        string? state = null,
        bool blockedByDoor = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actorId);

        lock (_gate)
        {
            if (targetPosition is null)
            {
                _tracks.Remove(actorId);
                return null;
            }

            if (!double.IsFinite(elapsedSeconds) || !IsFinite(position) || !IsFinite(targetPosition.Value))
                return null;

            double distanceToTarget = position.DistanceTo(targetPosition.Value);
            if (!double.IsFinite(distanceToTarget))
                return null;
            if (distanceToTarget <= MinTargetDistanceMeters)
            {
                _tracks.Remove(actorId);
                return null;
            }

            if (!_tracks.TryGetValue(actorId, out var track))
            {
                _tracks[actorId] = new ActorTrack
                {
                    AnchorPosition = position,
                    AnchorTimeSeconds = elapsedSeconds,
                };
                return null;
            }

            if (elapsedSeconds < track.AnchorTimeSeconds)
            {
                track.AnchorPosition = position;
                track.AnchorTimeSeconds = elapsedSeconds;
                track.LastReportTimeSeconds = null;
                return null;
            }

            double displacement = position.DistanceTo(track.AnchorPosition);
            if (!double.IsFinite(displacement) || displacement >= MinDisplacementMeters)
            {
                track.AnchorPosition = position;
                track.AnchorTimeSeconds = elapsedSeconds;
                track.LastReportTimeSeconds = null;
                return null;
            }

            double stuckFor = elapsedSeconds - track.AnchorTimeSeconds;
            if (stuckFor < StuckDurationSeconds)
                return null;

            if (track.LastReportTimeSeconds is { } lastReport)
            {
                if (elapsedSeconds < lastReport)
                    track.LastReportTimeSeconds = null;
                else if ((elapsedSeconds - lastReport) < ReportCooldownSeconds)
                    return null;
            }

            track.LastReportTimeSeconds = elapsedSeconds;
            return new StuckActorReport(
                actorId,
                position,
                targetPosition.Value,
                distanceToTarget,
                displacement,
                stuckFor,
                string.IsNullOrWhiteSpace(state) ? null : state,
                blockedByDoor);
        }
    }

    public bool RemoveActor(string actorId)
    {
        if (string.IsNullOrWhiteSpace(actorId))
            return false;
        lock (_gate)
            return _tracks.Remove(actorId);
    }

    public void Clear()
    {
        lock (_gate)
            _tracks.Clear();
    }

    private static bool IsFinite(DiagVector3 v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);
}
