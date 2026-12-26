using System;

namespace OpenCommonwealth.Services.Hkx;

public enum ExplosionArtTickAction
{
    None,
    UpdatePose,
    Expire,
}

public sealed class ExplosionArtPlayback
{
    private double _ageSeconds;
    private double _lastPosedSeconds;
    private float _startTime;
    private float _stopTime;

    public double AgeSeconds => _ageSeconds;
    public double DurationSeconds => _stopTime - _startTime;
    public string? StartCell { get; set; }

    public void Configure(float startTime, float stopTime)
    {
        _startTime = startTime;
        _stopTime = stopTime;
    }

    public ExplosionArtTickAction Step(double deltaSeconds, string? currentCell)
    {
        if (!string.Equals(StartCell, currentCell, StringComparison.Ordinal))
        {
            return ExplosionArtTickAction.Expire;
        }
        if (double.IsFinite(deltaSeconds) && deltaSeconds > 0.0)
        {
            _ageSeconds += deltaSeconds;
        }
        if (!double.IsFinite(DurationSeconds) || _ageSeconds >= DurationSeconds)
        {
            return ExplosionArtTickAction.Expire;
        }
        if (_ageSeconds - _lastPosedSeconds >= ExplosionArtRules.PoseIntervalSeconds)
        {
            _lastPosedSeconds = _ageSeconds;
            return ExplosionArtTickAction.UpdatePose;
        }
        return ExplosionArtTickAction.None;
    }
}

public static class ExplosionArtRules
{
    public const string CacheFolder = "explosion-art";
    public const double PoseIntervalSeconds = 1.0 / 15.0;
    public const string MeshesPrefix = "meshes\\";

    public static bool TryResolveArchive<T>(
        string? model,
        Func<string, bool> exists,
        Func<string, T?> read,
        out string resolvedPath,
        out T value) where T : class
    {
        ArgumentNullException.ThrowIfNull(exists);
        ArgumentNullException.ThrowIfNull(read);

        string clean = string.IsNullOrEmpty(model) ? string.Empty : model.Replace('/', '\\').TrimStart('\\');
        if (clean.Length > 0)
        {
            for (int i = 0; i < 2; i++)
            {
                string candidate = i == 0 ? MeshesPrefix + clean : clean;
                if (exists(candidate) && read(candidate) is { } found)
                {
                    resolvedPath = candidate;
                    value = found;
                    return true;
                }
            }
        }
        resolvedPath = string.Empty;
        value = default!;
        return false;
    }
}
