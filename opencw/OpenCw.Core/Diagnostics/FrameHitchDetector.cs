using System;

namespace OpenCommonwealth.Core.Diagnostics;

public sealed record FrameHitchReport(
    double DeltaMs,
    double ThresholdMs,
    string SceneName,
    int ActiveNodeCount,
    string? ActiveNodeName,
    int HitchCount,
    double MaxDeltaMs);

public sealed class FrameHitchDetector
{
    public const double DefaultThresholdMs = 100.0;

    private readonly object _gate = new();
    private double _thresholdMs;
    private int _hitchCount;
    private double _maxDeltaMs;

    public FrameHitchDetector(double thresholdMs = DefaultThresholdMs)
    {
        ValidateThreshold(thresholdMs);
        _thresholdMs = thresholdMs;
    }

    public double ThresholdMs
    {
        get
        {
            lock (_gate)
                return _thresholdMs;
        }
        set
        {
            ValidateThreshold(value);
            lock (_gate)
                _thresholdMs = value;
        }
    }

    public int HitchCount
    {
        get
        {
            lock (_gate)
                return _hitchCount;
        }
    }

    public double MaxDeltaMs
    {
        get
        {
            lock (_gate)
                return _maxDeltaMs;
        }
    }

    public FrameHitchReport? CheckFrame(
        double deltaMs,
        string? sceneName,
        int activeNodeCount,
        string? activeNodeName = null)
    {
        if (double.IsNaN(deltaMs) || double.IsInfinity(deltaMs) || deltaMs <= 0.0)
            return null;

        lock (_gate)
        {
            if (deltaMs <= _thresholdMs)
                return null;

            _hitchCount++;
            if (deltaMs > _maxDeltaMs)
                _maxDeltaMs = deltaMs;

            return new FrameHitchReport(
                deltaMs,
                _thresholdMs,
                string.IsNullOrWhiteSpace(sceneName) ? "(unknown)" : sceneName,
                Math.Max(0, activeNodeCount),
                string.IsNullOrWhiteSpace(activeNodeName) ? null : activeNodeName,
                _hitchCount,
                _maxDeltaMs);
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _hitchCount = 0;
            _maxDeltaMs = 0.0;
        }
    }

    private static void ValidateThreshold(double thresholdMs)
    {
        if (double.IsNaN(thresholdMs) || double.IsInfinity(thresholdMs) || thresholdMs <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(thresholdMs), thresholdMs, "Threshold must be a finite positive number.");
    }
}
